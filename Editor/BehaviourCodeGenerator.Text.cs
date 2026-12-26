using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace BetterUdon.Editor
{
    /// <summary>
    /// The text of values that are an <c>object[]</c> in Udon, which would print them as
    /// <c>System.Object[]</c>, and <c>KeyValuePair</c>, which is stored like a tuple.
    /// </summary>
    internal sealed partial class BehaviourCodeGenerator
    {
        /// <summary>True for a structure whose type Udon does not know, so its text has to be compiled.</summary>
        private bool HasCompiledText(ITypeSymbol type)
        {
            if (UdonTypeSystem.IsNullable(type, out ITypeSymbol underlying))
                return HasCompiledText(underlying);

            if (type is IArrayTypeSymbol array)
                return array.Rank > 1 || UdonExternSignatures.GetArrayTypeName(array) == "SystemObjectArray" &&
                    array.ElementType.SpecialType != SpecialType.System_Object || UdonTypeSystem.IsUserEnum(array.ElementType);

            return UdonTypeSystem.IsUserStruct(type) || type?.TypeKind == TypeKind.Delegate || TryGetListElementType(type, out _) ||
                   TryGetQueueElementType(type, out _) || TryGetStackElementType(type, out _) || TryGetHashSetElementType(type, out _) ||
                   TryGetDictionaryTypes(type, out _, out _);
        }

        private Slot EmitCompiledText(Slot value, SyntaxNode node)
        {
            if (IsListInterface(value.Type, out _) || IsDictionaryInterface(value.Type) || IsSetInterface(value.Type))
                AddError($"A '{value.Type.Name}' cannot be printed, because Udon does not know which collection it is.", node);

            if (value.Type.IsValueType && !UdonTypeSystem.IsNullable(value.Type, out _))
                return EmitStructText(value, node);

            Slot result = NewSlot(_stringType, "text");
            string endLabel = NewLabel("textEnd");
            Copy(ConstantSlot(_stringType, null), result);
            _asm.JumpIfFalse(EmitIsNotNull(value, node), endLabel);

            Copy(UdonTypeSystem.IsNullable(value.Type, out ITypeSymbol underlying)
                ? EmitStructText(Rebox(value, underlying), node)
                : ConstantSlot(_stringType, GetRuntimeName(value.Type)), result);

            _asm.MarkLabel(endLabel);
            return result;
        }

        private Slot EmitStructText(Slot value, SyntaxNode node)
        {
            INamedTypeSymbol type = (INamedTypeSymbol)value.Type;

            if (IsAnonymousTuple(type))
                return EmitAnonymousText(value, type, node);

            if (type.IsTupleType)
            {
                bool isPair = IsPairType(type);
                Slot text = ConstantSlot(_stringType, isPair ? "[" : "(");

                for (int i = 0; i < type.TupleElements.Length; i++)
                {
                    if (i > 0)
                        text = Concatenate(text, ConstantSlot(_stringType, ", "), node);

                    text = Concatenate(text, EmitText(ReadStructField(value, type, type.TupleElements[i]), node), node);
                }

                return Concatenate(text, ConstantSlot(_stringType, isPair ? "]" : ")"), node);
            }

            IMethodSymbol own = type.GetMembers("ToString").OfType<IMethodSymbol>()
                .FirstOrDefault(method => method.IsOverride && method.Parameters.Length == 0);

            return own != null
                ? InlineMethod(own, value, new List<Slot>(), node)
                : ConstantSlot(_stringType, GetRuntimeName(type));
        }

        /// <summary>The text of any value. It can be null, which joins like an empty text.</summary>
        private Slot EmitText(Slot value, SyntaxNode node)
        {
            value = EmitPrintable(value, node);
            return value.Type.SpecialType == SpecialType.System_String ? value : EmitToString(value, value.Type, _stringType);
        }

        /// <summary><c>builder.AppendJoin(", ", values)</c> with a collection.</summary>
        private bool TryEmitAppendJoin(IMethodSymbol method, Slot builder, List<Slot> arguments, SyntaxNode node, out Slot result)
        {
            result = null;

            if (method.Name != "AppendJoin" || GetFullName(method.ContainingType) != "System.Text.StringBuilder" ||
                !IsListInterface(Substitute(method.Parameters[1].Type), out _))
                return false;

            Slot text = EmitJoin(ConvertTo(arguments[0], _stringType), arguments[1], node);
            result = CallExtern(method.ContainingType.GetMembers("Append").OfType<IMethodSymbol>()
                .First(append => append.Parameters.Length == 1 && append.Parameters[0].Type.SpecialType == SpecialType.System_String), builder, text);
            return true;
        }

        /// <summary><c>string.Join</c> and <c>string.Concat</c> with a collection, or with an array that is not one of text or objects.</summary>
        private bool TryEmitJoin(IMethodSymbol method, List<Slot> arguments, SyntaxNode node, out Slot result)
        {
            result = null;

            if (method.ContainingType.SpecialType != SpecialType.System_String || !(method.Name == "Join" && arguments.Count == 2 || method.Name == "Concat" && arguments.Count == 1) ||
                !IsListInterface(Substitute(method.Parameters[arguments.Count - 1].Type), out _))
                return false;

            result = EmitJoin(arguments.Count == 2 ? arguments[0] : null, arguments[arguments.Count - 1], node);
            return true;
        }

        private Slot EmitJoin(Slot separator, Slot values, SyntaxNode node)
        {
            if (!TryGetSequence(values, values.Type, out Sequence sequence))
                sequence = Collect(QueryOf(values, values.Type, node), node);

            Slot text = NewSlot(_stringType, "joined");
            Copy(ConstantSlot(_stringType, ""), text);

            EmitCountedLoop(sequence.Count, node, index =>
            {
                if (separator != null)
                    EmitWhen(IsLess(IntConstant(0), index, node), () => Copy(Concatenate(text, separator, node), text));

                Copy(Concatenate(text, EmitText(ItemAt(sequence, index).Get(false), node), node), text);
            });

            return text;
        }

        #region KeyValuePair

        // C# cannot declare elements with these names, so they mark the tuple as a KeyValuePair.
        private static readonly string[] PairNames = { "<Key>", "<Value>" };

        private INamedTypeSymbol MakePairType(ITypeSymbol keyType, ITypeSymbol valueType) =>
            _model.Compilation.CreateTupleTypeSymbol(
                System.Collections.Immutable.ImmutableArray.Create(keyType, valueType),
                System.Collections.Immutable.ImmutableArray.Create(PairNames));

        private static bool IsPairType(ITypeSymbol type) =>
            type is INamedTypeSymbol { IsTupleType: true } tuple && tuple.TupleElements.Length == 2 && tuple.TupleElements[0].Name == PairNames[0];

        private Slot CreatePair(Slot key, Slot value, INamedTypeSymbol type)
        {
            Slot pair = NewObjectArraySlot(2, type);
            StoreStructField(pair, 0, ConvertTo(key, type.TupleElements[0].Type));
            StoreStructField(pair, 1, ConvertTo(value, type.TupleElements[1].Type));
            return pair;
        }

        private Slot ReadPairPart(Slot pair, string name)
        {
            INamedTypeSymbol type = (INamedTypeSymbol)pair.Type;
            return ReadStructField(pair, type, type.TupleElements[name == "Key" ? 0 : 1]);
        }

        /// <summary>True when the pair of a <c>foreach</c> is used for more than its key and value.</summary>
        private bool IsUsedAsWhole(ILocalSymbol pair, SyntaxNode body)
        {
            return IsCaptured(pair) || body.DescendantNodes().OfType<IdentifierNameSyntax>().Any(name =>
                name.Identifier.ValueText == pair.Name &&
                !(name.Parent is MemberAccessExpressionSyntax { Name: { Identifier: { ValueText: "Key" or "Value" } } } access && access.Expression == name) &&
                SymbolEqualityComparer.Default.Equals(GetSymbolInfo(name).Symbol, pair));
        }

        #endregion
    }
}
