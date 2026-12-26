using System;
using System.Collections.Generic;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace BetterUdon.Editor
{
    /// <summary>The LINQ methods that run a query and give one result, such as <c>ToList</c>, <c>First</c> and <c>Sum</c>.</summary>
    internal sealed partial class BehaviourCodeGenerator
    {
        private Slot EmitLinqResult(IMethodSymbol method, InvocationExpressionSyntax invocation)
        {
            LinqCall call = GetLinqCall(method, invocation);
            Query source = SourceOf(call);
            ITypeSymbol type = source.ElementType;
            SyntaxNode node = invocation;

            switch (call.Name)
            {
                case "ToList":
                    return EmitToList(source, Substitute(call.Method.TypeArguments[0]), node);

                case "ToArray":
                {
                    ITypeSymbol elementType = Substitute(call.Method.TypeArguments[0]);
                    return EmitListToArray(EmitToList(source, elementType, node), elementType, node);
                }

                case "ToHashSet":
                    return EmitToSet(source, Substitute(call.Method.TypeArguments[0]), node);

                case "ToDictionary":
                    return EmitToDictionary(call, source);

                case "Count":
                case "LongCount":
                {
                    ITypeSymbol countType = call.Method.ReturnType;

                    if (call.Count == 1 && source.Count != null)
                        return ConvertTo(source.Count(), countType);

                    Slot count = CopyToTemporary(IntConstant(0));
                    Filtered(call, source).Each(item => Copy(Calculate(count, "op_Addition", IntConstant(1), node), count));
                    return ConvertTo(count, countType);
                }

                case "Any":
                    if (call.Count == 1 && source.Count != null)
                        return IsLess(IntConstant(0), source.Count(), node);

                    return EmitContainsAny(Filtered(call, source));

                case "All":
                {
                    Selector predicate = SelectorOf(call, 1);
                    Query failing = new Query
                    {
                        ElementType = type,
                        Each = body => source.Each(item => EmitWhen(EmitLogicalNot(Call(predicate, node, item)), () => body(item))),
                    };
                    return EmitLogicalNot(EmitContainsAny(failing));
                }

                case "Contains":
                {
                    Slot wanted = CopyToTemporary(ConvertTo(EmitExpression(call.Arguments[1]), type));
                    Query matching = new Query
                    {
                        ElementType = type,
                        Each = body => source.Each(item => EmitWhen(EmitValueEquality(item, wanted, type, node), () => body(item))),
                    };
                    return EmitContainsAny(matching);
                }

                case "First":
                case "FirstOrDefault":
                case "Last":
                case "LastOrDefault":
                case "Single":
                case "SingleOrDefault":
                    return EmitOneOf(call, source);

                case "ElementAt":
                case "ElementAtOrDefault":
                    return EmitElementAt(call, source);

                case "Sum":
                case "Average":
                    return EmitSum(call, source);

                case "Min":
                case "Max":
                    return EmitExtreme(call, source);

                case "Aggregate":
                    return EmitAggregate(call, source);

                case "SequenceEqual":
                {
                    Query second = SourceOf(call, 1);
                    Sequence others = Collect(second, node);
                    Slot index = CopyToTemporary(IntConstant(0));
                    Slot isEqual = CopyToTemporary(ConstantSlot(_boolType, false));
                    string endLabel = NewLabel("sameEnd");

                    source.Each(item =>
                    {
                        _asm.JumpIfFalse(IsLess(index, others.Count, node), endLabel);
                        _asm.JumpIfFalse(EmitValueEquality(item, ItemAt(others, index).Get(false), type, node), endLabel);
                        Copy(Calculate(index, "op_Addition", IntConstant(1), node), index);
                    });

                    Copy(EmitBinaryOperator(index, others.Count, _intType, "op_Equality", _boolType, node), isEqual);
                    _asm.MarkLabel(endLabel);
                    return isEqual;
                }

                default:
                    AddError($"The LINQ method '{call.Name}' is not supported.", node);
                    return NewSlot(call.Method.ReturnsVoid ? _objectType : Substitute(call.Method.ReturnType), "bad");
            }
        }

        /// <summary>The second argument of <c>Count</c>, <c>Any</c>, <c>First</c> and similar is the same as <c>Where</c>.</summary>
        private Query Filtered(LinqCall call, Query source)
        {
            if (call.Count == 1)
                return source;

            Selector predicate = SelectorOf(call, 1);

            return new Query
            {
                ElementType = source.ElementType,
                Each = body => source.Each(item => EmitWhen(Call(predicate, call.Node, item), () => body(item))),
            };
        }

        /// <summary>The selector of <c>Sum(x => x.Price)</c> and similar is the same as <c>Select</c>.</summary>
        private Query Selected(LinqCall call, Query source)
        {
            if (call.Count == 1)
                return source;

            Selector selector = SelectorOf(call, 1);

            return new Query
            {
                ElementType = selector.ResultType,
                Each = body => source.Each(item => body(Call(selector, call.Node, item))),
            };
        }

        #region Collections

        private Slot EmitToList(Query source, ITypeSymbol elementType, SyntaxNode node)
        {
            Slot list = CreateList(elementType, source.Count?.Invoke() ?? IntConstant(0));
            source.Each(item => EmitSequencePush(list, elementType, ConvertTo(item, elementType), node));
            return list;
        }

        private Slot EmitToSet(Query source, ITypeSymbol elementType, SyntaxNode node)
        {
            Slot set = CreateList(elementType, IntConstant(0));
            source.Each(item => EmitWhenNew(set, ConvertTo(item, elementType), elementType, node, () => { }));
            return set;
        }

        private Slot EmitToDictionary(LinqCall call, Query source)
        {
            Selector getKey = SelectorOf(call, 1);
            Selector getValue = call.Count > 2 ? SelectorOf(call, 2) : null;
            ITypeSymbol keyType = getKey.ResultType;
            ITypeSymbol valueType = getValue?.ResultType ?? Substitute(call.Method.TypeArguments[0]);
            Slot dictionary = CreateDictionary(keyType, valueType, IntConstant(0));

            source.Each(item =>
            {
                Slot key = Call(getKey, call.Node, item);
                Slot value = getValue == null ? ConvertTo(item, valueType) : Call(getValue, call.Node, item);

                EmitWhen(IsLess(IntConstant(-1), EmitDictionaryFindIndex(dictionary, keyType, key, call.Node), call.Node), () =>
                    EmitFailure(Concatenate(ConstantSlot(_stringType,
                        "ArgumentException: An item with the same key has already been added. Key: "), EmitText(key, call.Node), call.Node)));

                EmitDictionarySet(dictionary, keyType, valueType, key, value, call.Node);
            });

            return dictionary;
        }

        #endregion

        #region One value

        private Slot EmitContainsAny(Query query)
        {
            Slot result = CopyToTemporary(ConstantSlot(_boolType, false));
            string endLabel = NewLabel("anyEnd");

            query.Each(item =>
            {
                Copy(ConstantSlot(_boolType, true), result);
                _asm.Jump(endLabel);
            });

            _asm.MarkLabel(endLabel);
            return result;
        }

        private void EmitInvalidOperation(string message) =>
            EmitFailure(ConstantSlot(_stringType, "InvalidOperationException: " + message));

        private Slot EmitOneOf(LinqCall call, Query source)
        {
            Slot result = NewSlot(source.ElementType, "one");
            Slot isFound = CopyToTemporary(ConstantSlot(_boolType, false));
            string endLabel = NewLabel("oneEnd");
            bool hasPredicate = call.Count > 1;
            EmitDefaultValue(result, source.ElementType);

            Filtered(call, source).Each(item =>
            {
                if (call.Name.StartsWith("Single", StringComparison.Ordinal))
                    EmitWhen(isFound, () => EmitInvalidOperation(hasPredicate
                        ? "Sequence contains more than one matching element"
                        : "Sequence contains more than one element"));

                Copy(item, result);
                Copy(ConstantSlot(_boolType, true), isFound);

                if (call.Name.StartsWith("First", StringComparison.Ordinal))
                    _asm.Jump(endLabel);
            });

            if (!call.Name.EndsWith("OrDefault", StringComparison.Ordinal))
                EmitWhen(EmitLogicalNot(isFound), () => EmitInvalidOperation(hasPredicate
                    ? "Sequence contains no matching element"
                    : "Sequence contains no elements"));

            _asm.MarkLabel(endLabel);
            return result;
        }

        private Slot EmitElementAt(LinqCall call, Query source)
        {
            Slot left = NumberOf(call, 1);
            Slot result = NewSlot(source.ElementType, "elementAt");
            string endLabel = NewLabel("elementAtEnd");
            string missingLabel = NewLabel("elementAtMissing");
            EmitDefaultValue(result, source.ElementType);
            _asm.JumpIfFalse(IsLess(IntConstant(-1), left, call.Node), missingLabel);

            source.Each(item =>
            {
                string nextLabel = NewLabel("elementAtNext");
                _asm.JumpIfFalse(EmitBinaryOperator(left, IntConstant(0), _intType, "op_Equality", _boolType, call.Node), nextLabel);
                Copy(item, result);
                _asm.Jump(endLabel);
                _asm.MarkLabel(nextLabel);
                Copy(Calculate(left, "op_Subtraction", IntConstant(1), call.Node), left);
            });

            _asm.MarkLabel(missingLabel);

            if (call.Name == "ElementAt")
                EmitFailure(ConstantSlot(_stringType, "ArgumentOutOfRangeException: Index was out of range."));

            _asm.MarkLabel(endLabel);
            return result;
        }

        #endregion

        #region Calculations

        /// <summary>Null values do not count.</summary>
        private Query WithoutNulls(Query source, SyntaxNode node, out ITypeSymbol valueType)
        {
            bool isNullable = UdonTypeSystem.IsNullable(source.ElementType, out ITypeSymbol underlying);
            valueType = isNullable ? underlying : source.ElementType;

            if (!isNullable && source.ElementType.IsValueType)
                return source;

            ITypeSymbol type = valueType;

            return new Query
            {
                ElementType = type,
                Each = body => source.Each(item => EmitWhen(EmitIsNotNull(item, node), () => body(Rebox(item, type)))),
            };
        }

        /// <summary>Adds in the types that .NET uses: <c>float</c> in double, and an average of integers in long.</summary>
        private Slot EmitSum(LinqCall call, Query source)
        {
            SyntaxNode node = call.Node;
            Query values = WithoutNulls(Selected(call, source), node, out ITypeSymbol valueType);
            ITypeSymbol resultType = Substitute(call.Method.ReturnType);
            bool isAverage = call.Name == "Average";

            ITypeSymbol sumType = valueType;
            if (valueType.SpecialType == SpecialType.System_Single)
                sumType = Special(SpecialType.System_Double);
            else if (isAverage && valueType.SpecialType == SpecialType.System_Int32)
                sumType = Special(SpecialType.System_Int64);

            Slot sum = CopyToTemporary(ConvertTo(IntConstant(0), sumType));
            Slot count = CopyToTemporary(IntConstant(0));

            values.Each(item =>
            {
                Copy(EmitBinaryOperator(sum, ConvertTo(item, sumType), sumType, "op_Addition", sumType, node), sum);

                if (isAverage)
                    Copy(Calculate(count, "op_Addition", IntConstant(1), node), count);
            });

            if (!isAverage)
                return ConvertTo(ConvertTo(sum, valueType), resultType);

            bool canBeNull = UdonTypeSystem.IsNullable(resultType, out ITypeSymbol averageType);
            averageType = canBeNull ? averageType : resultType;
            ITypeSymbol divisionType = averageType.SpecialType == SpecialType.System_Decimal ? averageType : Special(SpecialType.System_Double);

            Slot result = NewSlot(resultType, "average");
            EmitDefaultValue(result, resultType);
            string endLabel = NewLabel("averageEnd");
            string valueLabel = NewLabel("averageValue");
            _asm.JumpIfFalse(EmitBinaryOperator(count, IntConstant(0), _intType, "op_Equality", _boolType, node), valueLabel);

            if (!canBeNull)
                EmitInvalidOperation("Sequence contains no elements");

            _asm.Jump(endLabel);
            _asm.MarkLabel(valueLabel);
            Slot average = EmitBinaryOperator(ConvertTo(sum, divisionType), ConvertTo(count, divisionType), divisionType, "op_Division",
                divisionType, node);
            Copy(ConvertTo(ConvertTo(average, averageType), resultType), result);
            _asm.MarkLabel(endLabel);
            return result;
        }

        private Slot EmitExtreme(LinqCall call, Query source)
        {
            SyntaxNode node = call.Node;
            Query selected = Selected(call, source);
            Query values = WithoutNulls(selected, node, out ITypeSymbol valueType);
            Slot result = NewSlot(selected.ElementType, "extreme");
            Slot isFound = CopyToTemporary(ConstantSlot(_boolType, false));
            EmitDefaultValue(result, selected.ElementType);

            values.Each(item =>
            {
                string takeLabel = NewLabel("extremeTake");
                string nextLabel = NewLabel("extremeNext");
                _asm.JumpIfFalse(isFound, takeLabel);

                Slot best = Rebox(result, valueType);
                Slot order = call.Name == "Max" ? EmitCompare(best, item, valueType, node) : EmitCompare(item, best, valueType, node);
                _asm.JumpIfFalse(IsLess(order, IntConstant(0), node), nextLabel);

                _asm.MarkLabel(takeLabel);
                Copy(ConvertTo(item, result.Type), result);
                Copy(ConstantSlot(_boolType, true), isFound);
                _asm.MarkLabel(nextLabel);
            });

            if (selected.ElementType.IsValueType && !UdonTypeSystem.IsNullable(selected.ElementType, out _))
                EmitWhen(EmitLogicalNot(isFound), () => EmitInvalidOperation("Sequence contains no elements"));

            return result;
        }

        private Slot EmitAggregate(LinqCall call, Query source)
        {
            SyntaxNode node = call.Node;

            if (call.Count == 2)
            {
                Selector combine = SelectorOf(call, 1);
                Slot total = NewSlot(source.ElementType, "aggregate");
                Slot isFound = CopyToTemporary(ConstantSlot(_boolType, false));

                source.Each(item =>
                {
                    string firstLabel = NewLabel("aggregateFirst");
                    string nextLabel = NewLabel("aggregateNext");
                    _asm.JumpIfFalse(isFound, firstLabel);
                    Copy(Call(combine, node, total, item), total);
                    _asm.Jump(nextLabel);
                    _asm.MarkLabel(firstLabel);
                    Copy(item, total);
                    Copy(ConstantSlot(_boolType, true), isFound);
                    _asm.MarkLabel(nextLabel);
                });

                EmitWhen(EmitLogicalNot(isFound), () => EmitInvalidOperation("Sequence contains no elements"));
                return total;
            }

            Slot result = NumberOf(call, 1);
            Selector accumulate = SelectorOf(call, 2);
            Selector finish = call.Count > 3 ? SelectorOf(call, 3) : null;
            source.Each(item => Copy(Call(accumulate, node, result, item), result));
            return finish == null ? result : Call(finish, node, result);
        }

        #endregion
    }
}
