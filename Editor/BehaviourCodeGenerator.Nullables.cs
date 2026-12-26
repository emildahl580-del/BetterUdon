using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace BetterUdon.Editor
{
    /// <summary>
    /// <c>Nullable&lt;T&gt;</c>. Udon has no such type, but every heap slot of type <c>SystemObject</c>
    /// can hold either null or a boxed value, which is all a nullable is.
    ///
    /// The contents of a nullable cannot be changed in place, so copies may share the boxed value.
    /// Structs are cloned when they go in and when they come out.
    /// </summary>
    internal sealed partial class BehaviourCodeGenerator
    {
        private static ITypeSymbol StripNullable(ITypeSymbol type) =>
            UdonTypeSystem.IsNullable(type, out ITypeSymbol underlying) ? underlying : type;

        private static bool IsNullConstant(Slot value) => value.IsConstant && value.InitialValue == null;

        /// <summary>Conversions from, to and between nullables. False when neither side is one.</summary>
        private bool TryConvertNullable(Slot value, ITypeSymbol targetType, out Slot result)
        {
            result = null;
            ITypeSymbol sourceType = value.Type;
            bool fromNullable = UdonTypeSystem.IsNullable(sourceType, out ITypeSymbol sourceUnderlying);
            bool toNullable = UdonTypeSystem.IsNullable(targetType, out ITypeSymbol targetUnderlying);

            if (!fromNullable && !toNullable)
                return false;

            if (toNullable)
            {
                if (fromNullable && SymbolEqualityComparer.Default.Equals(sourceUnderlying, targetUnderlying))
                {
                    result = value;
                    return true;
                }

                result = NewSlot(targetType, "nullable");

                if (IsNullConstant(value) || sourceType == null || sourceType.SpecialType == SpecialType.System_Object)
                {
                    Copy(value, result);
                    return true;
                }

                if (!fromNullable)
                {
                    Copy(ConvertTo(value, targetUnderlying), result);
                    return true;
                }

                // int? to float?: null stays null, a value is converted.
                string endLabel = NewLabel("nullableConvEnd");
                Copy(ConstantSlot(_objectType, null), result);
                _asm.JumpIfFalse(EmitIsNotNull(value, null), endLabel);
                Copy(ConvertTo(EmitNullableValue(value, sourceUnderlying), targetUnderlying), result);
                _asm.MarkLabel(endLabel);
                return true;
            }

            // Boxing a nullable gives null or the boxed value, which is what the slot already holds.
            if (IsReferenceType(targetType))
            {
                if (targetType.SpecialType != SpecialType.System_String)
                    result = value;

                return result != null;
            }

            result = ConvertTo(EmitNullableValue(value, sourceUnderlying), targetType);
            return true;
        }

        /// <summary>The value inside a nullable that is known to hold one.</summary>
        private Slot EmitNullableValue(Slot nullable, ITypeSymbol underlying)
        {
            Slot value = NewSlot(underlying, "nullableValue");
            Copy(nullable, value);
            return MaybeCloneStruct(value);
        }

        private bool TryEmitNullableMember(IPropertySymbol property, ExpressionSyntax receiver, SyntaxNode node, out Slot result)
        {
            result = null;

            if (!UdonTypeSystem.IsNullable(Substitute(property.ContainingType), out ITypeSymbol underlying))
                return false;

            Slot value = EmitExpression(receiver);
            result = property.Name == "HasValue" ? EmitIsNotNull(value, node) : EmitNullableValue(value, underlying);
            return true;
        }

        private bool TryEmitNullableMethod(IMethodSymbol method, InvocationExpressionSyntax invocation, out Slot result)
        {
            result = null;

            if (!(invocation.Expression is MemberAccessExpressionSyntax memberAccess) ||
                !UdonTypeSystem.IsNullable(GetType(memberAccess.Expression), out ITypeSymbol underlying))
                return false;

            SeparatedSyntaxList<ArgumentSyntax> arguments = invocation.ArgumentList.Arguments;

            switch (method.Name)
            {
                case "GetValueOrDefault":
                {
                    Slot value = CopyToTemporary(EmitExpression(memberAccess.Expression));
                    result = NewSlot(underlying, "valueOrDefault");

                    if (arguments.Count > 0)
                        Copy(ConvertTo(EmitExpression(arguments[0].Expression), underlying), result);
                    else
                        EmitDefaultValue(result, underlying);

                    string endLabel = NewLabel("valueOrDefaultEnd");
                    _asm.JumpIfFalse(EmitIsNotNull(value, invocation), endLabel);
                    Copy(EmitNullableValue(value, underlying), result);
                    _asm.MarkLabel(endLabel);
                    return true;
                }

                case "ToString" when arguments.Count == 0 && !UdonTypeSystem.IsUserStruct(underlying):
                    Slot printed = EmitExpression(memberAccess.Expression);

                    if (UdonTypeSystem.IsUserEnum(underlying))
                    {
                        result = EmitNullableEnumText(printed, underlying, string.Empty, invocation);
                        return true;
                    }

                    result = EmitToString(printed, underlying, _stringType);
                    return true;

                case "ToString" when arguments.Count == 0:
                    result = Concatenate(ConstantSlot(_stringType, string.Empty), EmitText(EmitExpression(memberAccess.Expression), invocation), invocation);
                    return true;

                case "Equals" when arguments.Count == 1 && SymbolEqualityComparer.Default.Equals(StripNullable(GetType(arguments[0].Expression)), underlying):
                {
                    Slot left = CopyToTemporary(EmitExpression(memberAccess.Expression));
                    result = EmitNullableEquality(left, CopyToTemporary(EmitExpression(arguments[0].Expression)), underlying, invocation);
                    return true;
                }

                default:
                    AddError($"'{method.Name}' is not supported on a nullable value. Use '.Value' after checking '.HasValue'.", invocation);
                    result = NewSlot(method.ReturnType, "bad");
                    return true;
            }
        }

        private Slot CopyToTemporary(Slot value)
        {
            Slot temporary = NewSlot(value.Type, "snapshot");
            Copy(value, temporary);
            return temporary;
        }

        /// <summary>
        /// Operators on nullables: arithmetic with null gives null, ordering against null is false, and
        /// two nulls are equal.
        /// </summary>
        private bool TryEmitLiftedBinary(BinaryExpressionSyntax binary, Slot left, Slot right, out Slot result)
        {
            result = null;
            ITypeSymbol leftType = GetType(binary.Left);
            ITypeSymbol rightType = GetType(binary.Right);

            if (!UdonTypeSystem.IsNullable(leftType, out _) && !UdonTypeSystem.IsNullable(rightType, out _))
                return false;

            // Concatenation takes its operands as objects, so null is already handled there.
            if (GetType(binary)?.SpecialType == SpecialType.System_String)
                return false;

            SyntaxKind kind = binary.Kind();
            bool isEquality = kind == SyntaxKind.EqualsExpression || kind == SyntaxKind.NotEqualsExpression;

            if (isEquality && (IsNullExpression(binary.Left) || IsNullExpression(binary.Right)))
            {
                Slot tested = IsNullExpression(binary.Left) ? right : left;
                result = kind == SyntaxKind.EqualsExpression ? EmitIsNull(tested, binary) : EmitIsNotNull(tested, binary);
                return true;
            }

            IMethodSymbol method = GetSymbolInfo(binary).Symbol as IMethodSymbol;
            ITypeSymbol operandType = StripNullable(method != null && method.Parameters.Length == 2
                ? Substitute(method.Parameters[0].Type)
                : leftType);

            if (IsUserDefinedMethod(method))
            {
                result = EmitLiftedUserOperator(method, new List<Slot> { left, right }, binary);
                return true;
            }

            string name = method?.Name ?? (kind == SyntaxKind.EqualsExpression ? "op_Equality" : "op_Inequality");
            result = EmitLiftedOperator(left, right, operandType, name, StripNullable(GetType(binary)), binary);
            return true;
        }

        private Slot EmitLiftedOperator(Slot left, Slot right, ITypeSymbol operandType, string name,
            ITypeSymbol resultType, SyntaxNode node)
        {
            bool isEquality = name == "op_Equality" || name == "op_Inequality";
            bool isComparison = isEquality || name.StartsWith("op_Less", System.StringComparison.Ordinal) ||
                                name.StartsWith("op_Greater", System.StringComparison.Ordinal);

            if (operandType.SpecialType == SpecialType.System_Boolean && (name == "op_BitwiseAnd" || name == "op_BitwiseOr"))
                return EmitThreeValuedLogic(left, right, name == "op_BitwiseAnd", node);

            Slot result = NewSlot(isComparison ? _boolType : MakeNullable(resultType), "lifted");
            string endLabel = NewLabel("liftedEnd");
            string missingLabel = NewLabel("liftedNull");

            Slot leftHasValue = EmitIsNotNull(left, node);
            Slot rightHasValue = EmitIsNotNull(right, node);
            _asm.JumpIfFalse(leftHasValue, missingLabel);
            _asm.JumpIfFalse(rightHasValue, missingLabel);

            Slot leftValue = ConvertTo(left, operandType);
            Slot rightValue = ConvertTo(right, operandType);

            if (isEquality)
            {
                Slot equal = EmitValueEquality(leftValue, rightValue, operandType, node);
                Copy(name == "op_Equality" ? equal : EmitLogicalNot(equal), result);
            }
            else
            {
                Copy(EmitBinaryOperator(leftValue, rightValue, operandType, name, resultType, node), result);
            }

            _asm.Jump(endLabel);
            _asm.MarkLabel(missingLabel);

            if (isEquality)
                Copy(EmitBinaryOperator(leftHasValue, rightHasValue, _boolType, name, _boolType, node), result);
            else
                EmitDefaultValue(result, result.Type);

            _asm.MarkLabel(endLabel);
            return result;
        }

        /// <summary><c>false &amp; null</c> is false and <c>true | null</c> is true. Otherwise null wins.</summary>
        private Slot EmitThreeValuedLogic(Slot left, Slot right, bool isAnd, SyntaxNode node)
        {
            Slot result = NewSlot(MakeNullable(_boolType), "logic");
            string endLabel = NewLabel("logicEnd");
            string missingLabel = NewLabel("logicNull");
            Copy(ConstantSlot(_boolType, !isAnd), result);

            foreach (Slot operand in new[] { left, right })
            {
                string undecidedLabel = NewLabel("logicUndecided");
                _asm.JumpIfFalse(EmitIsNotNull(operand, node), undecidedLabel);
                Slot value = EmitNullableValue(operand, _boolType);
                _asm.JumpIfFalse(isAnd ? EmitLogicalNot(value) : value, undecidedLabel);
                _asm.Jump(endLabel);
                _asm.MarkLabel(undecidedLabel);
            }

            Copy(ConstantSlot(_objectType, null), result);
            _asm.JumpIfFalse(EmitIsNotNull(left, node), endLabel);
            _asm.JumpIfFalse(EmitIsNotNull(right, node), endLabel);
            Copy(ConstantSlot(_boolType, isAnd), result);
            _asm.MarkLabel(endLabel);
            return result;
        }

        /// <summary>An operator of a struct, used on nullable values of it.</summary>
        private Slot EmitLiftedUserOperator(IMethodSymbol method, List<Slot> operands, SyntaxNode node)
        {
            // An operator that takes nullables itself decides what null means.
            if (method.Parameters.Any(parameter => UdonTypeSystem.IsNullable(parameter.Type, out _)))
                return InlineMethod(method, null, operands.Select((operand, i) =>
                    ConvertTo(operand, Substitute(method.Parameters[i].Type))).ToList(), node);

            ITypeSymbol returnType = Substitute(method.ReturnType);
            bool isEquality = method.Name == "op_Equality" || method.Name == "op_Inequality";
            bool isComparison = isEquality || method.Name.StartsWith("op_Less", System.StringComparison.Ordinal) ||
                                method.Name.StartsWith("op_Greater", System.StringComparison.Ordinal);
            Slot result = NewSlot(isComparison ? returnType : MakeNullable(returnType), "lifted");
            string missingLabel = NewLabel("liftedNull");
            string endLabel = NewLabel("liftedEnd");
            List<Slot> hasValue = operands.Select(operand => EmitIsNotNull(operand, node)).ToList();

            foreach (Slot test in hasValue)
                _asm.JumpIfFalse(test, missingLabel);

            Copy(InlineMethod(method, null, operands.Select((operand, i) =>
                ConvertTo(operand, Substitute(method.Parameters[i].Type))).ToList(), node), result);
            _asm.Jump(endLabel);
            _asm.MarkLabel(missingLabel);

            if (isEquality)
                Copy(EmitBinaryOperator(hasValue[0], hasValue[1], _boolType, method.Name, _boolType, node), result);
            else
                EmitDefaultValue(result, result.Type);

            _asm.MarkLabel(endLabel);
            return result;
        }

        private Slot EmitLiftedUnary(ExpressionSyntax node, Slot operand, ITypeSymbol underlying, IMethodSymbol method)
        {
            if (IsUserDefinedMethod(method))
                return EmitLiftedUserOperator(method, new List<Slot> { operand }, node);

            ITypeSymbol resultType = StripNullable(GetType(node));
            Slot result = NewSlot(MakeNullable(resultType), "lifted");
            string endLabel = NewLabel("liftedEnd");

            Copy(ConstantSlot(_objectType, null), result);
            _asm.JumpIfFalse(EmitIsNotNull(operand, node), endLabel);

            // C# promotes small integers before applying the operator.
            Slot value = ConvertTo(EmitNullableValue(operand, underlying), resultType);
            Slot computed;

            if (method.Name == "op_OnesComplement")
            {
                computed = EmitComplement(value, resultType, node);
            }
            else if (method.Name == "op_UnaryNegation" && IsWhole(resultType) && IsChecked(node))
            {
                computed = EmitCheckedOperator(ZeroFor(resultType), value, resultType, "op_Subtraction");
            }
            else
            {
                computed = NewSlot(resultType, "unop");
                _asm.Push(value);
                _asm.Push(computed);
                Extern(UdonExternSignatures.BuiltinOperator(resultType, method.Name, resultType, resultType, true), "unary operator");
            }

            Copy(computed, result);

            _asm.MarkLabel(endLabel);
            return result;
        }

        private ITypeSymbol MakeNullable(ITypeSymbol type) =>
            ((INamedTypeSymbol)_model.Compilation.GetSpecialType(SpecialType.System_Nullable_T)).Construct(type);
    }
}
