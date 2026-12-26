using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace BetterUdon.Editor
{
    /// <summary>
    /// Values that C# produces one at a time while something loops over them: LINQ queries, iterator methods,
    /// and methods and properties that return one of those.
    ///
    /// Udon has no objects that could remember how far such a loop has got. A query therefore only exists
    /// while compiling: the code that uses the values is placed inside the loop that produces them. That is
    /// also why a query cannot be stored in a field, unlike the list that <c>ToList()</c> makes of it.
    /// </summary>
    internal sealed partial class BehaviourCodeGenerator
    {
        private sealed class Query
        {
            public ITypeSymbol ElementType;

            /// <summary>Emits the loop, and calls the argument once to emit what happens with each value.</summary>
            public Action<Action<Slot>> Each;

            /// <summary>Leaving the loop early has to run a <c>finally</c> block of the method that gives the values.</summary>
            public bool NeedsDispose;

            /// <summary>The number of values, when it is known without a loop.</summary>
            public Func<Slot> Count;

            /// <summary>For <c>OrderBy</c>: the values before sorting and what they are sorted by.</summary>
            public Query Unsorted;
            public List<SortKey> Keys;
        }

        /// <summary>Whose code is being compiled: the object that <c>this</c> stands for and the type arguments.</summary>
        private sealed class Frame
        {
            public Slot This;
            public bool ThisIsStruct;
            public Slot RemoteReceiver;
            public ITypeSymbol RemoteType;
            public List<Dictionary<ITypeParameterSymbol, ITypeSymbol>> TypeParameters;
            public List<IMethodSymbol> Methods;
        }

        /// <summary>The queries that local variables stand for.</summary>
        private readonly Dictionary<ISymbol, Query> _queryVariables = new Dictionary<ISymbol, Query>(SymbolEqualityComparer.Default);

        private const int MaxQueryNesting = 16;

        #region Recognising queries

        /// <summary>True for an expression whose values are only produced while something loops over them.</summary>
        private bool IsQuery(ExpressionSyntax expression, int depth = 0)
        {
            expression = Unwrap(expression);

            switch (expression)
            {
                case InvocationExpressionSyntax _:
                case IdentifierNameSyntax _:
                case MemberAccessExpressionSyntax _:
                case CastExpressionSyntax _:
                    break;

                case QueryExpressionSyntax _:
                    return true;

                default:
                    return false;
            }

            if (depth > MaxQueryNesting || !IsEnumerableInterface(GetTypeInfo(expression).Type))
                return false;

            if (expression is CastExpressionSyntax cast)
                return IsQuery(cast.Expression, depth);

            switch (GetSymbolInfo(expression).Symbol)
            {
                case IMethodSymbol method:
                    return IsLinq(method) || IsQueryMethod(method, depth);
                case IPropertySymbol property:
                    return IsQueryMethod(property.GetMethod, depth);
                case ILocalSymbol local:
                    return _queryVariables.ContainsKey(local);
                default:
                    return false;
            }
        }

        private static bool IsLinq(IMethodSymbol method) =>
            method?.ContainingType?.ToDisplayString() == "System.Linq.Enumerable";

        private static bool IsEnumerableInterface(ITypeSymbol type)
        {
            switch ((type as INamedTypeSymbol)?.ConstructedFrom.ToDisplayString())
            {
                case "System.Collections.Generic.IEnumerable<T>":
                case "System.Linq.IOrderedEnumerable<TElement>":
                case "System.Collections.Generic.IEnumerator<T>":
                case "System.Collections.IEnumerable":
                case "System.Collections.IEnumerator":
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>A method with <c>yield</c>, or one that only returns a query.</summary>
        private bool IsQueryMethod(IMethodSymbol method, int depth = 0)
        {
            if (method == null || method.DeclaringSyntaxReferences.Length == 0 || !IsEnumerableInterface(method.ReturnType) ||
                IsPolymorphic(method) && !method.ContainingType.IsSealed)
                return false;

            return IsIterator(method) || GetOnlyResult(method) is ExpressionSyntax result && IsQuery(result, depth + 1);
        }

        private static bool IsIterator(IMethodSymbol method) => FindYields(method).Count > 0;

        private static List<YieldStatementSyntax> FindYields(IMethodSymbol method)
        {
            SyntaxNode declaration = method.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax();

            return declaration == null
                ? new List<YieldStatementSyntax>()
                : declaration.DescendantNodes(node => node == declaration || !(node is LocalFunctionStatementSyntax))
                    .OfType<YieldStatementSyntax>().ToList();
        }

        /// <summary>The value of a method that does nothing but return it.</summary>
        private static ExpressionSyntax GetOnlyResult(IMethodSymbol method)
        {
            switch (method.DeclaringSyntaxReferences[0].GetSyntax())
            {
                case BaseMethodDeclarationSyntax declaration:
                    return declaration.ExpressionBody?.Expression ?? GetOnlyResult(declaration.Body);
                case LocalFunctionStatementSyntax function:
                    return function.ExpressionBody?.Expression ?? GetOnlyResult(function.Body);
                case AccessorDeclarationSyntax accessor:
                    return accessor.ExpressionBody?.Expression ?? GetOnlyResult(accessor.Body);
                case ArrowExpressionClauseSyntax arrow:
                    return arrow.Expression;
                default:
                    return null;
            }
        }

        private static ExpressionSyntax GetOnlyResult(BlockSyntax body) =>
            body?.Statements.Count == 1 ? (body.Statements[0] as ReturnStatementSyntax)?.Expression : null;

        #endregion

        #region Queries as values

        /// <summary>A query where a value is needed. That only works when the value is used up at once.</summary>
        private Slot EmitQueryValue(ExpressionSyntax expression)
        {
            Query query = BuildQuery(expression);
            Slot list = Rebox(EmitToList(query, query.ElementType, expression), MakeListType(query.ElementType));

            if (!IsUsedAtOnce(expression))
                AddError($"'{expression}' is a query, which can only be used by a 'foreach', by LINQ or as the value of a new variable. " +
                         "Add .ToList() or .ToArray() to use its values.", expression);

            return list;
        }

        /// <summary>True for an argument of a .NET method, such as <c>list.AddRange(query)</c>.</summary>
        private bool IsUsedAtOnce(ExpressionSyntax expression)
        {
            SyntaxNode node = expression;

            while (node.Parent is ParenthesizedExpressionSyntax)
                node = node.Parent;

            return node.Parent is ArgumentSyntax argument && GetSymbolInfo(argument.Parent.Parent).Symbol is IMethodSymbol method &&
                   method.DeclaringSyntaxReferences.Length == 0 && method.MethodKind != MethodKind.DelegateInvoke;
        }

        /// <summary><c>var alive = enemies.Where(...)</c> names the query. It runs each time the variable is used.</summary>
        private bool TryDeclareQuery(ILocalSymbol local, ExpressionSyntax value, SyntaxNode node)
        {
            if (value == null || IsEnumerator(GetType(value)) || !IsQuery(value))
                return false;

            if (IsAssignedLater(local, node))
                AddError($"'{local.Name}' is a query that is replaced later, which is not supported. Use a List<T> and .ToList().", node);
            else if (IsCaptured(local))
                AddError($"'{local.Name}' is a query that is used in a lambda, which is not supported. Use a List<T> and .ToList().", node);

            _queryVariables[local] = BuildQuery(value);
            return true;
        }

        private bool IsAssignedLater(ILocalSymbol local, SyntaxNode declaration)
        {
            SyntaxNode member = declaration.Ancestors().FirstOrDefault(node => node is MemberDeclarationSyntax) ?? declaration.Parent;

            return member.DescendantNodes().OfType<IdentifierNameSyntax>().Any(name =>
                name.Identifier.ValueText == local.Name &&
                (name.Parent is AssignmentExpressionSyntax assignment && assignment.Left == name ||
                 name.Parent is ArgumentSyntax argument && !argument.RefKindKeyword.IsKind(SyntaxKind.None)) &&
                SymbolEqualityComparer.Default.Equals(GetSymbolInfo(name).Symbol, local));
        }

        private ITypeSymbol MakeListType(ITypeSymbol elementType) =>
            _model.Compilation.GetTypeByMetadataName("System.Collections.Generic.List`1").Construct(elementType);

        private void EmitForEachQuery(CommonForEachStatementSyntax node, Query query)
        {
            string endLabel = NewLabel("queryEnd");
            int cleanups = _cleanups.Count;

            using (PushScope())
            {
                Action<Slot> bindElement = DeclareLoopVariable(node);
                _disposesQuery = query.NeedsDispose;

                query.Each(item =>
                {
                    string nextLabel = NewLabel("queryNext");
                    bindElement(item);
                    PushLoop(endLabel, nextLabel);
                    _loops.Peek().BreakCleanups = cleanups;
                    EmitStatement(node.Statement);
                    _loops.Pop();
                    _asm.MarkLabel(nextLabel);
                });
            }

            _asm.MarkLabel(endLabel);
        }

        #endregion

        #region Sources

        /// <summary>
        /// Evaluates what C# evaluates when the query is created, such as the collection and the number for
        /// <c>Take</c>. The loop comes later.
        /// </summary>
        private Query BuildQuery(ExpressionSyntax expression)
        {
            expression = Unwrap(expression);

            if (IsQuery(expression))
            {
                switch (expression)
                {
                    case CastExpressionSyntax cast:
                        return BuildQuery(cast.Expression);
                    case QueryExpressionSyntax syntax:
                        return BuildQueryExpression(syntax);
                }

                switch (GetSymbolInfo(expression).Symbol)
                {
                    case ILocalSymbol local:
                        return _queryVariables[local];
                    case IMethodSymbol method when IsLinq(method):
                        return BuildLinq(method, (InvocationExpressionSyntax)expression);
                    case IMethodSymbol method:
                        return BuildMethodQuery(method, expression);
                    case IPropertySymbol property:
                        return BuildMethodQuery(property.GetMethod, expression);
                }
            }

            return QueryOf(EmitExpression(expression), GetType(expression), expression);
        }

        /// <summary>The values of a collection, in the order of <c>foreach</c>.</summary>
        private Query QueryOf(Slot collection, ITypeSymbol type, SyntaxNode node)
        {
            type = Substitute(type);
            Slot source = CopyToTemporary(collection);

            // Enum.GetValues returns an 'Array' whose real type is known.
            if (type?.SpecialType == SpecialType.System_Array && collection.Type is IArrayTypeSymbol)
                type = collection.Type;

            if (type?.SpecialType == SpecialType.System_String)
            {
                ITypeSymbol charType = Special(SpecialType.System_Char);
                return QueryOf(() => new Sequence { Items = EmitToCharArray(source), ElementType = charType }, charType, node);
            }

            if (IsMultidimensional(type))
            {
                ITypeSymbol itemType = ((IArrayTypeSymbol)type).ElementType;
                return QueryOf(() => new Sequence { Items = GridItems(source), ElementType = itemType }, itemType, node);
            }

            if (TryGetStackElementType(type, out ITypeSymbol elementType))
            {
                return new Query
                {
                    ElementType = elementType,
                    Count = () => ListCount(source),
                    Each = body =>
                    {
                        Slot last = Calculate(ListCount(source), "op_Subtraction", IntConstant(1), node);
                        EmitCountedLoop(ListCount(source), node,
                            index => body(ListElementGet(source, elementType, Calculate(last, "op_Subtraction", index, node))));
                    },
                };
            }

            if (TryGetDictionaryTypes(type, out ITypeSymbol keyType, out ITypeSymbol valueType))
            {
                INamedTypeSymbol pairType = MakePairType(keyType, valueType);

                return new Query
                {
                    ElementType = pairType,
                    Count = () => DictionaryCount(source),
                    Each = body =>
                    {
                        Sequence keys = new Sequence { Items = DictionaryKeys(source), ElementType = keyType };
                        Sequence values = new Sequence { Items = DictionaryValues(source), ElementType = valueType };
                        EmitCountedLoop(DictionaryCount(source), node,
                            index => body(CreatePair(ItemAt(keys, index).Get(true), ItemAt(values, index).Get(true), pairType)));
                    },
                };
            }

            if (TryGetItemType(type, out elementType))
            {
                return QueryOf(() =>
                {
                    TryGetSequence(source, type, out Sequence sequence);
                    return sequence;
                }, elementType, node);
            }

            if (type != null && GetFullName(type) == "UnityEngine.Transform")
                return ChildrenOf(source, type, node);

            if (FindExternItems(type) is IMethodSymbol getItem && !UdonTypeSystem.HasLayout(type))
                return ExternItemsOf(source, type, getItem, node);

            if (UdonTypeSystem.HasLayout(type) && FindEnumerator(type) is IMethodSymbol getEnumerator)
                return BuildMethodQuery(getEnumerator, source, new List<Slot>(), node);

            AddError($"'{type?.ToDisplayString()}' is not a collection that BetterUdon can loop over.", node);
            return new Query { ElementType = _objectType, Each = body => { } };
        }

        private Query QueryOf(Func<Sequence> getSequence, ITypeSymbol elementType, SyntaxNode node)
        {
            Slot GetCount(Sequence sequence) => sequence.Count ?? ArrayLength(sequence.Items);

            return new Query
            {
                ElementType = elementType,
                Count = () => GetCount(getSequence()),
                Each = body =>
                {
                    Sequence sequence = getSequence();
                    EmitCountedLoop(GetCount(sequence), node, index => body(ItemAt(sequence, index).Get(true)));
                },
            };
        }

        /// <summary>What reads one item of a .NET collection such as <c>MatchCollection</c> or <c>Array</c>.</summary>
        private static IMethodSymbol FindExternItems(ITypeSymbol type)
        {
            if (type?.SpecialType == SpecialType.System_Array)
                return type.GetMembers("GetValue").OfType<IMethodSymbol>().First(method => IsInt(method));

            return type != null && type.GetMembers("Count").OfType<IPropertySymbol>().Any() &&
                   type.AllInterfaces.Any(candidate => candidate.SpecialType == SpecialType.System_Collections_IEnumerable)
                ? type.GetMembers().OfType<IPropertySymbol>().FirstOrDefault(property => property.IsIndexer && IsInt(property.GetMethod))?.GetMethod
                : null;

            bool IsInt(IMethodSymbol method) =>
                method?.Parameters.Length == 1 && method.Parameters[0].Type.SpecialType == SpecialType.System_Int32;
        }

        private Query ExternItemsOf(Slot source, ITypeSymbol type, IMethodSymbol getItem, SyntaxNode node)
        {
            Slot GetCount() => ReadExternMember(source,
                UdonExternSignatures.PropertyGet(type.GetMembers().OfType<IPropertySymbol>().First(member => member.Name == "Count" || member.Name == "Length")),
                _intType, node);

            return new Query
            {
                ElementType = getItem.ReturnType,
                Count = GetCount,
                Each = body => EmitCountedLoop(GetCount(), node, index => body(CallExtern(getItem, source, index))),
            };
        }

        /// <summary>Calls a function of Udon with the object, if there is one, and the arguments.</summary>
        private Slot CallExtern(IMethodSymbol method, params Slot[] arguments)
        {
            foreach (Slot argument in arguments)
                _asm.Push(argument);

            Slot result = method.ReturnsVoid ? null : NewSlot(method.ReturnType, "called");

            if (result != null)
                _asm.Push(result);

            Extern(UdonExternSignatures.Method(method), $"call to '{method.Name}'",
                method.MethodKind == MethodKind.PropertySet && !method.IsStatic ? ChangedReceiver(arguments[0]) : null);
            return result;
        }

        private Query ChildrenOf(Slot transform, ITypeSymbol type, SyntaxNode node)
        {
            Slot GetChildCount()
            {
                Slot count = NewSlot(_intType, "childCount");
                _asm.Push(transform);
                _asm.Push(count);
                Extern("UnityEngineTransform.__get_childCount__SystemInt32", "children");
                return count;
            }

            return new Query
            {
                ElementType = type,
                Each = body =>
                {
                    // Unity looks at the number of children again before each step.
                    Slot index = CopyToTemporary(IntConstant(0));
                    string loopLabel = NewLabel("childLoop");
                    string endLabel = NewLabel("childEnd");

                    _asm.MarkLabel(loopLabel);
                    _asm.JumpIfFalse(IsLess(index, GetChildCount(), node), endLabel);
                    Slot child = NewSlot(type, "child");
                    _asm.Push(transform);
                    _asm.Push(index);
                    _asm.Push(child);
                    Extern("UnityEngineTransform.__GetChild__SystemInt32__UnityEngineTransform", "children");
                    body(child);
                    Copy(Calculate(index, "op_Addition", IntConstant(1), node), index);
                    _asm.Jump(loopLabel);
                    _asm.MarkLabel(endLabel);
                },
            };
        }

        /// <summary><c>GetEnumerator()</c> of the project's own collections.</summary>
        private static IMethodSymbol FindEnumerator(ITypeSymbol type)
        {
            for (; type != null; type = type.BaseType)
            {
                IMethodSymbol method = type.GetMembers("GetEnumerator").OfType<IMethodSymbol>()
                    .FirstOrDefault(candidate => candidate.Parameters.Length == 0 && candidate.DeclaringSyntaxReferences.Length > 0);

                if (method != null)
                    return method;
            }

            return null;
        }

        #endregion

        #region Methods that return a query

        private Query BuildMethodQuery(IMethodSymbol method, ExpressionSyntax expression)
        {
            InvocationExpressionSyntax invocation = expression as InvocationExpressionSyntax;
            ExpressionSyntax target = invocation?.Expression ?? expression;
            ExpressionSyntax receiverSyntax = (target as MemberAccessExpressionSyntax)?.Expression;
            Slot receiver = null;

            if (target is MemberBindingExpressionSyntax)
                receiver = _conditionalReceiver;
            else if (receiverSyntax != null && !method.IsStatic && !IsBehaviourReceiver(receiverSyntax) && !(receiverSyntax is ThisExpressionSyntax))
                receiver = EmitExpression(receiverSyntax);

            receiver = receiver == null ? null : CopyToTemporary(receiver);
            List<Slot> arguments = invocation == null
                ? new List<Slot>()
                : EmitConstructorArguments(method, invocation.ArgumentList, invocation, out _);

            if (method.ReducedFrom != null)
            {
                method = UnreduceExtension(method);
                arguments.Insert(0, receiver);
                receiver = null;
            }

            return BuildMethodQuery(method, receiver, arguments, expression);
        }

        /// <param name="receiver">The object that the method belongs to. Null for the one whose code is being compiled.</param>
        private Query BuildMethodQuery(IMethodSymbol method, Slot receiver, List<Slot> arguments, SyntaxNode node)
        {
            // A method that loops over itself needs new variables each time, which only an enumerator object has.
            bool isRecursive = _methodsInProgress.Contains(method);

            if (isRecursive && !IsIterator(method))
            {
                AddError($"'{method.Name}' loops over itself without 'yield', so it never ends.", node);
                return new Query { ElementType = _objectType, Each = body => { } };
            }

            if (method.IsStatic)
                RunStaticConstructor(method.ContainingType);

            // The parameters keep the values from now, also when the loop runs later or more than once.
            Dictionary<ISymbol, Slot> variables = new Dictionary<ISymbol, Slot>(SymbolEqualityComparer.Default);
            Frame outside = GetFrame();
            PushTypeParameterMap(method);
            _methodsInProgress.Add(method);

            if (receiver != null)
            {
                ITypeSymbol type = Substitute(method.ContainingType);
                bool isObject = UdonTypeSystem.HasLayout(type);
                _thisSlot = isObject ? Rebox(receiver, type) : receiver;
                _thisIsStruct = isObject;
                _remoteReceiver = isObject ? null : receiver;
                _remoteType = isObject ? null : method.ContainingType;
            }
            else if (method.IsStatic)
            {
                _thisIsStruct = false;
            }

            Frame inside = GetFrame();
            Query result;

            using (Slots.Scope scope = PushScope())
            {
                for (int i = 0; i < method.Parameters.Length; i++)
                {
                    IParameterSymbol parameter = method.OriginalDefinition.Parameters[i];
                    Slot slot = DeclareLocal(parameter, Substitute(method.Parameters[i].Type), parameter.Name);
                    Copy(ConvertTo(arguments[i], slot.Type), slot);
                    BoxIfCaptured(parameter);
                }

                if (isRecursive || HasYieldWithCleanup(method))
                {
                    result = BuildEnumeratorQuery(method, node);
                }
                else if (IsIterator(method))
                {
                    result = BuildIterator(method, node);
                }
                else if (GetOnlyResult(method) is ExpressionSyntax value)
                {
                    // 'GetEnumerator() => items.GetEnumerator()'
                    if (method.Name == "GetEnumerator" && Unwrap(value) is InvocationExpressionSyntax
                        { Expression: MemberAccessExpressionSyntax { Name: { Identifier: { ValueText: "GetEnumerator" } } } access })
                        value = access.Expression;

                    result = BuildQuery(value);
                }
                else
                {
                    AddError($"'{method.Name}' can only be looped over when it uses 'yield' or only returns the values of a collection.", node);
                    result = new Query { ElementType = _objectType, Each = body => { } };
                }

                foreach (KeyValuePair<ISymbol, Slot> variable in scope.Values)
                    variables[variable.Key] = variable.Value;
            }

            SetFrame(outside);

            return new Query
            {
                ElementType = result.ElementType,
                NeedsDispose = result.NeedsDispose,
                Each = body =>
                {
                    Frame user = GetFrame();
                    SetFrame(inside);

                    using (Slots.Scope scope = PushScope())
                    {
                        foreach (KeyValuePair<ISymbol, Slot> variable in variables)
                            scope.Values[variable.Key] = variable.Value;

                        result.Each(item =>
                        {
                            // What happens with the value is code of the method that uses the query. That can be the
                            // same method, whose own parameters the ones of this call would hide.
                            SetFrame(user);

                            foreach (ISymbol variable in variables.Keys)
                                scope.Values.Remove(variable);

                            body(item);

                            foreach (KeyValuePair<ISymbol, Slot> variable in variables)
                                scope.Values[variable.Key] = variable.Value;

                            SetFrame(inside);
                        });
                    }

                    SetFrame(user);
                },
            };
        }

        private Frame GetFrame() => new Frame
        {
            This = _thisSlot,
            ThisIsStruct = _thisIsStruct,
            RemoteReceiver = _remoteReceiver,
            RemoteType = _remoteType,
            TypeParameters = _typeParameterMaps.ToList(),
            Methods = _methodsInProgress.ToList(),
        };

        private void SetFrame(Frame frame)
        {
            _thisSlot = frame.This;
            _thisIsStruct = frame.ThisIsStruct;
            _remoteReceiver = frame.RemoteReceiver;
            _remoteType = frame.RemoteType;
            _typeParameterMaps.Clear();
            _typeParameterMaps.AddRange(frame.TypeParameters);
            _methodsInProgress.Clear();
            _methodsInProgress.UnionWith(frame.Methods);
        }

        #endregion
    }
}
