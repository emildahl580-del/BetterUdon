using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace BetterUdon.Editor
{
    /// <summary>
    /// <c>checked</c>. Udon calculates without looking at overflow, so the program tests the result itself, and ends the
    /// event like any other exception. <c>System.Convert</c> does notice overflow, but its exception stops the behaviour forever.
    /// </summary>
    internal sealed partial class BehaviourCodeGenerator
    {
        /// <summary>Whether C# looks for overflow at this place. The method that is called from there does not.</summary>
        private static bool IsChecked(SyntaxNode node)
        {
            for (; node != null; node = node.Parent)
            {
                switch (node)
                {
                    case CheckedExpressionSyntax expression: return expression.IsKind(SyntaxKind.CheckedExpression);
                    case CheckedStatementSyntax statement: return statement.Keyword.IsKind(SyntaxKind.CheckedKeyword);
                    case MemberDeclarationSyntax _: return false;
                }
            }

            return false;
        }

        private void FailOnOverflow(Slot overflows) =>
            EmitWhen(overflows, () => EmitFailure(ConstantSlot(_stringType, "OverflowException: Arithmetic operation resulted in an overflow.")));

        private static bool CanOverflow(string name) => name == "op_Addition" || name == "op_Subtraction" || name == "op_Multiply";

        /// <summary><c>+</c>, <c>-</c> and <c>*</c> on whole numbers.</summary>
        private Slot EmitCheckedOperator(Slot left, Slot right, ITypeSymbol storage, string name)
        {
            ITypeSymbol type = PromotedType(storage);
            SpecialType kind = type.SpecialType;
            Slot result;

            if (kind == SpecialType.System_Int32 || kind == SpecialType.System_UInt32)
            {
                // The largest product of two uints only fits in a ulong.
                ITypeSymbol wide = Special(kind == SpecialType.System_UInt32 && name == "op_Multiply"
                    ? SpecialType.System_UInt64
                    : SpecialType.System_Int64);
                result = EmitCheckedConversion(EmitBinaryOperator(ConvertTo(left, wide), ConvertTo(right, wide), wide, name, wide, null), wide, type);
            }
            else
            {
                left = CopyToTemporary(ConvertTo(left, type));
                right = CopyToTemporary(ConvertTo(right, type));
                result = kind == SpecialType.System_UInt64
                    ? EmitCheckedUInt64(left, right, type, name)
                    : EmitCheckedInt64(left, right, type, name);
            }

            return EmitCheckedConversion(result, type, storage);
        }

        private Slot EmitCheckedInt64(Slot left, Slot right, ITypeSymbol type, string name)
        {
            Slot zero = ConstantSlot(type, 0L);

            if (name == "op_Multiply")
            {
                // long.MinValue / -1 is an exception of its own, so that product is tested first.
                Slot minusOne = ConstantSlot(type, -1L);
                EmitWhen(Compare(left, minusOne, "op_Equality"), () => FailOnOverflow(Compare(right, ConstantSlot(type, long.MinValue), "op_Equality")));
                EmitWhen(Compare(right, minusOne, "op_Equality"), () => FailOnOverflow(Compare(left, ConstantSlot(type, long.MinValue), "op_Equality")));
            }

            Slot result = CopyToTemporary(Combine(left, right, name));

            if (name == "op_Multiply")
            {
                EmitWhen(Compare(left, zero, "op_Inequality"), () =>
                    FailOnOverflow(Compare(Combine(result, left, "op_Division"), right, "op_Inequality")));
                return result;
            }

            // A sum has the sign of one of its parts, and a difference that of the left side unless both have the same sign.
            Slot other = Combine(name == "op_Addition" ? right : left, name == "op_Addition" ? result : right, "op_ExclusiveOr");
            FailOnOverflow(Compare(Combine(Combine(left, result, "op_ExclusiveOr"), other, "op_BitwiseAnd"), zero, "op_LessThan"));
            return result;

            Slot Combine(Slot a, Slot b, string operatorName) => EmitBinaryOperator(a, b, type, operatorName, type, null);
            Slot Compare(Slot a, Slot b, string operatorName) => EmitBinaryOperator(a, b, type, operatorName, _boolType, null);
        }

        private Slot EmitCheckedUInt64(Slot left, Slot right, ITypeSymbol type, string name)
        {
            Slot result = CopyToTemporary(EmitBinaryOperator(left, right, type, name, type, null));

            switch (name)
            {
                case "op_Addition":
                    FailOnOverflow(EmitBinaryOperator(result, left, type, "op_LessThan", _boolType, null));
                    break;

                case "op_Subtraction":
                    FailOnOverflow(EmitBinaryOperator(left, right, type, "op_LessThan", _boolType, null));
                    break;

                default:
                    EmitWhen(EmitBinaryOperator(left, ConstantSlot(type, 0UL), type, "op_Inequality", _boolType, null), () =>
                        FailOnOverflow(EmitBinaryOperator(EmitBinaryOperator(result, left, type, "op_Division", type, null), right, type,
                            "op_Inequality", _boolType, null)));
                    break;
            }

            return result;
        }

        /// <summary>A conversion that C# writes as a cast, or does itself for <c>b += 1</c> on a byte.</summary>
        private Slot EmitCheckedConversion(Slot value, ITypeSymbol sourceType, ITypeSymbol targetType)
        {
            bool isNullable = UdonTypeSystem.IsNullable(sourceType, out ITypeSymbol sourceNumber);
            bool toNullable = UdonTypeSystem.IsNullable(targetType, out ITypeSymbol targetNumber);
            ITypeSymbol source = NumericStorageType(isNullable ? sourceNumber : sourceType);
            ITypeSymbol target = NumericStorageType(toNullable ? targetNumber : targetType);

            // C# always checks conversions from decimal, and so does Udon.
            if (!IsNumeric(source) || !IsNumeric(target) || source.SpecialType == target.SpecialType || source.SpecialType == SpecialType.System_Decimal ||
                !IsWhole(target))
                return ConvertTo(value, targetType, false);

            value = CopyToTemporary(value);

            if (isNullable && toNullable)
                EmitWhen(EmitIsNotNull(value, null), () => EmitRangeTest(ConvertTo(EmitNullableValue(value, sourceNumber), source), source, target));
            else
                EmitRangeTest(ConvertTo(value, source), source, target);

            return ConvertTo(value, targetType, false);
        }

        /// <summary>C# drops the bits that do not fit after <c>b &lt;&lt;= 1</c> on a byte, also when it checks the others.</summary>
        private static bool MayOverflowOnStore(AssignmentExpressionSyntax assignment) =>
            assignment.Kind() is (SyntaxKind.AddAssignmentExpression or SyntaxKind.SubtractAssignmentExpression or
                SyntaxKind.MultiplyAssignmentExpression or SyntaxKind.DivideAssignmentExpression) && IsChecked(assignment);

        /// <summary>The value that <c>b += 1</c>, <c>b++</c> or <c>foreach</c> writes to its variable.</summary>
        private Slot ConvertResult(Slot value, ITypeSymbol type, SyntaxNode node) =>
            IsChecked(node) ? EmitCheckedConversion(value, value.Type, type) : ConvertTo(value, type, false);

        private Slot ZeroFor(ITypeSymbol type) =>
            type.SpecialType == SpecialType.System_Int64 ? ConstantSlot(type, 0L) : ConstantSlot(type, 0);

        private static bool IsWhole(ITypeSymbol type) => IsIntegral(type) || type?.SpecialType == SpecialType.System_Char;

        private void EmitRangeTest(Slot value, ITypeSymbol source, ITypeSymbol target)
        {
            (decimal minimum, decimal maximum) = RangeOf(target.SpecialType);

            if (IsFloating(source))
            {
                // The cast drops the fraction first, so 255.9 still fits in a byte. NaN never fits.
                ITypeSymbol doubleType = Special(SpecialType.System_Double);
                Slot number = CopyToTemporary(ConvertTo(value, doubleType));
                bool isExact = minimum - 1 == (decimal)(double)(minimum - 1);
                Slot aboveMinimum = EmitBinaryOperator(number, ConstantSlot(doubleType, isExact ? (double)(minimum - 1) : (double)minimum), doubleType,
                    isExact ? "op_GreaterThan" : "op_GreaterThanOrEqual", _boolType, null);
                FailOnOverflow(EmitLogicalNot(aboveMinimum));
                FailOnOverflow(EmitLogicalNot(EmitBinaryOperator(number, ConstantSlot(doubleType, (double)(maximum + 1)), doubleType, "op_LessThan",
                    _boolType, null)));
                return;
            }

            (decimal lowest, decimal highest) = RangeOf(source.SpecialType);
            bool isUnsigned = source.SpecialType == SpecialType.System_UInt64;
            ITypeSymbol work = isUnsigned ? source : Special(SpecialType.System_Int64);

            if (lowest >= minimum && highest <= maximum)
                return;

            value = CopyToTemporary(ConvertTo(value, work));

            if (lowest < minimum)
                FailOnOverflow(EmitBinaryOperator(value, Limit(minimum), work, "op_LessThan", _boolType, null));
            if (highest > maximum)
                FailOnOverflow(EmitBinaryOperator(value, Limit(maximum), work, "op_GreaterThan", _boolType, null));

            Slot Limit(decimal limit) => ConstantSlot(work, isUnsigned ? (object)(ulong)limit : (long)limit);
        }

        private static (decimal Minimum, decimal Maximum) RangeOf(SpecialType type)
        {
            switch (type)
            {
                case SpecialType.System_SByte: return (sbyte.MinValue, sbyte.MaxValue);
                case SpecialType.System_Byte: return (byte.MinValue, byte.MaxValue);
                case SpecialType.System_Int16: return (short.MinValue, short.MaxValue);
                case SpecialType.System_UInt16:
                case SpecialType.System_Char: return (ushort.MinValue, ushort.MaxValue);
                case SpecialType.System_Int32: return (int.MinValue, int.MaxValue);
                case SpecialType.System_UInt32: return (uint.MinValue, uint.MaxValue);
                case SpecialType.System_Int64: return (long.MinValue, long.MaxValue);
                default: return (ulong.MinValue, ulong.MaxValue);
            }
        }
    }
}
