using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace BetterUdon.Editor
{
    /// <summary>
    /// <c>IEnumerable&lt;T&gt;</c>, <c>IReadOnlyList&lt;T&gt;</c> and the other interfaces of collections.
    ///
    /// Udon cannot tell at runtime which collection a variable holds, so a variable of these types always
    /// holds something that is laid out like a <c>List&lt;T&gt;</c>. A list is that already, and shares its items
    /// with the variable. An array gets a small list object around it, which uses the same array.
    /// </summary>
    internal sealed partial class BehaviourCodeGenerator
    {
        private static bool IsListInterface(ITypeSymbol type, out ITypeSymbol elementType)
        {
            elementType = null;

            if (!(type is INamedTypeSymbol { TypeKind: TypeKind.Interface, IsGenericType: true } named))
                return false;

            switch (named.ConstructedFrom.ToDisplayString())
            {
                case "System.Collections.Generic.IEnumerable<T>":
                case "System.Collections.Generic.ICollection<T>":
                case "System.Collections.Generic.IList<T>":
                case "System.Collections.Generic.IReadOnlyCollection<T>":
                case "System.Collections.Generic.IReadOnlyList<T>":
                    elementType = named.TypeArguments[0];
                    return true;

                case "System.Linq.IGrouping<TKey, TElement>":
                    elementType = named.TypeArguments[1];
                    return true;

                case "System.Linq.ILookup<TKey, TElement>":
                    elementType = named.AllInterfaces.First(candidate =>
                        candidate.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T).TypeArguments[0];
                    return true;

                default:
                    return false;
            }
        }

        private static bool IsDictionaryInterface(ITypeSymbol type)
        {
            string name = (type as INamedTypeSymbol)?.ConstructedFrom.ToDisplayString();

            return name == "System.Collections.Generic.IDictionary<TKey, TValue>" ||
                   name == "System.Collections.Generic.IReadOnlyDictionary<TKey, TValue>";
        }

        private static bool IsSetInterface(ITypeSymbol type) =>
            (type as INamedTypeSymbol)?.ConstructedFrom.ToDisplayString() == "System.Collections.Generic.ISet<T>";

        /// <summary>
        /// The collection that a member is used on. <c>Count</c> of an <c>IDictionary</c> is declared by
        /// <c>ICollection</c>, which does not say how the collection is stored.
        /// </summary>
        private static ITypeSymbol OwnerOf(ISymbol member, ITypeSymbol receiverType) =>
            IsDictionaryInterface(receiverType) || IsSetInterface(receiverType) ? receiverType : member.ContainingType;

        private ITypeSymbol OwnerOf(IMethodSymbol method, InvocationExpressionSyntax invocation)
        {
            if (!IsListInterface(method.ContainingType, out _))
                return method.ContainingType;

            return OwnerOf(method, invocation.Expression is MemberAccessExpressionSyntax memberAccess
                ? GetType(memberAccess.Expression)
                : _conditionalReceiver?.Type);
        }

        /// <summary>Turns a collection into what a variable of an interface type holds.</summary>
        private bool TryConvertToInterface(Slot value, ITypeSymbol targetType, out Slot result)
        {
            result = value;
            ITypeSymbol sourceType = value.Type;

            if (IsListInterface(sourceType, out _) && targetType is IArrayTypeSymbol)
            {
                AddError($"A '{sourceType.Name}' cannot be converted to an array. Use .ToArray().");
                return true;
            }

            if (!IsListInterface(targetType, out ITypeSymbol elementType) || sourceType == null || value.IsConstant && value.InitialValue == null ||
                sourceType.SpecialType == SpecialType.System_Object || TryGetListElementType(sourceType, out _))
                return false;

            // 'null' stays null.
            if (sourceType is IArrayTypeSymbol { Rank: 1 } || sourceType.SpecialType == SpecialType.System_String)
            {
                Slot source = CopyToTemporary(value);
                result = NewSlot(targetType, "items");
                Copy(ConstantSlot(_objectType, null), result);
                Slot wrapper = result;

                EmitWhen(EmitIsNotNull(source, null), () =>
                {
                    Slot items = source.Type is IArrayTypeSymbol ? source : EmitToCharArray(source);
                    CreateObjectArray(wrapper, 2);
                    StoreStructField(wrapper, ListItemsIndex, items);
                    StoreStructField(wrapper, ListCountIndex, ArrayLength(items));
                });
                return true;
            }

            bool canChange = targetType.Name == "ICollection" || targetType.Name == "IList";

            if (!canChange && (TryGetQueueElementType(sourceType, out _) || TryGetHashSetElementType(sourceType, out _)))
                return false;

            AddError($"'{sourceType.ToDisplayString()}' cannot be stored as '{targetType.ToDisplayString()}'. " +
                     "Use .ToList() or .ToArray(), or keep its own type.");
            return true;
        }

        /// <summary>
        /// <c>Keys</c> of an <c>IDictionary</c> is an <c>ICollection</c>. The copy that is made for it would
        /// miss later changes, so it can only be used at once.
        /// </summary>
        private Slot EmitDictionaryPart(Slot dictionary, IPropertySymbol property, SyntaxNode node)
        {
            TryGetDictionaryTypes(dictionary.Type, out ITypeSymbol keyType, out ITypeSymbol valueType);
            bool keys = property.Name == "Keys";
            ITypeSymbol elementType = keys ? keyType : valueType;

            if (!(node.Parent is MemberAccessExpressionSyntax || node is ExpressionSyntax expression && IsUsedAtOnce(expression)))
                AddError($"'{property.Name}' of an '{dictionary.Type.Name}' cannot be stored. Use .ToList(), or the type Dictionary.", node);

            Sequence items = new Sequence
            {
                Items = keys ? DictionaryKeys(dictionary) : DictionaryValues(dictionary),
                Count = DictionaryCount(dictionary),
                ElementType = elementType,
            };
            Slot list = CreateList(elementType, items.Count);
            EmitCountedLoop(items.Count, node, index => EmitSequencePush(list, elementType, ItemAt(items, index).Get(true), node));
            return Rebox(list, property.Type);
        }
    }
}
