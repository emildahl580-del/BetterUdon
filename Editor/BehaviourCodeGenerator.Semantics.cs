using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace BetterUdon.Editor
{
    /// <summary>
    /// Members that C# calls without their name in the source: the accessors of an event, <c>Equals</c> behind
    /// a comparison, and the check behind a cast.
    /// </summary>
    internal sealed partial class BehaviourCodeGenerator
    {
        /// <summary>
        /// Parameters of type <c>object</c> that hold a struct. The struct itself does not know its type, so
        /// <c>other is Cell</c> in <c>Equals(object other)</c> is answered with this.
        /// </summary>
        private readonly Dictionary<Slot, ITypeSymbol> _structsInObjects = new Dictionary<Slot, ITypeSymbol>();

        #region Events

        /// <summary><c>Changed += handler</c> for an event that declares <c>add</c> and <c>remove</c>.</summary>
        private bool TryEmitEventAccessor(AssignmentExpressionSyntax assignment)
        {
            bool isAdd = assignment.IsKind(SyntaxKind.AddAssignmentExpression);

            if (!isAdd && !assignment.IsKind(SyntaxKind.SubtractAssignmentExpression) ||
                !(GetSymbolInfo(assignment.Left).Symbol is IEventSymbol eventSymbol) || !HasEventAccessors(eventSymbol))
                return false;

            IMethodSymbol accessor = isAdd ? eventSymbol.AddMethod : eventSymbol.RemoveMethod;
            ExpressionSyntax left = Unwrap(assignment.Left);
            Slot receiver = null;

            if (!eventSymbol.IsStatic)
            {
                receiver = left is MemberBindingExpressionSyntax ? _conditionalReceiver
                    : left is MemberAccessExpressionSyntax access && !IsBehaviourReceiver(access.Expression)
                        ? Hold(EmitStructContainer(access.Expression, eventSymbol.ContainingType), MayHaveSideEffects(assignment.Right))
                        : _thisSlot;
            }

            ITypeSymbol type = Substitute(eventSymbol.Type);
            Slot handler = TryEmitDelegateValue(assignment.Right, type, assignment, out Slot method) ? method : EmitExpression(assignment.Right);
            List<Slot> arguments = new List<Slot> { handler };

            if (receiver != null && UdonTypeSystem.IsUserClass(Substitute(eventSymbol.ContainingType)))
                EmitObjectCall(accessor, receiver, arguments, assignment);
            else if (receiver != null && DerivesFromBetterUdon(eventSymbol.ContainingType) &&
                     (receiver != _thisSlot || IsRemoteMemberOf(eventSymbol)))
                InlineRemoteMethod(accessor, receiver, arguments, assignment);
            else
                InlineMethod(accessor, receiver, arguments, assignment);

            return true;
        }

        private static bool HasEventAccessors(IEventSymbol eventSymbol)
        {
            return eventSymbol.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax() is EventDeclarationSyntax;
        }

        #endregion

        #region Delegates

        private Slot EmitDelegateOperand(ExpressionSyntax expression, ITypeSymbol type)
        {
            return TryEmitDelegateValue(expression, type, expression, out Slot method) ? method : EmitExpression(expression);
        }

        /// <summary><c>handlers + value</c> or <c>handlers - value</c>. Neither array is changed.</summary>
        private Slot EmitDelegateUpdate(Slot handlers, Slot value, bool add)
        {
            ITypeSymbol[] types = { _objectArrayType, _objectArrayType };
            Slot result = add
                ? CallHelper("addHandlers", types, _objectArrayType, EmitAddHandlers, handlers, value)
                : CallHelper("removeHandlers", types, _objectArrayType, EmitRemoveHandlers, handlers, value);

            return Rebox(result, handlers.Type ?? value.Type);
        }

        private void EmitAddHandlers(List<Slot> parameters, Slot result, string endLabel)
        {
            Slot first = parameters[0], second = parameters[1];

            Copy(second, result);
            _asm.JumpIfFalse(EmitIsNotNull(first, null), endLabel);
            Copy(first, result);
            _asm.JumpIfFalse(EmitIsNotNull(second, null), endLabel);

            Slot firstLength = ArrayLength(first);
            Slot secondLength = ArrayLength(second);
            Slot combined = NewSlot(_objectArrayType, "handlers");
            CreateArray(combined, _objectArrayType, Calculate(firstLength, "op_Addition", secondLength, null));
            EmitArrayCopy(first, IntConstant(0), combined, IntConstant(0), firstLength);
            EmitArrayCopy(second, IntConstant(0), combined, firstLength, secondLength);
            Copy(combined, result);
        }

        /// <summary>Like C#, removes the last place where all handlers of the second delegate follow each other.</summary>
        private void EmitRemoveHandlers(List<Slot> parameters, Slot result, string endLabel)
        {
            Slot handlers = parameters[0], removed = parameters[1];

            Copy(handlers, result);
            _asm.JumpIfFalse(EmitIsNotNull(handlers, null), endLabel);
            _asm.JumpIfFalse(EmitIsNotNull(removed, null), endLabel);

            Slot length = ArrayLength(handlers);
            Slot removedLength = ArrayLength(removed);
            Slot rest = Calculate(length, "op_Subtraction", removedLength, null);
            Slot part = NewSlot(_objectArrayType, "handlers");

            _asm.JumpIfFalse(Compare(removedLength, "op_GreaterThan", IntConstant(0)), endLabel);
            _asm.JumpIfFalse(Compare(rest, "op_GreaterThanOrEqual", IntConstant(0)), endLabel);
            CreateArray(part, _objectArrayType, removedLength);

            EmitCountedLoop(Calculate(rest, "op_Addition", IntConstant(1), null), null, index =>
            {
                Slot start = Calculate(rest, "op_Subtraction", index, null);
                EmitArrayCopy(handlers, start, part, IntConstant(0), removedLength);
                _asm.JumpIfFalse(EmitDelegateEquality(part, removed, null), _loops.Peek().ContinueLabel);

                // A delegate without handlers is null.
                Copy(ConstantSlot(_objectType, null), result);
                _asm.JumpIfFalse(Compare(rest, "op_GreaterThan", IntConstant(0)), endLabel);

                Slot shorter = NewSlot(_objectArrayType, "handlers");
                CreateArray(shorter, _objectArrayType, rest);
                EmitArrayCopy(handlers, IntConstant(0), shorter, IntConstant(0), start);
                EmitArrayCopy(handlers, Calculate(start, "op_Addition", removedLength, null), shorter, start, index);
                Copy(shorter, result);
                _asm.Jump(endLabel);
            });
        }

        /// <summary>
        /// Two closures are the same when they share their variables. A closure is created each time a method
        /// becomes a delegate, so the arrays themselves are different.
        /// </summary>
        private Slot EmitClosureEquality(Slot left, Slot right, SyntaxNode node)
        {
            Slot result = NewSlot(_boolType, "sameClosure");
            string endLabel = NewLabel("sameClosureEnd");

            Copy(EmitBinaryOperator(left, right, _objectType, "op_Equality", _boolType, node), result);
            _asm.JumpIfFalse(EmitIsNotNull(left, node), endLabel);
            _asm.JumpIfFalse(EmitIsNotNull(right, node), endLabel);

            Slot leftBoxes = Rebox(left, _objectArrayType);
            Slot rightBoxes = Rebox(right, _objectArrayType);
            Copy(Compare(ArrayLength(leftBoxes), "op_Equality", ArrayLength(rightBoxes)), result);
            _asm.JumpIfFalse(result, endLabel);

            EmitCountedLoop(ArrayLength(leftBoxes), node, index =>
            {
                Slot leftBox = new ArrayElementLValue(this, leftBoxes, index, _objectArrayType, _objectType).Get(false);
                Slot rightBox = new ArrayElementLValue(this, rightBoxes, index, _objectArrayType, _objectType).Get(false);
                Copy(EmitBinaryOperator(leftBox, rightBox, _objectType, "op_Equality", _boolType, node), result);
                _asm.JumpIfFalse(result, endLabel);
            });

            _asm.MarkLabel(endLabel);
            return result;
        }

        private Slot Compare(Slot left, string comparison, Slot right) =>
            EmitBinaryOperator(left, right, _intType, comparison, _boolType, null);

        private void EmitArrayCopy(Slot source, Slot sourceIndex, Slot target, Slot targetIndex, Slot count)
        {
            _asm.Push(source);
            _asm.Push(sourceIndex);
            _asm.Push(target);
            _asm.Push(targetIndex);
            _asm.Push(count);
            Extern("SystemArray.__Copy__SystemArray_SystemInt32_SystemArray_SystemInt32_SystemInt32__SystemVoid", "array copy");
        }

        #endregion

        #region Helper blocks

        /// <summary>Emits the code of a helper: parameters, result, and the label at its end.</summary>
        private delegate void HelperBody(List<Slot> parameters, Slot result, string endLabel);

        private readonly Dictionary<string, CallableBlock> _helpers = new Dictionary<string, CallableBlock>();
        private readonly Queue<KeyValuePair<CallableBlock, HelperBody>> _pendingHelpers = new Queue<KeyValuePair<CallableBlock, HelperBody>>();

        /// <summary>Calls code that the program contains once, however often it is used.</summary>
        private Slot CallHelper(string name, ITypeSymbol[] parameterTypes, ITypeSymbol returnType, HelperBody body, params Slot[] arguments)
        {
            if (!_helpers.TryGetValue(name, out CallableBlock block))
            {
                CallableBlock current = _currentBlock;
                _currentBlock = null;
                block = new CallableBlock { Label = NewLabel(name), ReturnAddress = NewSlot(_uintType, "helperReturn"), ReturnSlot = NewSlot(returnType, "helperResult") };
                block.ParameterSlots.AddRange(parameterTypes.Select(type => NewSlot(type, "helperParam")));
                _currentBlock = current;

                _helpers.Add(name, block);
                _pendingHelpers.Enqueue(new KeyValuePair<CallableBlock, HelperBody>(block, body));
            }

            return EmitBlockCall(block, arguments.ToList());
        }

        private void EmitPendingHelpers()
        {
            while (_pendingHelpers.Count > 0)
            {
                KeyValuePair<CallableBlock, HelperBody> helper = _pendingHelpers.Dequeue();
                CallableBlock previousBlock = _currentBlock;
                string endLabel = NewLabel("helperEnd");

                _currentBlock = helper.Key;
                _asm.MarkLabel(helper.Key.Label);
                helper.Value(helper.Key.ParameterSlots, helper.Key.ReturnSlot, endLabel);
                _asm.MarkLabel(endLabel);
                _asm.JumpIndirect(helper.Key.ReturnAddress, helper.Key.ReturnLabels);
                _currentBlock = previousBlock;
            }
        }

        #endregion

        #region Types at run time

        /// <summary><c>a.GetType() == b.GetType()</c> and <c>a.GetType() == typeof(Dog)</c> for classes and structs of the project.</summary>
        private bool TryEmitTypeComparison(BinaryExpressionSyntax binary, out Slot result)
        {
            result = null;

            if (!binary.IsKind(SyntaxKind.EqualsExpression) && !binary.IsKind(SyntaxKind.NotEqualsExpression) ||
                !IsTypeOfValue(binary.Left, out ITypeSymbol left, out _) || !IsTypeOfValue(binary.Right, out ITypeSymbol right, out _) ||
                !IsOnlyInCompiler(left) && !IsOnlyInCompiler(right))
                return false;

            Slot leftName = Hold(EmitTypeName(binary.Left), MayHaveSideEffects(binary.Right));
            result = EmitBinaryOperator(leftName, EmitTypeName(binary.Right), _stringType,
                binary.IsKind(SyntaxKind.EqualsExpression) ? "op_Equality" : "op_Inequality", _boolType, binary);
            return true;
        }

        /// <summary><c>typeof(Dog).Name</c> and <c>animal.GetType().Name</c></summary>
        private bool TryEmitNameOfType(IPropertySymbol property, ExpressionSyntax receiver, out Slot result)
        {
            result = null;

            if (property.Name != "Name" && property.Name != "FullName" || GetFullName(GetType(receiver)) != "System.Type")
                return false;

            if (!IsTypeOfValue(receiver, out ITypeSymbol type, out bool isExact) || !isExact && !IsOnlyInCompiler(type))
            {
                Slot value = EmitExpression(receiver);
                result = NewSlot(_stringType, "typeName");
                _asm.Push(value);
                _asm.Push(result);
                Extern($"SystemType.__get_{property.Name}__SystemString", "name of a type");
                return true;
            }

            if (isExact)
            {
                if (!(Unwrap(receiver) is TypeOfExpressionSyntax))
                    EmitTypeName(receiver);

                result = ConstantSlot(_stringType, property.Name == "Name" ? type.MetadataName : GetRuntimeName(type));
                return true;
            }

            result = EmitTypeName(receiver);

            if (property.Name == "Name")
                result = CallHelper("shortTypeName", new ITypeSymbol[] { _stringType }, _stringType, EmitShortTypeName, result);

            return true;
        }

        /// <summary>'Animals.Box`1[System.Int32]' becomes 'Box`1'.</summary>
        private void EmitShortTypeName(List<Slot> parameters, Slot result, string endLabel)
        {
            Slot name = parameters[0];
            Slot position = NewSlot(_intType, "position");

            void Find(string method, string text)
            {
                _asm.Push(name);
                _asm.Push(ConstantSlot(_stringType, text));
                _asm.Push(position);
                Extern($"SystemString.__{method}__SystemString__SystemInt32", "name of a type");
            }

            string plainLabel = NewLabel("plainName");
            Find("IndexOf", "[");
            _asm.JumpIfFalse(Compare(position, "op_GreaterThan", IntConstant(0)), plainLabel);
            _asm.Push(name);
            _asm.Push(IntConstant(0));
            _asm.Push(position);
            _asm.Push(name);
            Extern("SystemString.__Substring__SystemInt32_SystemInt32__SystemString", "name of a type");
            _asm.MarkLabel(plainLabel);

            foreach (string separator in new[] { ".", "+" })
            {
                Find("LastIndexOf", separator);
                Slot start = Calculate(position, "op_Addition", IntConstant(1), null);
                _asm.Push(name);
                _asm.Push(start);
                _asm.Push(name);
                Extern("SystemString.__Substring__SystemInt32__SystemString", "name of a type");
            }

            Copy(name, result);
        }

        /// <summary>
        /// True for <c>typeof(X)</c> and <c>value.GetType()</c>. The type is exact when no value of another
        /// type is possible.
        /// </summary>
        private bool IsTypeOfValue(ExpressionSyntax expression, out ITypeSymbol type, out bool isExact)
        {
            expression = Unwrap(expression);
            type = null;
            isExact = false;

            if (expression is TypeOfExpressionSyntax typeOf)
            {
                type = Substitute(GetTypeInfo(typeOf.Type).Type);
                isExact = type != null && type.TypeKind != TypeKind.TypeParameter;
                return isExact;
            }

            if (!(expression is InvocationExpressionSyntax call) ||
                !(GetSymbolInfo(call).Symbol is IMethodSymbol { Name: "GetType", IsStatic: false } method) ||
                method.ContainingType.SpecialType != SpecialType.System_Object || call.Expression is MemberBindingExpressionSyntax)
                return false;

            type = call.Expression is MemberAccessExpressionSyntax access ? GetType(access.Expression) : _thisSlot.Type ?? _behaviourType;
            isExact = type.IsValueType && !UdonTypeSystem.IsNullable(type, out _);
            return true;
        }

        /// <summary>True for types that Udon does not know, whose values cannot be asked for their type.</summary>
        private bool IsOnlyInCompiler(ITypeSymbol type)
        {
            return IsAlwaysObject(type) || UdonTypeSystem.IsUserStruct(type) || UdonTypeSystem.IsUserEnum(type) || MayHoldObject(type) ||
                   DerivesFromBetterUdon(type);
        }

        /// <summary>The full name of <c>typeof(X)</c> or <c>value.GetType()</c>.</summary>
        private Slot EmitTypeName(ExpressionSyntax expression)
        {
            IsTypeOfValue(expression, out ITypeSymbol type, out bool isExact);
            expression = Unwrap(expression);

            if (expression is TypeOfExpressionSyntax)
                return ConstantSlot(_stringType, DerivesFromBetterUdon(type) ? type.ToDisplayString() : GetRuntimeName(type));

            Slot value = ((InvocationExpressionSyntax)expression).Expression is MemberAccessExpressionSyntax access
                ? EmitExpression(access.Expression)
                : _thisSlot;

            // To Udon, every behaviour is an UdonBehaviour.
            if (DerivesFromBetterUdon(type))
            {
                Slot name = NewSlot(_stringType, "typeName");
                Copy(EmitGetProgramVariable(value, TypeMarkerSymbol, "type of a behaviour"), name);
                return name;
            }

            if (_structsInObjects.TryGetValue(value, out ITypeSymbol structType))
                return ConstantSlot(_stringType, GetRuntimeName(structType));

            if (isExact)
                return ConstantSlot(_stringType, GetRuntimeName(type));

            if (IsAlwaysObject(type))
                return EmitInheritedFromObject(GetObjectMethod("ToString"), value, new List<Slot>(), expression);

            Slot result = NewSlot(_stringType, "typeName");
            string otherLabel = NewLabel("typeNameOther");
            string endLabel = NewLabel("typeNameEnd");

            _asm.JumpIfFalse(EmitHasClassName(value, expression), otherLabel);
            Copy(EmitInheritedFromObject(GetObjectMethod("ToString"), value, new List<Slot>(), expression), result);
            _asm.Jump(endLabel);

            _asm.MarkLabel(otherLabel);
            Slot runtimeType = NewSlot(_systemTypeSymbol, "runtimeType");
            _asm.Push(value);
            _asm.Push(runtimeType);
            Extern("SystemObject.__GetType__SystemType", "type of a value");
            _asm.Push(runtimeType);
            _asm.Push(result);
            Extern("SystemType.__get_FullName__SystemString", "name of a type");
            _asm.MarkLabel(endLabel);
            return result;
        }

        #endregion

        private static bool IsComparer(ITypeSymbol type) =>
            type.Name == "IComparer" || type.Name == "IEqualityComparer" || type.AllInterfaces.Any(i => i.Name == "IComparer" || i.Name == "IEqualityComparer");

        private string DescribeUnassignable(ExpressionSyntax expression)
        {
            return Unwrap(expression) is InvocationExpressionSyntax call && GetSymbolInfo(call).Symbol is IMethodSymbol { ReturnsByRef: true } method
                ? $"'{method.Name}' returns a reference, which is not supported. Return the index, or use an indexer with get and set."
                : $"'{expression}' is not assignable.";
        }

        #region Equality

        private IMethodSymbol FindOperator(ITypeSymbol type, string name)
        {
            return type.GetMembers(name).OfType<IMethodSymbol>().FirstOrDefault(method => method.Parameters.Length == 1);
        }

        /// <summary>The <c>Equals</c> that a struct declares. Null when C# compares the fields.</summary>
        private IMethodSymbol FindStructEquals(ITypeSymbol type)
        {
            if (!(type is INamedTypeSymbol { IsTupleType: false, IsAnonymousType: false } named) || named.DeclaringSyntaxReferences.Length == 0)
                return null;

            List<IMethodSymbol> declared = named.GetMembers("Equals").OfType<IMethodSymbol>()
                .Where(method => !method.IsStatic && method.Parameters.Length == 1 && method.DeclaringSyntaxReferences.Length > 0)
                .ToList();

            return declared.FirstOrDefault(method => SymbolEqualityComparer.Default.Equals(method.Parameters[0].Type, type)) ??
                   declared.FirstOrDefault(method => method.IsOverride);
        }

        /// <summary><c>object.Equals(a, b)</c></summary>
        private Slot EmitStaticEquals(InvocationExpressionSyntax invocation)
        {
            ExpressionSyntax first = invocation.ArgumentList.Arguments[0].Expression;
            ExpressionSyntax second = invocation.ArgumentList.Arguments[1].Expression;
            ITypeSymbol type = GetType(first);
            ITypeSymbol otherType = GetType(second);
            Slot left = Hold(EmitExpression(first), MayHaveSideEffects(second));
            Slot right = EmitExpression(second);

            if (type != null && SymbolEqualityComparer.Default.Equals(type, otherType))
                return EmitValueEquality(left, right, type, invocation);

            return IsAlwaysObject(type) && IsAlwaysObject(otherType)
                ? EmitObjectEquality(left, right, type, invocation)
                : EmitUnknownEquality(left, right, invocation);
        }

        /// <summary>Compares two values of type <c>object</c>, which can be objects of a class with its own Equals.</summary>
        private Slot EmitUnknownEquality(Slot left, Slot right, SyntaxNode node)
        {
            IMethodSymbol objectEquals = GetObjectMethod("Equals");
            Slot result = EmitBoxedEquals(left, right);

            if (!GetProjectClasses().Any(candidate =>
                    FindImplementation(candidate, objectEquals).ContainingType.SpecialType != SpecialType.System_Object))
                return result;

            string endLabel = NewLabel("unknownEqualsEnd");
            _asm.JumpIfFalse(EmitIsNotNull(right, node), endLabel);
            _asm.JumpIfFalse(EmitHasClassName(left, node), endLabel);
            ObjectDispatcher dispatcher = GetObjectDispatcher(objectEquals, (INamedTypeSymbol)_objectType, new ITypeSymbol[] { _objectType }, _boolType);
            Copy(EmitBlockCall(dispatcher.Block, new List<Slot> { left, right }), result);
            _asm.MarkLabel(endLabel);
            return result;
        }

        #endregion

        /// <summary>Ends the event when an object is cast to a class that it does not have.</summary>
        private void EmitCheckCast(Slot value, ITypeSymbol type, CastExpressionSyntax cast)
        {
            ITypeSymbol sourceType = GetType(cast.Expression);

            if (value == null || value.IsConstant || !(IsAlwaysObject(type) || UdonTypeSystem.IsCompiledObject(type)) || !IsReferenceType(sourceType) || IsAssignableTo(sourceType, type))
                return;

            string endLabel = NewLabel("castEnd");
            _asm.JumpIfFalse(EmitIsNotNull(value, cast), endLabel);
            _asm.JumpIfFalse(EmitLogicalNot(EmitTypeTest(value, sourceType, type, cast)), endLabel);

            Slot text = ConstantSlot(_stringType, "InvalidCastException: Specified cast is not valid.");

            if (IsAlwaysObject(sourceType))
            {
                Slot name = EmitInheritedFromObject(GetObjectMethod("ToString"), value, new List<Slot>(), cast);
                text = EmitConcat(EmitConcat(ConstantSlot(_stringType, "InvalidCastException: Unable to cast object of type '"), name),
                    ConstantSlot(_stringType, $"' to type '{GetRuntimeName(type)}'."));
            }

            EmitFailure(text);
            _asm.MarkLabel(endLabel);
        }

        private Slot EmitConcat(Slot left, Slot right) => EmitBinaryOperator(left, right, _stringType, "op_Addition", _stringType, null);
    }
}
