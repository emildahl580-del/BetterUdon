using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace BetterUdon.Editor
{
    /// <summary>
    /// Arrays with several dimensions, and the methods of <c>System.Array</c> for elements that Udon stores
    /// differently.
    ///
    /// Udon only has arrays with one dimension. <c>new int[2, 3]</c> is an <c>object[]</c> that holds an
    /// <c>int[6]</c> and the lengths 2 and 3, and <c>grid[y, x]</c> is element <c>y * 3 + x</c>.
    /// </summary>
    internal sealed partial class BehaviourCodeGenerator
    {
        private static bool IsMultidimensional(ITypeSymbol type) => type is IArrayTypeSymbol { Rank: > 1 };

        /// <summary>The array with all elements, row by row.</summary>
        private Slot GridItems(Slot grid)
        {
            Slot items = NewSlot(MakeArrayType(((IArrayTypeSymbol)grid.Type).ElementType), "gridItems");
            PushObjectArrayIndex(grid, 0, items);
            return items;
        }

        private Slot GridLength(Slot grid, int dimension)
        {
            Slot length = NewSlot(_intType, "gridLength");
            PushObjectArrayIndex(grid, dimension + 1, length);
            return length;
        }

        private Slot CreateGrid(IArrayTypeSymbol type, IReadOnlyList<Slot> lengths, Slot items)
        {
            Slot grid = NewObjectArraySlot(lengths.Count + 1, type);
            StoreStructField(grid, 0, items);

            for (int i = 0; i < lengths.Count; i++)
                StoreStructField(grid, i + 1, lengths[i]);

            return grid;
        }

        private Slot EmitGridCreation(IArrayTypeSymbol type, IReadOnlyList<ExpressionSyntax> sizes, SyntaxNode node)
        {
            List<Slot> lengths = sizes.Select((size, i) =>
                Hold(ConvertTo(EmitExpression(size), _intType), sizes.Skip(i + 1).Any(MayHaveSideEffects))).ToList();
            Slot count = lengths.Aggregate((left, right) => Calculate(left, "op_Multiply", right, node));

            ITypeSymbol itemsType = MakeArrayType(type.ElementType);
            Slot items = NewSlot(itemsType, "gridItems");
            CreateArray(items, itemsType, count);

            if (StartsAsNull(type.ElementType))
                FillDefaultStructs(items, itemsType, count, type.ElementType, node);

            return CreateGrid(type, lengths, items);
        }

        private Slot EmitGridInitializer(InitializerExpressionSyntax initializer, IArrayTypeSymbol type)
        {
            List<Slot> lengths = new List<Slot>();
            List<ExpressionSyntax> values = new List<ExpressionSyntax> { initializer };

            for (int i = 0; i < type.Rank; i++)
            {
                // C# makes sure that all rows are equally long.
                int length = values.Count == 0 ? 0 : ((InitializerExpressionSyntax)values[0]).Expressions.Count;
                lengths.Add(IntConstant(length));
                values = values.SelectMany(value => ((InitializerExpressionSyntax)value).Expressions).ToList();
            }

            return CreateGrid(type, lengths, EmitArrayOf(values, MakeArrayType(type.ElementType)));
        }

        private LValue GridElementLValue(Slot grid, IReadOnlyList<Slot> position, SyntaxNode node)
        {
            Slot index = position[0];

            for (int i = 1; i < position.Count; i++)
                index = Calculate(Calculate(index, "op_Multiply", GridLength(grid, i), node), "op_Addition", position[i], node);

            Slot items = GridItems(grid);
            return new ArrayElementLValue(this, items, index, items.Type, ((IArrayTypeSymbol)grid.Type).ElementType);
        }

        private bool TryEmitGridProperty(Slot grid, IPropertySymbol property, SyntaxNode node, out Slot result)
        {
            result = null;

            if (!IsMultidimensional(grid?.Type))
                return false;

            if (property.Name == "Length")
                result = ArrayLength(GridItems(grid));
            else if (property.Name == "Rank")
                result = IntConstant(((IArrayTypeSymbol)grid.Type).Rank);
            else
                AddError($"'{property.Name}' is not supported on arrays with several dimensions.", node);

            result = result ?? NewSlot(property.Type, "bad");
            return true;
        }

        /// <summary>
        /// Methods of <c>System.Array</c> on arrays with several dimensions, and on arrays of the project's own
        /// structs, where Udon would copy references. Replaces <paramref name="arguments"/> when the normal
        /// call can continue with the elements.
        /// </summary>
        private bool TryEmitStoredArrayMethod(IMethodSymbol method, Slot instance, List<Slot> arguments, SyntaxNode node, out Slot result)
        {
            result = null;

            if (method.ContainingType.SpecialType != SpecialType.System_Array)
            {
                if (IsMultidimensional(instance?.Type) || arguments.Any(argument => IsMultidimensional(argument?.Type)))
                    AddError($"An array with several dimensions cannot be passed to '{method.ContainingType.Name}.{method.Name}'.", node);

                return false;
            }

            if (IsMultidimensional(instance?.Type))
            {
                result = EmitGridMethod(method, instance, arguments, node);
                return true;
            }

            bool isElementwise = method.Name == "Clear" || method.Name == "Copy";

            for (int i = 0; i < arguments.Count; i++)
            {
                if (!IsMultidimensional(arguments[i]?.Type))
                    continue;

                if (!isElementwise)
                    AddError($"'Array.{method.Name}' is not supported on arrays with several dimensions.", node);

                arguments[i] = GridItems(arguments[i]);
            }

            ITypeSymbol elementType = ((instance ?? arguments.FirstOrDefault())?.Type as IArrayTypeSymbol)?.ElementType;

            if (!UdonTypeSystem.IsUserStruct(elementType) && !(method.Name == "Clear" && StartsAsNull(elementType)))
                return false;

            switch (method.Name)
            {
                case "Clone":
                    result = CloneArray(instance, node);
                    return true;

                case "CopyTo":
                    CopyStructs(instance, IntConstant(0), arguments[0], ConvertTo(arguments[1], _intType), ArrayLength(instance), node);
                    return true;

                case "Copy" when arguments.Count == 3:
                    CopyStructs(arguments[0], IntConstant(0), arguments[1], IntConstant(0), ConvertTo(arguments[2], _intType), node);
                    return true;

                case "Copy":
                    CopyStructs(arguments[0], ConvertTo(arguments[1], _intType), arguments[2], ConvertTo(arguments[3], _intType),
                        ConvertTo(arguments[4], _intType), node);
                    return true;

                case "Clear":
                {
                    Sequence sequence = new Sequence { Items = arguments[0], ElementType = elementType };
                    EmitCountedLoop(arguments[2], node, index =>
                        ItemAt(sequence, Calculate(arguments[1], "op_Addition", index, node)).Set(EmitDefaultValueSlot(elementType)));
                    return true;
                }

                default:
                    return false;
            }
        }

        private Slot EmitGridMethod(IMethodSymbol method, Slot grid, List<Slot> arguments, SyntaxNode node)
        {
            int rank = ((IArrayTypeSymbol)grid.Type).Rank;

            switch (method.Name)
            {
                case "GetLength":
                case "GetUpperBound":
                {
                    Slot position = Calculate(ConvertTo(arguments[0], _intType), "op_Addition", IntConstant(1), node);
                    Slot value = NewSlot(_intType, "gridLength");
                    _asm.Push(grid);
                    _asm.Push(position);
                    _asm.Push(value);
                    Extern("SystemObjectArray.__Get__SystemInt32__SystemObject", "array length");
                    return method.Name == "GetLength" ? value : Calculate(value, "op_Subtraction", IntConstant(1), node);
                }

                case "GetLowerBound":
                    return IntConstant(0);

                case "Clone":
                    return CreateGrid((IArrayTypeSymbol)grid.Type, Enumerable.Range(0, rank).Select(i => GridLength(grid, i)).ToList(),
                        CloneArray(GridItems(grid), node));

                default:
                    AddError($"'{method.Name}' is not supported on arrays with several dimensions.", node);
                    return method.ReturnsVoid ? null : NewSlot(method.ReturnType, "bad");
            }
        }

        private Slot CloneArray(Slot array, SyntaxNode node)
        {
            Slot length = ArrayLength(array);
            Slot clone = NewSlot(array.Type, "clone");
            CreateArray(clone, array.Type, length);
            CopyElements(array, IntConstant(0), clone, IntConstant(0), length, node);
            return clone;
        }

        private void CopyElements(Slot source, Slot sourceStart, Slot target, Slot targetStart, Slot count, SyntaxNode node)
        {
            if (UdonTypeSystem.IsUserStruct(((IArrayTypeSymbol)source.Type).ElementType))
                CopyStructs(source, sourceStart, target, targetStart, count, node);
            else
                CopyReferences(source, sourceStart, target, targetStart, count);
        }

        private void CopyReferences(Slot source, Slot sourceStart, Slot target, Slot targetStart, Slot count)
        {
            _asm.Push(source);
            _asm.Push(sourceStart);
            _asm.Push(target);
            _asm.Push(targetStart);
            _asm.Push(count);
            Extern("SystemArray.__Copy__SystemArray_SystemInt32_SystemArray_SystemInt32_SystemInt32__SystemVoid", "array copy");
        }

        /// <summary>Copies the structs themselves. Source and target can be parts of the same array.</summary>
        private void CopyStructs(Slot source, Slot sourceStart, Slot target, Slot targetStart, Slot count, SyntaxNode node)
        {
            ITypeSymbol elementType = ((IArrayTypeSymbol)source.Type).ElementType;
            Slot copies = NewSlot(source.Type, "copies");
            CreateArray(copies, source.Type, count);

            Sequence from = new Sequence { Items = source, ElementType = elementType };
            Sequence to = new Sequence { Items = copies, ElementType = elementType };
            EmitCountedLoop(count, node, index =>
                ItemAt(to, index).Set(ItemAt(from, Calculate(sourceStart, "op_Addition", index, node)).Get(true)));

            CopyReferences(copies, IntConstant(0), target, targetStart, count);
        }
    }
}
