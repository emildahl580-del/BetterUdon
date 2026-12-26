using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace BetterUdon.Editor
{
    /// <summary>
    /// Tuples and deconstruction. A tuple is a struct without a declaration, so it uses the same
    /// <c>object[]</c> layout as a user struct and shares its copying, equality and collection support.
    /// </summary>
    internal sealed partial class BehaviourCodeGenerator
    {
        private Slot EmitTuple(TupleExpressionSyntax tuple)
        {
            ITypeSymbol type = GetType(tuple);

            if (!TryGetTupleElements(type, tuple.Arguments.Count, out List<IFieldSymbol> elements))
            {
                AddError("Unable to determine the type of the tuple.", tuple);
                return NewSlot(_objectType, "bad");
            }

            Slot result = NewObjectArraySlot(elements.Count, type);

            for (int i = 0; i < elements.Count; i++)
            {
                ExpressionSyntax expression = tuple.Arguments[i].Expression;
                ITypeSymbol elementType = Substitute(elements[i].Type);

                if (!TryEmitDelegateValue(expression, elementType, expression, out Slot value))
                    value = EmitExpression(expression);

                if (value != null)
                    StoreStructField(result, i, ConvertTo(value, elementType));
            }

            return result;
        }

        private static bool TryGetTupleElements(ITypeSymbol type, int count, out List<IFieldSymbol> elements)
        {
            elements = type is INamedTypeSymbol named && named.IsTupleType ? named.TupleElements.ToList() : null;
            return elements != null && elements.Count == count;
        }

        /// <summary>Reads a field without copying it; the caller copies when it stores the value.</summary>
        private Slot ReadStructField(Slot container, ITypeSymbol structType, IFieldSymbol field)
        {
            Slot result = NewSlot(field.Type, "field");
            return PushObjectArrayIndex(container, GetFieldIndex(structType, field), result);
        }

        /// <summary>
        /// <c>(int, int)</c> to <c>(long, float)</c> converts each element. Tuples that only differ in
        /// their element names are the same value.
        /// </summary>
        private Slot ConvertTuple(Slot value, ITypeSymbol targetType)
        {
            if (!(value.Type is INamedTypeSymbol sourceTuple) ||
                !TryGetTupleElements(targetType, sourceTuple.TupleElements.Length, out List<IFieldSymbol> targets))
                return value;

            Slot result = NewObjectArraySlot(targets.Count, targetType);

            for (int i = 0; i < targets.Count; i++)
                StoreStructField(result, i,
                    ConvertTo(ReadStructField(value, sourceTuple, sourceTuple.TupleElements[i]), Substitute(targets[i].Type)));

            return result;
        }

        private static bool IsDeconstruction(AssignmentExpressionSyntax assignment)
        {
            return assignment.IsKind(SyntaxKind.SimpleAssignmentExpression) &&
                   (assignment.Left is TupleExpressionSyntax ||
                    assignment.Left is DeclarationExpressionSyntax declaration &&
                    declaration.Designation is ParenthesizedVariableDesignationSyntax);
        }

        /// <summary>
        /// <c>(a, b) = value</c>. The targets are evaluated first, then the whole right-hand side, then
        /// the assignments run, which is what makes <c>(a, b) = (b, a)</c> swap.
        /// </summary>
        private Slot EmitDeconstruction(AssignmentExpressionSyntax assignment)
        {
            List<object> targets = CollectTargets(assignment.Left);
            Slot value = EmitExpression(assignment.Right);

            if (value != null)
                AssignTargets(targets, value, ModelFor(assignment).GetDeconstructionInfo(assignment), assignment);

            return value;
        }

        /// <summary>
        /// The targets as a tree: an <see cref="LValue"/>, the <see cref="ISymbol"/> of a new variable,
        /// null for a discard, or a nested list.
        /// </summary>
        private List<object> CollectTargets(SyntaxNode left)
        {
            switch (left)
            {
                case TupleExpressionSyntax tuple:
                    return tuple.Arguments.Select(argument => CollectTarget(argument.Expression)).ToList();

                case DeclarationExpressionSyntax declaration:
                    return CollectTargets(declaration.Designation);

                default:
                    return ((ParenthesizedVariableDesignationSyntax)left).Variables.Select(CollectTarget).ToList();
            }
        }

        private object CollectTarget(SyntaxNode node)
        {
            switch (node)
            {
                case TupleExpressionSyntax _:
                case ParenthesizedVariableDesignationSyntax _:
                    return CollectTargets(node);

                case DeclarationExpressionSyntax declaration:
                    return CollectTarget(declaration.Designation);

                case SingleVariableDesignationSyntax single:
                    return GetDeclaredSymbol(single);

                case DiscardDesignationSyntax _:
                    return null;
            }

            ExpressionSyntax expression = (ExpressionSyntax)node;

            if (GetSymbolInfo(expression).Symbol is IDiscardSymbol)
                return null;

            LValue target = EmitHeldLValue(expression, true);

            if (target == null)
                AddError($"'{expression}' is not assignable.", expression);

            return target;
        }

        private void AssignTargets(List<object> targets, Slot value, DeconstructionInfo info, SyntaxNode node)
        {
            List<Slot> parts;

            if (TryGetTupleElements(value.Type, targets.Count, out List<IFieldSymbol> elements))
            {
                parts = elements.Select(element => ReadStructField(value, value.Type, element)).ToList();
            }
            else if (CanDeconstruct(value.Type, info.Method))
            {
                parts = EmitDeconstruct(value, info.Method, node);
            }
            else
            {
                AddError($"'{value.Type}' cannot be deconstructed. Tuples, and classes and structs with a Deconstruct method, are supported.", node);
                return;
            }

            AssignParts(targets, parts, info, node);
        }

        private bool CanDeconstruct(ITypeSymbol type, IMethodSymbol method)
        {
            return method != null && (IsUserDefinedMethod(method) || IsRecordMember(method)) &&
                   (method.IsStatic || method.ReducedFrom != null || UdonTypeSystem.HasLayout(type));
        }

        /// <summary>Calls <c>Deconstruct</c>, which can be an extension method, and returns its out parameters.</summary>
        private List<Slot> EmitDeconstruct(Slot value, IMethodSymbol method, SyntaxNode node)
        {
            if (method.ReducedFrom != null)
                method = UnreduceExtension(method);

            method = SubstituteMember(method);
            List<Slot> arguments = method.Parameters.Select(parameter => EmitDefaultValueSlot(Substitute(parameter.Type))).ToList();

            if (method.IsStatic)
            {
                arguments[0] = value;
                InlineMethod(method, null, arguments, node);
                return arguments.Skip(1).ToList();
            }

            if (UdonTypeSystem.IsUserClass(value.Type))
                EmitObjectCall(method, value, arguments, node);
            else
                InlineMethod(method, value, arguments, node);

            return arguments;
        }

        private void AssignParts(List<object> targets, List<Slot> parts, DeconstructionInfo info, SyntaxNode node)
        {
            for (int i = 0; i < targets.Count && parts != null && i < parts.Count; i++)
            {
                switch (targets[i])
                {
                    case LValue target:
                        target.Set(parts[i]);
                        break;

                    case ILocalSymbol local:
                        Slot slot = DeclareLocal(local, Substitute(local.Type), local.Name);
                        Copy(ConvertTo(parts[i], slot.Type), slot);
                        BoxIfCaptured(local);
                        break;

                    case List<object> nested:
                        AssignTargets(nested, parts[i], i < info.Nested.Length ? info.Nested[i] : default, node);
                        break;
                }
            }
        }
    }
}
