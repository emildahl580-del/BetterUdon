using System;
using System.Collections.Generic;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace BetterUdon.Editor
{
    /// <summary>
    /// Queue&lt;T&gt; and Stack&lt;T&gt; implemented on the same two-element array representation as
    /// List&lt;T&gt;: <c>[ T[] items, int count ]</c>.
    ///
    /// Queue.Dequeue shifts the live elements down; Stack uses the tail as its top. Both are reference
    /// types, like the BCL versions.
    /// </summary>
    internal sealed partial class BehaviourCodeGenerator
    {
        private static bool TryGetQueueElementType(ITypeSymbol type, out ITypeSymbol elementType)
        {
            return TryGetSingleTypeArgument(type, "System.Collections.Generic.Queue<T>", out elementType);
        }

        private static bool TryGetStackElementType(ITypeSymbol type, out ITypeSymbol elementType)
        {
            return TryGetSingleTypeArgument(type, "System.Collections.Generic.Stack<T>", out elementType);
        }

        private static bool TryGetHashSetElementType(ITypeSymbol type, out ITypeSymbol elementType)
        {
            return TryGetSingleTypeArgument(type, "System.Collections.Generic.HashSet<T>", out elementType) ||
                   TryGetSingleTypeArgument(type, "System.Collections.Generic.ISet<T>", out elementType);
        }

        private static bool TryGetSingleTypeArgument(ITypeSymbol type, string definition, out ITypeSymbol elementType)
        {
            elementType = null;

            if (!(type is INamedTypeSymbol named) || !named.IsGenericType || named.TypeArguments.Length != 1)
                return false;

            if (named.ConstructedFrom?.ToDisplayString() != definition)
                return false;

            elementType = named.TypeArguments[0];
            return true;
        }

        private bool TryEmitQueueMethod(IMethodSymbol method, InvocationExpressionSyntax invocation, out Slot result)
        {
            return TryEmitSequenceMethod(method, invocation, true, out result);
        }

        private bool TryEmitStackMethod(IMethodSymbol method, InvocationExpressionSyntax invocation, out Slot result)
        {
            return TryEmitSequenceMethod(method, invocation, false, out result);
        }

        private bool TryEmitHashSetMethod(IMethodSymbol method, InvocationExpressionSyntax invocation, out Slot result)
        {
            result = null;

            if (method.IsStatic || !TryGetHashSetElementType(OwnerOf(method, invocation), out ITypeSymbol elementType))
                return false;

            Slot set = EmitCallReceiver(invocation);
            if (set == null)
                return false;

            List<Slot> arguments = EmitCollectionArguments(invocation, method);

            switch (method.Name)
            {
                case "Add":
                    result = CopyToTemporary(ConstantSlot(_boolType, false));
                    AddNew(ConvertTo(arguments[0], elementType), result);
                    return true;

                case "Remove":
                {
                    Slot index = EmitListIndexOf(set, elementType, arguments[0], invocation);
                    Slot isRemoved = result = CopyToTemporary(IsLess(IntConstant(-1), index, invocation));
                    EmitWhen(isRemoved, () => EmitShiftDown(set, elementType, index, invocation));
                    return true;
                }

                case "Contains":
                    result = EmitSequenceContains(set, elementType, arguments[0], invocation);
                    return true;

                case "Clear":
                    SetListCount(set, IntConstant(0));
                    return true;

                case "ToArray":
                    result = EmitSequenceToArray(set, elementType, invocation);
                    return true;

                case "TrimExcess":
                    EmitSequenceTrimExcess(set, elementType);
                    return true;

                case "EnsureCapacity":
                    EmitEnsureCapacity(set, elementType, ConvertTo(arguments[0], _intType));
                    result = ArrayLength(ListItems(set));
                    return true;

                case "CopyTo":
                    EmitCopyTo(QueryOf(set, method.ContainingType, invocation), arguments, invocation);
                    return true;

                case "RemoveWhere":
                    result = EmitRemoveAll(set, elementType, item => CallDelegate(method, 0, arguments[0], item), invocation);
                    return true;
            }

            if (arguments.Count != 1)
                return false;

            // The other values are read first, because they may come from this set.
            Query others = QueryOf(arguments[0], GetType(invocation.ArgumentList.Arguments[0].Expression), invocation);
            Slot other = EmitToSet(others, elementType, invocation);

            Slot HasAll(Slot container, Slot values) => EmitLogicalNot(EmitContainsAny(new Query
            {
                ElementType = elementType,
                Each = body => EachOf(values, value =>
                    EmitWhen(EmitLogicalNot(EmitSequenceContains(container, elementType, value, invocation)), () => body(value))),
            }));

            void EachOf(Slot values, Action<Slot> body) => QueryOf(values, method.ContainingType, invocation).Each(body);

            void AddNew(Slot value, Slot isAdded = null) => EmitWhenNew(set, value, elementType, invocation, () =>
            {
                if (isAdded != null)
                    Copy(ConstantSlot(_boolType, true), isAdded);
            });

            switch (method.Name)
            {
                case "UnionWith":
                    EachOf(other, value => AddNew(value));
                    return true;

                case "ExceptWith":
                    EmitRemoveAll(set, elementType, item => EmitSequenceContains(other, elementType, item, invocation), invocation);
                    return true;

                case "IntersectWith":
                    EmitRemoveAll(set, elementType, item => EmitLogicalNot(EmitSequenceContains(other, elementType, item, invocation)), invocation);
                    return true;

                case "SymmetricExceptWith":
                {
                    Slot added = EmitToSet(new Query
                    {
                        ElementType = elementType,
                        Each = body => EachOf(other, value =>
                            EmitWhen(EmitLogicalNot(EmitSequenceContains(set, elementType, value, invocation)), () => body(value))),
                    }, elementType, invocation);
                    EmitRemoveAll(set, elementType, item => EmitSequenceContains(other, elementType, item, invocation), invocation);
                    EachOf(added, value => EmitSequencePush(set, elementType, value, invocation));
                    return true;
                }

                case "Overlaps":
                    result = EmitContainsAny(new Query
                    {
                        ElementType = elementType,
                        Each = body => EachOf(other, value =>
                            EmitWhen(EmitSequenceContains(set, elementType, value, invocation), () => body(value))),
                    });
                    return true;

                case "SetEquals":
                    result = Both(EmitBinaryOperator(ListCount(set), ListCount(other), _intType, "op_Equality", _boolType, invocation),
                        () => HasAll(set, other));
                    return true;

                case "IsSubsetOf":
                    result = HasAll(other, set);
                    return true;

                case "IsProperSubsetOf":
                    result = Both(IsLess(ListCount(set), ListCount(other), invocation), () => HasAll(other, set));
                    return true;

                case "IsSupersetOf":
                    result = HasAll(set, other);
                    return true;

                case "IsProperSupersetOf":
                    result = Both(IsLess(ListCount(other), ListCount(set), invocation), () => HasAll(set, other));
                    return true;

                default:
                    AddError($"HashSet<T>.{method.Name} is not supported by the BetterUdon compiler.", invocation);
                    return true;
            }

            Slot Both(Slot first, Func<Slot> second)
            {
                Slot both = CopyToTemporary(ConstantSlot(_boolType, false));
                EmitWhen(first, () => Copy(second(), both));
                return both;
            }
        }

        /// <summary>Copies values into the array of a <c>CopyTo(array, index)</c>.</summary>
        private void EmitCopyTo(Query source, List<Slot> arguments, SyntaxNode node)
        {
            Slot array = arguments[0];
            Sequence target = new Sequence { Items = array, ElementType = ((IArrayTypeSymbol)array.Type).ElementType };
            Slot position = CopyToTemporary(arguments.Count > 1 ? ConvertTo(arguments[1], _intType) : IntConstant(0));
            Slot end = arguments.Count > 2 ? Calculate(position, "op_Addition", arguments[2], node) : null;
            string endLabel = NewLabel("copyToEnd");

            source.Each(item =>
            {
                if (end != null)
                    _asm.JumpIfFalse(IsLess(position, end, node), endLabel);

                ItemAt(target, position).Set(item);
                Copy(Calculate(position, "op_Addition", IntConstant(1), node), position);
            });

            _asm.MarkLabel(endLabel);
        }

        /// <summary>Removes one item and moves the later ones down.</summary>
        private void EmitShiftDown(Slot collection, ITypeSymbol elementType, Slot position, SyntaxNode node)
        {
            Sequence items = new Sequence { Items = ListItems(collection), Count = ListCount(collection), ElementType = elementType };
            Slot next = Calculate(position, "op_Addition", IntConstant(1), node);
            EmitCopyItems(items, next, items, position, Calculate(items.Count, "op_Subtraction", next, node), node);
            SetListCount(collection, Calculate(items.Count, "op_Subtraction", IntConstant(1), node));
        }

        /// <summary>Removes the items for which the condition holds, and returns how many there were.</summary>
        private Slot EmitRemoveAll(Slot collection, ITypeSymbol elementType, Func<Slot, Slot> isRemoved, SyntaxNode node)
        {
            Sequence items = new Sequence { Items = ListItems(collection), Count = ListCount(collection), ElementType = elementType };
            Slot kept = CopyToTemporary(IntConstant(0));

            EmitCountedLoop(items.Count, node, index =>
            {
                Slot item = CopyToTemporary(ItemAt(items, index).Get(false));

                EmitWhen(EmitLogicalNot(isRemoved(item)), () =>
                {
                    ItemAt(items, kept).Set(item);
                    Copy(Calculate(kept, "op_Addition", IntConstant(1), node), kept);
                });
            });

            SetListCount(collection, kept);
            return Calculate(items.Count, "op_Subtraction", kept, node);
        }

        private bool TryEmitSequenceMethod(IMethodSymbol method, InvocationExpressionSyntax invocation, bool queue, out Slot result)
        {
            result = null;

            ITypeSymbol elementType;
            bool isQueue = TryGetQueueElementType(method.ContainingType, out elementType);
            bool isStack = !isQueue && TryGetStackElementType(method.ContainingType, out elementType);

            if (method.IsStatic || (queue ? !isQueue : !isStack))
                return false;

            Slot collection = EmitCallReceiver(invocation);
            if (collection == null)
                return false;

            // The variable of an 'out' argument has no value to read.
            List<Slot> arguments = method.Name.StartsWith("Try", StringComparison.Ordinal)
                ? new List<Slot>()
                : EmitCollectionArguments(invocation, method);

            switch (method.Name)
            {
                case "Enqueue":
                case "Push":
                    EmitSequencePush(collection, elementType, arguments[0], invocation);
                    return true;

                case "Dequeue":
                case "Pop":
                case "Peek":
                    EmitWhen(EmitLogicalNot(IsLess(IntConstant(0), ListCount(collection), invocation)), () =>
                        EmitInvalidOperation(isQueue ? "Queue empty." : "Stack empty."));
                    result = EmitTakeNext(collection, elementType, isQueue, method.Name != "Peek", invocation);
                    return true;

                case "TryDequeue":
                case "TryPop":
                case "TryPeek":
                {
                    LValue target = EmitOutArgument(invocation.ArgumentList.Arguments[0].Expression);
                    Slot isFound = result = CopyToTemporary(IsLess(IntConstant(0), ListCount(collection), invocation));
                    Slot next = NewSlot(elementType, "next");
                    EmitDefaultValue(next, elementType);
                    EmitWhen(isFound, () =>
                        Copy(EmitTakeNext(collection, elementType, isQueue, method.Name != "TryPeek", invocation), next));
                    target?.Set(next);
                    return true;
                }

                case "CopyTo":
                    EmitCopyTo(QueryOf(collection, method.ContainingType, invocation), arguments, invocation);
                    return true;

                case "Clear":
                    SetListCount(collection, IntConstant(0));
                    return true;

                case "Contains":
                    result = EmitSequenceContains(collection, elementType, arguments[0], invocation);
                    return true;

                case "ToArray":
                    result = isQueue
                        ? EmitSequenceToArray(collection, elementType, invocation)
                        : EmitListToArray(EmitToList(QueryOf(collection, method.ContainingType, invocation), elementType, invocation), elementType, invocation);
                    return true;

                case "TrimExcess":
                    EmitSequenceTrimExcess(collection, elementType);
                    return true;

                default:
                    return false;
            }
        }

        private void EmitSequenceTrimExcess(Slot collection, ITypeSymbol elementType)
        {
            Slot count = ListCount(collection);
            Slot capacity = ArrayLength(ListItems(collection));
            Slot hasExcess = EmitBinaryOperator(capacity, count, _intType, "op_GreaterThan", _boolType, null);
            string endLabel = NewLabel("trimEnd");
            _asm.JumpIfFalse(hasExcess, endLabel);
            EmitListSetCapacity(collection, elementType, count);
            _asm.MarkLabel(endLabel);
        }

        private Slot EmitSequenceProperty(SyntaxNode access, IPropertySymbol property, Slot collection, ITypeSymbol elementType)
        {
            if (property.Name == "Count")
                return ListCount(collection);

            if (property.Name == "Capacity")
                return ArrayLength(ListItems(collection));

            AddError($"{property.ContainingType?.Name}.{property.Name} is not supported by the BetterUdon compiler.", access);
            return NewSlot(property.Type, "bad");
        }

        private void EmitSequencePush(Slot collection, ITypeSymbol elementType, Slot value, SyntaxNode node)
        {
            Slot count = ListCount(collection);
            Slot required = EmitBinaryOperator(count, IntConstant(1), _intType, "op_Addition", _intType, node);
            EmitEnsureCapacity(collection, elementType, required);
            ListElementSet(collection, elementType, count, value);
            SetListCount(collection, required);
        }

        /// <summary>The first item of a queue or the last item of a stack, which must not be empty.</summary>
        private Slot EmitTakeNext(Slot collection, ITypeSymbol elementType, bool isQueue, bool removes, SyntaxNode node)
        {
            Slot last = Calculate(ListCount(collection), "op_Subtraction", IntConstant(1), node);
            Slot next = CopyToTemporary(ListElementGet(collection, elementType, isQueue ? IntConstant(0) : last));

            if (removes && isQueue)
                EmitShiftDown(collection, elementType, IntConstant(0), node);
            else if (removes)
                SetListCount(collection, last);

            return next;
        }

        private Slot EmitSequenceContains(Slot collection, ITypeSymbol elementType, Slot value, SyntaxNode node)
        {
            Slot index = EmitListIndexOf(collection, elementType, value, node);
            Slot result = NewSlot(_boolType, "contains");
            Copy(EmitBinaryOperator(index, IntConstant(0), _intType, "op_GreaterThanOrEqual", _boolType, node), result);
            return result;
        }

        private Slot EmitSequenceToArray(Slot collection, ITypeSymbol elementType, SyntaxNode node)
        {
            ITypeSymbol arrayType = MakeArrayType(elementType);
            Slot count = ListCount(collection);
            Slot result = NewSlot(arrayType, "toArray");
            CreateArray(result, arrayType, count);

            Slot index = NewSlot(_intType, "i");
            Copy(IntConstant(0), index);

            string loopLabel = NewLabel("toArrayLoop");
            string loopEnd = NewLabel("toArrayEnd");
            _asm.MarkLabel(loopLabel);

            Slot inRange = EmitBinaryOperator(index, count, _intType, "op_LessThan", _boolType, node);
            _asm.JumpIfFalse(inRange, loopEnd);

            ArrayElementLValue target = new ArrayElementLValue(this, result, index, arrayType, elementType);
            target.Set(ListElementGet(collection, elementType, index));

            Copy(EmitBinaryOperator(index, IntConstant(1), _intType, "op_Addition", _intType, node), index);
            _asm.Jump(loopLabel);
            _asm.MarkLabel(loopEnd);
            return result;
        }
    }
}
