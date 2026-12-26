using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace BetterUdon.Editor
{
    /// <summary>
    /// Sorting, searching and bulk edits. <c>List&lt;T&gt;</c> and <c>System.Array</c> share the code,
    /// because both are an array of items and a count.
    /// </summary>
    internal sealed partial class BehaviourCodeGenerator
    {
        private sealed class Sequence
        {
            public Slot Items;
            public Slot Count;
            public ITypeSymbol ElementType;
        }

        /// <summary>The items of a collection, in the order in which <c>foreach</c> visits them.</summary>
        private bool TryGetSequence(Slot collection, ITypeSymbol type, out Sequence sequence)
        {
            sequence = null;

            if (collection == null)
                return false;

            if (type is IArrayTypeSymbol { Rank: 1 } array)
                sequence = new Sequence { Items = collection, Count = ArrayLength(collection), ElementType = array.ElementType };
            else if (TryGetListElementType(type, out ITypeSymbol elementType) || TryGetQueueElementType(type, out elementType) ||
                     TryGetHashSetElementType(type, out elementType))
                sequence = new Sequence { Items = ListItems(collection), Count = ListCount(collection), ElementType = elementType };
            else if (TryGetDictionaryCollectionTypes(type, out ITypeSymbol keyType, out ITypeSymbol valueType, out bool keys))
            {
                Slot dictionary = DictionaryOfCollection(collection);
                sequence = new Sequence
                {
                    Items = keys ? DictionaryKeys(dictionary) : DictionaryValues(dictionary),
                    Count = DictionaryCount(dictionary),
                    ElementType = keys ? keyType : valueType,
                };
            }

            return sequence != null;
        }

        private bool TryGetItemType(ITypeSymbol type, out ITypeSymbol elementType)
        {
            if (type is IArrayTypeSymbol { Rank: 1 } array)
            {
                elementType = array.ElementType;
                return true;
            }

            if (TryGetDictionaryCollectionTypes(type, out ITypeSymbol keyType, out ITypeSymbol valueType, out bool keys))
            {
                elementType = keys ? keyType : valueType;
                return true;
            }

            return TryGetListElementType(type, out elementType) || TryGetQueueElementType(type, out elementType) ||
                   TryGetHashSetElementType(type, out elementType);
        }

        private LValue ItemAt(Sequence sequence, Slot index) =>
            new ArrayElementLValue(this, sequence.Items, index, MakeArrayType(sequence.ElementType), sequence.ElementType);

        #region List<T>

        private bool TryEmitListAlgorithm(IMethodSymbol method, Slot list, ITypeSymbol elementType, List<Slot> arguments,
            InvocationExpressionSyntax node, out Slot result)
        {
            result = null;
            Sequence sequence = new Sequence { Items = ListItems(list), Count = ListCount(list), ElementType = elementType };

            switch (method.Name)
            {
                case "AddRange":
                    EmitInsertRange(list, elementType, sequence.Count, arguments[0], GetType(node.ArgumentList.Arguments[0].Expression), node);
                    return true;

                case "InsertRange":
                    EmitInsertRange(list, elementType, arguments[0], arguments[1], GetType(node.ArgumentList.Arguments[1].Expression), node);
                    return true;

                case "GetRange":
                {
                    result = CreateList(elementType, arguments[1]);
                    EmitCopyItems(sequence, arguments[0], new Sequence { Items = ListItems(result), ElementType = elementType },
                        IntConstant(0), arguments[1], node);
                    SetListCount(result, arguments[1]);
                    return true;
                }

                case "RemoveRange":
                {
                    Slot end = Calculate(arguments[0], "op_Addition", arguments[1], node);
                    EmitCopyItems(sequence, end, sequence, arguments[0], Calculate(sequence.Count, "op_Subtraction", end, node), node);
                    SetListCount(list, Calculate(sequence.Count, "op_Subtraction", arguments[1], node));
                    return true;
                }

                case "RemoveAll":
                    result = EmitRemoveAll(list, elementType, item => CallDelegate(method, 0, arguments[0], item), node);
                    return true;

                case "CopyTo" when arguments.Count < 3:
                    EmitCopyTo(QueryOf(list, method.ContainingType, node), arguments, node);
                    return true;

                case "CopyTo":
                    EmitCopyItems(sequence, arguments[0], new Sequence { Items = arguments[1], ElementType = elementType },
                        arguments[2], arguments[3], node);
                    return true;

                case "FindAll":
                {
                    Slot found = result = CreateList(elementType, IntConstant(0));
                    EmitForMatches(sequence, method, 0, arguments[0], node, item => EmitSequencePush(found, elementType, item, node));
                    return true;
                }

                case "ConvertAll":
                {
                    ITypeSymbol targetType = Substitute(method.TypeArguments[0]);
                    Slot converted = result = CreateList(targetType, sequence.Count);
                    EmitCountedLoop(sequence.Count, node, index => EmitSequencePush(converted, targetType,
                        CallDelegate(method, 0, arguments[0], ItemAt(sequence, index).Get(true)), node));
                    return true;
                }

                default:
                    return TryEmitSequenceAlgorithm(method, sequence, arguments, 0, node, out result);
            }
        }

        private void EmitInsertRange(Slot list, ITypeSymbol elementType, Slot position, Slot source, ITypeSymbol sourceType,
            InvocationExpressionSyntax node)
        {
            if (!TryGetSequence(source, sourceType, out Sequence added) ||
                !SymbolEqualityComparer.Default.Equals(added.ElementType, elementType))
                TryGetSequence(EmitToList(QueryOf(source, sourceType, node), elementType, node), MakeListType(elementType), out added);

            Slot count = ListCount(list);
            Slot required = Calculate(count, "op_Addition", added.Count, node);
            EmitEnsureCapacity(list, elementType, required);

            Sequence target = new Sequence { Items = ListItems(list), Count = count, ElementType = elementType };

            Slot tail = Calculate(count, "op_Subtraction", position, node);
            EmitWhen(IsLess(IntConstant(0), tail, node), () =>
                CopyReferences(target.Items, position, target.Items, Calculate(position, "op_Addition", added.Count, node), tail));

            EmitCopyItems(added, IntConstant(0), target, position, added.Count, node);
            SetListCount(list, required);
        }

        /// <summary>Copies upwards, which also works for moving items of one array towards its start.</summary>
        private void EmitCopyItems(Sequence source, Slot sourceIndex, Sequence target, Slot targetIndex, Slot count, SyntaxNode node)
        {
            if (!UdonTypeSystem.IsUserStruct(source.ElementType))
            {
                // Nothing to copy is not an error, whatever the other values are.
                EmitWhen(IsLess(IntConstant(0), count, node), () =>
                    CopyReferences(source.Items, sourceIndex, target.Items, targetIndex, count));
                return;
            }

            EmitCountedLoop(count, node, index =>
                ItemAt(target, Calculate(targetIndex, "op_Addition", index, node))
                    .Set(ItemAt(source, Calculate(sourceIndex, "op_Addition", index, node)).Get(true)));
        }

        /// <summary><c>new List&lt;int&gt;(numbers)</c>, and the same for a queue, stack and set.</summary>
        private void EmitCopyConstructor(Slot collection, ITypeSymbol elementType, Slot source, ITypeSymbol sourceType, bool unique, SyntaxNode node)
        {
            QueryOf(source, sourceType, node).Each(item =>
            {
                Slot value = CastItem(item, elementType);

                if (unique)
                    EmitWhenNew(collection, value, elementType, node, () => { });
                else
                    EmitSequencePush(collection, elementType, value, node);
            });
        }

        #endregion

        #region Array

        private bool TryEmitArrayAlgorithm(IMethodSymbol method, InvocationExpressionSyntax node, out Slot result)
        {
            result = null;

            if (!method.IsStatic || method.ContainingType.SpecialType != SpecialType.System_Array)
                return false;

            SeparatedSyntaxList<ArgumentSyntax> syntax = node.ArgumentList.Arguments;

            if (method.Name == "Empty")
            {
                result = NewSlot(MakeArrayType(Substitute(method.TypeArguments[0])), "empty");
                CreateArray(result, result.Type, IntConstant(0));
                return true;
            }

            if (syntax.Count == 0 || syntax.Any(argument => argument.NameColon != null) ||
                !(GetType(syntax[0].Expression) is IArrayTypeSymbol { Rank: 1 } arrayType))
                return false;

            ITypeSymbol elementType = arrayType.ElementType;

            switch (method.Name)
            {
                case "Resize":
                {
                    LValue target = EmitHeldLValue(syntax[0].Expression, true);
                    Slot size = Hold(ConvertTo(EmitExpression(syntax[1].Expression), _intType));
                    Sequence previous = new Sequence { Items = Hold(target.Get(false)), ElementType = elementType };
                    previous.Count = CopyToTemporary(IntConstant(0));

                    string missingLabel = NewLabel("resizeNull");
                    _asm.JumpIfFalse(EmitIsNotNull(previous.Items, node), missingLabel);
                    Copy(ArrayLength(previous.Items), previous.Count);
                    _asm.MarkLabel(missingLabel);

                    Slot resized = NewSlot(arrayType, "resized");
                    CreateArray(resized, arrayType, size);
                    Sequence next = new Sequence { Items = resized, ElementType = elementType };

                    EmitCountedLoop(size, node, index =>
                    {
                        string beyondLabel = NewLabel("resizeBeyond");
                        _asm.JumpIfFalse(EmitBinaryOperator(index, previous.Count, _intType, "op_LessThan", _boolType, node), beyondLabel);
                        ItemAt(next, index).Set(ItemAt(previous, index).Get(false));
                        _asm.Jump(_loops.Peek().ContinueLabel);
                        _asm.MarkLabel(beyondLabel);

                        if (StartsAsNull(elementType))
                            ItemAt(next, index).Set(EmitDefaultValueSlot(elementType));
                        else
                            _asm.Jump(_loops.Peek().BreakLabel);
                    });

                    target.Set(resized);
                    return true;
                }

                case "Fill" when syntax.Count == 2:
                case "FindAll":
                case "ConvertAll":
                case "Reverse" when syntax.Count == 1:
                case "Sort" when syntax.Count == 1 || TryGetDelegateInvoke(Substitute(method.Parameters[1].Type), out _) ||
                                 syntax.Count == 2 && UdonTypeSystem.IsComparerInterface(method.Parameters[1].Type):
                case "IndexOf" when syntax.Count == 2:
                case "LastIndexOf" when syntax.Count == 2:
                case "BinarySearch" when syntax.Count == 2:
                case "Find":
                case "FindLast":
                case "FindIndex" when syntax.Count == 2:
                case "FindLastIndex" when syntax.Count == 2:
                case "Exists":
                case "TrueForAll":
                case "ForEach":
                    break;

                default:
                    return false;
            }

            List<Slot> arguments = EmitCollectionArguments(node, method);
            Slot array = Hold(arguments[0]);
            Sequence sequence = new Sequence { Items = array, Count = ArrayLength(array), ElementType = elementType };

            switch (method.Name)
            {
                case "Fill":
                {
                    Slot value = ConvertTo(arguments[1], elementType);
                    EmitCountedLoop(sequence.Count, node, index => ItemAt(sequence, index).Set(MaybeCloneStruct(value)));
                    return true;
                }

                case "FindAll":
                {
                    Slot found = CreateList(elementType, IntConstant(0));
                    EmitForMatches(sequence, method, 1, arguments[1], node, item => EmitSequencePush(found, elementType, item, node));
                    result = EmitListToArray(found, elementType, node);
                    return true;
                }

                case "ConvertAll":
                {
                    ITypeSymbol targetType = Substitute(method.TypeArguments[1]);
                    result = NewSlot(MakeArrayType(targetType), "converted");
                    CreateArray(result, result.Type, sequence.Count);
                    Sequence converted = new Sequence { Items = result, ElementType = targetType };
                    EmitCountedLoop(sequence.Count, node, index => ItemAt(converted, index)
                        .Set(CallDelegate(method, 1, arguments[1], ItemAt(sequence, index).Get(true))));
                    return true;
                }

                default:
                    return TryEmitSequenceAlgorithm(method, sequence, arguments, 1, node, out result);
            }
        }

        #endregion

        #region Shared

        /// <param name="first">The position of the first argument after the array.</param>
        private bool TryEmitSequenceAlgorithm(IMethodSymbol method, Sequence sequence, List<Slot> arguments, int first,
            SyntaxNode node, out Slot result)
        {
            result = null;
            int argumentCount = arguments.Count - first;
            ITypeSymbol elementType = sequence.ElementType;

            switch (method.Name)
            {
                case "Sort" when argumentCount == 0:
                    if (IsNumericType(elementType) && UdonRegistry.Instance.HasExtern(SortExtern))
                    {
                        _asm.Push(sequence.Items);
                        _asm.Push(IntConstant(0));
                        _asm.Push(sequence.Count);
                        Extern(SortExtern, "sort");
                    }
                    else
                    {
                        EmitMergeSort(sequence, (left, right) => EmitCompare(left, right, elementType, node), node);
                    }

                    return true;

                case "Sort" when argumentCount == 1 && TryGetDelegateInvoke(Substitute(method.Parameters[first].Type), out _):
                    EmitMergeSort(sequence, (left, right) => CallDelegate(method, first, arguments[first], left, right), node);
                    return true;

                case "Sort" when argumentCount == 1 && UdonTypeSystem.IsComparerInterface(method.Parameters[first].Type):
                    EmitMergeSort(sequence, ComparerOf(arguments[first], elementType, node), node);
                    return true;

                case "Reverse" when argumentCount == 0:
                {
                    Slot last = Calculate(sequence.Count, "op_Subtraction", IntConstant(1), node);

                    EmitCountedLoop(Calculate(sequence.Count, "op_Division", IntConstant(2), node), node, index =>
                    {
                        Slot opposite = Calculate(last, "op_Subtraction", index, node);
                        Slot item = CopyToTemporary(ItemAt(sequence, index).Get(false));
                        ItemAt(sequence, index).Set(ItemAt(sequence, opposite).Get(false));
                        ItemAt(sequence, opposite).Set(item);
                    });
                    return true;
                }

                case "ForEach" when argumentCount == 1:
                    EmitCountedLoop(sequence.Count, node, index => CallDelegate(method, first, arguments[first], ItemAt(sequence, index).Get(true)));
                    return true;

                case "IndexOf" when argumentCount == 1:
                case "LastIndexOf" when argumentCount == 1:
                {
                    Slot wanted = ConvertTo(arguments[first], elementType);

                    if (method.Name == "IndexOf" && HasNativeSearch(elementType))
                    {
                        result = EmitNativeSearch(sequence.Items, sequence.Count, elementType, wanted);
                        return true;
                    }

                    result = EmitSearch(sequence, method.Name == "LastIndexOf",
                        item => EmitValueEquality(item, wanted, elementType, node), node);
                    return true;
                }

                case "BinarySearch" when argumentCount == 1:
                    result = EmitBinarySearch(sequence, ConvertTo(arguments[first], elementType), node);
                    return true;

                case "FindIndex" when argumentCount == 1:
                case "FindLastIndex" when argumentCount == 1:
                case "Find" when argumentCount == 1:
                case "FindLast" when argumentCount == 1:
                case "Exists" when argumentCount == 1:
                case "TrueForAll" when argumentCount == 1:
                {
                    bool isAll = method.Name == "TrueForAll";
                    Slot position = EmitSearch(sequence, method.Name.StartsWith("FindLast", StringComparison.Ordinal), item =>
                    {
                        Slot matches = CallDelegate(method, first, arguments[first], item);
                        return isAll ? EmitLogicalNot(matches) : matches;
                    }, node);

                    if (method.Name.EndsWith("Index", StringComparison.Ordinal))
                    {
                        result = position;
                        return true;
                    }

                    Slot found = EmitBinaryOperator(position, IntConstant(0), _intType, isAll ? "op_LessThan" : "op_GreaterThanOrEqual",
                        _boolType, node);

                    if (isAll || method.Name == "Exists")
                    {
                        result = found;
                        return true;
                    }

                    result = NewSlot(elementType, "found");
                    EmitDefaultValue(result, elementType);
                    string missingLabel = NewLabel("findMissing");
                    _asm.JumpIfFalse(found, missingLabel);
                    Copy(ItemAt(sequence, position).Get(true), result);
                    _asm.MarkLabel(missingLabel);
                    return true;
                }

                default:
                    return false;
            }
        }

        private const string SortExtern = "SystemArray.__Sort__SystemArray_SystemInt32_SystemInt32__SystemVoid";

        private Slot Calculate(Slot left, string operatorName, Slot right, SyntaxNode node) =>
            EmitBinaryOperator(left, right, _intType, operatorName, _intType, node);

        /// <summary>Calls the delegate that was passed as argument <paramref name="parameter"/> of a method.</summary>
        /// <summary>Compares two values with an object of an own class that implements <c>IComparer&lt;T&gt;</c>, or as usual when it is null.</summary>
        private Func<Slot, Slot, Slot> ComparerOf(Slot comparer, ITypeSymbol elementType, SyntaxNode node)
        {
            ITypeSymbol type = comparer.Type;
            INamedTypeSymbol comparerType = type.AllInterfaces.Append(type as INamedTypeSymbol).FirstOrDefault(candidate =>
                candidate != null && UdonTypeSystem.IsComparerInterface(candidate) && IsAssignableTo(elementType, candidate.TypeArguments[0]));

            if (comparerType == null || !UdonTypeSystem.IsUserClass(type) && !IsObjectInterface(comparerType))
            {
                AddError(UdonAlternatives.Comparers, node);
                return (left, right) => IntConstant(0);
            }

            IMethodSymbol compare = comparerType.GetMembers("Compare").OfType<IMethodSymbol>().Single();
            ITypeSymbol valueType = comparerType.TypeArguments[0];
            comparer = CopyToTemporary(comparer);

            return (left, right) =>
            {
                Slot result = NewSlot(_intType, "compared");
                string defaultLabel = NewLabel("compareDefault");
                string endLabel = NewLabel("compareEnd");
                left = CopyToTemporary(left);
                right = CopyToTemporary(right);
                _asm.JumpIfFalse(EmitIsNotNull(comparer, node), defaultLabel);
                Copy(EmitVirtualCall(compare, comparerType, comparer, new List<Slot> { ConvertTo(left, valueType), ConvertTo(right, valueType) }, node), result);
                _asm.Jump(endLabel);
                _asm.MarkLabel(defaultLabel);

                if (HasOrder(elementType))
                    Copy(EmitCompare(left, right, elementType, node), result);
                else
                    EmitFailure(ConstantSlot(_stringType, "InvalidOperationException: Failed to compare two elements in the array."));

                _asm.MarkLabel(endLabel);
                return result;
            };
        }

        private Slot CallDelegate(IMethodSymbol method, int parameter, Slot handler, params Slot[] arguments)
        {
            TryGetDelegateInvoke(Substitute(method.Parameters[parameter].Type), out IMethodSymbol invoke);
            return EmitDelegateCall(invoke, handler, arguments.ToList());
        }

        private void EmitForMatches(Sequence sequence, IMethodSymbol method, int parameter, Slot predicate, SyntaxNode node, Action<Slot> emit)
        {
            EmitCountedLoop(sequence.Count, node, index =>
            {
                Slot item = CopyToTemporary(ItemAt(sequence, index).Get(true));
                _asm.JumpIfFalse(CallDelegate(method, parameter, predicate, item), _loops.Peek().ContinueLabel);
                emit(item);
            });
        }

        /// <summary>The position of the first or last item that matches, or -1.</summary>
        private Slot EmitSearch(Sequence sequence, bool backwards, Func<Slot, Slot> matches, SyntaxNode node)
        {
            Slot position = CopyToTemporary(IntConstant(-1));
            Slot last = backwards ? Calculate(sequence.Count, "op_Subtraction", IntConstant(1), node) : null;

            EmitCountedLoop(sequence.Count, node, index =>
            {
                Slot current = backwards ? Calculate(last, "op_Subtraction", index, node) : index;
                _asm.JumpIfFalse(matches(ItemAt(sequence, current).Get(true)), _loops.Peek().ContinueLabel);
                Copy(current, position);
                _asm.Jump(_loops.Peek().BreakLabel);
            });

            return position;
        }

        /// <summary>
        /// Merges runs of 1, 2, 4... items between the array and a second one. It needs far fewer
        /// comparisons than a simple sort, and equal items keep their order.
        /// </summary>
        private void EmitMergeSort(Sequence sequence, Func<Slot, Slot, Slot> compare, SyntaxNode node)
        {
            ITypeSymbol arrayType = MakeArrayType(sequence.ElementType);
            Slot count = sequence.Count;
            Slot sortedItems = NewSlot(arrayType, "sortFrom");
            Slot otherItems = NewSlot(arrayType, "sortTo");
            Copy(sequence.Items, sortedItems);
            CreateArray(otherItems, arrayType, count);

            Sequence from = new Sequence { Items = sortedItems, ElementType = sequence.ElementType };
            Sequence to = new Sequence { Items = otherItems, ElementType = sequence.ElementType };

            Slot width = CopyToTemporary(IntConstant(1));
            Slot start = NewSlot(_intType, "sortStart");
            Slot left = NewSlot(_intType, "sortLeft");
            Slot right = NewSlot(_intType, "sortRight");
            Slot target = NewSlot(_intType, "sortTarget");

            string passLabel = NewLabel("sortPass"), runLabel = NewLabel("sortRun"), itemLabel = NewLabel("sortItem");
            string runEnd = NewLabel("sortRunEnd"), passEnd = NewLabel("sortPassEnd"), endLabel = NewLabel("sortEnd");
            string takeLeft = NewLabel("sortTakeLeft"), takeRight = NewLabel("sortTakeRight"), taken = NewLabel("sortTaken");

            _asm.MarkLabel(passLabel);
            _asm.JumpIfFalse(IsLess(width, count, node), endLabel);
            Copy(IntConstant(0), start);

            _asm.MarkLabel(runLabel);
            _asm.JumpIfFalse(IsLess(start, count, node), passEnd);
            Slot middle = EmitMinimum(Calculate(start, "op_Addition", width, node), count, node);
            Slot end = EmitMinimum(Calculate(middle, "op_Addition", width, node), count, node);
            Copy(start, left);
            Copy(middle, right);
            Copy(start, target);

            _asm.MarkLabel(itemLabel);
            _asm.JumpIfFalse(IsLess(target, end, node), runEnd);
            _asm.JumpIfFalse(IsLess(left, middle, node), takeRight);
            _asm.JumpIfFalse(IsLess(right, end, node), takeLeft);
            Slot order = compare(ItemAt(from, left).Get(false), ItemAt(from, right).Get(false));
            _asm.JumpIfFalse(EmitBinaryOperator(order, IntConstant(0), _intType, "op_GreaterThan", _boolType, node), takeLeft);

            _asm.MarkLabel(takeRight);
            ItemAt(to, target).Set(ItemAt(from, right).Get(false));
            Copy(Calculate(right, "op_Addition", IntConstant(1), node), right);
            _asm.Jump(taken);

            _asm.MarkLabel(takeLeft);
            ItemAt(to, target).Set(ItemAt(from, left).Get(false));
            Copy(Calculate(left, "op_Addition", IntConstant(1), node), left);

            _asm.MarkLabel(taken);
            Copy(Calculate(target, "op_Addition", IntConstant(1), node), target);
            _asm.Jump(itemLabel);

            _asm.MarkLabel(runEnd);
            Copy(end, start);
            _asm.Jump(runLabel);

            _asm.MarkLabel(passEnd);
            Slot swap = CopyToTemporary(sortedItems);
            Copy(otherItems, sortedItems);
            Copy(swap, otherItems);
            Copy(Calculate(width, "op_Addition", width, node), width);
            _asm.Jump(passLabel);

            // The result can be in either array. Copying an array onto itself changes nothing.
            _asm.MarkLabel(endLabel);
            _asm.Push(sortedItems);
            _asm.Push(IntConstant(0));
            _asm.Push(sequence.Items);
            _asm.Push(IntConstant(0));
            _asm.Push(count);
            Extern("SystemArray.__Copy__SystemArray_SystemInt32_SystemArray_SystemInt32_SystemInt32__SystemVoid", "sort");
        }

        private Slot IsLess(Slot left, Slot right, SyntaxNode node) =>
            EmitBinaryOperator(left, right, _intType, "op_LessThan", _boolType, node);

        private Slot EmitMinimum(Slot value, Slot limit, SyntaxNode node)
        {
            Slot result = CopyToTemporary(value);
            string withinLabel = NewLabel("withinLimit");
            _asm.JumpIfFalse(IsLess(limit, result, node), withinLabel);
            Copy(limit, result);
            _asm.MarkLabel(withinLabel);
            return result;
        }

        /// <summary>The position of a value in sorted items, or the complement of where it belongs.</summary>
        private Slot EmitBinarySearch(Sequence sequence, Slot wanted, SyntaxNode node)
        {
            Slot low = CopyToTemporary(IntConstant(0));
            Slot high = CopyToTemporary(Calculate(sequence.Count, "op_Subtraction", IntConstant(1), node));
            Slot result = NewSlot(_intType, "found");
            string loopLabel = NewLabel("searchLoop"), lowerLabel = NewLabel("searchLower");
            string missingLabel = NewLabel("searchMissing"), endLabel = NewLabel("searchEnd");

            _asm.MarkLabel(loopLabel);
            _asm.JumpIfFalse(Compare(low, "op_LessThanOrEqual", high), missingLabel);
            Copy(Calculate(Calculate(low, "op_Addition", high, node), "op_Division", IntConstant(2), node), result);
            Slot order = EmitCompare(ItemAt(sequence, result).Get(false), wanted, sequence.ElementType, node);
            _asm.JumpIfFalse(Compare(order, "op_Inequality", IntConstant(0)), endLabel);
            _asm.JumpIfFalse(Compare(order, "op_LessThan", IntConstant(0)), lowerLabel);
            Copy(Calculate(result, "op_Addition", IntConstant(1), node), low);
            _asm.Jump(loopLabel);

            _asm.MarkLabel(lowerLabel);
            Copy(Calculate(result, "op_Subtraction", IntConstant(1), node), high);
            _asm.Jump(loopLabel);

            // ~low
            _asm.MarkLabel(missingLabel);
            Copy(Calculate(IntConstant(-1), "op_Subtraction", low, node), result);
            _asm.MarkLabel(endLabel);
            return result;
        }

        private static IMethodSymbol FindCompareTo(ITypeSymbol type) =>
            type.AllInterfaces
                .Where(candidate => candidate.ConstructedFrom?.ToDisplayString() == "System.IComparable<T>" &&
                                    SymbolEqualityComparer.Default.Equals(candidate.TypeArguments[0], type))
                .Select(candidate => type.FindImplementationForInterfaceMember(candidate.GetMembers("CompareTo")[0]) as IMethodSymbol)
                .FirstOrDefault();

        /// <summary>Whether <see cref="EmitCompare"/> can compare values of this type.</summary>
        private static bool HasOrder(ITypeSymbol type)
        {
            if (UdonTypeSystem.IsNullable(type, out ITypeSymbol underlying))
                return HasOrder(underlying);

            if (type is INamedTypeSymbol { IsTupleType: true } tuple)
                return tuple.TupleElements.All(element => HasOrder(element.Type));

            return type.TypeKind == TypeKind.Enum || FindCompareTo(type) != null;
        }

        /// <summary>The order that <c>Sort()</c> uses when it gets no comparison.</summary>
        private Slot EmitCompare(Slot left, Slot right, ITypeSymbol type, SyntaxNode node)
        {
            if (type.SpecialType == SpecialType.System_String)
            {
                Slot order = NewSlot(_intType, "compare");
                _asm.Push(left);
                _asm.Push(right);
                _asm.Push(order);
                Extern("SystemString.__Compare__SystemString_SystemString__SystemInt32", "sort");
                return order;
            }

            if (IsNumericType(type))
                return EmitNumericCompare(left, right, type, node);

            if (type.SpecialType == SpecialType.System_Boolean || type.TypeKind == TypeKind.Enum)
                return EmitNumericCompare(ToNumber(left, node), ToNumber(right, node), _intType, node);

            if (UdonTypeSystem.IsNullable(type, out ITypeSymbol underlying))
                return EmitNullableCompare(left, right, underlying, node);

            if (type is INamedTypeSymbol { IsTupleType: true } tuple)
                return EmitTupleCompare(left, right, tuple, node);

            IMethodSymbol implementation = FindCompareTo(type);

            // DateTime and TimeSpan, for example.
            if (implementation != null && !UdonTypeSystem.HasLayout(type) && type.DeclaringSyntaxReferences.Length == 0)
                return CallExtern(implementation, left, right);

            if (implementation == null || !UdonTypeSystem.HasLayout(type))
            {
                AddError($"'{type.Name}' has no order. Sort by a number or a text of it, or pass a comparison: Sort((a, b) => ...).", node);
                return IntConstant(0);
            }

            return UdonTypeSystem.IsUserClass(type)
                ? EmitObjectCall(implementation, left, new List<Slot> { right }, node)
                : InlineMethod(implementation, left, new List<Slot> { right }, node);
        }

        /// <summary>A bool or an enum as an <c>int</c>.</summary>
        private Slot ToNumber(Slot value, SyntaxNode node)
        {
            if (value.Type.SpecialType != SpecialType.System_Boolean)
                return ConvertTo(value, _intType);

            Slot number = CopyToTemporary(IntConstant(0));
            string falseLabel = NewLabel("isFalse");
            _asm.JumpIfFalse(value, falseLabel);
            Copy(IntConstant(1), number);
            _asm.MarkLabel(falseLabel);
            return number;
        }

        /// <summary>Null comes before all values.</summary>
        private Slot EmitNullableCompare(Slot left, Slot right, ITypeSymbol underlying, SyntaxNode node)
        {
            Slot hasLeft = EmitIsNotNull(left, node);
            Slot hasRight = EmitIsNotNull(right, node);
            Slot order = CopyToTemporary(EmitNumericCompare(ToNumber(hasLeft, node), ToNumber(hasRight, node), _intType, node));
            string endLabel = NewLabel("compareNull");
            _asm.JumpIfFalse(hasLeft, endLabel);
            _asm.JumpIfFalse(hasRight, endLabel);
            Copy(EmitCompare(Rebox(left, underlying), Rebox(right, underlying), underlying, node), order);
            _asm.MarkLabel(endLabel);
            return order;
        }

        /// <summary>The first element that differs decides.</summary>
        private Slot EmitTupleCompare(Slot left, Slot right, INamedTypeSymbol type, SyntaxNode node)
        {
            Slot order = NewSlot(_intType, "compare");
            string endLabel = NewLabel("compareTuple");

            foreach (IFieldSymbol element in type.TupleElements)
            {
                Copy(EmitCompare(ReadStructField(left, type, element), ReadStructField(right, type, element), Substitute(element.Type), node), order);
                _asm.JumpIfFalse(EmitBinaryOperator(order, IntConstant(0), _intType, "op_Equality", _boolType, node), endLabel);
            }

            _asm.MarkLabel(endLabel);
            return order;
        }

        #endregion
    }
}
