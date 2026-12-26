using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace BetterUdon.Editor
{
    /// <summary>
    /// Static fields, auto properties and events declared in the project.
    ///
    /// A static variable is a heap slot of the program that uses it, created on first use. Udon programs
    /// cannot share memory, so every behaviour has its own copy.
    ///
    /// Initializers that are known while compiling become initial heap values. When a type has one that
    /// is not (<c>new List&lt;int&gt;()</c>), it and the initializers below it run once, before the first
    /// entry point that the behaviour receives. Variables of the behaviour itself use the same mechanism.
    /// </summary>
    internal sealed partial class BehaviourCodeGenerator
    {
        private sealed class StaticType
        {
            /// <summary>Fields whose initializers run in the program, in source order.</summary>
            public readonly List<IFieldSymbol> RuntimeFields = new List<IFieldSymbol>();

            /// <summary>Types whose static variables the initializers use, so they have to run first.</summary>
            public readonly List<StaticType> Dependencies = new List<StaticType>();

            public List<AssemblyBuilder.Line> Code;
            public bool Ordered;

            /// <summary>Null for the variables of the behaviour itself.</summary>
            public INamedTypeSymbol Type;
            public IMethodSymbol Constructor;
        }

        private readonly Dictionary<ISymbol, Slot> _staticSlots = new Dictionary<ISymbol, Slot>(SymbolEqualityComparer.Default);

        private readonly Dictionary<ITypeSymbol, StaticType> _staticTypes =
            new Dictionary<ITypeSymbol, StaticType>(SymbolEqualityComparer.Default);

        private readonly List<StaticType> _runtimeStaticTypes = new List<StaticType>();
        private StaticType _initializingStaticType;

        /// <summary>The slot of a static variable declared in the project, for reading and writing.</summary>
        private bool TryGetStaticSlot(ISymbol symbol, out Slot slot)
        {
            slot = null;

            if (symbol == null || !symbol.IsStatic || symbol.ContainingType == null ||
                symbol.ContainingType.DeclaringSyntaxReferences.Length == 0 ||
                UdonTypeSystem.IsExternAssembly(symbol.ContainingAssembly))
                return false;

            // Every set of type arguments has its own variables.
            symbol = SubstituteMember(symbol);
            ITypeSymbol type;

            switch (symbol)
            {
                // Members of an enum are constants too.
                case IFieldSymbol field when !field.IsConst:
                    type = field.Type;
                    break;
                case IPropertySymbol property when GetBackingField(property) is IFieldSymbol backing:
                    symbol = backing;
                    type = property.Type;
                    break;
                case IEventSymbol eventSymbol:
                    type = eventSymbol.Type;
                    break;
                default:
                    return false;
            }

            StaticType owner = UseStaticType(symbol.ContainingType);

            if (!_staticSlots.TryGetValue(symbol, out slot))
                slot = CreateStaticSlot(symbol, type, owner);

            return true;
        }

        private StaticType UseStaticType(INamedTypeSymbol type)
        {
            StaticType owner = GetStaticType(type);

            if (_initializingStaticType != null && owner != _initializingStaticType &&
                !_initializingStaticType.Dependencies.Contains(owner))
                _initializingStaticType.Dependencies.Add(owner);

            return owner;
        }

        /// <summary>
        /// A static constructor also runs when a static method or a constructor of its type is used. Like
        /// the initializers, it runs before the first event instead of right before the first use.
        /// </summary>
        private void RunStaticConstructor(INamedTypeSymbol type)
        {
            if (type != null && type.StaticConstructors.Any(constructor => !constructor.IsImplicitlyDeclared))
                UseStaticType((INamedTypeSymbol)Substitute(type));
        }

        private Slot CreateStaticSlot(ISymbol symbol, ITypeSymbol type, StaticType owner)
        {
            string name = symbol is IFieldSymbol named ? GetSlotName(named) : symbol.Name;
            Slot slot = _asm.AddSlot("__static_" + UdonTypeSystem.Sanitize(symbol.ContainingType.Name + "_" + name) + "_" + _slotCounter++,
                UdonTypeSystem.GetStorageTypeName(type), type);

            _staticSlots.Add(symbol, slot);

            if (symbol is IFieldSymbol field)
                slot.InitialValue = owner.RuntimeFields.Contains(field) ? GetDefaultValue(type) : EvaluateFieldInitializer(field);
            else
                slot.InitialValue = new object[0];

            return slot;
        }

        /// <summary>Finds out on first use which initializers of a type have to run in the program.</summary>
        private StaticType GetStaticType(INamedTypeSymbol type)
        {
            if (_staticTypes.TryGetValue(type, out StaticType result))
                return result;

            result = new StaticType { Type = type };
            _staticTypes.Add(type, result);

            result.Constructor = type.StaticConstructors.FirstOrDefault(c => !c.IsImplicitlyDeclared);

            foreach (IFieldSymbol field in type.GetMembers().OfType<IFieldSymbol>()
                         .Where(f => f.IsStatic && !f.IsConst && GetFieldInitializer(f) != null)
                         .OrderBy(f => GetFieldInitializer(f).SyntaxTree.FilePath, System.StringComparer.Ordinal)
                         .ThenBy(f => GetFieldInitializer(f).SpanStart))
            {
                // An initializer below one that runs in the program must not take effect before it.
                if (result.RuntimeFields.Count > 0 || !IsKnownWhileCompiling(field))
                    result.RuntimeFields.Add(field);
            }

            if (result.RuntimeFields.Count > 0 || result.Constructor != null)
            {
                _runtimeStaticTypes.Add(result);
                EmitStaticInitializers(result);
            }

            return result;
        }

        private readonly StaticType _behaviourFields = new StaticType();

        /// <summary>
        /// A variable of the behaviour can be initialized in the program too, unless its value comes from
        /// the inspector or the network, which would be overwritten.
        /// </summary>
        private bool InitializeInProgram(IFieldSymbol field, bool isSetFromOutside)
        {
            if (isSetFromOutside || GetFieldInitializer(field) == null || IsKnownWhileCompiling(field))
                return false;

            _behaviourFields.RuntimeFields.Add(field);
            return true;
        }

        private void EmitBehaviourFieldInitializers()
        {
            RunStaticConstructor(_behaviourType);

            if (_behaviourFields.RuntimeFields.Count == 0)
                return;

            _runtimeStaticTypes.Add(_behaviourFields);
            EmitStaticInitializers(_behaviourFields);
        }

        private bool IsKnownWhileCompiling(IFieldSymbol field)
        {
            if (IsMultidimensional(field.Type))
                return false;

            int diagnostics = _diagnostics.Count;
            EvaluateFieldInitializer(field);

            if (_diagnostics.Count == diagnostics)
                return true;

            _diagnostics.RemoveRange(diagnostics, _diagnostics.Count - diagnostics);
            return false;
        }

        /// <summary>The initializer of a field, or of the auto property it belongs to.</summary>
        private static ExpressionSyntax GetFieldInitializer(IFieldSymbol field)
        {
            ISymbol declared = field.AssociatedSymbol is IPropertySymbol property ? (ISymbol)property : field;

            switch (declared.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax())
            {
                case VariableDeclaratorSyntax declarator: return declarator.Initializer?.Value;
                case PropertyDeclarationSyntax declaration: return declaration.Initializer?.Value;
                default: return null;
            }
        }

        /// <summary>
        /// Compiles what the entry points only referred to: callable blocks, and static initializers, which
        /// go in front of the entry points.
        /// </summary>
        private void EmitDeferredCode()
        {
            // Compiling a handler or a method can call further ones.
            do
            {
                while (_pendingRecursiveBlocks.Count > 0)
                    EmitRecursiveBlock(_pendingRecursiveBlocks.Dequeue());

                EmitPendingHelpers();
            }
            while (CreateMissingDispatchers() | EmitPendingDelegateHandlers() | EmitPendingObjectDispatchers() | EmitPendingEnumerators() |
                   EmitPendingTaskEvents());

            EmitDelegateEntryPoints();
            FinishDelegateDispatchers();
            FinishObjectDispatchers();
            FinishEnumerators();
            RemoveUnneededFrames();
            EmitSuspensions();

            if (_runtimeStaticTypes.Count > 0)
                EmitStaticInitialization();
        }

        /// <summary>
        /// Compiled at the first use of the type, in the middle of other code, and set aside until every
        /// entry point is known. Compiling early makes delegates in the initializers known to later calls.
        /// </summary>
        private void EmitStaticInitializers(StaticType type)
        {
            int start = _asm.Lines.Count;
            StaticType previousType = _initializingStaticType;
            Slot previousThis = _thisSlot;
            bool previousThisIsStruct = _thisIsStruct;
            Slot previousReceiver = _remoteReceiver;
            ITypeSymbol previousRemoteType = _remoteType;
            CallableBlock previousBlock = _currentBlock;
            List<IMethodSymbol> methodsInProgress = _methodsInProgress.ToList();

            _initializingStaticType = type;
            _thisSlot = _udonThisSlot;
            _thisIsStruct = false;
            _remoteReceiver = null;
            _remoteType = null;
            _currentBlock = null;
            _methodsInProgress.Clear();
            PushTypeParameterMap(type.Type);

            try
            {
                using (PushScope())
                {
                    foreach (IFieldSymbol field in type.RuntimeFields)
                    {
                        if (!_fieldSlots.TryGetValue(field, out Slot slot))
                            TryGetStaticSlot(field, out slot);

                        ExpressionSyntax initializer = GetFieldInitializer(field);

                        if (!TryEmitDelegateLocalInitializer(slot, slot.Type, initializer, initializer))
                            SetIfPresent(new SlotLValue(this, slot), EmitInitializerValue(initializer, slot.Type));
                    }

                    if (type.Constructor != null)
                    {
                        ReturnContext returnContext = new ReturnContext { EndLabel = NewLabel("staticConstructorEnd") };
                        EmitMethodBody(type.Constructor, returnContext);
                        _asm.MarkLabel(returnContext.EndLabel);
                    }
                }
            }
            finally
            {
                PopTypeParameterMap();
                _initializingStaticType = previousType;
                _thisSlot = previousThis;
                _thisIsStruct = previousThisIsStruct;
                _remoteReceiver = previousReceiver;
                _remoteType = previousRemoteType;
                _currentBlock = previousBlock;
                _methodsInProgress.UnionWith(methodsInProgress);
            }

            type.Code = TakeLines(start);
        }

        /// <summary>
        /// Every entry point starts with a check that jumps to the initializers the first time. They exist
        /// once in the program and find their way back by the number of the entry point, which unlike a
        /// return address leaves the program readable for the optimizer.
        /// </summary>
        private void EmitStaticInitialization()
        {
            Slot ready = _asm.AddSlot("__staticsReady", "SystemBoolean", _boolType);
            ready.InitialValue = false;
            Slot entry = NewSlot(_intType, "staticsEntry");

            string initializeLabel = NewLabel("staticsInitialize");
            List<string> entryNames = _asm.Lines.Where(line => line.EmitLabel).Select(line => line.Label).ToList();
            List<string> resumeLabels = new List<string>();

            foreach (string name in entryNames)
            {
                string firstTime = NewLabel("staticsFirst");
                string resume = NewLabel("staticsResume");
                resumeLabels.Add(resume);

                int start = _asm.Lines.Count;
                _asm.JumpIfFalse(ready, firstTime);
                _asm.MarkLabel(resume);
                List<AssemblyBuilder.Line> check = TakeLines(start);
                _asm.Lines.InsertRange(_asm.Lines.FindIndex(line => line.EmitLabel && line.Label == name) + 1, check);

                _asm.MarkLabel(firstTime);
                Copy(IntConstant(resumeLabels.Count - 1), entry);
                _asm.Jump(initializeLabel);
            }

            _asm.MarkLabel(initializeLabel);
            Copy(ConstantSlot(_boolType, true), ready);

            foreach (StaticType type in _runtimeStaticTypes)
                AppendStaticInitializers(type);

            for (int i = 0; i < resumeLabels.Count - 1; i++)
            {
                string next = NewLabel("staticsNext");
                _asm.JumpIfFalse(EmitBinaryOperator(entry, IntConstant(i), _intType, "op_Equality", _boolType, null), next);
                _asm.Jump(resumeLabels[i]);
                _asm.MarkLabel(next);
            }

            _asm.Jump(resumeLabels[resumeLabels.Count - 1]);
        }

        private void AppendStaticInitializers(StaticType type)
        {
            if (type.Ordered)
                return;

            type.Ordered = true;

            foreach (StaticType dependency in type.Dependencies)
                AppendStaticInitializers(dependency);

            if (type.Code != null)
                _asm.Lines.AddRange(type.Code);
        }

        private List<AssemblyBuilder.Line> TakeLines(int start)
        {
            List<AssemblyBuilder.Line> lines = _asm.Lines.GetRange(start, _asm.Lines.Count - start);
            _asm.Lines.RemoveRange(start, lines.Count);
            return lines;
        }

        /// <summary>
        /// <c>value.Extension()</c> is a call of a static method whose first argument is the receiver.
        /// </summary>
        private static IMethodSymbol UnreduceExtension(IMethodSymbol method)
        {
            IMethodSymbol definition = method.ReducedFrom;

            return definition.IsGenericMethod && definition.TypeParameters.Length == method.TypeArguments.Length
                ? definition.Construct(method.TypeArguments.ToArray())
                : definition;
        }
    }
}
