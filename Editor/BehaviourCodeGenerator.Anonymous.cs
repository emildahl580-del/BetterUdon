using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace BetterUdon.Editor
{
    /// <summary>
    /// <c>new { item.Name, item.Price }</c>. It is stored like a tuple that can be null. Nothing can change
    /// it after it is created, so it does not matter that a tuple is copied and an object is shared.
    /// </summary>
    internal sealed partial class BehaviourCodeGenerator
    {
        // C# cannot declare elements that start with this, so it marks the tuple.
        private const string AnonymousPrefix = "<>";

        private ITypeSymbol MakeAnonymousType(INamedTypeSymbol type)
        {
            List<IPropertySymbol> properties = type.GetMembers().OfType<IPropertySymbol>().ToList();
            List<ITypeSymbol> types = properties.Select(property => Substitute(property.Type)).ToList();
            List<string> names = properties.Select(property => AnonymousPrefix + property.Name).ToList();

            // A tuple has at least two elements.
            while (types.Count < 2)
            {
                types.Add(_objectType);
                names.Add(AnonymousPrefix + types.Count);
            }

            return Special(SpecialType.System_Nullable_T) is INamedTypeSymbol nullable
                ? nullable.Construct(_model.Compilation.CreateTupleTypeSymbol(types.ToImmutableArray(), names.ToImmutableArray()))
                : (ITypeSymbol)type;
        }

        private static bool IsAnonymousTuple(ITypeSymbol type) =>
            type is INamedTypeSymbol { IsTupleType: true } tuple &&
            tuple.TupleElements[0].Name.StartsWith(AnonymousPrefix, StringComparison.Ordinal);

        private Slot EmitAnonymousObject(AnonymousObjectCreationExpressionSyntax syntax)
        {
            ITypeSymbol type = GetType(syntax);
            UdonTypeSystem.IsNullable(type, out ITypeSymbol tuple);
            Slot result = NewObjectArraySlot(((INamedTypeSymbol)tuple).TupleElements.Length, tuple);
            List<Slot> values = new List<Slot>();

            foreach (AnonymousObjectMemberDeclaratorSyntax member in syntax.Initializers)
                values.Add(CopyToTemporary(EmitExpression(member.Expression)));

            for (int i = 0; i < values.Count; i++)
                StoreStructField(result, i, values[i]);

            return Rebox(result, type);
        }

        private Slot ReadAnonymousPart(Slot value, IPropertySymbol property)
        {
            // 'a?.Name' has already looked whether 'a' is null, and passes the tuple itself.
            if (!UdonTypeSystem.IsNullable(value.Type, out ITypeSymbol tuple))
                tuple = value.Type;

            IFieldSymbol element = ((INamedTypeSymbol)tuple).TupleElements.First(field => field.Name == AnonymousPrefix + property.Name);
            return MaybeCloneStruct(ReadStructField(Rebox(value, tuple), tuple, element));
        }

        private Slot EmitAnonymousText(Slot value, INamedTypeSymbol type, SyntaxNode node)
        {
            Slot text = ConstantSlot(_stringType, "{");
            string separator = " ";

            foreach (IFieldSymbol element in type.TupleElements)
            {
                string name = element.Name.Substring(AnonymousPrefix.Length);

                if (char.IsDigit(name[0]))
                    continue;

                text = Concatenate(text, ConstantSlot(_stringType, separator + name + " = "), node);
                text = Concatenate(text, EmitText(ReadStructField(value, type, element), node), node);
                separator = ", ";
            }

            return Concatenate(text, ConstantSlot(_stringType, " }"), node);
        }

        /// <summary><c>==</c> asks if two variables hold the same object, which copies cannot answer.</summary>
        private void RejectAnonymousComparison(BinaryExpressionSyntax binary)
        {
            if ((binary.IsKind(SyntaxKind.EqualsExpression) || binary.IsKind(SyntaxKind.NotEqualsExpression)) &&
                GetTypeInfo(binary.Left).Type?.IsAnonymousType == true && GetTypeInfo(binary.Right).Type?.IsAnonymousType == true)
                AddError("Comparing objects of 'new { ... }' with '==' is not supported. Use Equals to compare their values.", binary);
        }
    }
}
