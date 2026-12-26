using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace BetterUdon.Editor
{
    /// <summary>
    /// Virtual and interface calls on objects of the project's own classes.
    ///
    /// Each called member has one dispatcher, a callable block that compares the class name in the object
    /// with every class it can be and runs the matching implementation. Like the delegate dispatchers they
    /// are filled in at the end, so a class counts even if it is first created further down. Being a block
    /// also lets an implementation call the same member on other objects, as trees do.
    ///
    /// A member that no class overrides is called directly.
    /// </summary>
    internal sealed partial class BehaviourCodeGenerator
    {
        private sealed class ObjectDispatcher
        {
            /// <summary>The called member, or null for a type test.</summary>
            public IMethodSymbol Method;
            public INamedTypeSymbol Type;
            public CallableBlock Block;
            public Slot Marker;
            public string EndLabel;
            public int SharedLocals;
            public readonly HashSet<ITypeSymbol> Compiled = new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default);
            public readonly List<AssemblyBuilder.Line> Code = new List<AssemblyBuilder.Line>();
        }

        private readonly List<ObjectDispatcher> _objectDispatchers = new List<ObjectDispatcher>();

        private readonly Dictionary<ITypeSymbol, bool> _typesWithObjects = new Dictionary<ITypeSymbol, bool>(SymbolEqualityComparer.Default);
        private List<INamedTypeSymbol> _projectClasses;

        #region Classes of the project

        /// <summary>Every class whose objects are arrays, with generic classes as their definition.</summary>
        private List<INamedTypeSymbol> GetProjectClasses()
        {
            if (_projectClasses == null)
            {
                _projectClasses = new List<INamedTypeSymbol>();
                CollectClasses(_model.Compilation.Assembly.GlobalNamespace, _projectClasses);
            }

            return _projectClasses;
        }

        private static void CollectClasses(INamespaceOrTypeSymbol container, List<INamedTypeSymbol> classes)
        {
            foreach (INamespaceOrTypeSymbol member in container.GetMembers().OfType<INamespaceOrTypeSymbol>())
            {
                // Compiled for the package itself. No object of these is ever printed or called through a base class.
                if (member is INamespaceSymbol && member.ToDisplayString() == CompiledNamespace)
                    continue;

                if (member is INamedTypeSymbol type && UdonTypeSystem.IsUserClass(type))
                    classes.Add(type);

                CollectClasses(member, classes);
            }
        }

        private static bool IsInsideGeneric(INamedTypeSymbol type)
        {
            for (; type != null; type = type.ContainingType)
            {
                if (type.IsGenericType)
                    return true;
            }

            return false;
        }

        /// <summary>The classes an object of static type <paramref name="type"/> can have.</summary>
        private List<INamedTypeSymbol> GetPossibleClasses(ITypeSymbol type)
        {
            return GetProjectClasses().Where(candidate => !candidate.IsAbstract && !IsInsideGeneric(candidate))
                .Concat(GetConstructedClasses())
                .Where(candidate => IsAssignableTo(candidate, type))
                .ToList();
        }

        /// <summary>True when a class is, inherits or implements a type, ignoring type arguments.</summary>
        private static bool DerivesFromDefinition(INamedTypeSymbol type, ITypeSymbol ancestor)
        {
            if (ancestor.TypeKind == TypeKind.Interface)
                return type.AllInterfaces.Any(i => SymbolEqualityComparer.Default.Equals(i.OriginalDefinition, ancestor.OriginalDefinition));

            for (; type != null; type = type.BaseType)
            {
                if (SymbolEqualityComparer.Default.Equals(type.OriginalDefinition, ancestor.OriginalDefinition))
                    return true;
            }

            return false;
        }

        /// <summary>True for an interface that a class of the project implements.</summary>
        private bool IsObjectInterface(ITypeSymbol type)
        {
            if (type?.TypeKind != TypeKind.Interface)
                return false;

            if (!_typesWithObjects.TryGetValue(type, out bool result))
            {
                result = GetProjectClasses().Any(candidate => DerivesFromDefinition(candidate, type));
                _typesWithObjects.Add(type, result);
            }

            return result;
        }

        private bool IsBehaviourInterface(ITypeSymbol type)
        {
            return type.TypeKind == TypeKind.Interface && GetDispatchBehaviourTypes().Any(candidate => IsAssignableTo(candidate, type));
        }

        /// <summary>
        /// True when a value of this type can only be null or an object of a project class. An interface of
        /// .NET, such as <c>IComparable</c>, can also hold a number or text.
        /// </summary>
        private bool IsAlwaysObject(ITypeSymbol type)
        {
            return UdonTypeSystem.IsUserClass(type) ||
                   UdonTypeSystem.IsUserInterface(type) && IsObjectInterface(type) && !IsBehaviourInterface(type);
        }

        #endregion

        #region Calls

        private static bool IsPolymorphic(IMethodSymbol method)
        {
            return method != null && !method.IsStatic && !method.IsSealed &&
                   (method.IsVirtual || method.IsAbstract || method.IsOverride);
        }

        /// <summary>A property of a class whose accessors may be overridden.</summary>
        private bool IsVirtualObjectProperty(IPropertySymbol property)
        {
            return !property.IsStatic && (property.IsVirtual || property.IsAbstract || property.IsOverride) &&
                   UdonTypeSystem.IsUserClass(property.ContainingType);
        }

        /// <summary>The same member of the type with its type parameters filled in.</summary>
        private T SubstituteMember<T>(T member) where T : class, ISymbol
        {
            ITypeSymbol containing = Substitute(member.ContainingType);
            T result = member;

            if (!SymbolEqualityComparer.Default.Equals(containing, member.ContainingType))
                result = containing.GetMembers(member.Name).OfType<T>()
                    .FirstOrDefault(m => SymbolEqualityComparer.Default.Equals(m.OriginalDefinition, member.OriginalDefinition)) ?? member;

            return result is IMethodSymbol { IsGenericMethod: true } generic && member is IMethodSymbol method
                ? (T)generic.ConstructedFrom.Construct(method.TypeArguments.Select(Substitute).ToArray())
                : result;
        }

        /// <summary>The method with the type arguments of <paramref name="call"/>, when it is generic.</summary>
        private static IMethodSymbol ConstructLike(IMethodSymbol method, IMethodSymbol call)
        {
            return method != null && method.IsGenericMethod && method.TypeParameters.Length == call.TypeArguments.Length
                ? method.ConstructedFrom.Construct(call.TypeArguments.ToArray())
                : method;
        }

        /// <summary>True for a parameter whose value goes back to the caller.</summary>
        private static bool IsReference(IParameterSymbol parameter)
        {
            return parameter.RefKind == RefKind.Ref || parameter.RefKind == RefKind.Out;
        }

        /// <summary>The most specific type that is known for the receiver of a call.</summary>
        private INamedTypeSymbol GetReceiverType(IMethodSymbol method, Slot receiver)
        {
            ITypeSymbol containing = Substitute(method.ContainingType);

            return receiver?.Type is INamedTypeSymbol known &&
                   (UdonTypeSystem.IsUserClass(known) || known.TypeKind == TypeKind.Interface) &&
                   (containing.SpecialType == SpecialType.System_Object || IsAssignableTo(known, containing))
                ? known
                : (INamedTypeSymbol)containing;
        }

        /// <summary>The implementation that an object of exactly this class uses. It can be abstract or null.</summary>
        private static IMethodSymbol FindImplementation(INamedTypeSymbol type, IMethodSymbol method)
        {
            return ConstructLike(FindImplementationDefinition(type, method.ConstructedFrom), method);
        }

        private static IMethodSymbol FindImplementationDefinition(INamedTypeSymbol type, IMethodSymbol method)
        {
            if (method.ContainingType.TypeKind == TypeKind.Interface)
            {
                method = type.FindImplementationForInterfaceMember(method) as IMethodSymbol;

                if (method == null || method.ContainingType.TypeKind == TypeKind.Interface)
                    return method;
            }

            for (INamedTypeSymbol current = type; current != null; current = current.BaseType)
            {
                foreach (IMethodSymbol candidate in current.GetMembers(method.Name).OfType<IMethodSymbol>())
                {
                    for (IMethodSymbol overridden = candidate; overridden != null; overridden = overridden.OverriddenMethod)
                    {
                        if (SymbolEqualityComparer.Default.Equals(overridden, method))
                            return candidate;
                    }
                }
            }

            return method;
        }

        /// <summary>True when the class of the object decides which implementation runs.</summary>
        private bool IsDispatched(IMethodSymbol method, INamedTypeSymbol type)
        {
            if (type.TypeKind == TypeKind.Interface)
                return true;

            IMethodSymbol known = FindImplementation(type, method);

            // A record can contain another one of its kind, so comparing or printing it can lead back here.
            if (IsRecordMember(known) && (known.Name == "Equals" || known.Name == "ToString"))
                return true;

            return known != null && IsPolymorphic(known) && (known.IsAbstract || GetProjectClasses().Any(candidate =>
                !SymbolEqualityComparer.Default.Equals(candidate, type.OriginalDefinition) &&
                DerivesFromDefinition(candidate, type) &&
                candidate.GetMembers(known.Name).OfType<IMethodSymbol>()
                    .Any(m => m.IsOverride && m.Arity == known.Arity && m.Parameters.Length == known.Parameters.Length)));
        }

        /// <summary>Calls a method or accessor on an object, choosing the implementation like C# does.</summary>
        private Slot EmitObjectCall(IMethodSymbol method, Slot receiver, List<Slot> arguments, SyntaxNode node)
        {
            method = SubstituteMember(method);
            INamedTypeSymbol type = GetReceiverType(method, receiver);

            if (method.IsGenericMethod && method.ContainingType.TypeKind == TypeKind.Interface)
                return EmitVirtualCall(method, type, receiver, arguments, node);

            return IsDispatched(method, type)
                ? EmitVirtualCall(method, type, receiver, arguments, node)
                : EmitExactCall(FindImplementation(type, method), receiver, arguments, node);
        }

        /// <summary>
        /// Handles a call on an object that C# decides at runtime. When only one implementation is possible,
        /// <paramref name="method"/> becomes that one and the normal call continues with it.
        /// </summary>
        private bool TryEmitObjectInvocation(ref IMethodSymbol method, Slot instance, List<Slot> arguments,
            InvocationExpressionSyntax invocation, out Slot result)
        {
            result = null;
            bool isObjectMember = method.ContainingType.SpecialType == SpecialType.System_Object;

            if (method.Name == "ToString" && method.Parameters.Length == 0 && !IsUserDefinedMethod(method) && HasCompiledText(instance.Type))
            {
                result = EmitCompiledText(instance, invocation);
                return true;
            }

            // Values of an interface that behaviours implement too.
            if (!IsAlwaysObject(instance.Type))
            {
                if (isObjectMember && method.Name == "ToString" && MayHoldObject(instance.Type))
                {
                    result = EmitToString(EmitPrintable(instance, invocation), _objectType, _stringType);
                    return true;
                }

                if (isObjectMember && method.Name == "Equals" && MayHoldObject(instance.Type))
                {
                    result = EmitValueEquality(instance, arguments[0], _objectType, invocation);
                    return true;
                }

                if (!isObjectMember || method.Name != "ToString" || !MayPrintObject(instance.Type))
                    return false;

                result = EmitObjectToString(instance, invocation);
                return true;
            }

            if (method.Name == "GetType" && isObjectMember)
            {
                AddError($"'GetType' is not supported on '{instance.Type.Name}'. Use 'is' to test for a class.", invocation);
                result = NewSlot(method.ReturnType, "bad");
                return true;
            }

            if (!IsPolymorphic(method))
            {
                if (IsRecordMember(method))
                    result = EmitRecordMember(SubstituteMember(method), instance, arguments, invocation);

                return IsRecordMember(method);
            }

            bool isBaseCall = invocation.Expression is MemberAccessExpressionSyntax { Expression: BaseExpressionSyntax _ };

            if (!isBaseCall)
            {
                IMethodSymbol called = SubstituteMember(method);
                INamedTypeSymbol type = GetReceiverType(called, instance);

                if (type.TypeKind == TypeKind.Interface || IsDispatched(called, type))
                {
                    result = EmitVirtualCall(called, type, instance, arguments, invocation);
                    return true;
                }

                method = FindImplementation(type, called) ?? method;
                isObjectMember = method.ContainingType.SpecialType == SpecialType.System_Object;
            }

            if (isObjectMember)
                result = EmitInheritedFromObject(method, instance, arguments, invocation);
            else if (IsRecordMember(method))
                result = EmitRecordMember(SubstituteMember(method), instance, arguments, invocation);

            return isObjectMember || IsRecordMember(method);
        }

        /// <summary>True for a variable of type <c>object</c>, when the project has classes that it can hold.</summary>
        private bool MayHoldObject(ITypeSymbol type)
        {
            return type?.SpecialType == SpecialType.System_Object && GetProjectClasses().Count > 0;
        }

        /// <summary>
        /// What an extern has to print for a value: the text of an object of a project class, otherwise the
        /// value itself.
        /// </summary>
        private Slot EmitPrintable(Slot value, SyntaxNode node)
        {
            if (MayPrintObject(value?.Type))
                return EmitObjectToString(value, node);

            if (HasCompiledText(value?.Type))
                return EmitCompiledText(value, node);

            if (UdonTypeSystem.IsUserEnum(value?.Type))
                return EmitEnumText(value, (INamedTypeSymbol)value.Type, node);

            if (UdonTypeSystem.IsNullable(value?.Type, out ITypeSymbol underlying) && UdonTypeSystem.IsUserEnum(underlying))
                return EmitNullableEnumText(value, underlying, null, node);

            if (!MayHoldObject(value?.Type) || value.IsConstant)
                return value;

            Slot result = NewSlot(_objectType, "printable");
            string endLabel = NewLabel("printableEnd");
            Copy(value, result);
            _asm.JumpIfFalse(EmitHasClassName(value, node), endLabel);

            ObjectDispatcher dispatcher = GetObjectDispatcher(GetObjectMethod("ToString"), (INamedTypeSymbol)_objectType,
                Enumerable.Empty<ITypeSymbol>(), _stringType);
            Slot text = EmitBlockCall(dispatcher.Block, new List<Slot> { value });

            // A tuple can start with text as well, but no class has that name.
            _asm.JumpIfFalse(EmitIsNotNull(text, node), endLabel);
            Copy(text, result);

            _asm.MarkLabel(endLabel);
            return result;
        }

        /// <summary>True for a type whose values can be objects, which Udon would print as an array.</summary>
        private bool MayPrintObject(ITypeSymbol type) => IsAlwaysObject(type) || UdonTypeSystem.IsUserInterface(type) && IsObjectInterface(type);

        /// <summary>Runs one implementation, without looking at the class of the object.</summary>
        private Slot EmitExactCall(IMethodSymbol implementation, Slot receiver, List<Slot> arguments, SyntaxNode node)
        {
            if (implementation == null || implementation.IsAbstract)
            {
                AddError("This member has no implementation.", node);
                return implementation == null || implementation.ReturnsVoid ? null : NewSlot(implementation.ReturnType, "bad");
            }

            if (implementation.ContainingType.SpecialType == SpecialType.System_Object)
                return EmitInheritedFromObject(implementation, receiver, arguments, node);

            if (IsRecordMember(implementation))
                return EmitRecordMember(implementation, receiver, arguments, node);

            if (implementation.AssociatedSymbol is IPropertySymbol property && GetBackingField(property) is IFieldSymbol backing)
            {
                LValue variable = ObjectFieldLValue(receiver, backing);

                if (implementation.MethodKind == MethodKind.PropertyGet)
                    return variable.Get(true);

                variable.Set(arguments[0]);
                return null;
            }

            return InlineMethod(implementation, receiver, arguments, node);
        }

        /// <summary>What an object does for a member that no class overrides.</summary>
        private Slot EmitInheritedFromObject(IMethodSymbol method, Slot receiver, List<Slot> arguments, SyntaxNode node)
        {
            switch (method.Name)
            {
                case "ToString":
                {
                    Slot marker = NewSlot(_stringType, "className");
                    PushObjectArrayIndex(receiver, 0, marker);

                    Slot name = NewSlot(_stringType, "className");
                    _asm.Push(marker);
                    _asm.Push(IntConstant(ClassMarkerPrefix.Length));
                    _asm.Push(name);
                    Extern("SystemString.__Substring__SystemInt32__SystemString", "class name");
                    return name;
                }

                case "Equals":
                    return EmitBinaryOperator(receiver, arguments[0], _objectType, "op_Equality", _boolType, node);

                case "GetHashCode":
                {
                    Slot hash = NewSlot(_intType, "hash");
                    _asm.Push(receiver);
                    _asm.Push(hash);
                    Extern("SystemObject.__GetHashCode__SystemInt32", "hash code");
                    return hash;
                }

                default:
                    AddError($"'{method.Name}' is not supported on objects of your own classes.", node);
                    return method.ReturnsVoid ? null : NewSlot(method.ReturnType, "bad");
            }
        }

        private LValue ObjectFieldLValue(Slot receiver, IFieldSymbol field)
        {
            return new StructFieldLValue(this, receiver, GetFieldIndex(receiver.Type, field), Substitute(field.Type));
        }

        /// <summary>
        /// The position of a field in a struct or object. A field of a base class has the same position in
        /// every class that inherits it.
        /// </summary>
        private int GetFieldIndex(ITypeSymbol type, IFieldSymbol field)
        {
            ITypeSymbol declaring = Substitute(field.ContainingType);
            return GetStructLayout(UdonTypeSystem.IsUserClass(declaring) ? declaring : type)?.GetIndex(field) ?? -1;
        }

        #endregion

        #region Dispatchers

        private Slot EmitVirtualCall(IMethodSymbol method, INamedTypeSymbol type, Slot receiver, List<Slot> arguments, SyntaxNode node)
        {
            string problem =
                method.RefKind != RefKind.None ? "returns a reference" : null;

            if (problem != null)
            {
                AddError($"'{method.Name}' {problem}, which is not supported for virtual and interface calls.", node);
                return method.ReturnsVoid ? null : NewSlot(method.ReturnType, "bad");
            }

            if (!GetProjectClasses().Any(candidate => !candidate.IsAbstract && DerivesFromDefinition(candidate, type)))
            {
                AddError($"No class that can be created implements '{method.Name}' of '{type.Name}'.", node);
                return method.ReturnsVoid ? null : NewSlot(method.ReturnType, "bad");
            }

            // Overrides are found by the definition of a generic method, and called with the same type arguments.
            IMethodSymbol root = method.ConstructedFrom;

            while (root.OverriddenMethod != null)
                root = root.OverriddenMethod;

            method = ConstructLike(root, method);

            ObjectDispatcher dispatcher = GetObjectDispatcher(method, type, method.Parameters.Select(p => p.Type),
                method.ReturnsVoid ? null : method.ReturnType);

            return EmitBlockCall(dispatcher.Block, receiver, arguments);
        }

        private ObjectDispatcher GetObjectDispatcher(IMethodSymbol method, INamedTypeSymbol type,
            IEnumerable<ITypeSymbol> parameterTypes, ITypeSymbol returnType)
        {
            ObjectDispatcher dispatcher = _objectDispatchers.FirstOrDefault(d =>
                SymbolEqualityComparer.Default.Equals(d.Method, method) && SymbolEqualityComparer.Default.Equals(d.Type, type));

            if (dispatcher != null)
                return dispatcher;

            CallableBlock block = new CallableBlock();
            dispatcher = new ObjectDispatcher { Method = method, Type = type, Block = block, EndLabel = NewLabel("objectDispatchEnd") };
            _objectDispatchers.Add(dispatcher);

            CallableBlock previousBlock = _currentBlock;
            _currentBlock = null;

            block.Label = NewLabel("objectDispatch");
            block.ReturnAddress = NewSlot(_uintType, "objectReturnAddress");
            block.ParameterSlots.Add(NewSlot(type, "objectReceiver"));

            foreach (ITypeSymbol parameterType in parameterTypes)
                block.ParameterSlots.Add(NewSlot(parameterType, "objectParam"));

            if (returnType != null)
                block.ReturnSlot = NewSlot(returnType, "objectResult");

            for (int i = 0; method != null && i < method.Parameters.Length; i++)
            {
                if (IsReference(method.Parameters[i]))
                    block.ReferenceParameters.Add(i + 1);
            }

            _currentBlock = block;
            int start = _asm.Lines.Count;
            _asm.MarkLabel(block.Label);

            if (block.ReturnSlot != null)
                EmitDefaultValue(block.ReturnSlot, returnType);

            // Reading the class of null stops the program, like calling a method on null does in C#.
            dispatcher.Marker = NewSlot(_stringType, "objectClass");
            PushObjectArrayIndex(block.ParameterSlots[0], 0, dispatcher.Marker);

            dispatcher.Code.AddRange(TakeLines(start));
            dispatcher.SharedLocals = block.Locals.Count;
            _currentBlock = previousBlock;
            return dispatcher;
        }

        /// <summary>Compiles the classes that dispatchers do not have yet. False when there were none.</summary>
        private bool EmitPendingObjectDispatchers()
        {
            bool any = false;

            // A generic method that calls itself with ever larger types would add dispatchers forever.
            for (int i = 0; i < _objectDispatchers.Count && !_genericExplosionReported; i++)
            {
                ObjectDispatcher dispatcher = _objectDispatchers[i];
                List<INamedTypeSymbol> pending = GetPossibleClasses(dispatcher.Type).Where(type => dispatcher.Compiled.Add(type)).ToList();
                any |= pending.Count > 0;

                foreach (IGrouping<ISymbol, INamedTypeSymbol> group in pending.GroupBy(
                             type => dispatcher.Method == null ? null : (ISymbol)FindImplementation(type, dispatcher.Method),
                             SymbolEqualityComparer.Default))
                    EmitDispatcherBranch(dispatcher, group.Key as IMethodSymbol, group);
            }

            return any;
        }

        private void EmitDispatcherBranch(ObjectDispatcher dispatcher, IMethodSymbol implementation, IEnumerable<INamedTypeSymbol> types)
        {
            CallableBlock block = dispatcher.Block;
            int start = _asm.Lines.Count;
            string matchLabel = NewLabel("objectMatch");
            string nextLabel = NewLabel("objectNext");

            _currentBlock = block;

            foreach (INamedTypeSymbol type in types)
            {
                string otherLabel = NewLabel("objectOther");
                Slot matches = EmitBinaryOperator(dispatcher.Marker, ConstantSlot(_stringType, ClassMarker(type)), _stringType,
                    "op_Equality", _boolType, null);
                _asm.JumpIfFalse(matches, otherLabel);
                _asm.Jump(matchLabel);
                _asm.MarkLabel(otherLabel);
            }

            _asm.Jump(nextLabel);
            _asm.MarkLabel(matchLabel);

            List<Slot> arguments = block.ParameterSlots.Skip(1).ToList();
            Slot value = dispatcher.Method == null
                ? ConstantSlot(_boolType, true)
                : EmitExactCall(implementation, block.ParameterSlots[0], arguments,
                    dispatcher.Method.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax());

            if (block.ReturnSlot != null && value != null)
                Copy(ConvertTo(value, block.ReturnSlot.Type), block.ReturnSlot);

            foreach (int i in block.ReferenceParameters)
                Copy(ConvertTo(arguments[i - 1], block.ParameterSlots[i].Type), block.ParameterSlots[i]);

            _asm.Jump(dispatcher.EndLabel);
            _asm.MarkLabel(nextLabel);

            // Only one branch runs at a time, so a call in the next one does not have to save these.
            block.Locals.RemoveRange(dispatcher.SharedLocals, block.Locals.Count - dispatcher.SharedLocals);
            _currentBlock = null;
            dispatcher.Code.AddRange(TakeLines(start));
        }

        private void FinishObjectDispatchers()
        {
            foreach (ObjectDispatcher dispatcher in _objectDispatchers)
            {
                _asm.Lines.AddRange(dispatcher.Code);
                _asm.MarkLabel(dispatcher.EndLabel);
                _asm.JumpIndirect(dispatcher.Block.ReturnAddress, dispatcher.Block.ReturnLabels);
            }
        }

        #endregion

        #region Values that can be an object or a behaviour

        /// <summary>True for a value that is not null and not a behaviour or a plain value.</summary>
        private Slot EmitIsArrayObject(Slot value, SyntaxNode node)
        {
            Slot result = NewSlot(_boolType, "isObject");
            string endLabel = NewLabel("isObjectEnd");
            Copy(ConstantSlot(_boolType, false), result);
            _asm.JumpIfFalse(EmitIsNotNull(value, node), endLabel);

            Slot runtimeType = NewSlot(_systemTypeSymbol, "runtimeType");
            _asm.Push(value);
            _asm.Push(runtimeType);
            Extern("SystemObject.__GetType__SystemType", "type test");
            Copy(EmitBoxedEquals(runtimeType, ConstantSlot(_systemTypeSymbol, typeof(object[]), "SystemType")), result);

            _asm.MarkLabel(endLabel);
            return result;
        }

        /// <summary>
        /// Runs <paramref name="onObject"/> or <paramref name="onBehaviour"/>, depending on what implements
        /// the interface and, when both do, on the value.
        /// </summary>
        private Slot EmitForReceiver(ITypeSymbol interfaceType, Slot receiver, ITypeSymbol resultType, Func<Slot> onObject,
            Func<Slot> onBehaviour, SyntaxNode node)
        {
            if (!IsObjectInterface(interfaceType))
                return onBehaviour();

            if (!IsBehaviourInterface(interfaceType))
                return onObject();

            Slot result = resultType == null || resultType.SpecialType == SpecialType.System_Void ? null : NewSlot(resultType, "either");
            string behaviourLabel = NewLabel("eitherBehaviour");
            string endLabel = NewLabel("eitherEnd");

            _asm.JumpIfFalse(EmitIsArrayObject(receiver, node), behaviourLabel);
            CopyResult(onObject(), result);
            _asm.Jump(endLabel);

            _asm.MarkLabel(behaviourLabel);
            CopyResult(onBehaviour(), result);

            _asm.MarkLabel(endLabel);
            return result;
        }

        private void CopyResult(Slot value, Slot result)
        {
            if (value != null && result != null)
                Copy(ConvertTo(value, result.Type), result);
        }

        #endregion

        /// <summary>True for a value that is an array which starts with text, as every object does.</summary>
        private Slot EmitHasClassName(Slot value, SyntaxNode node)
        {
            Slot result = NewSlot(_boolType, "hasClassName");
            string endLabel = NewLabel("hasClassNameEnd");
            Copy(ConstantSlot(_boolType, false), result);

            _asm.JumpIfFalse(EmitIsArrayObject(value, node), endLabel);
            _asm.JumpIfFalse(EmitBinaryOperator(ArrayLength(value), IntConstant(0), _intType, "op_GreaterThan", _boolType, node), endLabel);

            Slot first = NewSlot(_objectType, "marker");
            PushObjectArrayIndex(value, 0, first);
            _asm.JumpIfFalse(EmitIsNotNull(first, node), endLabel);

            Slot firstType = NewSlot(_systemTypeSymbol, "markerType");
            _asm.Push(first);
            _asm.Push(firstType);
            Extern("SystemObject.__GetType__SystemType", "type test");
            Copy(EmitBoxedEquals(firstType, ConstantSlot(_systemTypeSymbol, typeof(string), "SystemType")), result);

            _asm.MarkLabel(endLabel);
            return result;
        }

        #region Type tests

        /// <summary>
        /// Tests whether a value is an object of a class, or of a class that implements an interface.
        /// </summary>
        private Slot EmitClassTest(Slot value, ITypeSymbol sourceType, ITypeSymbol targetType, SyntaxNode node)
        {
            if (IsAssignableTo(sourceType, targetType))
                return EmitIsNotNull(value, node);

            bool isObject = IsAlwaysObject(sourceType);

            if (!isObject && sourceType?.SpecialType != SpecialType.System_Object && sourceType?.TypeKind != TypeKind.Interface)
                return ConstantSlot(_boolType, false);

            Slot result = NewSlot(_boolType, "isClass");
            string endLabel = NewLabel("isClassEnd");
            Copy(ConstantSlot(_boolType, false), result);
            _asm.JumpIfFalse(isObject ? EmitIsNotNull(value, node) : EmitHasClassName(value, node), endLabel);

            bool isSingleClass = targetType.TypeKind == TypeKind.Class && !GetProjectClasses().Any(candidate =>
                !SymbolEqualityComparer.Default.Equals(candidate, targetType.OriginalDefinition) && DerivesFromDefinition(candidate, targetType));

            if (isSingleClass)
            {
                Slot marker = NewSlot(_objectType, "marker");
                PushObjectArrayIndex(value, 0, marker);
                Copy(EmitBoxedEquals(marker, ConstantSlot(_stringType, ClassMarker(targetType))), result);
            }
            else
            {
                ObjectDispatcher test = GetObjectDispatcher(null, (INamedTypeSymbol)targetType, Enumerable.Empty<ITypeSymbol>(), _boolType);
                Copy(EmitBlockCall(test.Block, new List<Slot> { value }), result);
            }

            _asm.MarkLabel(endLabel);
            return result;
        }

        /// <summary>
        /// A test for an interface or behaviour type when the value may be an object. False when only the
        /// test for behaviours is needed.
        /// </summary>
        private bool TryEmitObjectTypeTest(Slot value, ITypeSymbol sourceType, ITypeSymbol targetType, SyntaxNode node, out Slot result)
        {
            result = null;

            if (UdonTypeSystem.IsUserClass(targetType))
            {
                result = EmitClassTest(value, sourceType, targetType, node);
                return true;
            }

            if (IsEnumerator(targetType))
            {
                result = EmitEnumeratorTest(value, sourceType, targetType, node);
                return true;
            }

            if (UdonTypeSystem.IsCompiledObject(targetType) && !UdonTypeSystem.IsComparerInterface(targetType))
            {
                result = EmitCoroutineTypeTest(value, sourceType, targetType, node);
                return true;
            }

            bool isInterface = targetType.TypeKind == TypeKind.Interface;

            if (!isInterface && !DerivesFromBetterUdon(targetType) || DerivesFromBetterUdon(sourceType))
                return false;

            if (IsAlwaysObject(sourceType) || isInterface && IsObjectInterface(targetType) && !IsBehaviourInterface(targetType))
            {
                result = isInterface ? EmitClassTest(value, sourceType, targetType, node) : ConstantSlot(_boolType, false);
                return true;
            }

            // Asking an object for the type of its behaviour would stop the program.
            if (!IsObjectInterface(sourceType) && (sourceType?.SpecialType != SpecialType.System_Object || GetProjectClasses().Count == 0))
                return false;

            result = NewSlot(_boolType, "isType");
            string behaviourLabel = NewLabel("isTypeBehaviour");
            string endLabel = NewLabel("isTypeEnd");

            _asm.JumpIfFalse(EmitIsArrayObject(value, node), behaviourLabel);
            Copy(isInterface ? EmitClassTest(value, sourceType, targetType, node) : ConstantSlot(_boolType, false), result);
            _asm.Jump(endLabel);
            _asm.MarkLabel(behaviourLabel);
            Copy(EmitBehaviourTypeTest(value, targetType, node), result);
            _asm.MarkLabel(endLabel);
            return true;
        }

        #endregion
    }
}
