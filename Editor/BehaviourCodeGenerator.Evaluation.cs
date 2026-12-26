using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace BetterUdon.Editor
{
    /// <summary>
    /// Left-to-right evaluation.
    ///
    /// Reading a variable yields its heap slot rather than a copy, which is only correct while nothing
    /// changes the variable before the value is consumed. In <c>i + Next()</c> the operand has to be
    /// copied first when <c>Next</c> may assign <c>i</c>. Copies are only emitted when a later operand
    /// can have side effects, so ordinary expressions do not grow.
    /// </summary>
    internal sealed partial class BehaviourCodeGenerator
    {
        /// <summary>
        /// Set just before an lvalue is created whose receiver and index have to keep their value until
        /// the write. Consumed by the outermost <see cref="TryEmitLValue"/> only.
        /// </summary>
        private bool _holdLValueOperands;

        private LValue EmitHeldLValue(ExpressionSyntax expression, bool hold)
        {
            _holdLValueOperands = hold;

            try
            {
                return EmitLValue(expression);
            }
            finally
            {
                _holdLValueOperands = false;
            }
        }

        /// <summary>True when evaluating the expression can change a variable.</summary>
        private bool MayHaveSideEffects(ExpressionSyntax expression)
        {
            if (expression == null)
                return false;

            // Creating a lambda does not run its body.
            foreach (SyntaxNode node in expression.DescendantNodesAndSelf(n => !(n is AnonymousFunctionExpressionSyntax)))
            {
                switch (node)
                {
                    case InvocationExpressionSyntax _:
                    case AwaitExpressionSyntax _:
                    case AssignmentExpressionSyntax _:
                    case ObjectCreationExpressionSyntax _:
                    case ImplicitObjectCreationExpressionSyntax _:
                    case DeclarationExpressionSyntax _:
                        return true;

                    case PostfixUnaryExpressionSyntax postfix
                        when postfix.IsKind(SyntaxKind.PostIncrementExpression) || postfix.IsKind(SyntaxKind.PostDecrementExpression):
                    case PrefixUnaryExpressionSyntax prefix
                        when prefix.IsKind(SyntaxKind.PreIncrementExpression) || prefix.IsKind(SyntaxKind.PreDecrementExpression):
                        return true;

                    case BinaryExpressionSyntax _:
                    case PrefixUnaryExpressionSyntax _:
                        if (IsUserDefinedMethod(GetSymbolInfo(node).Symbol as IMethodSymbol))
                            return true;
                        break;

                    // Accessors declared in the project can run arbitrary code.
                    case IdentifierNameSyntax _:
                    case ElementAccessExpressionSyntax _:
                        if (GetSymbolInfo(node).Symbol is IPropertySymbol property &&
                            property.DeclaringSyntaxReferences.Length > 0 && GetBackingField(property) == null)
                            return true;
                        break;
                }
            }

            return false;
        }

        /// <summary>
        /// Copies <paramref name="value"/> into its own slot when <paramref name="hold"/> is set.
        /// Structs were already cloned when they were read, and constants never change.
        /// </summary>
        private Slot Hold(Slot value, bool hold = true)
        {
            if (!hold || value == null || value.IsConstant || value == _udonThisSlot || UdonTypeSystem.IsUserStruct(value.Type))
                return value;

            Slot held = NewSlot(value.Type, "held");
            Copy(value, held);
            return held;
        }

        /// <summary>
        /// Index of the last argument that can have side effects, or -1. Values evaluated before it
        /// have to be held.
        /// </summary>
        private int LastSideEffect(BaseArgumentListSyntax arguments)
        {
            if (arguments == null)
                return -1;

            for (int i = arguments.Arguments.Count - 1; i >= 0; i--)
            {
                ArgumentSyntax argument = arguments.Arguments[i];

                if (argument.RefKindKeyword.IsKind(SyntaxKind.None) && MayHaveSideEffects(argument.Expression))
                    return i;
            }

            return -1;
        }

        /// <summary>Evaluates a call's receiver, keeping its value while the arguments are evaluated.</summary>
        private Slot EmitCallReceiver(InvocationExpressionSyntax invocation)
        {
            Slot receiver = invocation.Expression is MemberAccessExpressionSyntax memberAccess
                ? EmitExpression(memberAccess.Expression)
                : invocation.Expression is MemberBindingExpressionSyntax ? _conditionalReceiver : null;

            return Hold(receiver, LastSideEffect(invocation.ArgumentList) >= 0);
        }

        /// <summary>
        /// Evaluates constructor arguments in source order and binds them to parameters, honouring named
        /// arguments, declared default values and <c>params</c>.
        /// </summary>
        private List<Slot> EmitConstructorArguments(IMethodSymbol constructor, ArgumentListSyntax argumentList, SyntaxNode node,
            out LValue[] references)
        {
            int argumentCount = argumentList?.Arguments.Count ?? 0;
            int parameterCount = constructor?.Parameters.Length ?? argumentCount;
            int paramsIndex = constructor != null && parameterCount > 0 && constructor.Parameters[parameterCount - 1].IsParams
                ? parameterCount - 1
                : -1;
            int paramsStart = argumentCount;
            int lastSideEffect = LastSideEffect(argumentList);
            Slot[] bound = new Slot[parameterCount];
            references = new LValue[parameterCount];

            for (int i = 0; i < argumentCount; i++)
            {
                ArgumentSyntax argument = argumentList.Arguments[i];
                int target = argument.NameColon != null && constructor != null
                    ? IndexOfParameter(constructor, argument.NameColon.Name.Identifier.ValueText)
                    : i;

                if (paramsIndex >= 0 && target >= paramsIndex)
                {
                    paramsStart = System.Math.Min(paramsStart, i);
                    continue;
                }

                if (target < 0 || target >= parameterCount)
                    continue;

                if (constructor != null && IsReference(constructor.Parameters[target]))
                {
                    bound[target] = EmitReferenceArgument(argument, constructor.Parameters[target], out references[target]);
                    continue;
                }

                ITypeSymbol parameterType = constructor != null ? Substitute(constructor.Parameters[target].Type) : null;
                bound[target] = Hold(EmitCollectionArgument(argument.Expression, parameterType), i < lastSideEffect);
            }

            for (int i = 0; i < parameterCount; i++)
            {
                if (bound[i] != null || constructor == null)
                    continue;

                IParameterSymbol parameter = constructor.Parameters[i];
                ITypeSymbol parameterType = Substitute(parameter.Type);

                if (i == paramsIndex && parameterType is IArrayTypeSymbol arrayType)
                {
                    bound[i] = PackParams(argumentList, paramsStart, arrayType);
                }
                else if (parameter.HasExplicitDefaultValue)
                {
                    bound[i] = EmitDefaultArgument(parameter, parameterType);
                }
                else
                {
                    AddError($"Missing argument for parameter '{parameter.Name}'.", node);
                    bound[i] = EmitDefaultValueSlot(parameterType);
                }
            }

            return bound.ToList();
        }

        private Slot EmitDefaultArgument(IParameterSymbol parameter, ITypeSymbol type)
        {
            // 'T value = default' reports null for value types.
            return parameter.ExplicitDefaultValue == null
                ? EmitDefaultValueSlot(type)
                : EmitConstant(null, parameter.ExplicitDefaultValue, type);
        }

        /// <summary>
        /// What runs before the body of a constructor: the one named by <c>: this(...)</c>, or for a class the
        /// initializers of its variables and the constructor of its base class.
        /// </summary>
        private void EmitConstructorInitializer(IMethodSymbol constructor, ConstructorDeclarationSyntax declaration)
        {
            ConstructorInitializerSyntax initializer = declaration.Initializer;
            bool isClass = UdonTypeSystem.IsUserClass(constructor.ContainingType);

            if (isClass && initializer?.ThisOrBaseKeyword.IsKind(SyntaxKind.ThisKeyword) != true)
                EmitFieldInitializers(constructor.ContainingType, declaration);

            if (initializer == null)
            {
                if (isClass)
                    RunBaseConstructor(constructor.ContainingType, declaration);

                return;
            }

            if (!(GetSymbolInfo(initializer).Symbol is IMethodSymbol target) ||
                target.ContainingType.SpecialType == SpecialType.System_Object)
                return;

            List<Slot> arguments = EmitConstructorArguments(target, initializer.ArgumentList, initializer, out LValue[] references);

            if (isClass)
                RunConstructor(target, _thisSlot, arguments, initializer);
            else if (target.DeclaringSyntaxReferences.Length > 0)
                InlineMethod(target, _thisSlot, arguments, initializer);

            WriteReferences(references, arguments);
        }

        /// <summary>
        /// Applies an implicit user-defined conversion (<c>Vector3</c> to <c>Vector2</c>,
        /// <c>UnityEngine.Object</c> to <c>bool</c>, or an operator declared on a project struct).
        /// </summary>
        private Slot ApplyImplicitConversion(ExpressionSyntax expression, Slot value)
        {
            // The ends of 'a[1..3]' are used as numbers, not as System.Index.
            if (value == null || expression.Parent is RangeExpressionSyntax)
                return value;

            Conversion conversion = ModelFor(expression).GetConversion(expression);

            return conversion.IsUserDefined && conversion.IsImplicit
                ? EmitUserConversion(conversion.MethodSymbol, value, expression)
                : value;
        }

        private Slot EmitUserConversion(IMethodSymbol method, Slot value, SyntaxNode node)
        {
            if (method == null || method.Parameters.Length != 1)
                return value;

            if (IsUserDefinedMethod(method))
                return InlineMethod(method, null, new List<Slot> { value }, node);

            Slot result = NewSlot(method.ReturnType, "convert");
            _asm.Push(ConvertTo(value, method.Parameters[0].Type));
            _asm.Push(result);
            Extern(UdonExternSignatures.Method(method), "implicit conversion");
            return result;
        }

        /// <summary>
        /// True when the value of an assignment is discarded, so no result has to be produced for it.
        /// </summary>
        private static bool IsResultDiscarded(ExpressionSyntax expression)
        {
            return expression.Parent is ExpressionStatementSyntax ||
                   expression.Parent is ForStatementSyntax forStatement && forStatement.Condition != expression;
        }
    }
}
