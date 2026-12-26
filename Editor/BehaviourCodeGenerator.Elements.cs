using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace BetterUdon.Editor
{
    /// <summary>
    /// <c>a[^1]</c>, <c>a[1..3]</c>, the characters of a string, type tests on boxed values and the names
    /// of enum values.
    /// </summary>
    internal sealed partial class BehaviourCodeGenerator
    {
        private Slot EmitElementRead(ExpressionSyntax element)
        {
            if (TryEmitLValue(element, out LValue lvalue))
                return lvalue.Get(true);

            AddError($"'{element}' is not supported by the BetterUdon compiler.", element);
            return NewSlot(GetType(element) ?? _objectType, "bad");
        }

        /// <summary>An index, where <c>^n</c> counts from the end.</summary>
        private Slot EmitIndex(ExpressionSyntax index, Func<Slot> emitLength)
        {
            index = Unwrap(index);

            if (!index.IsKind(SyntaxKind.IndexExpression))
                return ConvertTo(EmitExpression(index), _intType);

            Slot length = emitLength();
            Slot offset = ConvertTo(EmitExpression(((PrefixUnaryExpressionSyntax)index).Operand), _intType);
            return EmitBinaryOperator(length, offset, _intType, "op_Subtraction", _intType, index);
        }

        /// <summary><c>array[start..end]</c> is a copy, <c>text[start..end]</c> a substring.</summary>
        private bool TryEmitRange(ElementAccessExpressionSyntax node, out Slot result)
        {
            result = null;

            if (node.ArgumentList.Arguments.Count != 1 ||
                !(Unwrap(node.ArgumentList.Arguments[0].Expression) is RangeExpressionSyntax range))
                return false;

            ITypeSymbol type = GetType(node.Expression);
            bool isString = type?.SpecialType == SpecialType.System_String;

            if (!isString && !(type is IArrayTypeSymbol { Rank: 1 }))
            {
                AddError("'[start..end]' is only supported on arrays and strings.", node);
                result = NewSlot(GetType(node) ?? _objectType, "bad");
                return true;
            }

            Slot source = Hold(EmitExpression(node.Expression), MayHaveSideEffects(range.LeftOperand) || MayHaveSideEffects(range.RightOperand));
            Slot length = isString ? StringLength(source) : ArrayLength(source);
            Slot start = range.LeftOperand == null
                ? IntConstant(0)
                : Hold(EmitIndex(range.LeftOperand, () => length), MayHaveSideEffects(range.RightOperand));
            Slot end = range.RightOperand == null ? length : EmitIndex(range.RightOperand, () => length);
            Slot count = EmitBinaryOperator(end, start, _intType, "op_Subtraction", _intType, node);

            result = NewSlot(type, "range");

            if (isString)
            {
                _asm.Push(source);
                _asm.Push(start);
                _asm.Push(count);
                _asm.Push(result);
                Extern("SystemString.__Substring__SystemInt32_SystemInt32__SystemString", "range");
                return true;
            }

            CreateArray(result, type, count);
            ITypeSymbol elementType = ((IArrayTypeSymbol)type).ElementType;

            if (UdonTypeSystem.IsUserStruct(elementType))
            {
                Slot target = result;
                EmitCountedLoop(count, node, index =>
                {
                    Slot from = EmitBinaryOperator(start, index, _intType, "op_Addition", _intType, node);
                    new ArrayElementLValue(this, target, index, type, elementType)
                        .Set(new ArrayElementLValue(this, source, from, type, elementType).Get(true));
                });
                return true;
            }

            _asm.Push(source);
            _asm.Push(start);
            _asm.Push(result);
            _asm.Push(IntConstant(0));
            _asm.Push(count);
            Extern("SystemArray.__Copy__SystemArray_SystemInt32_SystemArray_SystemInt32_SystemInt32__SystemVoid", "range");
            return true;
        }

        #region Strings

        private Slot StringLength(Slot text)
        {
            Slot length = NewSlot(_intType, "length");
            _asm.Push(text);
            _asm.Push(length);
            Extern("SystemString.__get_Length__SystemInt32", "string length");
            return length;
        }

        private Slot EmitToCharArray(Slot text)
        {
            Slot characters = NewSlot(MakeArrayType(Special(SpecialType.System_Char)), "characters");
            _asm.Push(text);
            _asm.Push(characters);
            Extern("SystemString.__ToCharArray__SystemCharArray", "characters of a string");
            return characters;
        }

        /// <summary>Udon does not expose the indexer of string.</summary>
        private Slot EmitCharAt(Slot text, Slot position)
        {
            ITypeSymbol charType = Special(SpecialType.System_Char);
            Slot characters = NewSlot(MakeArrayType(charType), "characters");
            _asm.Push(text);
            _asm.Push(position);
            _asm.Push(IntConstant(1));
            _asm.Push(characters);
            Extern("SystemString.__ToCharArray__SystemInt32_SystemInt32__SystemCharArray", "character of a string");
            return new ArrayElementLValue(this, characters, IntConstant(0), characters.Type, charType).Get(false);
        }

        #endregion

        #region Type tests

        /// <summary>True when the static types do not decide whether a value has the target type.</summary>
        private bool NeedsRuntimeTypeTest(ITypeSymbol sourceType, ITypeSymbol targetType)
        {
            return IsReferenceType(sourceType) && !UdonTypeSystem.IsUserClass(sourceType) && !IsAssignableTo(sourceType, targetType);
        }

        private Slot EmitRuntimeTypeTest(Slot value, ITypeSymbol targetType, SyntaxNode node)
        {
            Slot result = NewSlot(_boolType, "isInstance");
            Type systemType = KeepsItsType(targetType) ? UdonTypeSystem.ToSystemType(targetType) : null;

            if (systemType == null)
            {
                AddError($"A value cannot be tested for the type '{targetType}': Udon stores it as another type, so the test " +
                         "would give a wrong answer.", node);
                return result;
            }

            _asm.Push(ConstantSlot(_systemTypeSymbol, systemType, "SystemType"));
            _asm.Push(value);
            _asm.Push(result);
            Extern("SystemType.__IsInstanceOfType__SystemObject__SystemBoolean", "type test");
            return result;
        }

        /// <summary>
        /// False for the types that only exist in the compiler, whose values are arrays or numbers in Udon.
        /// </summary>
        private bool KeepsItsType(ITypeSymbol type)
        {
            if (type is IArrayTypeSymbol array)
                return array.Rank == 1 && !(array.ElementType is IArrayTypeSymbol) &&
                       !UdonTypeSystem.HasNoArrayType(array.ElementType) && KeepsItsType(array.ElementType);

            return !UdonTypeSystem.HasLayout(type) && !UdonTypeSystem.IsUserEnum(type) && !UdonTypeSystem.IsUserInterface(type) &&
                   !UdonTypeSystem.IsNullable(type, out _) && !DerivesFromBetterUdon(type) && type.TypeKind != TypeKind.Delegate &&
                   !(type is INamedTypeSymbol { IsGenericType: true });
        }

        private Slot EmitCast(CastExpressionSyntax cast)
        {
            ITypeSymbol type = GetType(cast);

            // '(Action)Method'
            if (type?.TypeKind == TypeKind.Delegate)
                return EmitDelegateOperand(Unwrap(cast.Expression), type);

            Slot value = EmitExpression(cast.Expression);

            if (GetSymbolInfo(cast).Symbol is IMethodSymbol { MethodKind: MethodKind.Conversion } conversion)
                value = EmitUserConversion(conversion, value, cast);
            else
                EmitCheckCast(value, type, cast);

            bool isUnboxed = UdonTypeSystem.IsUserStruct(type) && !UdonTypeSystem.IsUserStruct(value.Type);
            value = IsChecked(cast) ? EmitCheckedConversion(value, value.Type, type) : ConvertTo(value, type);

            // The object keeps its own copy of the struct.
            if (isUnboxed)
                return CloneStruct(Rebox(value, type));

            // An own enum in an object is a number, and only its type tells the name.
            return UdonTypeSystem.IsUserEnum(type) && value.Type?.SpecialType == SpecialType.System_Object ? Rebox(value, type) : value;
        }

        #endregion

        #region Enum names

        /// <summary>Udon stores an own enum as a number, so the names are part of the program.</summary>
        private Slot EmitEnumText(Slot value, INamedTypeSymbol type, SyntaxNode node)
        {
            ITypeSymbol numberType = PromotedType(type);
            Slot number = ConvertTo(value, numberType);
            Slot result = NewSlot(_stringType, "enumName");
            string endLabel = NewLabel("enumNameEnd");

            List<IFieldSymbol> members = type.GetMembers().OfType<IFieldSymbol>()
                .Where(member => member.HasConstantValue)
                .GroupBy(member => member.ConstantValue)
                .Select(group => group.First())
                .ToList();

            foreach (IFieldSymbol member in members)
            {
                string nextLabel = NewLabel("enumNameNext");
                _asm.JumpIfFalse(EmitBinaryOperator(number, EnumNumber(member.ConstantValue, numberType), numberType,
                    "op_Equality", _boolType, node), nextLabel);
                Copy(ConstantSlot(_stringType, member.Name), result);
                _asm.Jump(endLabel);
                _asm.MarkLabel(nextLabel);
            }

            Copy(EmitToString(number, numberType, _stringType), result);

            if (type.GetAttributes().Any(attribute => attribute.AttributeClass?.ToDisplayString() == "System.FlagsAttribute"))
                EmitFlagNames(number, numberType, members, result, endLabel, node);

            _asm.MarkLabel(endLabel);
            return result;
        }

        private Slot EmitNullableEnumText(Slot value, ITypeSymbol type, string whenNull, SyntaxNode node)
        {
            Slot result = NewSlot(_stringType, "enumText");
            string endLabel = NewLabel("enumTextEnd");
            Copy(ConstantSlot(_stringType, whenNull), result);
            _asm.JumpIfFalse(EmitIsNotNull(value, node), endLabel);
            Copy(EmitEnumText(EmitNullableValue(value, type), (INamedTypeSymbol)type, node), result);
            _asm.MarkLabel(endLabel);
            return result;
        }

        /// <summary><c>A | C</c> prints as "A, C", unless a bit has no name. Then the number stays.</summary>
        private void EmitFlagNames(Slot number, ITypeSymbol numberType, List<IFieldSymbol> members, Slot result, string endLabel, SyntaxNode node)
        {
            Slot rest = NewSlot(numberType, "flagsRest");
            Slot names = NewSlot(_stringType, "flagNames");
            Slot zero = EnumNumber(0, numberType);
            Copy(number, rest);
            Copy(ConstantSlot(_stringType, string.Empty), names);

            foreach (IFieldSymbol member in members.Where(m => Convert.ToDecimal(m.ConstantValue) != 0)
                         .OrderByDescending(m => unchecked(Convert.ToDecimal(m.ConstantValue) < 0
                             ? (decimal)(ulong)Convert.ToInt64(m.ConstantValue)
                             : Convert.ToDecimal(m.ConstantValue))))
            {
                Slot flag = EnumNumber(member.ConstantValue, numberType);
                string nextLabel = NewLabel("flagNext");
                Slot common = EmitBinaryOperator(rest, flag, numberType, "op_BitwiseAnd", numberType, node);
                _asm.JumpIfFalse(EmitBinaryOperator(common, flag, numberType, "op_Equality", _boolType, node), nextLabel);

                // The bits are all set, so removing them is a subtraction.
                Copy(EmitBinaryOperator(rest, flag, numberType, "op_Subtraction", numberType, node), rest);
                Copy(EmitBinaryOperator(ConstantSlot(_stringType, ", " + member.Name), names, _stringType,
                    "op_Addition", _stringType, node), names);
                _asm.MarkLabel(nextLabel);
            }

            _asm.JumpIfFalse(EmitBinaryOperator(number, zero, numberType, "op_Inequality", _boolType, node), endLabel);
            _asm.JumpIfFalse(EmitBinaryOperator(rest, zero, numberType, "op_Equality", _boolType, node), endLabel);
            _asm.Push(names);
            _asm.Push(IntConstant(2));
            _asm.Push(result);
            Extern("SystemString.__Substring__SystemInt32__SystemString", "enum names");
        }

        private Slot EnumNumber(object value, ITypeSymbol numberType) =>
            ConstantSlot(numberType, ConvertConstant(value, numberType.SpecialType) ?? value);

        #endregion
    }
}
