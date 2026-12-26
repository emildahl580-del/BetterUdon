using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace BetterUdon.Editor
{
    /// <summary>
    /// Finds every constructed generic class of the project, such as <c>Box&lt;int&gt;</c>.
    ///
    /// A behaviour can receive an object that only another behaviour creates, so virtual calls have to know
    /// the classes of all scripts. The types that the scripts name are the start. Generic code can name
    /// <c>Box&lt;T&gt;</c>, so its type parameters are replaced by every set of arguments it is used with, until
    /// nothing new turns up.
    /// </summary>
    internal sealed partial class BehaviourCodeGenerator
    {
        /// <summary>Generic code can create ever longer types, which would never end.</summary>
        private const int MaxConstructedSymbols = 2000;

        private static readonly ConditionalWeakTable<Compilation, List<INamedTypeSymbol>> _constructedClasses =
            new ConditionalWeakTable<Compilation, List<INamedTypeSymbol>>();

        private List<INamedTypeSymbol> GetConstructedClasses()
        {
            if (!GetProjectClasses().Any(IsInsideGeneric))
                return new List<INamedTypeSymbol>();

            return _constructedClasses.GetValue(_model.Compilation, FindConstructedClasses);
        }

        private static List<INamedTypeSymbol> FindConstructedClasses(Compilation compilation)
        {
            HashSet<ISymbol> found = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
            Dictionary<ISymbol, List<ISymbol>> mentionedIn = new Dictionary<ISymbol, List<ISymbol>>(SymbolEqualityComparer.Default);
            Queue<ISymbol> closed = new Queue<ISymbol>();

            void Add(ISymbol symbol)
            {
                if (found.Count >= MaxConstructedSymbols || !found.Add(symbol))
                    return;

                List<ITypeParameterSymbol> parameters = new List<ITypeParameterSymbol>();
                CollectTypeParameters(symbol, parameters);

                if (parameters.Count == 0)
                {
                    closed.Enqueue(symbol);
                    return;
                }

                foreach (ISymbol owner in parameters.Select(p => p.ContainingSymbol).Distinct(SymbolEqualityComparer.Default))
                {
                    if (!mentionedIn.TryGetValue(owner, out List<ISymbol> mentions))
                        mentionedIn.Add(owner, mentions = new List<ISymbol>());

                    mentions.Add(symbol);
                }
            }

            foreach (SyntaxTree tree in compilation.SyntaxTrees)
            {
                SemanticModel model = compilation.GetSemanticModel(tree);

                foreach (SyntaxNode node in tree.GetRoot().DescendantNodes())
                {
                    if (node is SimpleNameSyntax || node is ImplicitObjectCreationExpressionSyntax)
                        AddMentions(model.GetSymbolInfo(node).Symbol, Add);
                }
            }

            // Mentions can still grow while this runs, so every closed symbol is applied until nothing changes.
            List<ISymbol> applied = new List<ISymbol>();
            int before;

            do
            {
                before = found.Count;

                while (closed.Count > 0)
                    applied.Add(closed.Dequeue());

                foreach (ISymbol symbol in applied.ToList())
                {
                    if (!mentionedIn.TryGetValue(symbol.OriginalDefinition, out List<ISymbol> mentions))
                        continue;

                    foreach (ISymbol mention in mentions.ToList())
                        AddMentions(Construct(compilation, mention, symbol), Add);
                }
            }
            while (found.Count > before);

            return found.OfType<INamedTypeSymbol>()
                .Where(type => !type.IsAbstract && UdonTypeSystem.IsUserClass(type) && IsClosed(type))
                .ToList();
        }

        /// <summary>Reports the generic types and methods that a symbol consists of.</summary>
        private static void AddMentions(ISymbol symbol, System.Action<ISymbol> add)
        {
            switch (symbol)
            {
                case IArrayTypeSymbol array:
                    AddMentions(array.ElementType, add);
                    break;

                case INamedTypeSymbol { IsGenericType: true, IsUnboundGenericType: false } type:
                    foreach (ITypeSymbol argument in type.TypeArguments)
                        AddMentions(argument, add);

                    if (type.DeclaringSyntaxReferences.Length > 0)
                    {
                        add(type);
                        AddMentions(type.BaseType, add);
                    }

                    break;

                case IMethodSymbol method:
                    if (method.ReducedFrom != null)
                        method = UnreduceExtension(method);

                    foreach (ITypeSymbol argument in method.TypeArguments)
                        AddMentions(argument, add);

                    if (method.IsGenericMethod && method.DeclaringSyntaxReferences.Length > 0)
                        add(method);

                    AddMentions(method.ContainingType, add);
                    break;

                case IFieldSymbol _:
                case IPropertySymbol _:
                case IEventSymbol _:
                    AddMentions(symbol.ContainingType, add);
                    break;
            }
        }

        private static void CollectTypeParameters(ISymbol symbol, List<ITypeParameterSymbol> parameters)
        {
            switch (symbol)
            {
                case ITypeParameterSymbol parameter:
                    parameters.Add(parameter);
                    break;

                case IArrayTypeSymbol array:
                    CollectTypeParameters(array.ElementType, parameters);
                    break;

                case INamedTypeSymbol type:
                    foreach (ITypeSymbol argument in type.TypeArguments)
                        CollectTypeParameters(argument, parameters);
                    break;

                case IMethodSymbol method:
                    foreach (ITypeSymbol argument in method.TypeArguments)
                        CollectTypeParameters(argument, parameters);
                    break;
            }
        }

        private static bool IsClosed(ISymbol symbol)
        {
            List<ITypeParameterSymbol> parameters = new List<ITypeParameterSymbol>();
            CollectTypeParameters(symbol, parameters);
            return parameters.Count == 0;
        }

        /// <summary>Replaces the type parameters that <paramref name="owner"/> has arguments for.</summary>
        private static ISymbol Construct(Compilation compilation, ISymbol symbol, ISymbol owner)
        {
            switch (symbol)
            {
                case ITypeParameterSymbol parameter:
                    if (!SymbolEqualityComparer.Default.Equals(parameter.ContainingSymbol, owner.OriginalDefinition))
                        return parameter;

                    return owner is IMethodSymbol ownerMethod
                        ? ownerMethod.TypeArguments[parameter.Ordinal]
                        : ((INamedTypeSymbol)owner).TypeArguments[parameter.Ordinal];

                case IArrayTypeSymbol array:
                    return compilation.CreateArrayTypeSymbol((ITypeSymbol)Construct(compilation, array.ElementType, owner), array.Rank);

                case INamedTypeSymbol type when type.TypeArguments.Length > 0 && !type.IsTupleType:
                    return type.ConstructedFrom.Construct(ConstructAll(compilation, type.TypeArguments, owner));

                case IMethodSymbol method when method.TypeArguments.Length > 0:
                    return method.ConstructedFrom.Construct(ConstructAll(compilation, method.TypeArguments, owner));

                default:
                    return symbol;
            }
        }

        private static ITypeSymbol[] ConstructAll(Compilation compilation, IEnumerable<ITypeSymbol> arguments, ISymbol owner)
        {
            return arguments.Select(argument => (ITypeSymbol)Construct(compilation, argument, owner)).ToArray();
        }
    }
}
