using System;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace BetterUdon.Editor
{
    /// <summary>
    /// Numeric conversions with C# semantics.
    ///
    /// Udon only offers <c>System.Convert</c>, which rounds fractions and throws when a value does not
    /// fit. An unchecked C# cast truncates and wraps, so those steps are emitted explicitly.
    /// </summary>
    internal sealed partial class BehaviourCodeGenerator
    {
        private static ITypeSymbol NumericStorageType(ITypeSymbol type)
        {
            return type != null && type.TypeKind == TypeKind.Enum && type is INamedTypeSymbol named
                ? named.EnumUnderlyingType
                : type;
        }

        private static bool IsNumeric(ITypeSymbol type)
        {
            return IsIntegral(type) || IsFloating(type) ||
                   type != null && (type.SpecialType == SpecialType.System_Char || type.SpecialType == SpecialType.System_Decimal);
        }

        /// <summary>The type C# computes in: everything narrower than int is promoted to int.</summary>
        private ITypeSymbol PromotedType(ITypeSymbol type)
        {
            ITypeSymbol storage = NumericStorageType(type);
            return storage != null && IsNarrowerThanInt(storage) ? _intType : storage;
        }

        private ITypeSymbol Special(SpecialType type) => _model.Compilation.GetSpecialType(type);

        private Slot EmitNumericConversion(Slot value, ITypeSymbol sourceType, ITypeSymbol targetType)
        {
            ITypeSymbol source = NumericStorageType(sourceType);
            ITypeSymbol target = NumericStorageType(targetType);

            if (source.SpecialType == target.SpecialType)
                return Rebox(value, targetType);

            // Literals are converted while compiling, so 'byte b = 5' costs nothing at runtime.
            if (value.IsConstant && value.InitialValue != null && !(value.InitialValue is Enum) &&
                (targetType.TypeKind != TypeKind.Enum || UdonTypeSystem.IsUserEnum(targetType)))
            {
                object converted = ConvertConstant(value.InitialValue, target.SpecialType);

                if (converted != null)
                    return ConstantSlot(targetType, converted);
            }

            // Extern enums are boxed as the enum itself.
            if (!SymbolEqualityComparer.Default.Equals(source, sourceType))
                value = Rebox(value, source);

            Slot result = EmitStorageConversion(value, source, target);
            return SymbolEqualityComparer.Default.Equals(target, targetType) ? result : Rebox(result, targetType);
        }

        private Slot EmitStorageConversion(Slot value, ITypeSymbol source, ITypeSymbol target)
        {
            bool fractional = IsFloating(source) || source.SpecialType == SpecialType.System_Decimal;
            bool toFractional = IsFloating(target) || target.SpecialType == SpecialType.System_Decimal;

            if (fractional && toFractional)
                return EmitConversion(value, source, target);

            if (fractional)
            {
                // Out of range fractions have no defined value in C#. Narrow targets go through int
                // because Convert would throw, and Convert has no fraction to char conversion.
                if (IsNarrowerThanInt(target))
                    return EmitIntegerConversion(EmitTruncatingConversion(value, source, _intType), _intType, target);

                return EmitTruncatingConversion(value, source, target);
            }

            if (toFractional)
            {
                // Convert.ToSingle(char) and its siblings always throw.
                if (source.SpecialType == SpecialType.System_Char)
                {
                    value = EmitConversion(value, source, _intType);
                    source = _intType;
                }

                return EmitConversion(value, source, target);
            }

            return EmitIntegerConversion(value, source, target);
        }

        private static int BitSize(SpecialType type)
        {
            switch (type)
            {
                case SpecialType.System_Byte:
                case SpecialType.System_SByte: return 8;
                case SpecialType.System_Int16:
                case SpecialType.System_UInt16:
                case SpecialType.System_Char: return 16;
                case SpecialType.System_Int32:
                case SpecialType.System_UInt32: return 32;
                default: return 64;
            }
        }

        private static bool IsSignedInteger(SpecialType type)
        {
            return type == SpecialType.System_SByte || type == SpecialType.System_Int16 ||
                   type == SpecialType.System_Int32 || type == SpecialType.System_Int64;
        }

        private Slot EmitIntegerConversion(Slot value, ITypeSymbol source, ITypeSymbol target)
        {
            SpecialType from = source.SpecialType;
            SpecialType to = target.SpecialType;

            if (from == to)
                return value;

            int fromBits = BitSize(from);
            int toBits = BitSize(to);
            bool fits = IsSignedInteger(from)
                ? IsSignedInteger(to) && toBits >= fromBits
                : toBits > fromBits || toBits == fromBits && !IsSignedInteger(to);

            if (fits)
                return EmitConversion(value, source, target);

            ITypeSymbol longType = Special(SpecialType.System_Int64);
            ITypeSymbol ulongType = Special(SpecialType.System_UInt64);

            if (from == SpecialType.System_UInt64)
            {
                value = EmitReinterpret64(value, ulongType, longType);
                source = longType;

                if (to == SpecialType.System_Int64)
                    return value;
            }

            if (to == SpecialType.System_UInt64)
            {
                if (from != SpecialType.System_Int64)
                    value = EmitConversion(value, source, longType);

                return EmitReinterpret64(value, longType, ulongType);
            }

            // Work in a type that can hold both the source and the unsigned form of the target.
            ITypeSymbol work = toBits < 32 && BitSize(source.SpecialType) <= 32 && from != SpecialType.System_UInt32
                ? _intType
                : longType;

            if (source.SpecialType != work.SpecialType)
                value = EmitConversion(value, source, work);

            long mask = (1L << toBits) - 1;
            value = EmitBinaryOperator(value, IntegerConstant(work, mask), work, "op_BitwiseAnd", work, null);

            if (IsSignedInteger(to))
            {
                // Sign extension: (x ^ signBit) - signBit.
                Slot sign = IntegerConstant(work, 1L << (toBits - 1));
                value = EmitBinaryOperator(value, sign, work, "op_ExclusiveOr", work, null);
                value = EmitBinaryOperator(value, sign, work, "op_Subtraction", work, null);
            }

            return work.SpecialType == to ? value : EmitConversion(value, work, target);
        }

        private Slot IntegerConstant(ITypeSymbol type, long value)
        {
            return ConstantSlot(type, type.SpecialType == SpecialType.System_Int32 ? (object)(int)value : value);
        }

        /// <summary>Converts between long and ulong while keeping all 64 bits.</summary>
        private Slot EmitReinterpret64(Slot value, ITypeSymbol source, ITypeSymbol target)
        {
            bool fromSigned = source.SpecialType == SpecialType.System_Int64;
            Slot lowMask = fromSigned
                ? ConstantSlot(source, long.MaxValue)
                : ConstantSlot(source, (ulong)long.MaxValue);
            Slot topBit = fromSigned
                ? ConstantSlot(target, 1UL << 63)
                : ConstantSlot(target, long.MinValue);

            Slot result = NewSlot(target, "bits");
            Copy(EmitConversion(EmitBinaryOperator(value, lowMask, source, "op_BitwiseAnd", source, null), source, target), result);

            Slot hasTopBit = fromSigned
                ? EmitBinaryOperator(value, ConstantSlot(source, 0L), source, "op_LessThan", _boolType, null)
                : EmitBinaryOperator(value, lowMask, source, "op_GreaterThan", _boolType, null);

            string endLabel = NewLabel("bitsEnd");
            _asm.JumpIfFalse(hasTopBit, endLabel);
            Copy(EmitBinaryOperator(result, topBit, target, "op_Addition", target, null), result);
            _asm.MarkLabel(endLabel);
            return result;
        }

        /// <summary>
        /// The unchecked C# conversion of a boxed number, or null when the value is not numeric or has
        /// no defined result.
        /// </summary>
        private static object ConvertConstant(object value, SpecialType target)
        {
            if (value is float || value is double || value is decimal)
            {
                switch (target)
                {
                    case SpecialType.System_Single: return Convert.ToSingle(value);
                    case SpecialType.System_Double: return Convert.ToDouble(value);
                }

                try
                {
                    decimal number = Convert.ToDecimal(value);

                    if (target == SpecialType.System_Decimal)
                        return number;

                    number = decimal.Truncate(number);

                    if (target == SpecialType.System_UInt64)
                        return decimal.ToUInt64(number);

                    value = decimal.ToInt64(number);
                }
                catch (OverflowException)
                {
                    return null;
                }
            }

            long bits;

            switch (value)
            {
                case char c: bits = c; break;
                case ulong u when target == SpecialType.System_Single: return (float)u;
                case ulong u when target == SpecialType.System_Double: return (double)u;
                case ulong u when target == SpecialType.System_Decimal: return (decimal)u;
                case ulong u: bits = unchecked((long)u); break;
                case byte _:
                case sbyte _:
                case short _:
                case ushort _:
                case int _:
                case uint _:
                case long _: bits = Convert.ToInt64(value); break;
                default: return null;
            }

            unchecked
            {
                switch (target)
                {
                    case SpecialType.System_Byte: return (byte)bits;
                    case SpecialType.System_SByte: return (sbyte)bits;
                    case SpecialType.System_Int16: return (short)bits;
                    case SpecialType.System_UInt16: return (ushort)bits;
                    case SpecialType.System_Char: return (char)bits;
                    case SpecialType.System_Int32: return (int)bits;
                    case SpecialType.System_UInt32: return (uint)bits;
                    case SpecialType.System_Int64: return bits;
                    case SpecialType.System_UInt64: return (ulong)bits;
                    case SpecialType.System_Single: return (float)bits;
                    case SpecialType.System_Double: return (double)bits;
                    case SpecialType.System_Decimal: return (decimal)bits;
                    default: return null;
                }
            }
        }

        /// <summary>
        /// Emits a predefined C# operator. The operands are converted to the operator's own parameter
        /// types, which for compound assignment differ from the type of the assigned variable.
        /// </summary>
        private Slot EmitPredefinedOperator(IMethodSymbol operatorMethod, Slot left, Slot right, SyntaxNode node)
        {
            ITypeSymbol leftType = Substitute(operatorMethod.Parameters[0].Type);
            ITypeSymbol rightType = Substitute(operatorMethod.Parameters[1].Type);

            string signature = UdonExternSignatures.Operator(operatorMethod);

            if (operatorMethod.ReturnType.SpecialType == SpecialType.System_String)
            {
                left = UdonTypeSystem.IsUserClass(left?.Type) ? EmitObjectToString(left, node) : left;
                right = UdonTypeSystem.IsUserClass(right?.Type) ? EmitObjectToString(right, node) : right;
            }

            Slot result = NewSlot(operatorMethod.ReturnType, "binop");
            _asm.Push(ConvertTo(left, leftType));
            _asm.Push(ConvertTo(right, rightType));
            _asm.Push(result);
            Extern(signature, $"operator '{operatorMethod.Name}'");
            return result;
        }
    }
}
