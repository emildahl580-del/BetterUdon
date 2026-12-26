using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace BetterUdon.Editor
{
    /// <summary>
    /// Variables shared between a method and its lambdas.
    ///
    /// C# moves a captured variable into an object that the method and every lambda point to. The same
    /// is done here with a one element <c>object[]</c>, the box. It is created each time the variable's
    /// declaration runs, so every iteration of a loop body captures its own variable. Variables that no
    /// lambda captures stay in plain heap slots.
    /// </summary>
    internal sealed partial class BehaviourCodeGenerator
    {
        /// <summary>The type of the variable inside each box slot.</summary>
        private readonly Dictionary<Slot, ITypeSymbol> _boxedTypes = new Dictionary<Slot, ITypeSymbol>();

        /// <summary>Captured variables per method, property or field declaration.</summary>
        private readonly Dictionary<SyntaxNode, HashSet<ISymbol>> _capturedVariables =
            new Dictionary<SyntaxNode, HashSet<ISymbol>>();

        /// <summary>
        /// Moves a variable that has just been initialised into a box when a lambda captures it.
        /// </summary>
        private void BoxIfCaptured(ISymbol variable)
        {
            if (!IsCaptured(variable))
                return;

            Slot value = FindLocal(variable);

            // A lambda that initialises the variable needed the box earlier.
            if (_boxedTypes.ContainsKey(value))
                return;

            Slot box = NewSlot(_objectArrayType, "box");
            CreateObjectArray(box, 1);
            StoreStructField(box, 0, value);

            _boxedTypes[box] = value.Type;
            _scopes[_scopes.Count - 1][variable] = box;
        }

        private LValue LocalLValue(Slot local)
        {
            return _boxedTypes.TryGetValue(local, out ITypeSymbol type)
                ? new StructFieldLValue(this, local, 0, type)
                : (LValue)new SlotLValue(this, local);
        }

        private bool IsCaptured(ISymbol variable)
        {
            SyntaxNode declaration = variable.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax();
            SyntaxNode member = declaration?.AncestorsAndSelf().FirstOrDefault(node => node is MemberDeclarationSyntax);

            if (member == null)
                return false;

            if (!_capturedVariables.TryGetValue(member, out HashSet<ISymbol> captured))
            {
                captured = new HashSet<ISymbol>(SymbolEqualityComparer.Default);

                foreach (AnonymousFunctionExpressionSyntax lambda in member.DescendantNodes().OfType<AnonymousFunctionExpressionSyntax>()
                             .Where(lambda => !IsInlined(lambda)))
                    captured.UnionWith(FindFreeVariables(lambda));

                foreach (IdentifierNameSyntax name in member.DescendantNodes().OfType<IdentifierNameSyntax>())
                {
                    // A local function that is called is part of the method. One used as a value is like a lambda,
                    // and so is one that runs later or makes an enumerator, as those with 'yield' that call themselves do.
                    if (GetSymbolInfo(name).Symbol is IMethodSymbol { MethodKind: MethodKind.LocalFunction } function &&
                        (!(name.Parent is InvocationExpressionSyntax call && call.Expression == name) || MakesEnumerator(function) || function.IsAsync ||
                         IsIterator(function) && (HasYieldWithCleanup(function) || name.Ancestors().Any(node => node is LocalFunctionStatementSyntax))))
                        captured.UnionWith(FindFreeVariables(function.DeclaringSyntaxReferences[0].GetSyntax()));
                }

                _capturedVariables[member] = captured;
            }

            return captured.Contains(variable);
        }

        /// <summary>
        /// The variables a lambda uses but does not declare, including those reached through the local
        /// functions it calls.
        /// </summary>
        private List<ISymbol> FindFreeVariables(SyntaxNode lambda)
        {
            List<ISymbol> variables = new List<ISymbol>();
            HashSet<ISymbol> seen = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
            CollectFreeVariables(lambda, lambda, seen, variables);
            return variables;
        }

        private void CollectFreeVariables(SyntaxNode body, SyntaxNode lambda, HashSet<ISymbol> seen, List<ISymbol> variables)
        {
            foreach (IdentifierNameSyntax identifier in body.DescendantNodes().OfType<IdentifierNameSyntax>())
            {
                // The name in 'Spawn(count: 3)' is a parameter of Spawn, not a variable that is used here.
                if (identifier.Parent is NameColonSyntax)
                    continue;

                ISymbol symbol = GetSymbolInfo(identifier).Symbol;

                if (symbol is IMethodSymbol { MethodKind: MethodKind.LocalFunction } localFunction)
                {
                    SyntaxNode functionNode = localFunction.DeclaringSyntaxReferences[0].GetSyntax();

                    if (!lambda.Span.Contains(functionNode.Span) && seen.Add(localFunction.OriginalDefinition))
                    {
                        List<ISymbol> reached = new List<ISymbol>();
                        CollectFreeVariables(functionNode, functionNode, seen, reached);
                        variables.AddRange(reached.Where(variable => IsDeclaredOutside(variable, lambda)));
                    }

                    continue;
                }

                if ((symbol is ILocalSymbol { IsConst: false } || symbol is IParameterSymbol) &&
                    IsDeclaredOutside(symbol, lambda) && seen.Add(symbol))
                {
                    variables.Add(symbol);
                }
            }
        }

        private static bool IsDeclaredOutside(ISymbol variable, SyntaxNode node)
        {
            SyntaxReference declaration = variable.DeclaringSyntaxReferences.FirstOrDefault();
            return declaration != null &&
                   (declaration.SyntaxTree != node.SyntaxTree || !node.Span.Contains(declaration.Span));
        }

        private List<ISymbol> GetLambdaCaptures(IMethodSymbol lambda)
        {
            if (_lambdaCaptures.TryGetValue(lambda, out List<ISymbol> cached))
                return cached;

            SyntaxNode node = lambda.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax();
            List<ISymbol> captures = node is AnonymousFunctionExpressionSyntax || node is LocalFunctionStatementSyntax
                ? FindFreeVariables(node)
                : new List<ISymbol>();

            _lambdaCaptures[lambda] = captures;
            return captures;
        }

        /// <summary>The boxes a lambda needs, stored next to its delegate entry.</summary>
        private Slot CreateLambdaClosure(IMethodSymbol method, SyntaxNode node)
        {
            List<ISymbol> captures = GetLambdaCaptures(method);

            if (captures.Count == 0)
                return null;

            Slot closure = NewSlot(_objectArrayType, "closure");
            CreateObjectArray(closure, captures.Count);

            for (int i = 0; i < captures.Count; i++)
            {
                Slot box = FindLocal(captures[i]);

                if (box == null || !_boxedTypes.ContainsKey(box))
                {
                    AddError($"Unable to capture '{captures[i].Name}' in a lambda.", node);
                    continue;
                }

                StoreStructField(closure, i, box);
            }

            return closure;
        }

        /// <summary>Makes the captured variables visible while the lambda body is inlined.</summary>
        private Slots.Scope PushCapturedScope(IMethodSymbol method, Slot closure)
        {
            Slots.Scope scope = PushScope();
            List<ISymbol> captures = GetLambdaCaptures(method);

            for (int i = 0; i < captures.Count; i++)
            {
                ITypeSymbol type = captures[i] is ILocalSymbol local ? local.Type : ((IParameterSymbol)captures[i]).Type;
                Slot box = NewSlot(_objectArrayType, "box");
                PushObjectArrayIndex(closure, i, box);
                _boxedTypes[box] = Substitute(type);
                scope.Values[captures[i]] = box;
            }

            return scope;
        }
    }
}
