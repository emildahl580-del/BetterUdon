using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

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

            if (targetType.TypeKind == TypeKind.Enum && !UdonTypeSystem.IsUserEnum(targetType) && !(value.IsConstant && value.InitialValue != null))
                return EmitNumberToEnum(ConvertTo(value, target), (INamedTypeSymbol)targetType);

            if (sourceType.TypeKind == TypeKind.Enum && !UdonTypeSystem.IsUserEnum(sourceType))
            {
                value = value.IsConstant && value.InitialValue != null
                    ? ConstantSlot(source, ConvertConstant(Convert.ChangeType(value.InitialValue, Enum.GetUnderlyingType(value.InitialValue.GetType())), source.SpecialType))
                    : EmitEnumToNumber(value, source);
                return ConvertTo(value, targetType);
            }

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

            if (!SymbolEqualityComparer.Default.Equals(source, sourceType))
                value = Rebox(value, source);

            Slot result = EmitStorageConversion(value, source, target);
            return SymbolEqualityComparer.Default.Equals(target, targetType) ? result : Rebox(result, targetType);
        }

        /// <summary><c>Math.Clamp</c>, which Udon does not have.</summary>
        private Slot EmitClamp(IMethodSymbol method, List<Slot> arguments, SyntaxNode node)
        {
            ITypeSymbol type = method.ReturnType;
            Slot minimum = ConvertTo(arguments[1], type);
            Slot maximum = ConvertTo(arguments[2], type);
            Slot result = CopyToTemporary(ConvertTo(arguments[0], type));

            EmitWhen(EmitBinaryOperator(maximum, minimum, type, "op_LessThan", _boolType, node), () =>
                EmitFailure(ConstantSlot(_stringType, "ArgumentException: The minimum of Math.Clamp is greater than the maximum.")));
            EmitWhen(EmitBinaryOperator(result, minimum, type, "op_LessThan", _boolType, node), () => Copy(minimum, result));
            EmitWhen(EmitBinaryOperator(maximum, result, type, "op_LessThan", _boolType, node), () => Copy(maximum, result));
            return result;
        }

        /// <summary>Operators on numbers that Udon does not have, in terms of those that it has.</summary>
        private bool TryEmitNumericOperator(Slot left, Slot right, ITypeSymbol type, string name, ITypeSymbol resultType, SyntaxNode node, out Slot result)
        {
            result = null;
            ITypeSymbol storage = NumericStorageType(type);

            if (storage == null)
                return false;

            if (CanOverflow(name) && IsWhole(storage) &&
                node is (BinaryExpressionSyntax or AssignmentExpressionSyntax or PrefixUnaryExpressionSyntax or PostfixUnaryExpressionSyntax) && IsChecked(node))
            {
                result = ConvertTo(EmitCheckedOperator(left, right, storage, name), resultType);
                return true;
            }

            // Enums of Unity and .NET have no operators. Neither do small numbers, where C# calculates with int.
            bool isExternEnum = type.TypeKind == TypeKind.Enum && !UdonTypeSystem.IsUserEnum(type);

            if (isExternEnum && (name == "op_Equality" || name == "op_Inequality"))
            {
                Slot equal = NewSlot(_boolType, "sameEnum");
                _asm.Push(ConvertTo(left, type));
                _asm.Push(ConvertTo(right, type));
                _asm.Push(equal);
                Extern("SystemObject.__Equals__SystemObject_SystemObject__SystemBoolean", "enum comparison");
                result = name == "op_Equality" ? equal : EmitLogicalNot(equal);
                return true;
            }

            // Udon can only tell whether two characters are the same.
            bool isCharacterOrder = storage.SpecialType == SpecialType.System_Char && name != "op_Equality" && name != "op_Inequality";

            if (isExternEnum || isCharacterOrder || IsNarrowerThanInt(storage) && resultType.SpecialType != SpecialType.System_Boolean)
            {
                ITypeSymbol work = PromotedType(type);
                bool isComparison = resultType.SpecialType == SpecialType.System_Boolean;
                result = EmitBinaryOperator(ConvertTo(left, work), ConvertTo(right, work), work, name, isComparison ? _boolType : work, node);
                result = isComparison ? result : ConvertTo(result, resultType);
                return true;
            }

            // Udon has '%' for int, float and double only.
            if (name != "op_Modulus" ||
                !(storage.SpecialType is SpecialType.System_Int64 or SpecialType.System_UInt32 or SpecialType.System_UInt64))
                return false;

            left = CopyToTemporary(ConvertTo(left, type));
            right = CopyToTemporary(ConvertTo(right, type));
            Slot quotient = EmitBinaryOperator(left, right, type, "op_Division", type, node);
            result = EmitBinaryOperator(left, EmitBinaryOperator(quotient, right, type, "op_Multiply", type, node), type, "op_Subtraction", type, node);
            return true;
        }

        /// <summary><c>~value</c>. Udon has no such operator, but turning every bit around with <c>^</c> is the same.</summary>
        private Slot EmitComplement(Slot value, ITypeSymbol type, SyntaxNode node)
        {
            ITypeSymbol work = PromotedType(type);
            object allBits;

            switch (work.SpecialType)
            {
                case SpecialType.System_UInt32: allBits = uint.MaxValue; break;
                case SpecialType.System_Int64: allBits = -1L; break;
                case SpecialType.System_UInt64: allBits = ulong.MaxValue; break;
                default: allBits = -1; break;
            }

            return ConvertTo(EmitBinaryOperator(ConvertTo(value, work), ConstantSlot(work, allBits), work, "op_ExclusiveOr", work, node), type);
        }

        /// <summary>Enums of Unity and .NET keep their own type in Udon, so a copy would not be a number.</summary>
        private Slot EmitEnumToNumber(Slot value, ITypeSymbol numberType)
        {
            Slot result = NewSlot(numberType, "enumNumber");
            _asm.Push(value);
            _asm.Push(result);
            Extern($"SystemConvert.__To{GetClrName(numberType)}__SystemObject__{UdonTypeSystem.GetUdonTypeName(numberType)}", "enum conversion");
            return result;
        }

        private const int MaxEnumTable = 4096;

        /// <summary>
        /// Udon cannot make an enum of Unity or .NET from a number. The program has a table with the enum of
        /// every number up to a power of two, which includes combinations of flags.
        /// </summary>
        private Slot EmitNumberToEnum(Slot number, INamedTypeSymbol type)
        {
            Slot result = NewSlot(type, "enum");
            Type systemType = UdonTypeSystem.ToSystemType(type);
            List<decimal> values = SortedMembers(type).Select(member => Convert.ToDecimal(member.ConstantValue)).ToList();

            // Some room for loops, which count past the last value.
            int size = 256;

            while (values.Count > 0 && size <= values.Max() && size <= MaxEnumTable)
                size *= 2;

            if (systemType == null || size > MaxEnumTable || values.Any(value => value < 0))
            {
                AddError($"A number cannot be converted to '{type.Name}' while the program runs. Use a switch that returns the values you need.");
                return result;
            }

            if (!_enumTables.TryGetValue(type, out Slot table))
            {
                table = ConstantSlot(MakeArrayType(_objectType), Enumerable.Range(0, size).Select(value => Enum.ToObject(systemType, value)).ToArray());
                _enumTables[type] = table;
            }

            _asm.Push(table);
            _asm.Push(ConvertTo(number, _intType));
            _asm.Push(result);
            Extern("SystemObjectArray.__Get__SystemInt32__SystemObject", "enum conversion");
            return result;
        }

        private readonly Dictionary<ITypeSymbol, Slot> _enumTables = new Dictionary<ITypeSymbol, Slot>(SymbolEqualityComparer.Default);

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

            // 'day + 1' has an enum on one side.
            ITypeSymbol operandType = rightType.TypeKind == TypeKind.Enum ? rightType : leftType;

            if ((operandType.TypeKind == TypeKind.Enum || SymbolEqualityComparer.Default.Equals(leftType, rightType)) &&
                TryEmitNumericOperator(left, right, operandType, operatorMethod.Name, operatorMethod.ReturnType, node, out Slot calculated))
                return calculated;

            string signature = UdonExternSignatures.Operator(operatorMethod);

            if (operatorMethod.ReturnType.SpecialType == SpecialType.System_String)
            {
                left = EmitPrintable(left, node);
                right = EmitPrintable(right, node);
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
