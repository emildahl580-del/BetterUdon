using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace BetterUdon.Editor
{
    internal sealed partial class BehaviourCodeGenerator
    {
        #region LValues

        private abstract class LValue
        {
            public abstract ITypeSymbol Type { get; }

            /// <summary>Reads the value. When <paramref name="clone"/> is set user structs are copied.</summary>
            public abstract Slot Get(bool clone);

            public abstract void Set(Slot value);
        }

        private sealed class SlotLValue : LValue
        {
            private readonly BehaviourCodeGenerator _owner;
            private readonly Slot _slot;

            public SlotLValue(BehaviourCodeGenerator owner, Slot slot)
            {
                _owner = owner;
                _slot = slot;
            }

            public override ITypeSymbol Type => _slot.Type;

            public override Slot Get(bool clone) => clone ? _owner.MaybeCloneStruct(_slot) : _slot;

            public override void Set(Slot value)
            {
                Slot converted = _owner.ConvertTo(value, _slot.Type);
                _owner.Copy(converted, _slot);
            }
        }

        private sealed class ArrayElementLValue : LValue
        {
            private readonly BehaviourCodeGenerator _owner;
            private readonly Slot _array;
            private readonly Slot _index;
            private readonly ITypeSymbol _elementType;
            private readonly ITypeSymbol _arrayType;

            public ArrayElementLValue(BehaviourCodeGenerator owner, Slot array, Slot index, ITypeSymbol arrayType, ITypeSymbol elementType)
            {
                _owner = owner;
                _array = array;
                _index = index;
                _arrayType = arrayType;
                _elementType = elementType;
            }

            public override ITypeSymbol Type => _elementType;

            public override Slot Get(bool clone)
            {
                Slot result = _owner.NewSlot(_elementType, "elem");
                _owner._asm.Push(_array);
                _owner._asm.Push(_index);
                _owner._asm.Push(result);
                _owner.Extern(UdonExternSignatures.ArrayGet(_arrayType), "array element read");

                return clone ? _owner.MaybeCloneStruct(result) : result;
            }

            public override void Set(Slot value)
            {
                Slot converted = _owner.ConvertTo(value, _elementType);
                _owner._asm.Push(_array);
                _owner._asm.Push(_index);
                _owner._asm.Push(converted);
                _owner.Extern(UdonExternSignatures.ArraySet(_arrayType), "array element write");
            }
        }

        private sealed class StructFieldLValue : LValue
        {
            private readonly BehaviourCodeGenerator _owner;
            private readonly Slot _container;
            private readonly int _index;
            private readonly ITypeSymbol _fieldType;

            public StructFieldLValue(BehaviourCodeGenerator owner, Slot container, int index, ITypeSymbol fieldType)
            {
                _owner = owner;
                _container = container;
                _index = index;
                _fieldType = fieldType;
            }

            public override ITypeSymbol Type => _fieldType;

            public override Slot Get(bool clone)
            {
                Slot result = _owner.NewSlot(_fieldType, "field");
                _owner.PushObjectArrayIndex(_container, _index, result);
                return clone ? _owner.MaybeCloneStruct(result) : result;
            }

            public override void Set(Slot value)
            {
                Slot converted = _owner.ConvertTo(value, _fieldType);
                Slot indexSlot = _owner.IntConstant(_index);
                _owner._asm.Push(_container);
                _owner._asm.Push(indexSlot);
                _owner._asm.Push(converted);
                _owner.Extern("SystemObjectArray.__Set__SystemInt32_SystemObject__SystemVoid", "struct field write");
            }
        }

        /// <summary>
        /// A member of a Unity struct that is itself stored in an array or an object, such as
        /// <c>points[i].y</c>. Reading the struct gives a copy, which has to be stored again.
        /// </summary>
        private sealed class NestedMemberLValue : LValue
        {
            private readonly BehaviourCodeGenerator _owner;
            private readonly LValue _container;
            private readonly Slot _copy;
            private readonly LValue _member;
            private readonly bool _mayBeOutdated;

            public NestedMemberLValue(BehaviourCodeGenerator owner, LValue container, Slot copy, LValue member, bool mayBeOutdated)
            {
                _owner = owner;
                _mayBeOutdated = mayBeOutdated;
                _container = container;
                _copy = copy;
                _member = member;
            }

            public override ITypeSymbol Type => _member.Type;

            public override Slot Get(bool clone) => _member.Get(clone);

            public override void Set(Slot value)
            {
                // The assigned value may have changed another member of the struct.
                if (_mayBeOutdated)
                    _owner.Copy(_container.Get(false), _copy);

                _member.Set(value);
                _container.Set(_copy);
            }
        }

        /// <summary>
        /// An lvalue backed by user code, used for properties that declare their own accessor bodies.
        /// </summary>
        private sealed class CallbackLValue : LValue
        {
            private readonly Func<bool, Slot> _get;
            private readonly Action<Slot> _set;
            private readonly ITypeSymbol _type;

            public CallbackLValue(ITypeSymbol type, Func<bool, Slot> get, Action<Slot> set)
            {
                _type = type;
                _get = get;
                _set = set;
            }

            public override ITypeSymbol Type => _type;

            public override Slot Get(bool clone) => _get(clone);

            public override void Set(Slot value) => _set(value);
        }

        private sealed class ExternMemberLValue : LValue
        {
            private readonly BehaviourCodeGenerator _owner;
            private readonly Slot _instance;
            private readonly string _getSignature;
            private readonly string _setSignature;
            private readonly ITypeSymbol _fieldType;

            public ExternMemberLValue(BehaviourCodeGenerator owner, Slot instance, string getSignature, string setSignature, ITypeSymbol fieldType)
            {
                _owner = owner;
                _instance = instance;
                _getSignature = getSignature;
                _setSignature = setSignature;
                _fieldType = fieldType;
            }

            public override ITypeSymbol Type => _fieldType;

            public override Slot Get(bool clone)
            {
                Slot result = _owner.NewSlot(_fieldType, "memb");
                if (_instance != null)
                    _owner._asm.Push(_instance);

                _owner._asm.Push(result);
                _owner.Extern(_getSignature, "member read");
                return result;
            }

            public override void Set(Slot value)
            {
                Slot converted = _owner.ConvertTo(value, _fieldType);

                if (_instance != null)
                    _owner._asm.Push(_instance);

                _owner._asm.Push(converted);
                _owner.Extern(_setSignature, "member write", ChangedReceiver(_instance));
            }
        }

        #endregion

        #region Helpers

        private void Copy(Slot source, Slot target)
        {
            _asm.Copy(source, target);
        }

        private void Extern(string signature, string context)
        {
            ValidateExtern(signature, context);
            _asm.Extern(signature);
        }

        private void Extern(string signature, string context, int[] byRefInputs)
        {
            ValidateExtern(signature, context);
            _asm.Extern(signature, byRefInputs);
        }

        /// <summary>
        /// A setter of a Unity struct writes into the variable that it is called on. The optimizer has to know, or it
        /// could let the variable share its slot with the constant that it was copied from.
        /// </summary>
        private static int[] ChangedReceiver(Slot receiver) => receiver?.Type?.IsValueType == true ? new[] { 0 } : null;

        private Slot IntConstant(int value)
        {
            Slot constant = ConstantSlot(_intType, value);
            return constant;
        }

        private Slot PushObjectArrayIndex(Slot container, int index, Slot target)
        {
            _asm.Push(container);
            _asm.Push(IntConstant(index));
            _asm.Push(target);
            Extern("SystemObjectArray.__Get__SystemInt32__SystemObject", "struct field read");
            return target;
        }

        private Slots.Scope PushScope()
        {
            Dictionary<ISymbol, Slot> scope = new Dictionary<ISymbol, Slot>(SymbolEqualityComparer.Default);
            _scopes.Add(scope);
            return new Slots.Scope(this, scope);
        }

        internal void PopScope()
        {
            _scopes.RemoveAt(_scopes.Count - 1);
        }

        private Slot DeclareLocal(ISymbol symbol, ITypeSymbol type, string hint = null)
        {
            Slot slot = NewSlot(type, hint ?? symbol.Name);
            _scopes[_scopes.Count - 1][symbol] = slot;
            return slot;
        }

        /// <summary>What the <c>ref</c> variables in scope refer to.</summary>
        private readonly Dictionary<ISymbol, LValue> _referenceVariables =
            new Dictionary<ISymbol, LValue>(SymbolEqualityComparer.Default);

        private Slot FindLocal(ISymbol symbol)
        {
            for (int i = _scopes.Count - 1; i >= 0; i--)
            {
                if (_scopes[i].TryGetValue(symbol, out Slot slot))
                    return slot;
            }

            return null;
        }

        private ITypeSymbol GetType(ExpressionSyntax expression)
        {
            if (expression == null)
                return null;

            TypeInfo info = GetTypeInfo(expression);
            return Substitute(info.Type ?? info.ConvertedType);
        }

        /// <summary>
        /// Roslyn nodes can only be queried through the semantic model of the tree they belong to.
        /// </summary>
        private SemanticModel ModelFor(SyntaxNode node)
        {
            if (node == null || node.SyntaxTree == _model.SyntaxTree)
                return _model;

            foreach (SyntaxTree tree in _model.Compilation.SyntaxTrees)
            {
                if (ReferenceEquals(tree, node.SyntaxTree))
                    return _model.Compilation.GetSemanticModel(node.SyntaxTree);
            }

            bool samePathAsCompilationTree = _model.Compilation.SyntaxTrees.Any(t =>
                string.Equals(t.FilePath, node.SyntaxTree.FilePath, StringComparison.OrdinalIgnoreCase));

            throw new InvalidOperationException(
                $"Syntax node from a tree that is not part of the compilation. Node tree: '{node.SyntaxTree.FilePath}', model tree: '{_model.SyntaxTree.FilePath}', " +
                $"compilation contains {_model.Compilation.SyntaxTrees.Count()} trees, same path present: {samePathAsCompilationTree}.");
        }

        private TypeInfo GetTypeInfo(ExpressionSyntax expression) => ModelFor(expression).GetTypeInfo(expression);

        private SymbolInfo GetSymbolInfo(SyntaxNode node) => ModelFor(node).GetSymbolInfo(node);

        private Microsoft.CodeAnalysis.Optional<object> GetConstantValue(ExpressionSyntax expression) =>
            ModelFor(expression).GetConstantValue(expression);

        private ISymbol GetDeclaredSymbol(SyntaxNode node) => ModelFor(node).GetDeclaredSymbol(node);

        private Slot EmitDiscard(Slot value)
        {
            return value;
        }

        #endregion

        #region Structs

        private StructLayout GetStructLayout(ITypeSymbol type)
        {
            type = Substitute(type);
            if (_structLayouts.TryGetValue(type, out StructLayout layout))
                return layout;

            INamedTypeSymbol named = type as INamedTypeSymbol;
            if (named == null)
                return null;

            layout = new StructLayout(named);
            _structLayouts[type] = layout;
            return layout;
        }

        private Slot MaybeCloneStruct(Slot value)
        {
            if (value?.Type == null || !UdonTypeSystem.IsUserStruct(value.Type))
                return value;

            if (value == _movedStruct)
            {
                _movedStruct = null;
                return value;
            }

            return CloneStruct(value);
        }

        /// <summary>
        /// Creates a new heap object that is a deep copy of <paramref name="source"/>.
        /// </summary>
        private Slot CloneStruct(Slot source)
        {
            StructLayout layout = GetStructLayout(source.Type);
            if (layout == null)
                return source;

            Slot result;
            bool isCopied = _cloneSignature != null;

            if (isCopied)
            {
                result = NewSlot(source.Type, "struct");
                _asm.Push(source);
                _asm.Push(result);
                Extern(_cloneSignature, "struct copy");
            }
            else
            {
                result = NewObjectArraySlot(layout.Fields.Count, source.Type);
            }

            _unsharedStructs.Add(result);

            foreach (IFieldSymbol field in layout.Fields)
            {
                if (isCopied && !UdonTypeSystem.IsUserStruct(field.Type))
                    continue;

                Slot fieldValue = NewSlot(field.Type);
                PushObjectArrayIndex(source, layout.GetIndex(field), fieldValue);

                if (UdonTypeSystem.IsUserStruct(field.Type))
                    fieldValue = CloneStruct(fieldValue);

                StoreStructField(result, layout.GetIndex(field), fieldValue);
            }

            return result;
        }

        private void StoreStructField(Slot container, int index, Slot value)
        {
            _asm.Push(container);
            _asm.Push(IntConstant(index));
            _asm.Push(value);
            Extern("SystemObjectArray.__Set__SystemInt32_SystemObject__SystemVoid", "struct field write");
        }

        private void CreateObjectArray(Slot target, int size)
        {
            _asm.Push(IntConstant(size));
            _asm.Push(target);
            Extern("SystemObjectArray.__ctor__SystemInt32__SystemObjectArray", "struct allocation");
        }

        /// <summary>
        /// Writes the default value for a struct (all fields zero / null) into <paramref name="target"/>.
        /// </summary>
        private void EmitDefaultValue(Slot target, ITypeSymbol type)
        {
            if (UdonTypeSystem.IsUserStruct(type))
            {
                StructLayout layout = GetStructLayout(type);
                if (layout == null)
                    return;

                CreateObjectArray(target, layout.Fields.Count);

                foreach (IFieldSymbol field in layout.Fields)
                {
                    Slot fieldValue = NewSlot(field.Type);
                    EmitDefaultValue(fieldValue, field.Type);
                    StoreStructField(target, layout.GetIndex(field), fieldValue);
                }

                return;
            }

            object defaultValue = GetDefaultValue(type);
            Slot constant = ConstantSlot(type, defaultValue);
            if (target != null && constant != target)
                _asm.Copy(constant, target);
        }

        private object GetDefaultValue(ITypeSymbol type)
        {
            if (type == null)
                return null;

            if (UdonTypeSystem.IsNullable(type, out _))
                return null;

            if (UdonTypeSystem.IsUserStruct(type))
            {
                StructLayout layout = GetStructLayout(type);
                if (layout == null)
                    return null;

                object[] fields = new object[layout.Fields.Count];
                for (int i = 0; i < fields.Length; i++)
                    fields[i] = GetDefaultValue(layout.Fields[i].Type);

                return fields;
            }

            if (type.TypeKind == TypeKind.Enum)
            {
                // User enums are stored as their underlying integer; extern enums keep their real value.
                if (UdonTypeSystem.IsUserEnum(type))
                    return ConvertConstant(0, NumericStorageType(type).SpecialType);

                Type enumType = UdonTypeSystem.ToSystemType(type);
                return enumType != null ? Enum.ToObject(enumType, 0) : 0;
            }

            if (type.IsValueType)
            {
                Type systemType = UdonTypeSystem.ToSystemType(type);
                if (systemType != null)
                    return Activator.CreateInstance(systemType);

                return null;
            }

            return null;
        }

        #endregion

        #region Entry points

        private readonly Dictionary<string, Slot> _parameterSlots = new Dictionary<string, Slot>();

        private Slot GetParameterSlot(string name, ITypeSymbol type)
        {
            if (_parameterSlots.TryGetValue(name, out Slot existing))
                return existing;

            // The VM writes event arguments by their exact symbol name (onPlayerJoinedPlayer,
            // amount__param, ...), so the heap variable cannot use the compiler's mangled names.
            Slot slot = _asm.AddSlot(name, UdonTypeSystem.GetStorageTypeName(type), type);
            slot.IsParameter = true;
            _parameterSlots.Add(name, slot);
            return slot;
        }

        private void EmitEventEntryPoint(UdonEventDefinition definition, IMethodSymbol method)
        {
            _asm.MarkEntryPoint(definition.UdonName);
            _exportedEntryPoints.Add(definition.UdonName);

            // UdonSharp has OnDeserialization() too, without the result.
            bool ignoresResult = definition.UdonName == "_onDeserialization" && method.Parameters.Length == 0;

            if (method.Parameters.Length != definition.ArgumentSymbols.Length && !ignoresResult)
            {
                AddError($"{method.Name} must take {definition.ArgumentSymbols.Length} argument(s) to match the Udon event.", method.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax());
                Halt();
                return;
            }

            ReturnContext returnContext = new ReturnContext { EndLabel = NewLabel("eventEnd") };

            if (definition.UdonName == "_onDisable")
                EmitCoroutinesOnDisable();

            if (IsEnumerator(method.ReturnType))
            {
                EmitCoroutineEvent(definition, method);
                return;
            }

            if (!method.ReturnsVoid)
            {
                Slot returnValue = GetParameterSlot("__returnValue", _objectType);
                returnContext.ReturnSlot = returnValue;
            }

            // The structs have to reflect the values that just arrived before user code runs, and the
            // OnChange callbacks fire before the user's handler sees the new state.
            if (definition.UdonName == "_onDeserialization")
            {
                EmitArrivedValues();
            }
            else if (definition.UdonName == "_onEnable" || definition.UdonName == "_start")
            {
                EmitUnpackBeforeStart();
            }

            using (PushScope())
            {
                List<Slot> arguments = new List<Slot>();
                bool mayStartEvents = method.DeclaringSyntaxReferences[0].GetSyntax().DescendantNodes()
                    .Any(node => node is InvocationExpressionSyntax || node is AssignmentExpressionSyntax);

                for (int i = 0; i < method.Parameters.Length; i++)
                {
                    Slot parameterSlot = GetParameterSlot(definition.ArgumentSymbols[i], method.Parameters[i].Type);

                    if (definition.ArgumentTypes != null)
                        definition.ArgumentTypes[i] = method.Parameters[i].Type;

                    // The same event can run again before this one ends, for example when OnOwnershipTransferred calls
                    // SetOwner. Its arguments are written into the same variables, so the method works on copies.
                    if (mayStartEvents)
                    {
                        Slot argument = parameterSlot;
                        argument.IsParameter = false;
                        argument.IsField = true;
                        parameterSlot = NewSlot(method.Parameters[i].Type, method.Parameters[i].Name);
                        _asm.Copy(argument, parameterSlot);
                    }

                    // The body of a method in a generic base class names the parameters of the definition.
                    _scopes[_scopes.Count - 1][method.OriginalDefinition.Parameters[i]] = parameterSlot;
                    arguments.Add(parameterSlot);
                }

                if (IsRecursiveMethod(method))
                {
                    EmitRecursiveEntryPoint(method, arguments, returnContext.ReturnSlot);
                }
                else
                {
                    foreach (IParameterSymbol parameter in method.OriginalDefinition.Parameters)
                        BoxIfCaptured(parameter);

                    EmitMethodBody(method, returnContext);
                }
            }

            _asm.MarkLabel(returnContext.EndLabel);

            // Packing runs on the way out, so a body that returns early still publishes the structs.
            if (definition.UdonName == "_onPreSerialization")
                EmitBeforeSerialization();
            else if (definition.UdonName == "_start")
                EmitCallbacksAfterStart();

            Halt();
        }

        private void EmitCustomEventEntryPoint(IMethodSymbol method)
        {
            string name = method.Name;
            if (_exportedEntryPoints.Contains(name))
                return;

            // Events win over public methods with the same name.
            if (UdonRegistry.Instance.TryGetEvent(name, out _))
                return;

            _asm.MarkEntryPoint(name);
            _exportedEntryPoints.Add(name);

            if (IsRecursiveMethod(method))
            {
                EmitRecursiveEntryPoint(method, new List<Slot>(), null);
                Halt();
                return;
            }

            ReturnContext returnContext = new ReturnContext { EndLabel = NewLabel("methodEnd") };

            using (PushScope())
            {
                EmitMethodBody(method, returnContext);
            }

            _asm.MarkLabel(returnContext.EndLabel);
            Halt();
        }

        private void EmitMethodBody(IMethodSymbol method, ReturnContext returnContext)
        {
            if (method.DeclaringSyntaxReferences.Length == 0)
                return;

            SyntaxNode node = method.DeclaringSyntaxReferences[0].GetSyntax();

            if (method.IsAsync && !_compilesAsyncBody)
            {
                EmitAsyncCall(method, returnContext, node);
                return;
            }

            _compilesAsyncBody = false;

            BlockSyntax body = null;
            ExpressionSyntax expressionBody = null;

            if (node is MethodDeclarationSyntax methodDeclaration)
            {
                body = methodDeclaration.Body;
                expressionBody = methodDeclaration.ExpressionBody?.Expression;
            }
            else if (node is ConstructorDeclarationSyntax constructorDeclaration)
            {
                body = constructorDeclaration.Body;
                expressionBody = constructorDeclaration.ExpressionBody?.Expression;

                if (!method.IsStatic)
                    EmitConstructorInitializer(method, constructorDeclaration);
            }
            else if (node is OperatorDeclarationSyntax || node is ConversionOperatorDeclarationSyntax)
            {
                BaseMethodDeclarationSyntax operatorDeclaration = (BaseMethodDeclarationSyntax)node;
                body = operatorDeclaration.Body;
                expressionBody = operatorDeclaration.ExpressionBody?.Expression;
            }
            else if (node is LocalFunctionStatementSyntax localFunction)
            {
                body = localFunction.Body;
                expressionBody = localFunction.ExpressionBody?.Expression;
            }
            else if (node is AccessorDeclarationSyntax accessorDeclaration)
            {
                body = accessorDeclaration.Body;
                expressionBody = accessorDeclaration.ExpressionBody?.Expression;
            }
            else if (node is ArrowExpressionClauseSyntax arrowClause)
            {
                // The getter of an expression bodied property.
                expressionBody = arrowClause.Expression;
            }
            else if (node is ParenthesizedLambdaExpressionSyntax parenthesizedLambda)
            {
                body = parenthesizedLambda.Block;
                expressionBody = parenthesizedLambda.ExpressionBody;
            }
            else if (node is SimpleLambdaExpressionSyntax simpleLambda)
            {
                body = simpleLambda.Block;
                expressionBody = simpleLambda.ExpressionBody;
            }
            else if (node is AnonymousMethodExpressionSyntax anonymousMethod)
            {
                body = anonymousMethod.Block;
            }

            if (body == null)
            {
                if (expressionBody != null)
                {
                    Slot value = EmitExpression(expressionBody);

                    if (returnContext.ReturnSlot != null)
                        Move(value, moved => Copy(ConvertTo(moved, method.IsAsync ? returnContext.ReturnSlot.Type : method.ReturnType), returnContext.ReturnSlot));

                    return;
                }

                return;
            }

            returnContext.Cleanups = _cleanups.Count;
            _returns.Push(returnContext);
            EmitBlock(body);
            _returns.Pop();
        }

        private void Halt() => _asm.Halt();

        #endregion

        #region Statements

        private void EmitBlock(BlockSyntax block)
        {
            using (PushScope())
            {
                EmitStatements(block.Statements, 0);
            }
        }

        private void EmitStatement(StatementSyntax statement)
        {
            _currentNode = statement;

            if (statement is CommonForEachStatementSyntax { AwaitKeyword: { RawKind: not 0 } } ||
                statement is UsingStatementSyntax { AwaitKeyword: { RawKind: not 0 } } ||
                statement is LocalDeclarationStatementSyntax { AwaitKeyword: { RawKind: not 0 } })
            {
                AddError("'await foreach' and 'await using' are not supported.", statement);
                return;
            }

            switch (statement)
            {
                case BlockSyntax block:
                    EmitBlock(block);
                    break;

                case LocalDeclarationStatementSyntax localDeclaration:
                    EmitLocalDeclaration(localDeclaration);
                    break;

                case ExpressionStatementSyntax expressionStatement:
                    EmitExpression(expressionStatement.Expression);
                    break;

                case IfStatementSyntax ifStatement:
                    EmitIf(ifStatement);
                    break;

                case WhileStatementSyntax whileStatement:
                    EmitWhile(whileStatement);
                    break;

                case DoStatementSyntax doStatement:
                    EmitDo(doStatement);
                    break;

                case ForStatementSyntax forStatement:
                    EmitFor(forStatement);
                    break;

                case CommonForEachStatementSyntax forEachStatement:
                    EmitForEach(forEachStatement);
                    break;

                case ReturnStatementSyntax returnStatement:
                    EmitReturn(returnStatement);
                    break;

                case YieldStatementSyntax yieldStatement:
                    EmitYield(yieldStatement);
                    break;

                case BreakStatementSyntax _:
                    if (_loops.Count > 0)
                    {
                        EmitCleanups(_loops.Peek().BreakCleanups);
                        _asm.Jump(_loops.Peek().BreakLabel);
                    }

                    break;

                case ContinueStatementSyntax _:
                    if (_loops.Count > 0)
                    {
                        EmitCleanups(_loops.Peek().ContinueCleanups);
                        _asm.Jump(_loops.Peek().ContinueLabel);
                    }

                    break;

                case SwitchStatementSyntax switchStatement:
                    EmitSwitch(switchStatement);
                    break;

                case EmptyStatementSyntax _:
                    break;

                case ThrowStatementSyntax throwStatement:
                    EmitThrow(throwStatement.Expression, throwStatement);
                    break;

                case TryStatementSyntax tryStatement:
                    EmitTry(tryStatement);
                    break;

                case UsingStatementSyntax usingStatement:
                    EmitUsing(usingStatement);
                    break;

                case GotoStatementSyntax gotoStatement:
                    EmitGoto(gotoStatement);
                    break;

                case LabeledStatementSyntax labeled:
                    EmitLabeled(labeled);
                    break;

                case CheckedStatementSyntax checkedStatement:
                    EmitBlock(checkedStatement.Block);
                    break;

                case LockStatementSyntax lockStatement:
                    // Udon runs one event at a time, so nothing has to be locked.
                    EmitExpression(lockStatement.Expression);
                    EmitStatement(lockStatement.Statement);
                    break;

                case LocalFunctionStatementSyntax _:
                    // Local functions are inlined at their call sites, the declaration itself emits
                    // no code.
                    break;

                default:
                    AddError($"Unsupported statement '{statement.Kind()}'.", statement);
                    break;
            }
        }

        private void EmitLocalDeclaration(LocalDeclarationStatementSyntax declaration) => EmitVariables(declaration.Declaration);

        private void EmitVariables(VariableDeclarationSyntax declaration)
        {
            if (declaration.Type is RefTypeSyntax)
            {
                EmitReferenceVariables(declaration);
                return;
            }

            ITypeSymbol declaredType = Substitute(GetTypeInfo(declaration.Type).Type);

            foreach (VariableDeclaratorSyntax declarator in declaration.Variables)
            {
                ILocalSymbol localSymbol = GetDeclaredSymbol(declarator) as ILocalSymbol;
                ITypeSymbol type = Substitute(localSymbol?.Type ?? declaredType);

                if (localSymbol == null) continue;

                if (TryDeclareQuery(localSymbol, declarator.Initializer?.Value, declarator))
                    continue;

                Slot slot = DeclareLocal(localSymbol, type, declarator.Identifier.ValueText);

                // The Udon heap is shared between invocations of the same program, so locals have to be
                // reset to their default value every time the declaration is executed.
                if (!ReplacesWholeStruct(localSymbol, type, declarator.Initializer))
                    EmitDefaultValue(slot, type);

                if (declarator.Initializer != null)
                    EmitVariableInitializer(localSymbol, slot, declarator.Initializer.Value, declarator);

                BoxIfCaptured(localSymbol);
            }
        }

        /// <summary>
        /// <c>ref int x = ref values[i]</c>. The variable is another name for <c>values[i]</c>, with the array
        /// and index of this moment.
        /// </summary>
        private void EmitReferenceVariables(VariableDeclarationSyntax declaration)
        {
            foreach (VariableDeclaratorSyntax declarator in declaration.Variables)
            {
                LValue target = declarator.Initializer?.Value is RefExpressionSyntax reference
                    ? EmitHeldLValue(reference.Expression, true)
                    : null;

                if (target != null)
                    _referenceVariables[GetDeclaredSymbol(declarator)] = target;
                else if (declarator.Initializer?.Value is RefExpressionSyntax { Expression: InvocationExpressionSyntax call })
                    AddError(DescribeUnassignable(call), declarator);
                else
                    AddError($"'{declarator.Identifier.ValueText}' has to refer to a variable, a field or an element of an array or list.", declarator);
            }
        }

        private bool TryGetVariable(ISymbol symbol, out LValue variable)
        {
            if (_referenceVariables.TryGetValue(symbol, out variable))
                return true;

            Slot local = FindLocal(symbol);
            variable = local == null ? null : LocalLValue(local);
            return variable != null;
        }

        private void EmitVariableInitializer(ILocalSymbol local, Slot slot, ExpressionSyntax initializer, SyntaxNode node)
        {
            // A lambda that refers to the variable it initialises needs the box before it is created.
            if (IsCaptured(local) && initializer.DescendantNodesAndSelf().OfType<AnonymousFunctionExpressionSyntax>().Any())
            {
                BoxIfCaptured(local);
                LValue target = LocalLValue(FindLocal(local));

                if (!TryEmitDelegateAssignment(target, initializer, node))
                    SetIfPresent(target, EmitInitializerValue(initializer, slot.Type));

                return;
            }

            if (!TryEmitDelegateLocalInitializer(slot, slot.Type, initializer, node))
                Move(EmitInitializerValue(initializer, slot.Type), value => SetIfPresent(new SlotLValue(this, slot), value));
        }

        /// <summary>An error path can produce no value; the diagnostic has already been reported.</summary>
        private static void SetIfPresent(LValue target, Slot value)
        {
            if (value != null)
                target.Set(value);
        }

        /// <summary><c>int[] a = { 1, 2 }</c> has no expression of its own, only the declared type.</summary>
        private Slot EmitInitializerValue(ExpressionSyntax initializer, ITypeSymbol type)
        {
            return initializer is InitializerExpressionSyntax arrayInitializer && type is IArrayTypeSymbol
                ? EmitArrayInitializer(arrayInitializer, type, initializer)
                : EmitExpression(initializer);
        }

        private void EmitIf(IfStatementSyntax ifStatement)
        {
            string elseLabel = NewLabel("else");
            string endLabel = NewLabel("endif");

            Slot condition = EmitCondition(ifStatement.Condition);
            _asm.JumpIfFalse(condition, elseLabel);

            EmitStatement(ifStatement.Statement);

            if (ifStatement.Else != null)
            {
                _asm.Jump(endLabel);
                _asm.MarkLabel(elseLabel);
                EmitStatement(ifStatement.Else.Statement);
                _asm.MarkLabel(endLabel);
            }
            else
            {
                _asm.MarkLabel(elseLabel);
            }
        }

        private Slot EmitCondition(ExpressionSyntax expression)
        {
            Slot value = EmitExpression(expression);
            ITypeSymbol type = GetType(expression);

            // A type can declare 'operator true' instead of a conversion to bool.
            if (value != null && UdonTypeSystem.HasLayout(type) && value.Type?.SpecialType != SpecialType.System_Boolean &&
                FindOperator(type, "op_True") is IMethodSymbol isTrue)
                return InlineMethod(isTrue, null, new List<Slot> { value }, expression);

            return ConvertTo(value, _boolType, false);
        }

        private void EmitWhile(WhileStatementSyntax whileStatement)
        {
            string conditionLabel = NewLabel("whileCond");
            string endLabel = NewLabel("whileEnd");

            _asm.MarkLabel(conditionLabel);
            Slot condition = EmitCondition(whileStatement.Condition);
            _asm.JumpIfFalse(condition, endLabel);

            PushLoop(endLabel, conditionLabel);
            EmitStatement(whileStatement.Statement);
            _loops.Pop();

            _asm.Jump(conditionLabel);
            _asm.MarkLabel(endLabel);
        }

        private void EmitDo(DoStatementSyntax doStatement)
        {
            string bodyLabel = NewLabel("doBody");
            string conditionLabel = NewLabel("doCond");
            string endLabel = NewLabel("doEnd");

            _asm.MarkLabel(bodyLabel);

            PushLoop(endLabel, conditionLabel);
            EmitStatement(doStatement.Statement);
            _loops.Pop();

            _asm.MarkLabel(conditionLabel);
            Slot condition = EmitCondition(doStatement.Condition);
            _asm.JumpIfFalse(condition, endLabel);
            _asm.Jump(bodyLabel);
            _asm.MarkLabel(endLabel);
        }

        private void EmitFor(ForStatementSyntax forStatement)
        {
            using (PushScope())
            {
                if (forStatement.Declaration != null)
                {
                    foreach (VariableDeclaratorSyntax declarator in forStatement.Declaration.Variables)
                    {
                        ILocalSymbol localSymbol = GetDeclaredSymbol(declarator) as ILocalSymbol;
                        ITypeSymbol type = Substitute(localSymbol?.Type);

                        if (localSymbol == null) continue;
                Slot slot = DeclareLocal(localSymbol, type, declarator.Identifier.ValueText);
                        EmitDefaultValue(slot, type);

                        if (declarator.Initializer != null)
                            EmitVariableInitializer(localSymbol, slot, declarator.Initializer.Value, declarator);

                        BoxIfCaptured(localSymbol);
                    }
                }

                foreach (ExpressionSyntax initializer in forStatement.Initializers)
                    EmitExpression(initializer);

                string conditionLabel = NewLabel("forCond");
                string incrementLabel = NewLabel("forInc");
                string endLabel = NewLabel("forEnd");

                _asm.MarkLabel(conditionLabel);

                if (forStatement.Condition != null)
                {
                    Slot condition = EmitCondition(forStatement.Condition);
                    _asm.JumpIfFalse(condition, endLabel);
                }

                PushLoop(endLabel, incrementLabel);
                EmitStatement(forStatement.Statement);
                _loops.Pop();

                _asm.MarkLabel(incrementLabel);
                foreach (ExpressionSyntax incrementor in forStatement.Incrementors)
                    EmitExpression(incrementor);

                _asm.Jump(conditionLabel);
                _asm.MarkLabel(endLabel);
            }
        }

        private void EmitReturn(ReturnStatementSyntax returnStatement)
        {
            if (_returns.Count == 0)
                return;

            ReturnContext context = _returns.Peek();

            if (returnStatement.Expression != null && context.ReturnSlot != null)
            {
                Slot value = EmitExpression(returnStatement.Expression);
                Move(value, moved => Copy(ConvertTo(moved, context.ReturnSlot.Type), context.ReturnSlot));
            }

            EmitCleanups(context.Cleanups);
            _asm.Jump(context.EndLabel);
        }

        #endregion
    }

    internal static class Slots
    {
        internal sealed class Scope : IDisposable
        {
            private readonly BehaviourCodeGenerator _owner;
            public readonly Dictionary<ISymbol, Slot> Values;

            public Scope(BehaviourCodeGenerator owner, Dictionary<ISymbol, Slot> values)
            {
                _owner = owner;
                Values = values;
            }

            public void Dispose() => _owner.PopScope();
        }
    }
}
