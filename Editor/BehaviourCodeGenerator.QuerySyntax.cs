using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace BetterUdon.Editor
{
    /// <summary>
    /// <c>from enemy in enemies where enemy.IsAlive orderby enemy.Health select enemy.Name</c>.
    ///
    /// The variables of a query, such as <c>enemy</c>, are locals inside its loop. Clauses that need all
    /// values first, such as <c>orderby</c>, store the variables of every step in arrays.
    /// </summary>
    internal sealed partial class BehaviourCodeGenerator
    {
        /// <summary>The clauses so far.</summary>
        private sealed class QuerySteps
        {
            /// <summary>Emits the loops, and calls the argument where all variables have their values.</summary>
            public Action<Action> Each;
            public readonly List<(ISymbol symbol, ITypeSymbol type)> Variables = new List<(ISymbol, ITypeSymbol)>();
        }

        private Query BuildQueryExpression(QueryExpressionSyntax syntax)
        {
            QuerySteps steps = new QuerySteps { Each = emit => emit() };
            AddFrom(steps, syntax.FromClause, BuildQuery(syntax.FromClause.Expression));
            return BuildQueryBody(steps, syntax.Body);
        }

        private Query BuildQueryBody(QuerySteps steps, QueryBodySyntax syntax)
        {
            foreach (QueryClauseSyntax clause in syntax.Clauses)
                AddClause(steps, clause);

            Query result = BuildQueryResult(steps, syntax.SelectOrGroup);

            if (syntax.Continuation == null)
                return result;

            // 'group ... into g' starts again with g as the only variable.
            QuerySteps next = new QuerySteps();
            ISymbol variable = GetDeclaredSymbol(syntax.Continuation);
            next.Variables.Add((variable, result.ElementType));
            next.Each = emit => result.Each(item => WithVariable(variable, item, emit));
            return BuildQueryBody(next, syntax.Continuation.Body);
        }

        private Query BuildQueryResult(QuerySteps steps, SelectOrGroupClauseSyntax syntax)
        {
            if (syntax is SelectClauseSyntax select)
            {
                return new Query
                {
                    ElementType = GetType(select.Expression),
                    Each = body => steps.Each(() => body(EmitExpression(select.Expression))),
                };
            }

            GroupClauseSyntax group = (GroupClauseSyntax)syntax;

            return GroupsOf(GetType(group.ByExpression), GetType(group.GroupExpression), group, add => steps.Each(() =>
                add(EmitExpression(group.ByExpression), () => EmitExpression(group.GroupExpression))));
        }

        private void AddClause(QuerySteps steps, QueryClauseSyntax syntax)
        {
            Action<Action> previous = steps.Each;

            switch (syntax)
            {
                case FromClauseSyntax from:
                    // The collection can depend on the variables, so it is evaluated in each step.
                    AddFrom(steps, from, null);
                    break;

                case WhereClauseSyntax where:
                    steps.Each = emit => previous(() => EmitWhen(EmitCondition(where.Condition), emit));
                    break;

                case LetClauseSyntax let:
                {
                    ISymbol variable = GetDeclaredSymbol(let);
                    steps.Variables.Add((variable, GetType(let.Expression)));
                    steps.Each = emit => previous(() => WithVariable(variable, EmitExpression(let.Expression), emit));
                    break;
                }

                case OrderByClauseSyntax orderBy:
                    AddOrderBy(steps, orderBy);
                    break;

                case JoinClauseSyntax join:
                    AddJoin(steps, join);
                    break;

                default:
                    AddError($"'{syntax}' is not supported in a query.", syntax);
                    break;
            }
        }

        private void WithVariable(ISymbol variable, Slot value, Action emit)
        {
            using (PushScope())
            {
                Copy(value, DeclareLocal(variable, value.Type, variable.Name));
                emit();
            }
        }

        private void AddFrom(QuerySteps steps, FromClauseSyntax syntax, Query source)
        {
            Action<Action> previous = steps.Each;
            ISymbol variable = GetDeclaredSymbol(syntax);
            ITypeSymbol type = syntax.Type == null ? null : Substitute(GetTypeInfo(syntax.Type).Type);

            // 'from Transform child in transform'
            Slot Convert(Slot item) => type == null ? item : CastItem(item, type);

            type ??= source?.ElementType ?? GetQueryElementType(syntax);
            steps.Variables.Add((variable, type));
            steps.Each = emit => previous(() =>
                (source ?? BuildQuery(syntax.Expression)).Each(item => WithVariable(variable, Convert(item), emit)));
        }

        /// <summary>The type of the values that a clause loops over.</summary>
        private ITypeSymbol GetQueryElementType(FromClauseSyntax syntax)
        {
            ITypeSymbol type = GetType(syntax.Expression);

            if (type is IArrayTypeSymbol array)
                return array.ElementType;

            return Substitute(new[] { type }.Concat(type.AllInterfaces).OfType<INamedTypeSymbol>()
                .FirstOrDefault(candidate => candidate.ConstructedFrom.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T)
                ?.TypeArguments[0] ?? _objectType);
        }

        private void AddOrderBy(QuerySteps steps, OrderByClauseSyntax syntax)
        {
            Action<Action> previous = steps.Each;
            List<(ISymbol symbol, ITypeSymbol type)> variables = steps.Variables.ToList();

            steps.Each = emit =>
            {
                // One list per variable and per key, with an item for each step.
                List<Slot> values = variables.Select(variable => CreateList(variable.type, IntConstant(0))).ToList();
                List<ITypeSymbol> keyTypes = syntax.Orderings.Select(ordering => GetType(ordering.Expression)).ToList();
                List<Slot> keys = keyTypes.Select(type => CreateList(type, IntConstant(0))).ToList();

                previous(() =>
                {
                    for (int i = 0; i < variables.Count; i++)
                        EmitSequencePush(values[i], variables[i].type, LocalLValue(FindLocal(variables[i].symbol)).Get(true), syntax);

                    for (int i = 0; i < keys.Count; i++)
                        EmitSequencePush(keys[i], keyTypes[i], EmitExpression(syntax.Orderings[i].Expression), syntax);
                });

                Slot count = ListCount(keys[0]);
                List<Sequence> sortKeys = keys.Select((list, i) => new Sequence { Items = ListItems(list), ElementType = keyTypes[i] }).ToList();
                List<SortKey> orderings = syntax.Orderings
                    .Select(ordering => new SortKey { Descending = ordering.IsKind(SyntaxKind.DescendingOrdering) }).ToList();
                Sequence order = EmitOrder(sortKeys, orderings, count, syntax);

                EmitCountedLoop(count, syntax, index =>
                {
                    Slot position = ItemAt(order, index).Get(false);

                    using (PushScope())
                    {
                        for (int i = 0; i < variables.Count; i++)
                            Copy(ListElementGet(values[i], variables[i].type, position),
                                DeclareLocal(variables[i].symbol, variables[i].type, variables[i].symbol.Name));

                        emit();
                    }
                });
            };
        }

        private void AddJoin(QuerySteps steps, JoinClauseSyntax syntax)
        {
            Action<Action> previous = steps.Each;
            Query inner = BuildQuery(syntax.InExpression);
            ISymbol variable = GetDeclaredSymbol(syntax);
            ISymbol group = syntax.Into == null ? null : GetDeclaredSymbol(syntax.Into);
            ITypeSymbol type = inner.ElementType;
            ITypeSymbol keyType = GetType(syntax.LeftExpression);
            ITypeSymbol innerKeyType = GetType(syntax.RightExpression);

            if (syntax.Type != null)
                AddError("A type in 'join' is not supported.", syntax);

            steps.Variables.Add(group == null ? (variable, type) : (group, MakeListType(type)));

            steps.Each = emit =>
            {
                Sequence items = Collect(inner, syntax);
                Sequence keys = CreateSequence(innerKeyType, items.Count);
                EmitCountedLoop(items.Count, syntax, index => WithVariable(variable, ItemAt(items, index).Get(true),
                    () => ItemAt(keys, index).Set(EmitExpression(syntax.RightExpression))));

                previous(() =>
                {
                    Slot key = CopyToTemporary(EmitExpression(syntax.LeftExpression));
                    Slot matches = group == null ? null : Rebox(CreateList(type, IntConstant(0)), MakeListType(type));

                    EmitMatches(items, keys, key, keyType, syntax, match =>
                    {
                        if (group == null)
                            WithVariable(variable, match, emit);
                        else
                            EmitSequencePush(matches, type, match, syntax);
                    });

                    if (group != null)
                        WithVariable(group, matches, emit);
                });
            };
        }
    }
}
