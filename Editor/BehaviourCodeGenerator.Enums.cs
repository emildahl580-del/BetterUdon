using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace BetterUdon.Editor
{
    /// <summary>
    /// The methods of <c>System.Enum</c>. Udon has none of them, but the compiler knows the names and values
    /// of every enum, so they become part of the program.
    /// </summary>
    internal sealed partial class BehaviourCodeGenerator
    {
        private bool TryEmitEnumMethod(IMethodSymbol method, InvocationExpressionSyntax invocation, out Slot result)
        {
            result = null;

            if (method.ContainingType?.SpecialType != SpecialType.System_Enum)
                return false;

            List<ExpressionSyntax> arguments = invocation.ArgumentList.Arguments.Select(argument => argument.Expression).ToList();

            if (!method.IsStatic)
                return TryEmitEnumInstanceMethod(method, arguments, invocation, out result);

            ITypeSymbol type = method.IsGenericMethod
                ? Substitute(method.TypeArguments[0])
                : arguments.Count > 0 && Unwrap(arguments[0]) is TypeOfExpressionSyntax typeOf
                    ? Substitute(GetTypeInfo(typeOf.Type).Type)
                    : null;

            if (!method.IsGenericMethod && arguments.Count > 0)
                arguments.RemoveAt(0);

            if (!(type is INamedTypeSymbol { TypeKind: TypeKind.Enum } enumType))
            {
                AddError($"'Enum.{method.Name}' needs to know the enum while compiling. Use typeof(...) as its argument.", invocation);
                result = NewSlot(method.ReturnType, "bad");
                return true;
            }

            switch (method.Name)
            {
                case "GetValues":
                    result = EmitArrayOf(enumType, SortedMembers(enumType)
                        .Select(member => EmitConstant(null, member.ConstantValue, enumType)).ToList(), invocation);
                    return true;

                case "GetNames":
                    result = EmitArrayOf(_stringType, SortedMembers(enumType)
                        .Select(member => ConstantSlot(_stringType, member.Name)).ToList(), invocation);
                    return true;

                case "GetName":
                    result = CopyToTemporary(ConstantSlot(_stringType, null));
                    EmitFindMember(EmitEnumNumber(arguments[0], enumType, invocation), enumType, result, null, invocation);
                    return true;

                case "IsDefined":
                {
                    result = CopyToTemporary(ConstantSlot(_boolType, false));

                    if (GetType(arguments[0])?.SpecialType == SpecialType.System_String)
                        EmitFindName(CopyToTemporary(EmitExpression(arguments[0])), enumType, false, NewSlot(PromotedType(enumType), "value"), result, invocation);
                    else
                        EmitFindMember(EmitEnumNumber(arguments[0], enumType, invocation), enumType, null, result, invocation);

                    return true;
                }

                case "ToObject":
                    result = ConvertTo(EmitEnumNumber(arguments[0], enumType, invocation), enumType);
                    return true;

                case "Parse":
                case "TryParse":
                    result = EmitParseEnum(method, enumType, arguments, invocation);
                    return true;

                default:
                    AddError($"'Enum.{method.Name}' is not supported by the BetterUdon compiler.", invocation);
                    result = NewSlot(method.ReturnType, "bad");
                    return true;
            }
        }

        private bool TryEmitEnumInstanceMethod(IMethodSymbol method, List<ExpressionSyntax> arguments, InvocationExpressionSyntax invocation, out Slot result)
        {
            result = null;

            if (arguments.Count != 1 || !(invocation.Expression is MemberAccessExpressionSyntax access) ||
                !(GetType(access.Expression) is INamedTypeSymbol { TypeKind: TypeKind.Enum } type) ||
                !(GetType(arguments[0]) is ITypeSymbol otherType) || otherType.SpecialType == SpecialType.System_Object)
                return false;

            ITypeSymbol numberType = PromotedType(type);
            Slot value = CopyToTemporary(ConvertTo(EmitExpression(access.Expression), numberType));
            Slot other = EmitExpression(arguments[0]);

            if (!SymbolEqualityComparer.Default.Equals(type, otherType))
            {
                // C# throws for HasFlag and CompareTo with another type.
                if (method.Name != "Equals")
                    AddError($"'{method.Name}' needs a value of '{type.Name}'.", invocation);

                result = ConstantSlot(method.Name == "CompareTo" ? _intType : _boolType, method.Name == "CompareTo" ? (object)0 : false);
                return true;
            }

            other = CopyToTemporary(ConvertTo(other, numberType));

            switch (method.Name)
            {
                case "HasFlag":
                    result = EmitBinaryOperator(EmitBinaryOperator(value, other, numberType, "op_BitwiseAnd", numberType, invocation), other,
                        numberType, "op_Equality", _boolType, invocation);
                    return true;

                case "Equals":
                    result = EmitBinaryOperator(value, other, numberType, "op_Equality", _boolType, invocation);
                    return true;

                case "CompareTo":
                    result = EmitNumericCompare(value, other, numberType, invocation);
                    return true;

                default:
                    return false;
            }
        }

        /// <summary>The members in the order of <c>Enum.GetValues</c>, where negative values come last.</summary>
        private static List<IFieldSymbol> SortedMembers(INamedTypeSymbol type) =>
            type.GetMembers().OfType<IFieldSymbol>().Where(member => member.HasConstantValue)
                .OrderBy(member => member.ConstantValue is ulong value ? value : unchecked((ulong)Convert.ToInt64(member.ConstantValue)))
                .ToList();

        private Slot EmitArrayOf(ITypeSymbol elementType, List<Slot> values, SyntaxNode node)
        {
            Slot array = NewSlot(MakeArrayType(elementType), "values");
            CreateArray(array, array.Type, IntConstant(values.Count));
            Sequence items = new Sequence { Items = array, ElementType = elementType };

            for (int i = 0; i < values.Count; i++)
                ItemAt(items, IntConstant(i)).Set(values[i]);

            return array;
        }

        private Slot EmitEnumNumber(ExpressionSyntax expression, INamedTypeSymbol enumType, SyntaxNode node)
        {
            Slot value = EmitExpression(expression);

            if (NumericStorageType(value.Type) == null)
            {
                AddError($"'{expression}' must be a number or a '{enumType.Name}'.", node);
                return EnumNumber(0, PromotedType(enumType));
            }

            return CopyToTemporary(ConvertTo(value, PromotedType(enumType)));
        }

        /// <summary>Looks up the member with this value.</summary>
        private void EmitFindMember(Slot number, INamedTypeSymbol type, Slot name, Slot isFound, SyntaxNode node)
        {
            string endLabel = NewLabel("memberEnd");

            foreach (IFieldSymbol member in SortedMembers(type).GroupBy(member => member.ConstantValue).Select(group => group.First()))
            {
                EmitWhen(EmitBinaryOperator(number, EnumNumber(member.ConstantValue, number.Type), number.Type, "op_Equality", _boolType, node), () =>
                {
                    if (name != null)
                        Copy(ConstantSlot(_stringType, member.Name), name);

                    if (isFound != null)
                        Copy(ConstantSlot(_boolType, true), isFound);

                    _asm.Jump(endLabel);
                });
            }

            _asm.MarkLabel(endLabel);
        }

        /// <summary>Looks up the member with this name.</summary>
        private void EmitFindName(Slot text, INamedTypeSymbol type, bool ignoresCase, Slot number, Slot isFound, SyntaxNode node)
        {
            string endLabel = NewLabel("nameEnd");

            if (ignoresCase)
                text = EmitTextCall(text, "ToLowerInvariant");

            foreach (IFieldSymbol member in SortedMembers(type))
            {
                Slot name = ConstantSlot(_stringType, ignoresCase ? member.Name.ToLowerInvariant() : member.Name);

                EmitWhen(EmitBinaryOperator(text, name, _stringType, "op_Equality", _boolType, node), () =>
                {
                    Copy(EnumNumber(member.ConstantValue, number.Type), number);
                    Copy(ConstantSlot(_boolType, true), isFound);
                    _asm.Jump(endLabel);
                });
            }

            _asm.MarkLabel(endLabel);
        }

        private Slot EmitTextCall(Slot text, string method)
        {
            Slot result = NewSlot(_stringType, "text");
            _asm.Push(text);
            _asm.Push(result);
            Extern($"SystemString.__{method}__SystemString", method);
            return result;
        }

        private Slot EmitParseEnum(IMethodSymbol method, INamedTypeSymbol type, List<ExpressionSyntax> arguments, InvocationExpressionSyntax node)
        {
            bool isTry = method.Name == "TryParse";
            ITypeSymbol numberType = PromotedType(type);
            Slot text = CopyToTemporary(EmitExpression(arguments[0]));
            bool ignoresCase = false;

            if (arguments.Count > (isTry ? 2 : 1))
            {
                Optional<object> constant = GetConstantValue(arguments[1]);
                ignoresCase = true.Equals(constant.Value);

                if (!constant.HasValue)
                    AddError($"'Enum.{method.Name}' needs 'true' or 'false' for ignoreCase.", node);
            }

            LValue target = isTry ? EmitOutArgument(arguments[arguments.Count - 1]) : null;
            Slot number = CopyToTemporary(EnumNumber(0, numberType));
            Slot isFound = CopyToTemporary(ConstantSlot(_boolType, false));

            EmitWhen(EmitIsNotNull(text, node), () =>
            {
                if (type.GetAttributes().Any(attribute => attribute.AttributeClass?.ToDisplayString() == "System.FlagsAttribute"))
                    EmitParseFlags(text, type, ignoresCase, number, isFound, node);
                else
                    EmitParseMember(EmitTextCall(text, "Trim"), type, ignoresCase, number, isFound, node);
            });

            if (isTry)
            {
                target?.Set(ConvertTo(number, type));
                return isFound;
            }

            EmitWhen(EmitLogicalNot(isFound), () =>
                EmitFailure(Concatenate(Concatenate(ConstantSlot(_stringType, "ArgumentException: Requested value '"), text, node),
                    ConstantSlot(_stringType, "' was not found."), node)));
            return ConvertTo(number, type);
        }

        /// <summary>A name or a number.</summary>
        private void EmitParseMember(Slot text, INamedTypeSymbol type, bool ignoresCase, Slot number, Slot isFound, SyntaxNode node)
        {
            EmitFindName(text, type, ignoresCase, number, isFound, node);

            EmitWhen(EmitLogicalNot(isFound), () =>
            {
                string typeName = UdonTypeSystem.GetUdonTypeName(number.Type);
                _asm.Push(text);
                _asm.Push(number);
                _asm.Push(isFound);
                Extern($"{typeName}.__TryParse__SystemString_{typeName}Ref__SystemBoolean", "TryParse");
            });
        }

        /// <summary><c>"Head, Legs"</c>.</summary>
        private void EmitParseFlags(Slot text, INamedTypeSymbol type, bool ignoresCase, Slot number, Slot isFound, SyntaxNode node)
        {
            ITypeSymbol charType = Special(SpecialType.System_Char);
            Slot separators = EmitArrayOf(charType, new List<Slot> { ConstantSlot(charType, ',') }, node);
            Slot parts = NewSlot(MakeArrayType(_stringType), "parts");
            _asm.Push(text);
            _asm.Push(separators);
            _asm.Push(parts);
            Extern("SystemString.__Split__SystemCharArray__SystemStringArray", "split");

            EmitCountedLoop(ArrayLength(parts), node, index =>
            {
                Slot part = CopyToTemporary(EnumNumber(0, number.Type));
                Copy(ConstantSlot(_boolType, false), isFound);
                Slot name = ItemAt(new Sequence { Items = parts, ElementType = _stringType }, index).Get(false);
                EmitParseMember(EmitTextCall(name, "Trim"), type, ignoresCase, part, isFound, node);
                Copy(EmitBinaryOperator(number, part, number.Type, "op_BitwiseOr", number.Type, node), number);

                EmitWhen(EmitLogicalNot(isFound), () =>
                {
                    Copy(EnumNumber(0, number.Type), number);
                    _asm.Jump(_loops.Peek().BreakLabel);
                });
            });
        }
    }
}
