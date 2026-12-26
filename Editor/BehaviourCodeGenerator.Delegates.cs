using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace BetterUdon.Editor
{
    /// <summary>
    /// Delegates and events. A delegate is an array of <c>[ target, handler ID, closure, owner ]</c> entries.
    ///
    /// The owner is the program that created the entry, the only one that is sure to contain the handler.
    /// Another program that finds the entry, in a field or event of the owner or in an argument, sets the
    /// arguments on the owner and raises an event there. Handler IDs are derived from the source, so
    /// delegates to the same method are equal whichever program created them.
    ///
    /// Every signature has one dispatcher, a callable block that walks the entries and runs the handler
    /// with that ID. Its handlers are added after everything else has been compiled, so a call reaches the
    /// ones that are assigned further down in the program too.
    /// </summary>
    internal sealed partial class BehaviourCodeGenerator
    {
        private sealed class DelegateHandler
        {
            public int Id;
            public IMethodSymbol Method;
            public string Signature;

            /// <summary>What the type parameters around a lambda stand for, or null.</summary>
            public Dictionary<ITypeParameterSymbol, ITypeSymbol> TypeArguments;
        }

        private sealed class DelegateDispatcher
        {
            public CallableBlock Block;
            public string Signature;
            public Slot Id;
            public Slot Target;
            public Slot Closure;
            public string NextLabel;
            public int SharedLocals;
            public int HandlersCompiled;
            public readonly List<AssemblyBuilder.Line> Code = new List<AssemblyBuilder.Line>();
            public readonly List<AssemblyBuilder.Line> Epilogue = new List<AssemblyBuilder.Line>();
        }

        private readonly Dictionary<string, DelegateHandler> _delegateHandlerKeys = new Dictionary<string, DelegateHandler>();
        private readonly Dictionary<IMethodSymbol, int> _delegateMethodNumbers =
            new Dictionary<IMethodSymbol, int>(SymbolEqualityComparer.Default);
        private readonly List<DelegateHandler> _delegateHandlers = new List<DelegateHandler>();
        private readonly List<DelegateDispatcher> _delegateDispatchers = new List<DelegateDispatcher>();
        private readonly Dictionary<IMethodSymbol, List<ISymbol>> _lambdaCaptures =
            new Dictionary<IMethodSymbol, List<ISymbol>>(SymbolEqualityComparer.Default);

        private static bool TryGetDelegateInvoke(ITypeSymbol type, out IMethodSymbol invoke)
        {
            invoke = (type as INamedTypeSymbol)?.DelegateInvokeMethod;
            return invoke != null;
        }

        private static bool IsDelegateInvoke(IMethodSymbol method)
        {
            return method != null &&
                   method.Name == "Invoke" &&
                   method.ContainingType is INamedTypeSymbol named &&
                   named.TypeKind == TypeKind.Delegate &&
                   named.DelegateInvokeMethod != null;
        }

        private void CreateEventSlots()
        {
            for (INamedTypeSymbol current = _behaviourType; current != null; current = current.BaseType)
            {
                if (current.ToDisplayString() == "BetterUdon.BetterUdonBehaviour")
                    continue;

                foreach (IEventSymbol eventSymbol in current.GetMembers().OfType<IEventSymbol>())
                {
                    if (eventSymbol.IsStatic || _fieldSlots.ContainsKey(eventSymbol))
                        continue;

                    Slot slot = _asm.AddSlot(eventSymbol.Name, "SystemObject", eventSymbol.Type);
                    slot.InitialValue = new object[0];
                    _fieldSlots[eventSymbol] = slot;
                }
            }
        }

        private bool TryEmitDelegateValue(ExpressionSyntax expression, ITypeSymbol targetType, SyntaxNode node,
            out Slot result)
        {
            result = null;

            if (!TryGetDelegateInvoke(targetType, out IMethodSymbol invoke))
                return false;

            // An invocation returns a value; it is not a method group delegate target.
            if (expression is InvocationExpressionSyntax)
                return false;

            ISymbol symbol = GetSymbolInfo(expression).Symbol;
            IMethodSymbol lambda = symbol as IMethodSymbol;

            if (lambda == null && expression is LambdaExpressionSyntax lambdaSyntax)
                lambda = GetSymbolInfo(lambdaSyntax.Body).Symbol as IMethodSymbol;

            if (lambda == null)
                return false;

            if (!TryGetDelegateMethod(expression, invoke, node, out IMethodSymbol method, out Slot target))
            {
                result = NewSlot(targetType, "bad");
                return true;
            }

            result = CreateDelegateArray(CreateDelegateEntry(target, GetDelegateMethodId(method),
                CreateLambdaClosure(method, node)));
            return true;
        }

        private bool TryEmitDelegateAssignment(LValue target, ExpressionSyntax value, SyntaxNode node)        {
            if (target == null || !TryGetDelegateInvoke(target.Type, out IMethodSymbol invoke))
                return false;

            if (value is InvocationExpressionSyntax)
                return false;

            if (value.IsKind(Microsoft.CodeAnalysis.CSharp.SyntaxKind.NullLiteralExpression) ||
                !(GetSymbolInfo(value).Symbol is IMethodSymbol))
                return false;

            if (!TryGetDelegateMethod(value, invoke, node, out IMethodSymbol method, out Slot targetSlot))
                return true;

            target.Set(CreateDelegateArray(CreateDelegateEntry(targetSlot, GetDelegateMethodId(method),
                CreateLambdaClosure(method, node))));
            return true;
        }

        private bool TryEmitDelegateLocalInitializer(Slot slot, ITypeSymbol type, ExpressionSyntax value, SyntaxNode node)
        {
            if (!TryGetDelegateInvoke(type, out IMethodSymbol invoke))
                return false;

            if (value is InvocationExpressionSyntax)
                return false;

            if (value.IsKind(Microsoft.CodeAnalysis.CSharp.SyntaxKind.NullLiteralExpression) ||
                !(GetSymbolInfo(value).Symbol is IMethodSymbol))
                return false;

            if (!TryGetDelegateMethod(value, invoke, node, out IMethodSymbol method, out Slot targetSlot))
                return true;

            Copy(CreateDelegateArray(CreateDelegateEntry(targetSlot, GetDelegateMethodId(method),
                CreateLambdaClosure(method, node))), slot);
            return true;
        }

        private bool TryGetDelegateMethod(ExpressionSyntax value, IMethodSymbol invoke, SyntaxNode node,
            out IMethodSymbol method, out Slot target)
        {
            method = GetSymbolInfo(value).Symbol as IMethodSymbol;
            target = null;

            if (method == null)
                return false;

            // A generic method is a different handler for each set of type arguments.
            if (method.IsGenericMethod)
                method = method.ConstructedFrom.Construct(method.TypeArguments.Select(Substitute).ToArray());

            // The caller finds the array itself, because nothing converts the result of a delegate.
            if (IsListInterface(Substitute(invoke.ReturnType), out _) && !TryGetListElementType(Substitute(method.ReturnType), out _))
                AddError($"'{value}' returns another type than the delegate. Use a lambda: x => {method.Name}(x).", node);

            if (HasNoInstance(method))
                return true;

            bool isObject = IsAlwaysObject(method.ContainingType);

            if (!isObject && !DerivesFromBetterUdon(method.ContainingType))
            {
                AddError($"Delegate target '{method.Name}' must belong to a BetterUdon behaviour or a class. Use a lambda.", node);
                return false;
            }

            if (isObject && IsPolymorphic(method) && value is MemberAccessExpressionSyntax { Expression: BaseExpressionSyntax _ })
            {
                AddError($"'{value}' cannot be stored in a delegate, because calling it would run the override. Use a lambda.", node);
                return false;
            }

            if (value is MemberAccessExpressionSyntax memberAccess && !IsBehaviourReceiver(memberAccess.Expression))
            {
                target = EmitExpression(memberAccess.Expression);

                if (target != null)
                    return true;
            }
            else if (isObject || IsOwnOrBaseType(method.ContainingType) || IsRemoteMemberOf(method))
            {
                target = _thisSlot;
                return true;
            }

            AddError($"Delegate target '{method.Name}' needs a behaviour reference.", node);
            return false;
        }

        /// <summary>
        /// True for a static method, and for a lambda written in a static member. Roslyn does not mark
        /// such a lambda as static.
        /// </summary>
        private static bool HasNoInstance(IMethodSymbol method)
        {
            ISymbol member = method;

            while (!member.IsStatic && member is IMethodSymbol { MethodKind: MethodKind.AnonymousFunction or MethodKind.LocalFunction })
                member = member.ContainingSymbol;

            return member.IsStatic;
        }

        private int GetDelegateMethodId(IMethodSymbol method)
        {
            string signature = DescribeSignature(method);
            INamedTypeSymbol containingType = method.ContainingType;
            bool isGenericMember = method.MethodKind == MethodKind.Ordinary && containingType.IsGenericType;

            if (isGenericMember)
                method = ConstructLike(method.OriginalDefinition, method);

            if (!_delegateMethodNumbers.TryGetValue(method, out int number))
            {
                number = _delegateMethodNumbers.Count;
                _delegateMethodNumbers.Add(method, number);
            }

            // Code in a generic method or type is a different handler for each set of type arguments.
            Dictionary<ITypeParameterSymbol, ITypeSymbol> typeArguments = null;
            string key = number.ToString(System.Globalization.CultureInfo.InvariantCulture);

            foreach (ITypeParameterSymbol parameter in GetTypeParametersAround(method))
            {
                typeArguments = typeArguments ??
                    new Dictionary<ITypeParameterSymbol, ITypeSymbol>(SymbolEqualityComparer.Default);
                typeArguments[parameter] = Substitute(isGenericMember ? containingType.TypeArguments[parameter.Ordinal] : parameter);
                key += "|" + typeArguments[parameter].ToDisplayString();
            }

            if (_delegateHandlerKeys.TryGetValue(key, out DelegateHandler handler))
                return handler.Id;

            int id = StableHash(DescribeHandler(method) + key.Substring(key.IndexOf('|') + 1));

            while (_delegateHandlers.Any(other => other.Id == id))
                id++;

            handler = new DelegateHandler
            {
                Id = id,
                Method = method,
                Signature = signature,
                TypeArguments = typeArguments,
            };

            _delegateHandlers.Add(handler);
            _delegateHandlerKeys.Add(key, handler);
            return handler.Id;
        }

        /// <summary>The same text for the same method or lambda in every program of the project.</summary>
        private static string DescribeHandler(IMethodSymbol method)
        {
            string name = method.ContainingType.ToDisplayString() + "." + method.ToDisplayString();

            if (method.MethodKind == MethodKind.Ordinary)
                return name + "|";

            SyntaxReference source = method.DeclaringSyntaxReferences[0];
            return $"{name}|{source.SyntaxTree.FilePath}|{source.Span.Start}|";
        }

        /// <summary>FNV-1a. <c>GetHashCode</c> of a string is not the same in every process.</summary>
        private static int StableHash(string text)
        {
            uint hash = 2166136261;

            foreach (char character in text)
                hash = unchecked((hash ^ character) * 16777619);

            return unchecked((int)hash);
        }

        private static IEnumerable<ITypeParameterSymbol> GetTypeParametersAround(IMethodSymbol method)
        {
            for (ISymbol symbol = method.ContainingSymbol; symbol != null; symbol = symbol.ContainingSymbol)
            {
                IEnumerable<ITypeParameterSymbol> parameters =
                    symbol is IMethodSymbol containingMethod ? containingMethod.TypeParameters :
                    symbol is INamedTypeSymbol containingType ? containingType.TypeParameters :
                    Enumerable.Empty<ITypeParameterSymbol>();

                foreach (ITypeParameterSymbol parameter in parameters)
                    yield return parameter;
            }
        }

        /// <summary>
        /// Delegates with the same description share a dispatcher. References are all described as
        /// <c>object</c>, because C# lets an <c>Action&lt;Animal&gt;</c> be used as an <c>Action&lt;Dog&gt;</c>.
        /// </summary>
        private string DescribeSignature(IMethodSymbol method)
        {
            return DelegateSlotType(method.ReturnType).ToDisplayString() + "(" + string.Join(",", method.Parameters.Select(parameter =>
                (IsReference(parameter) ? "ref " : "") + DelegateSlotType(parameter.Type).ToDisplayString())) + ")";
        }

        private ITypeSymbol DelegateSlotType(ITypeSymbol type)
        {
            type = Substitute(type);
            return type.IsReferenceType ? _objectType : type;
        }

        /// <summary>A value from a dispatcher as the type that the program works with.</summary>
        private Slot FromDelegateSlot(Slot value, ITypeSymbol type)
        {
            type = Substitute(type);
            return value == null || SymbolEqualityComparer.Default.Equals(value.Type, type) ? value : Rebox(value, type);
        }

        /// <summary>Calls the handlers of a delegate. New values of ref parameters replace the arguments.</summary>
        private Slot EmitDelegateCall(IMethodSymbol invoke, Slot delegateValue, List<Slot> arguments)
        {
            Slot result = EmitBlockCall(GetDelegateDispatcher(invoke).Block, delegateValue, arguments);

            for (int i = 0; i < arguments.Count; i++)
            {
                if (IsReference(invoke.Parameters[i]))
                    arguments[i] = FromDelegateSlot(arguments[i], invoke.Parameters[i].Type);
            }

            return FromDelegateSlot(result, invoke.ReturnType);
        }

        private Slot CreateDelegateEntry(Slot target, int methodId, Slot closure = null)
        {
            Slot entry = NewSlot(_objectArrayType, "delegateEntry");
            CreateObjectArray(entry, 4);
            StoreStructField(entry, 0, target ?? ConstantSlot(_objectType, null));
            StoreStructField(entry, 1, IntConstant(methodId));
            StoreStructField(entry, 2, closure ?? ConstantSlot(_objectType, null));
            StoreStructField(entry, 3, _udonThisSlot);
            return entry;
        }

        private Slot CreateDelegateArray(params Slot[] entries)
        {
            Slot array = NewSlot(_objectArrayType, "delegateEntries");
            CreateObjectArray(array, entries.Length);

            for (int i = 0; i < entries.Length; i++)
                StoreStructField(array, i, entries[i]);

            return array;
        }

        private Slot CopyDelegateArray(Slot source, Slot extraEntry = null)
        {
            Slot length = ArrayLength(source);
            Slot newLength = extraEntry != null
                ? EmitBinaryOperator(length, IntConstant(1), _intType, "op_Addition", _intType, null)
                : length;

            Slot copy = NewSlot(_objectArrayType, "delegateEntries");
            CreateArray(copy, _objectArrayType, newLength);

            Slot index = NewSlot(_intType, "i");
            Copy(IntConstant(0), index);
            string loopLabel = NewLabel("delegateCopy");
            string endLabel = NewLabel("delegateCopyEnd");
            _asm.MarkLabel(loopLabel);

            Slot inRange = EmitBinaryOperator(index, length, _intType, "op_LessThan", _boolType, null);
            _asm.JumpIfFalse(inRange, endLabel);

            ArrayElementLValue sourceElement = new ArrayElementLValue(this, source, index, _objectArrayType, _objectType);
            ArrayElementLValue targetElement = new ArrayElementLValue(this, copy, index, _objectArrayType, _objectType);
            targetElement.Set(sourceElement.Get(false));

            Copy(EmitBinaryOperator(index, IntConstant(1), _intType, "op_Addition", _intType, null), index);
            _asm.Jump(loopLabel);
            _asm.MarkLabel(endLabel);

            if (extraEntry != null)
            {
                ArrayElementLValue last = new ArrayElementLValue(this, copy, length, _objectArrayType, _objectType);
                last.Set(extraEntry);
            }

            return copy;
        }

        private bool TryEmitDelegateAdd(LValue target, ExpressionSyntax value, bool add, SyntaxNode node)
        {
            if (target == null || !TryGetDelegateInvoke(target.Type, out IMethodSymbol invoke))
                return false;

            if (value is InvocationExpressionSyntax)
                return false;

            if (value.IsKind(Microsoft.CodeAnalysis.CSharp.SyntaxKind.NullLiteralExpression) ||
                !(GetSymbolInfo(value).Symbol is IMethodSymbol))
                return false;

            if (!TryGetDelegateMethod(value, invoke, node, out IMethodSymbol method, out Slot targetSlot))
                return true;

            int id = GetDelegateMethodId(method);
            Slot entry = CreateDelegateEntry(targetSlot, id, CreateLambdaClosure(method, node));
            Slot current = target.Get(false);
            string endLabel = NewLabel("delegateUpdateEnd");
            Slot isNull = EmitBinaryOperator(current, ConstantSlot(_objectType, null), _objectType,
                "op_Equality", _boolType, node);
            string notNullLabel = NewLabel("delegateUpdateNotNull");

            _asm.JumpIfFalse(isNull, notNullLabel);

            if (add)
                target.Set(CreateDelegateArray(entry));

            _asm.Jump(endLabel);
            _asm.MarkLabel(notNullLabel);

            if (add)
            {
                target.Set(CopyDelegateArray(current, entry));
            }
            else
            {
                Slot length = ArrayLength(current);
                Slot index = EmitDelegateFindEntry(current, id, targetSlot, node);
                string missingLabel = NewLabel("delegateRemoveMissing");
                string foundLabel = NewLabel("delegateRemoveFound");
                Slot found = EmitBinaryOperator(index, IntConstant(0), _intType, "op_GreaterThanOrEqual",
                    _boolType, node);
                _asm.JumpIfFalse(found, missingLabel);
                _asm.Jump(foundLabel);
                _asm.MarkLabel(missingLabel);
                _asm.Jump(endLabel);
                _asm.MarkLabel(foundLabel);

                Slot one = IntConstant(1);
                Slot shorter = EmitBinaryOperator(length, one, _intType, "op_Subtraction", _intType, node);
                Slot isEmpty = EmitBinaryOperator(shorter, IntConstant(0), _intType, "op_LessThanOrEqual",
                    _boolType, node);
                string notEmptyLabel = NewLabel("delegateRemoveNotEmpty");
                _asm.JumpIfFalse(isEmpty, notEmptyLabel);
                target.Set(ConstantSlot(_objectType, null));
                _asm.Jump(endLabel);
                _asm.MarkLabel(notEmptyLabel);

                Slot copy = NewSlot(_objectArrayType, "delegateEntries");
                CreateArray(copy, _objectArrayType, shorter);
                Slot sourceIndex = NewSlot(_intType, "src");
                Slot targetIndex = NewSlot(_intType, "dst");
                Copy(IntConstant(0), sourceIndex);
                Copy(IntConstant(0), targetIndex);

                string loopLabel = NewLabel("delegateRemoveLoop");
                string loopEnd = NewLabel("delegateRemoveEnd");
                _asm.MarkLabel(loopLabel);
                Slot inRange = EmitBinaryOperator(sourceIndex, length, _intType, "op_LessThan", _boolType, node);
                _asm.JumpIfFalse(inRange, loopEnd);
                Slot skip = EmitBinaryOperator(sourceIndex, index, _intType, "op_Equality", _boolType, node);
                string copyLabel = NewLabel("delegateRemoveCopy");
                string nextLabel = NewLabel("delegateRemoveNext");
                _asm.JumpIfFalse(skip, copyLabel);
                Copy(EmitBinaryOperator(sourceIndex, IntConstant(1), _intType, "op_Addition", _intType, node), sourceIndex);
                _asm.Jump(nextLabel);
                _asm.MarkLabel(copyLabel);

                ArrayElementLValue sourceElement = new ArrayElementLValue(this, current, sourceIndex, _objectArrayType, _objectType);
                ArrayElementLValue targetElement = new ArrayElementLValue(this, copy, targetIndex, _objectArrayType, _objectType);
                targetElement.Set(sourceElement.Get(false));
                Copy(EmitBinaryOperator(targetIndex, IntConstant(1), _intType, "op_Addition", _intType, node), targetIndex);
                Copy(EmitBinaryOperator(sourceIndex, IntConstant(1), _intType, "op_Addition", _intType, node), sourceIndex);

                _asm.MarkLabel(nextLabel);
                _asm.Jump(loopLabel);
                _asm.MarkLabel(loopEnd);
                target.Set(copy);
            }

            _asm.MarkLabel(endLabel);
            return true;
        }

        private Slot EmitDelegateFindEntry(Slot array, int methodId, Slot target, SyntaxNode node)
        {
            Slot result = NewSlot(_intType, "findId");
            Copy(IntConstant(-1), result);
            Slot length = ArrayLength(array);
            Slot index = NewSlot(_intType, "i");
            Copy(IntConstant(0), index);

            string loopLabel = NewLabel("findIdLoop");
            string nextLabel = NewLabel("findIdNext");
            string endLabel = NewLabel("findIdEnd");
            _asm.MarkLabel(loopLabel);
            Slot inRange = EmitBinaryOperator(index, length, _intType, "op_LessThan", _boolType, node);
            _asm.JumpIfFalse(inRange, endLabel);

            ArrayElementLValue entryElement = new ArrayElementLValue(this, array, index, _objectArrayType, _objectType);
            Slot entry = entryElement.Get(false);
            Slot id = NewSlot(_intType, "entryId");
            PushObjectArrayIndex(entry, 1, id);

            Slot equal = EmitBinaryOperator(id, IntConstant(methodId), _intType,
                "op_Equality", _boolType, node);
            _asm.JumpIfFalse(equal, nextLabel);

            Slot entryTarget = NewSlot(_objectType, "entryTarget");
            PushObjectArrayIndex(entry, 0, entryTarget);
            Slot targetEqual = EmitBinaryOperator(entryTarget,
                target ?? ConstantSlot(_objectType, null), _objectType, "op_Equality", _boolType, node);
            _asm.JumpIfFalse(targetEqual, nextLabel);

            Copy(index, result);
            _asm.Jump(endLabel);

            _asm.MarkLabel(nextLabel);
            Copy(EmitBinaryOperator(index, IntConstant(1), _intType, "op_Addition", _intType, node), index);
            _asm.Jump(loopLabel);
            _asm.MarkLabel(endLabel);
            return result;
        }

        private Slot EmitDelegateEquality(Slot left, Slot right, SyntaxNode node)
        {
            Slot result = NewSlot(_boolType, "delegateEqual");
            Copy(ConstantSlot(_boolType, false), result);

            string endLabel = NewLabel("delegateEqEnd");
            string leftNotNull = NewLabel("delegateEqLeftNotNull");
            string bothNotNull = NewLabel("delegateEqBothNotNull");
            string loopLabel = NewLabel("delegateEqLoop");
            string matchedLabel = NewLabel("delegateEqMatched");

            Slot leftNull = EmitBinaryOperator(left, ConstantSlot(_objectType, null), _objectType,
                "op_Equality", _boolType, node);
            _asm.JumpIfFalse(leftNull, leftNotNull);

            Slot rightNull = EmitBinaryOperator(right, ConstantSlot(_objectType, null), _objectType,
                "op_Equality", _boolType, node);
            Copy(rightNull, result);
            _asm.Jump(endLabel);

            _asm.MarkLabel(leftNotNull);
            Slot rightMissing = EmitBinaryOperator(right, ConstantSlot(_objectType, null), _objectType,
                "op_Equality", _boolType, node);
            _asm.JumpIfFalse(rightMissing, bothNotNull);
            _asm.Jump(endLabel);

            _asm.MarkLabel(bothNotNull);
            Slot leftLength = ArrayLength(left);
            Slot rightLength = ArrayLength(right);
            Slot sameLength = EmitBinaryOperator(leftLength, rightLength, _intType,
                "op_Equality", _boolType, node);
            _asm.JumpIfFalse(sameLength, endLabel);

            Slot index = NewSlot(_intType, "delegateEqIndex");
            Copy(IntConstant(0), index);

            _asm.MarkLabel(loopLabel);
            Slot inRange = EmitBinaryOperator(index, leftLength, _intType, "op_LessThan", _boolType, node);
            _asm.JumpIfFalse(inRange, matchedLabel);

            Slot leftEntry = new ArrayElementLValue(this, left, index, _objectArrayType, _objectType).Get(false);
            Slot rightEntry = new ArrayElementLValue(this, right, index, _objectArrayType, _objectType).Get(false);

            Slot leftId = NewSlot(_intType, "delegateEqLeftId");
            PushObjectArrayIndex(leftEntry, 1, leftId);
            Slot rightId = NewSlot(_intType, "delegateEqRightId");
            PushObjectArrayIndex(rightEntry, 1, rightId);
            Slot idsEqual = EmitBinaryOperator(leftId, rightId, _intType, "op_Equality", _boolType, node);
            _asm.JumpIfFalse(idsEqual, endLabel);

            Slot leftTarget = NewSlot(_objectType, "delegateEqLeftTarget");
            PushObjectArrayIndex(leftEntry, 0, leftTarget);
            Slot rightTarget = NewSlot(_objectType, "delegateEqRightTarget");
            PushObjectArrayIndex(rightEntry, 0, rightTarget);
            Slot targetsEqual = EmitBinaryOperator(leftTarget, rightTarget, _objectType,
                "op_Equality", _boolType, node);
            _asm.JumpIfFalse(targetsEqual, endLabel);

            Slot leftClosure = NewSlot(_objectType, "delegateEqLeftClosure");
            PushObjectArrayIndex(leftEntry, 2, leftClosure);
            Slot rightClosure = NewSlot(_objectType, "delegateEqRightClosure");
            PushObjectArrayIndex(rightEntry, 2, rightClosure);
            Slot closuresEqual = EmitBinaryOperator(leftClosure, rightClosure, _objectType,
                "op_Equality", _boolType, node);
            _asm.JumpIfFalse(closuresEqual, endLabel);

            Copy(EmitBinaryOperator(index, IntConstant(1), _intType, "op_Addition", _intType, node), index);
            _asm.Jump(loopLabel);

            _asm.MarkLabel(matchedLabel);
            Copy(ConstantSlot(_boolType, true), result);

            _asm.MarkLabel(endLabel);
            return result;
        }

        private Slot EmitDelegateInvocation(IMethodSymbol invoke, InvocationExpressionSyntax invocation,
            Slot forcedReceiver)
        {
            if (!TryGetDelegateInvoke(invoke.ContainingType, out IMethodSymbol signature))
                return null;

            // The invoked expression itself is the delegate value. For `pair.Value()` or
            // `other.Callback()` that is the whole member access, not its receiver. C# evaluates it
            // before the arguments, and a handler may change the invocation list while it runs.
            Slot ids = Hold(forcedReceiver ?? EmitExpression(invocation.Expression));

            int lastSideEffect = LastSideEffect(invocation.ArgumentList);
            SeparatedSyntaxList<ArgumentSyntax> written = invocation.ArgumentList.Arguments;

            if (written.Count != signature.Parameters.Length || written.Any(argument => argument.NameColon != null))
            {
                AddError($"Calling a delegate needs all {signature.Parameters.Length} argument(s), in order and without names.", invocation);
                return null;
            }

            LValue[] references = new LValue[written.Count];
            List<Slot> arguments = new List<Slot>();

            for (int i = 0; i < written.Count; i++)
                arguments.Add(IsReference(signature.Parameters[i])
                    ? EmitReferenceArgument(written[i], signature.Parameters[i], out references[i])
                    : Hold(EmitExpression(written[i].Expression), i < lastSideEffect));

            if (ids == null)
                return null;

            Slot result = EmitDelegateCall(signature, ids, arguments);
            WriteReferences(references, arguments);
            return result;
        }

        private DelegateDispatcher GetDelegateDispatcher(IMethodSymbol invoke)
        {
            string signature = DescribeSignature(invoke);
            DelegateDispatcher dispatcher = _delegateDispatchers.FirstOrDefault(d => d.Signature == signature);

            if (dispatcher != null)
                return dispatcher;

            dispatcher = new DelegateDispatcher { Signature = signature, Block = new CallableBlock() };
            _delegateDispatchers.Add(dispatcher);

            CallableBlock previousBlock = _currentBlock;
            CallableBlock block = dispatcher.Block;

            _currentBlock = null;
            block.Label = NewLabel("delegateDispatch");
            block.ReturnAddress = NewSlot(_uintType, "delegateReturnAddress");
            block.ParameterSlots.Add(NewSlot(_objectArrayType, "delegateEntriesParam"));

            foreach (IParameterSymbol parameter in invoke.Parameters)
            {
                if (IsReference(parameter))
                    block.ReferenceParameters.Add(block.ParameterSlots.Count);

                block.ParameterSlots.Add(NewSlot(DelegateSlotType(parameter.Type), "delegateParam"));
            }

            if (!invoke.ReturnsVoid)
                block.ReturnSlot = NewSlot(DelegateSlotType(invoke.ReturnType), "delegateResult");

            _currentBlock = block;

            int start = _asm.Lines.Count;
            EmitDispatcherLoop(dispatcher, invoke, out string endLabel, out string loopLabel, out Slot index);
            dispatcher.Code.AddRange(TakeLines(start));

            start = _asm.Lines.Count;
            _asm.MarkLabel(dispatcher.NextLabel);
            Copy(EmitBinaryOperator(index, IntConstant(1), _intType, "op_Addition", _intType, null), index);
            _asm.Jump(loopLabel);
            _asm.MarkLabel(endLabel);
            _asm.JumpIndirect(block.ReturnAddress, block.ReturnLabels);
            dispatcher.Epilogue.AddRange(TakeLines(start));

            dispatcher.SharedLocals = block.Locals.Count;
            _currentBlock = previousBlock;
            return dispatcher;
        }

        /// <summary>Walks the entries and reads the ID, target and closure of each one.</summary>
        private void EmitDispatcherLoop(DelegateDispatcher dispatcher, IMethodSymbol invoke, out string endLabel,
            out string loopLabel, out Slot index)
        {
            CallableBlock block = dispatcher.Block;
            Slot entries = block.ParameterSlots[0];

            endLabel = NewLabel("delegateEnd");
            loopLabel = NewLabel("delegateLoop");
            dispatcher.NextLabel = NewLabel("delegateNext");

            _asm.MarkLabel(block.Label);

            if (block.ReturnSlot != null)
                EmitDefaultValue(block.ReturnSlot, block.ReturnSlot.Type);

            string notNullLabel = NewLabel("delegateNotNull");
            Slot isNull = EmitBinaryOperator(entries, ConstantSlot(_objectType, null), _objectType,
                "op_Equality", _boolType, null);
            _asm.JumpIfFalse(isNull, notNullLabel);
            _asm.Jump(endLabel);
            _asm.MarkLabel(notNullLabel);

            Slot length = ArrayLength(entries);
            index = NewSlot(_intType, "delegateIndex");
            Copy(IntConstant(0), index);

            _asm.MarkLabel(loopLabel);
            Slot inRange = EmitBinaryOperator(index, length, _intType, "op_LessThan", _boolType, null);
            _asm.JumpIfFalse(inRange, endLabel);

            Slot entry = new ArrayElementLValue(this, entries, index, _objectArrayType, _objectType).Get(false);

            dispatcher.Target = NewSlot(_objectType, "delegateTarget");
            PushObjectArrayIndex(entry, 0, dispatcher.Target);

            dispatcher.Id = NewSlot(_intType, "delegateMethodId");
            PushObjectArrayIndex(entry, 1, dispatcher.Id);

            dispatcher.Closure = NewSlot(_objectType, "delegateClosure");
            PushObjectArrayIndex(entry, 2, dispatcher.Closure);

            Slot owner = NewSlot(_objectType, "delegateOwner");
            PushObjectArrayIndex(entry, 3, owner);
            string ownLabel = NewLabel("delegateOwn");
            Slot isForeign = EmitBinaryOperator(owner, _udonThisSlot, _objectType, "op_Inequality", _boolType, null);
            _asm.JumpIfFalse(isForeign, ownLabel);
            EmitForeignDelegateCall(dispatcher, entry, owner, invoke);
            _asm.Jump(dispatcher.NextLabel);
            _asm.MarkLabel(ownLabel);
        }

        private static string DelegateEventName(string signature) =>
            "__delegate_" + unchecked((uint)StableHash(signature)).ToString("x8", System.Globalization.CultureInfo.InvariantCulture);

        /// <summary>Runs one entry in the program that created it. <c>SendCustomEvent</c> returns when it is done.</summary>
        private void EmitForeignDelegateCall(DelegateDispatcher dispatcher, Slot entry, Slot owner, IMethodSymbol invoke)
        {
            string name = DelegateEventName(dispatcher.Signature);
            CallableBlock block = dispatcher.Block;

            EmitWriteBehaviourMember(owner, name + "_entries", CreateDelegateArray(entry));

            for (int i = 1; i < block.ParameterSlots.Count; i++)
                EmitWriteBehaviourMember(owner, name + "_" + (i - 1), block.ParameterSlots[i]);

            _asm.Push(owner);
            _asm.Push(ConstantSlot(_stringType, name));
            Extern($"{UdonReceiverType}.__SendCustomEvent__SystemString__SystemVoid", "delegate of another behaviour");

            if (block.ReturnSlot != null)
                Copy(EmitReadBehaviourMember(owner, name + "_result", block.ReturnSlot.Type, null), block.ReturnSlot);

            foreach (int i in block.ReferenceParameters)
                Copy(EmitReadBehaviourMember(owner, name + "_" + (i - 1), block.ParameterSlots[i].Type, null), block.ParameterSlots[i]);
        }

        /// <summary>
        /// Handlers can be called from other programs, so each signature needs a dispatcher here even if
        /// this program never calls one itself. False when there was nothing to add.
        /// </summary>
        private bool CreateMissingDispatchers()
        {
            int before = _delegateDispatchers.Count;

            foreach (DelegateHandler handler in _delegateHandlers.ToList())
            {
                if (handler.TypeArguments != null)
                    _typeParameterMaps.Add(handler.TypeArguments);

                GetDelegateDispatcher(handler.Method);

                if (handler.TypeArguments != null)
                    PopTypeParameterMap();
            }

            return _delegateDispatchers.Count > before;
        }

        /// <summary>The events that <see cref="EmitForeignDelegateCall"/> raises.</summary>
        private void EmitDelegateEntryPoints()
        {
            foreach (DelegateDispatcher dispatcher in _delegateDispatchers)
            {
                if (_delegateHandlers.All(handler => handler.Signature != dispatcher.Signature))
                    continue;

                string name = DelegateEventName(dispatcher.Signature);
                CallableBlock block = dispatcher.Block;
                List<Slot> parameters = block.ParameterSlots
                    .Select((slot, i) => GetParameterSlot(name + (i == 0 ? "_entries" : "_" + (i - 1)), slot.Type))
                    .ToList();
                List<Slot> arguments = new List<Slot>(parameters);

                _asm.MarkEntryPoint(name);
                Slot result = EmitBlockCall(block, arguments);

                foreach (int i in block.ReferenceParameters)
                    Copy(arguments[i], parameters[i]);

                if (result != null)
                    Copy(result, GetParameterSlot(name + "_result", block.ReturnSlot.Type));

                Halt();
            }
        }

        private LValue CreateEventLValue(IEventSymbol eventSymbol, Slot owner, SyntaxNode node)
        {
            return new CallbackLValue(eventSymbol.Type,
                clone => EmitReadBehaviourMember(owner, eventSymbol.Name, eventSymbol.Type, node, clone),
                value => EmitWriteBehaviourMember(owner, eventSymbol.Name, value));
        }

        /// <summary>Compiles the handlers that dispatchers do not have yet. False when there were none.</summary>
        private bool EmitPendingDelegateHandlers()
        {
            bool any = false;

            for (int i = 0; i < _delegateDispatchers.Count; i++)
            {
                DelegateDispatcher dispatcher = _delegateDispatchers[i];

                while (dispatcher.HandlersCompiled < _delegateHandlers.Count)
                {
                    DelegateHandler handler = _delegateHandlers[dispatcher.HandlersCompiled++];

                    if (handler.Signature != dispatcher.Signature)
                        continue;

                    EmitDelegateHandler(dispatcher, handler);
                    any = true;
                }
            }

            return any;
        }

        private void EmitDelegateHandler(DelegateDispatcher dispatcher, DelegateHandler handler)
        {
            CallableBlock block = dispatcher.Block;
            IMethodSymbol method = handler.Method;
            SyntaxNode node = method.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax();
            int start = _asm.Lines.Count;

            _currentBlock = block;

            if (handler.TypeArguments != null)
                _typeParameterMaps.Add(handler.TypeArguments);

            string notThisLabel = NewLabel("delegateNotThis");
            Slot matches = EmitBinaryOperator(dispatcher.Id, IntConstant(handler.Id), _intType, "op_Equality", _boolType, node);
            _asm.JumpIfFalse(matches, notThisLabel);

            List<Slot> arguments = block.ParameterSlots.Skip(1)
                .Select((slot, i) => FromDelegateSlot(slot, method.Parameters[i].Type))
                .ToList();
            Slot value;

            using (PushCapturedScope(method, dispatcher.Closure))
            {
                Slot target = HasNoInstance(method) ? null : dispatcher.Target;
                bool isObject = target != null && IsAlwaysObject(method.ContainingType);
                bool isInlined = target == null || isObject;

                if (isObject && IsPolymorphic(method))
                    value = EmitObjectCall(method, target, arguments, node);
                else if (isInlined && IsRecursiveMethod(method))
                    value = EmitRecursiveCall(method, target, arguments, node);
                else if (!IsUserDefinedMethod(method) && method.DeclaringSyntaxReferences.Length == 0)
                    value = EmitStaticExtern(method, arguments);
                else if (isInlined)
                    value = InlineMethod(method, target, arguments, node);
                else
                    value = InlineRemoteMethod(method, dispatcher.Target, arguments, node);
            }

            if (block.ReturnSlot != null && value != null)
                Copy(ConvertTo(value, block.ReturnSlot.Type), block.ReturnSlot);

            foreach (int i in block.ReferenceParameters)
                Copy(ConvertTo(arguments[i - 1], block.ParameterSlots[i].Type), block.ParameterSlots[i]);

            _asm.Jump(dispatcher.NextLabel);
            _asm.MarkLabel(notThisLabel);

            if (handler.TypeArguments != null)
                PopTypeParameterMap();

            // Only one handler runs at a time, so a call in the next one does not have to save these.
            block.Locals.RemoveRange(dispatcher.SharedLocals, block.Locals.Count - dispatcher.SharedLocals);
            _currentBlock = null;
            dispatcher.Code.AddRange(TakeLines(start));
        }

        /// <summary>Calls a .NET or Unity method that is used as a delegate, such as <c>Mathf.Abs</c>.</summary>
        private Slot EmitStaticExtern(IMethodSymbol method, List<Slot> arguments)
        {
            for (int i = 0; i < arguments.Count; i++)
                _asm.Push(ConvertTo(PrintsArguments(method) ? EmitPrintable(arguments[i], null) : arguments[i], method.Parameters[i].Type));

            Slot result = method.ReturnsVoid ? null : NewSlot(method.ReturnType, "called");

            if (result != null)
                _asm.Push(result);

            Extern(UdonExternSignatures.Method(method), $"call to '{method.Name}'");
            return result;
        }

        private void FinishDelegateDispatchers()
        {
            foreach (DelegateDispatcher dispatcher in _delegateDispatchers)
            {
                _asm.Lines.AddRange(dispatcher.Code);
                _asm.Lines.AddRange(dispatcher.Epilogue);
            }
        }
    }
}
