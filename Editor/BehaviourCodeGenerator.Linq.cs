using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace BetterUdon.Editor
{
    /// <summary>
    /// The LINQ methods that give another query. Each one wraps the loop of the query before it, so
    /// <c>enemies.Where(...).Select(...).ToList()</c> is a single loop without lists in between.
    /// </summary>
    internal sealed partial class BehaviourCodeGenerator
    {
        /// <summary>A function passed to LINQ. A lambda is compiled in place, anything else is called as a delegate.</summary>
        private sealed class Selector
        {
            public IMethodSymbol Lambda;
            public AnonymousFunctionExpressionSyntax Syntax;
            public IMethodSymbol Invoke;
            public Slot Delegate;
            public bool TakesIndex;
            public ITypeSymbol ResultType;
        }

        private sealed class SortKey
        {
            public Selector Selector;
            public bool Descending;

            /// <summary>Null to compare as usual.</summary>
            public Func<Slot, Slot, Slot> Compare;
        }

        #region Arguments

        /// <summary>The arguments of a LINQ method. The first is the query that it is called on.</summary>
        private sealed class LinqCall
        {
            public IMethodSymbol Method;
            public SyntaxNode Node;

            /// <summary>Null for the value before <c>?.</c></summary>
            public List<ExpressionSyntax> Arguments;

            public int Count => Arguments.Count;
            public string Name => Method.Name;
        }

        private LinqCall GetLinqCall(IMethodSymbol method, InvocationExpressionSyntax invocation)
        {
            List<ExpressionSyntax> arguments = invocation.ArgumentList.Arguments.Select(argument => argument.Expression).ToList();

            if (method.ReducedFrom != null)
                method = UnreduceExtension(method);

            // 'items.Where(...)', and not 'Enumerable.Where(items, ...)'.
            if (GetSymbolInfo(invocation).Symbol is IMethodSymbol { ReducedFrom: { } })
                arguments.Insert(0, (invocation.Expression as MemberAccessExpressionSyntax)?.Expression);

            if (invocation.ArgumentList.Arguments.Any(argument => argument.NameColon != null))
                AddError($"Named arguments of '{method.Name}' are not supported.", invocation);

            // The comparer is always the last argument.
            if (method.Parameters.Any(parameter => parameter.Type.Name == "IEqualityComparer" || parameter.Type.Name == "IComparer" && !(method.Name is "OrderBy" or "OrderByDescending" or "ThenBy" or "ThenByDescending")))
            {
                AddError($"'{method.Name}' with a comparer is not supported.", invocation);
                arguments.RemoveAt(arguments.Count - 1);
            }

            return new LinqCall { Method = method, Node = invocation, Arguments = arguments };
        }

        private Query SourceOf(LinqCall call, int argument = 0)
        {
            ExpressionSyntax expression = call.Arguments[argument];

            return expression == null
                ? QueryOf(_conditionalReceiver, _conditionalReceiver.Type, call.Node)
                : BuildQuery(expression);
        }

        private Slot NumberOf(LinqCall call, int argument) =>
            CopyToTemporary(ConvertTo(EmitExpression(call.Arguments[argument]), Substitute(call.Method.Parameters[argument].Type)));

        private Selector SelectorOf(LinqCall call, int argument)
        {
            TryGetDelegateInvoke(Substitute(call.Method.Parameters[argument].Type), out IMethodSymbol invoke);
            ExpressionSyntax expression = Unwrap(call.Arguments[argument]);

            Selector selector = new Selector
            {
                Invoke = invoke,
                TakesIndex = invoke.Parameters.Length == 2,
                ResultType = Substitute(invoke.ReturnType),
            };

            if (expression is AnonymousFunctionExpressionSyntax lambda)
            {
                selector.Syntax = lambda;
                selector.Lambda = (IMethodSymbol)GetSymbolInfo(lambda).Symbol;
            }
            else
            {
                selector.Delegate = CopyToTemporary(EmitCollectionArgument(expression, Substitute(call.Method.Parameters[argument].Type)));
            }

            return selector;
        }

        /// <summary>True for a lambda that is compiled in place, so that it needs no boxes for its variables.</summary>
        private bool IsInlined(AnonymousFunctionExpressionSyntax lambda)
        {
            SyntaxNode node = lambda;

            while (node.Parent is ParenthesizedExpressionSyntax)
                node = node.Parent;

            return lambda.AsyncKeyword.IsKind(SyntaxKind.None) &&
                   node.Parent is ArgumentSyntax { Parent: { Parent: InvocationExpressionSyntax invocation } } &&
                   IsLinq(GetSymbolInfo(invocation).Symbol as IMethodSymbol);
        }

        private Slot Call(Selector selector, SyntaxNode node, params Slot[] arguments)
        {
            return selector.Lambda != null
                ? InlineMethod(selector.Lambda, null, arguments.ToList(), node)
                : EmitDelegateCall(selector.Invoke, selector.Delegate, arguments.ToList());
        }

        /// <summary>Calls a selector that can also take the position of the value as a second argument.</summary>
        private Func<Slot, Slot> CallWithIndex(Selector selector, SyntaxNode node)
        {
            if (!selector.TakesIndex)
                return item => Call(selector, node, item);

            Slot next = CopyToTemporary(IntConstant(0));

            return item =>
            {
                Slot index = CopyToTemporary(next);
                Copy(Calculate(next, "op_Addition", IntConstant(1), node), next);
                return Call(selector, node, item, index);
            };
        }

        #endregion

        private Query BuildLinq(IMethodSymbol method, InvocationExpressionSyntax invocation)
        {
            LinqCall call = GetLinqCall(method, invocation);
            SyntaxNode node = invocation;

            switch (call.Name)
            {
                case "Empty":
                    return new Query { ElementType = Substitute(call.Method.TypeArguments[0]), Each = body => { }, Count = () => IntConstant(0) };

                case "Range":
                {
                    Slot start = NumberOf(call, 0);
                    Slot count = NumberOf(call, 1);
                    return new Query
                    {
                        ElementType = _intType,
                        Each = body => EmitCountedLoop(count, node, index => body(Calculate(start, "op_Addition", index, node))),
                    };
                }

                case "Repeat":
                {
                    Slot value = NumberOf(call, 0);
                    Slot count = NumberOf(call, 1);
                    return new Query
                    {
                        ElementType = value.Type,
                        Each = body => EmitCountedLoop(count, node, index => body(MaybeCloneStruct(value))),
                    };
                }
            }

            Query source = SourceOf(call);
            ITypeSymbol type = source.ElementType;

            switch (call.Name)
            {
                case "AsEnumerable":
                    return source;

                case "Where":
                {
                    Selector predicate = SelectorOf(call, 1);
                    return new Query
                    {
                        ElementType = type,
                        Each = body =>
                        {
                            Func<Slot, Slot> matches = CallWithIndex(predicate, node);
                            source.Each(item => EmitWhen(matches(item), () => body(item)));
                        },
                    };
                }

                case "Select":
                {
                    Selector selector = SelectorOf(call, 1);

                    return new Query
                    {
                        ElementType = selector.ResultType,
                        Count = selector.TakesIndex ? null : source.Count,
                        Each = body =>
                        {
                            Func<Slot, Slot> convert = CallWithIndex(selector, node);
                            source.Each(item => body(convert(item)));
                        },
                    };
                }

                case "SelectMany":
                    return BuildSelectMany(call, source);

                case "Cast":
                case "OfType":
                {
                    ITypeSymbol target = Substitute(call.Method.TypeArguments[0]);
                    return new Query
                    {
                        ElementType = target,
                        Each = body => source.Each(item =>
                        {
                            if (call.Name == "Cast")
                                body(CastItem(item, target));
                            else
                                EmitWhen(EmitTypeTest(item, item.Type, target, node), () => body(CastItem(item, target)));
                        }),
                    };
                }

                case "Take":
                {
                    Slot count = NumberOf(call, 1);
                    return new Query
                    {
                        ElementType = type,
                        Each = body =>
                        {
                            Slot left = CopyToTemporary(count);
                            string endLabel = NewLabel("takeEnd");
                            _asm.JumpIfFalse(IsLess(IntConstant(0), left, node), endLabel);

                            source.Each(item =>
                            {
                                body(item);
                                Copy(Calculate(left, "op_Subtraction", IntConstant(1), node), left);
                                _asm.JumpIfFalse(IsLess(IntConstant(0), left, node), endLabel);
                            });

                            _asm.MarkLabel(endLabel);
                        },
                    };
                }

                case "Skip":
                {
                    Slot count = NumberOf(call, 1);
                    return new Query
                    {
                        ElementType = type,
                        Each = body =>
                        {
                            Slot left = CopyToTemporary(count);

                            source.Each(item =>
                            {
                                string takeLabel = NewLabel("skipTake");
                                string nextLabel = NewLabel("skipNext");
                                _asm.JumpIfFalse(IsLess(IntConstant(0), left, node), takeLabel);
                                Copy(Calculate(left, "op_Subtraction", IntConstant(1), node), left);
                                _asm.Jump(nextLabel);
                                _asm.MarkLabel(takeLabel);
                                body(item);
                                _asm.MarkLabel(nextLabel);
                            });
                        },
                    };
                }

                case "TakeWhile":
                {
                    Selector predicate = SelectorOf(call, 1);
                    return new Query
                    {
                        ElementType = type,
                        Each = body =>
                        {
                            string endLabel = NewLabel("takeEnd");
                            Func<Slot, Slot> matches = CallWithIndex(predicate, node);

                            source.Each(item =>
                            {
                                _asm.JumpIfFalse(matches(item), endLabel);
                                body(item);
                            });

                            _asm.MarkLabel(endLabel);
                        },
                    };
                }

                case "SkipWhile":
                {
                    Selector predicate = SelectorOf(call, 1);
                    return new Query
                    {
                        ElementType = type,
                        Each = body =>
                        {
                            Slot isSkipping = CopyToTemporary(ConstantSlot(_boolType, true));
                            Func<Slot, Slot> matches = CallWithIndex(predicate, node);

                            source.Each(item =>
                            {
                                string takeLabel = NewLabel("skipTake");
                                string nextLabel = NewLabel("skipNext");
                                _asm.JumpIfFalse(isSkipping, takeLabel);
                                Copy(matches(item), isSkipping);
                                _asm.JumpIfFalse(isSkipping, takeLabel);
                                _asm.Jump(nextLabel);
                                _asm.MarkLabel(takeLabel);
                                body(item);
                                _asm.MarkLabel(nextLabel);
                            });
                        },
                    };
                }

                case "TakeLast":
                case "SkipLast":
                {
                    Slot count = NumberOf(call, 1);
                    return FromBuffer(source, node, items =>
                    {
                        // A negative number counts as 0.
                        Slot part = EmitMinimum(count, items.Count, node);
                        EmitWhen(IsLess(part, IntConstant(0), node), () => Copy(IntConstant(0), part));
                        Slot rest = Calculate(items.Count, "op_Subtraction", part, node);
                        return call.Name == "TakeLast" ? (rest, part) : (IntConstant(0), rest);
                    });
                }

                case "Reverse":
                    return new Query
                    {
                        ElementType = type,
                        Count = source.Count,
                        Each = body =>
                        {
                            Sequence items = Collect(source, node);
                            Slot last = Calculate(items.Count, "op_Subtraction", IntConstant(1), node);
                            EmitCountedLoop(items.Count, node,
                                index => body(ItemAt(items, Calculate(last, "op_Subtraction", index, node)).Get(false)));
                        },
                    };

                case "OrderBy":
                case "OrderByDescending":
                case "ThenBy":
                case "ThenByDescending":
                {
                    bool isFirst = call.Name.StartsWith("OrderBy", StringComparison.Ordinal);
                    List<SortKey> keys = isFirst ? new List<SortKey>() : source.Keys.ToList();
                    Selector selector = SelectorOf(call, 1);
                    keys.Add(new SortKey
                    {
                        Selector = selector,
                        Compare = call.Count > 2 ? ComparerOf(EmitExpression(call.Arguments[2]), selector.ResultType, node) : null,
                        Descending = call.Name.EndsWith("Descending", StringComparison.Ordinal),
                    });
                    return Sorted(isFirst ? source : source.Unsorted, keys, node);
                }

                case "Distinct":
                case "Union":
                {
                    Query second = call.Name == "Union" ? SourceOf(call, 1) : null;
                    Query all = second == null ? source : Joined(type, source.Each, second.Each);
                    return new Query
                    {
                        ElementType = type,
                        Each = body =>
                        {
                            Slot seen = CreateList(type, IntConstant(0));
                            all.Each(item => EmitWhenNew(seen, item, type, node, () => body(item)));
                        },
                    };
                }

                case "Except":
                case "Intersect":
                {
                    Query second = SourceOf(call, 1);
                    return new Query
                    {
                        ElementType = type,
                        Each = body =>
                        {
                            Slot others = EmitToSet(second, type, node);

                            source.Each(item =>
                            {
                                if (call.Name == "Except")
                                {
                                    EmitWhenNew(others, item, type, node, () => body(item));
                                    return;
                                }

                                // Each value counts only once.
                                Slot position = EmitListIndexOf(others, type, item, node);
                                EmitWhen(IsLess(IntConstant(-1), position, node), () =>
                                {
                                    EmitRemoveAt(others, type, position, node);
                                    body(item);
                                });
                            });
                        },
                    };
                }

                case "Concat":
                    return Joined(type, source.Each, SourceOf(call, 1).Each);

                case "Append":
                case "Prepend":
                {
                    Slot added = CopyToTemporary(ConvertTo(EmitExpression(call.Arguments[1]), type));
                    Action<Action<Slot>> single = body => body(MaybeCloneStruct(added));
                    return call.Name == "Append" ? Joined(type, source.Each, single) : Joined(type, single, source.Each);
                }

                case "DefaultIfEmpty":
                {
                    Slot value = call.Count > 1 ? CopyToTemporary(ConvertTo(EmitExpression(call.Arguments[1]), type)) : null;
                    return new Query
                    {
                        ElementType = type,
                        Each = body =>
                        {
                            Slot isEmpty = CopyToTemporary(ConstantSlot(_boolType, true));

                            Share(type, body, emit =>
                            {
                                source.Each(item =>
                                {
                                    Copy(ConstantSlot(_boolType, false), isEmpty);
                                    emit(item);
                                });

                                EmitWhen(isEmpty, () => emit(value == null ? EmitDefaultValueSlot(type) : MaybeCloneStruct(value)));
                            });
                        },
                    };
                }

                case "Zip":
                    return BuildZip(call, source);

                case "GroupBy":
                    return BuildGroupBy(call, source);

                case "Join":
                case "GroupJoin":
                    return BuildJoin(call, source);

                default:
                    AddError($"The LINQ method '{call.Name}' is not supported.", node);
                    return new Query { ElementType = _objectType, Each = body => { } };
            }
        }

        private Slot CastItem(Slot item, ITypeSymbol type)
        {
            Slot value = ConvertTo(item, type);
            return SymbolEqualityComparer.Default.Equals(value.Type, type) ? value : Rebox(value, type);
        }

        #region Building blocks

        private void EmitWhen(Slot condition, Action emitBody)
        {
            string endLabel = NewLabel("whenEnd");
            _asm.JumpIfFalse(condition, endLabel);
            emitBody();
            _asm.MarkLabel(endLabel);
        }

        /// <summary>Runs the body when the list does not contain the value yet, and adds it.</summary>
        private void EmitWhenNew(Slot list, Slot item, ITypeSymbol type, SyntaxNode node, Action emitBody)
        {
            EmitWhen(IsLess(EmitListIndexOf(list, type, item, node), IntConstant(0), node), () =>
            {
                EmitSequencePush(list, type, item, node);
                emitBody();
            });
        }

        private void EmitRemoveAt(Slot list, ITypeSymbol type, Slot position, SyntaxNode node)
        {
            Sequence items = new Sequence { Items = ListItems(list), Count = ListCount(list), ElementType = type };
            Slot last = CopyToTemporary(Calculate(items.Count, "op_Subtraction", IntConstant(1), node));
            ItemAt(items, position).Set(ItemAt(items, last).Get(false));
            SetListCount(list, last);
        }

        /// <summary>
        /// Several places produce values for one body. The body is emitted once and jumps back to where the
        /// value came from.
        /// </summary>
        private void Share(ITypeSymbol type, Action<Slot> body, Action<Action<Slot>> emitSources)
        {
            Slot value = NewSlot(type, "shared");
            Slot returnAddress = NewSlot(_uintType, "sharedReturn");
            List<string> returnLabels = new List<string>();
            string bodyLabel = NewLabel("sharedBody");
            string startLabel = NewLabel("sharedStart");

            _asm.Jump(startLabel);
            _asm.MarkLabel(bodyLabel);
            body(value);
            _asm.JumpIndirect(returnAddress, returnLabels);
            _asm.MarkLabel(startLabel);

            emitSources(item =>
            {
                string returnLabel = NewLabel("sharedNext");
                returnLabels.Add(returnLabel);
                Copy(ConvertTo(item, type, false), value);
                Copy(LabelAddress(returnLabel), returnAddress);
                _asm.Jump(bodyLabel);
                _asm.MarkLabel(returnLabel);
            });
        }

        private Slot LabelAddress(string label)
        {
            Slot address = _asm.AddSlot("__returnTo_" + _slotCounter++, "SystemUInt32", _uintType);
            address.AddressLabel = label;
            return address;
        }

        /// <summary>The values of the first loop, then those of the second.</summary>
        private Query Joined(ITypeSymbol type, Action<Action<Slot>> first, Action<Action<Slot>> second)
        {
            return new Query
            {
                ElementType = type,
                Each = body => Share(type, body, emit =>
                {
                    first(emit);
                    second(emit);
                }),
            };
        }

        private Sequence Collect(Query source, SyntaxNode node)
        {
            Slot list = EmitToList(source, source.ElementType, node);
            return new Sequence { Items = Rebox(ListItems(list), MakeArrayType(source.ElementType)), Count = ListCount(list), ElementType = source.ElementType };
        }

        /// <summary>Collects all values first, and then passes on some of them.</summary>
        private Query FromBuffer(Query source, SyntaxNode node, Func<Sequence, (Slot start, Slot count)> getPart)
        {
            return new Query
            {
                ElementType = source.ElementType,
                Each = body =>
                {
                    Sequence items = Collect(source, node);
                    (Slot start, Slot count) = getPart(items);
                    EmitCountedLoop(count, node, index => body(ItemAt(items, Calculate(start, "op_Addition", index, node)).Get(false)));
                },
            };
        }

        #endregion

        #region Sorting

        /// <summary>Computes the keys once per value, like C#, and sorts the positions of the values.</summary>
        private Query Sorted(Query source, List<SortKey> keys, SyntaxNode node)
        {
            return new Query
            {
                ElementType = source.ElementType,
                Count = source.Count,
                Unsorted = source,
                Keys = keys,
                Each = body =>
                {
                    Sequence items = Collect(source, node);
                    List<Sequence> values = keys.Select(key => EmitKeys(items, key.Selector, node)).ToList();
                    Sequence order = EmitOrder(values, keys, items.Count, node);
                    EmitCountedLoop(items.Count, node, index => body(ItemAt(items, ItemAt(order, index).Get(false)).Get(false)));
                },
            };
        }

        /// <summary>The positions of the values after sorting by the first keys, then by the second, and so on.</summary>
        private Sequence EmitOrder(List<Sequence> keys, List<SortKey> sortKeys, Slot count, SyntaxNode node)
        {
            Sequence order = CreateSequence(_intType, count);
            EmitCountedLoop(count, node, index => ItemAt(order, index).Set(index));

            EmitMergeSort(order, (left, right) =>
            {
                Slot result = NewSlot(_intType, "order");
                string endLabel = NewLabel("orderEnd");

                for (int i = 0; i < keys.Count; i++)
                {
                    Slot first = ItemAt(keys[i], sortKeys[i].Descending ? right : left).Get(false);
                    Slot second = ItemAt(keys[i], sortKeys[i].Descending ? left : right).Get(false);
                    Copy(sortKeys[i].Compare?.Invoke(first, second) ?? EmitCompare(first, second, keys[i].ElementType, node), result);

                    if (i < keys.Count - 1)
                        _asm.JumpIfFalse(EmitBinaryOperator(result, IntConstant(0), _intType, "op_Equality", _boolType, node), endLabel);
                }

                _asm.MarkLabel(endLabel);
                return result;
            }, node);

            return order;
        }

        private Sequence CreateSequence(ITypeSymbol elementType, Slot count)
        {
            Slot array = NewSlot(MakeArrayType(elementType), "values");
            CreateArray(array, array.Type, count);
            return new Sequence { Items = array, Count = count, ElementType = elementType };
        }

        private Sequence EmitKeys(Sequence items, Selector selector, SyntaxNode node)
        {
            Sequence keys = CreateSequence(selector.ResultType, items.Count);
            EmitCountedLoop(items.Count, node, index => ItemAt(keys, index).Set(Call(selector, node, ItemAt(items, index).Get(true))));
            return keys;
        }

        #endregion

        #region Several queries

        private Query BuildSelectMany(LinqCall call, Query source)
        {
            Selector selector = SelectorOf(call, 1);
            Selector combine = call.Count > 2 ? SelectorOf(call, 2) : null;
            ITypeSymbol innerType = Substitute(((INamedTypeSymbol)Substitute(selector.Invoke.ReturnType)).TypeArguments[0]);

            return new Query
            {
                ElementType = combine?.ResultType ?? innerType,
                Each = body =>
                {
                    Slot next = CopyToTemporary(IntConstant(0));

                    source.Each(item =>
                    {
                        List<Slot> arguments = new List<Slot> { item };

                        if (selector.TakesIndex)
                        {
                            arguments.Add(CopyToTemporary(next));
                            Copy(Calculate(next, "op_Addition", IntConstant(1), call.Node), next);
                        }

                        void EmitInner(Query inner) =>
                            inner.Each(value => body(combine == null ? value : Call(combine, call.Node, item, value)));

                        if (!(selector.Syntax?.Body is ExpressionSyntax result))
                        {
                            Slot values = Call(selector, call.Node, arguments.ToArray());
                            EmitInner(QueryOf(values, values.Type, call.Node));
                            return;
                        }

                        // 'x => x.Items.Where(...)' is a query itself, so its loop goes inside this one.
                        using (PushScope())
                        {
                            for (int i = 0; i < arguments.Count; i++)
                            {
                                IParameterSymbol parameter = selector.Lambda.Parameters[i];
                                Copy(arguments[i], DeclareLocal(parameter, Substitute(parameter.Type), parameter.Name));
                                BoxIfCaptured(parameter);
                            }

                            EmitInner(BuildQuery(result));
                        }
                    });
                },
            };
        }

        private Query BuildZip(LinqCall call, Query source)
        {
            Query second = SourceOf(call, 1);
            Selector combine = call.Count > 2 ? SelectorOf(call, 2) : null;
            ITypeSymbol type = combine?.ResultType ?? Substitute(((INamedTypeSymbol)call.Method.ReturnType).TypeArguments[0]);

            return new Query
            {
                ElementType = type,
                Each = body =>
                {
                    Sequence others = Collect(second, call.Node);
                    Slot index = CopyToTemporary(IntConstant(0));
                    string endLabel = NewLabel("zipEnd");

                    source.Each(item =>
                    {
                        _asm.JumpIfFalse(IsLess(index, others.Count, call.Node), endLabel);
                        Slot other = ItemAt(others, index).Get(false);
                        Copy(Calculate(index, "op_Addition", IntConstant(1), call.Node), index);
                        body(combine == null ? CreateTuple((INamedTypeSymbol)type, item, other) : Call(combine, call.Node, item, other));
                    });

                    _asm.MarkLabel(endLabel);
                },
            };
        }

        private Slot CreateTuple(INamedTypeSymbol type, params Slot[] values)
        {
            Slot tuple = NewObjectArraySlot(values.Length, type);

            for (int i = 0; i < values.Length; i++)
                StoreStructField(tuple, i, ConvertTo(values[i], Substitute(type.TupleElements[i].Type)));

            return tuple;
        }

        /// <summary>A group is a list with the key behind its items and count.</summary>
        private const int GroupKeyIndex = 2;

        private Slot CreateGroup(Slot key, ITypeSymbol elementType, ITypeSymbol groupType)
        {
            Slot group = NewObjectArraySlot(3, groupType);
            Slot items = NewSlot(MakeArrayType(elementType), "groupItems");
            CreateArray(items, items.Type, IntConstant(0));
            StoreStructField(group, ListItemsIndex, items);
            StoreStructField(group, ListCountIndex, IntConstant(0));
            StoreStructField(group, GroupKeyIndex, key);
            return group;
        }

        private Query BuildGroupBy(LinqCall call, Query source)
        {
            Selector getKey = SelectorOf(call, 1);

            // The last argument can turn each group into a result: it takes the key and the values.
            bool hasResult = call.Method.Parameters.Last().Name == "resultSelector";
            Selector getResult = hasResult ? SelectorOf(call, call.Count - 1) : null;
            Selector getValue = call.Count - (hasResult ? 1 : 0) > 2 ? SelectorOf(call, 2) : null;

            ITypeSymbol keyType = getKey.ResultType;
            ITypeSymbol valueType = getValue?.ResultType ?? source.ElementType;
            Query groups = GroupsOf(keyType, valueType, call.Node, add => source.Each(item =>
            {
                Slot key = Call(getKey, call.Node, item);
                add(key, () => getValue == null ? item : Call(getValue, call.Node, item));
            }));

            return getResult == null ? groups : new Query
            {
                ElementType = getResult.ResultType,
                Each = body => groups.Each(group => body(Call(getResult, call.Node, ReadGroupKey(group, keyType), group))),
            };
        }

        /// <param name="emitValues">Emits the loop over the values, and calls its argument with the key and the value.</param>
        private Query GroupsOf(ITypeSymbol keyType, ITypeSymbol valueType, SyntaxNode node, Action<Action<Slot, Func<Slot>>> emitValues)
        {
            ITypeSymbol groupType = _model.Compilation.GetTypeByMetadataName("System.Linq.IGrouping`2").Construct(keyType, valueType);

            return new Query
            {
                ElementType = groupType,
                Each = body =>
                {
                    Slot groups = EmitGroups(keyType, valueType, groupType, node, emitValues);
                    Sequence all = new Sequence { Items = ListItems(groups), Count = ListCount(groups), ElementType = groupType };
                    EmitCountedLoop(all.Count, node, index => body(ItemAt(all, index).Get(false)));
                },
            };
        }

        private Slot EmitGroups(ITypeSymbol keyType, ITypeSymbol valueType, ITypeSymbol groupType, SyntaxNode node, Action<Action<Slot, Func<Slot>>> emitValues)
        {
            Slot keys = CreateList(keyType, IntConstant(0));
            Slot groups = CreateList(groupType, IntConstant(0));

            emitValues((key, getValue) =>
            {
                Slot position = CopyToTemporary(EmitListIndexOf(keys, keyType, key, node));

                EmitWhen(IsLess(position, IntConstant(0), node), () =>
                {
                    Copy(ListCount(keys), position);
                    EmitSequencePush(keys, keyType, key, node);
                    EmitSequencePush(groups, groupType, CreateGroup(key, valueType, groupType), node);
                });

                EmitSequencePush(ListElementGet(groups, groupType, position), valueType, getValue(), node);
            });

            return groups;
        }

        /// <summary>A lookup is a list of its groups.</summary>
        private Slot EmitToLookup(LinqCall call, Query source)
        {
            Selector getKey = SelectorOf(call, 1);
            Selector getValue = call.Count > 2 ? SelectorOf(call, 2) : null;
            ITypeSymbol lookupType = Substitute(call.Method.ReturnType);
            IsLookup(lookupType, out ITypeSymbol keyType, out ITypeSymbol valueType, out ITypeSymbol groupType);

            return Rebox(EmitGroups(keyType, valueType, groupType, call.Node, add => source.Each(item =>
            {
                Slot key = Call(getKey, call.Node, item);
                add(key, () => getValue == null ? item : Call(getValue, call.Node, item));
            })), lookupType);
        }

        private static bool IsLookup(ITypeSymbol type, out ITypeSymbol keyType, out ITypeSymbol valueType, out ITypeSymbol groupType)
        {
            keyType = valueType = groupType = null;

            if (!(type is INamedTypeSymbol { Name: "ILookup" } lookup) || !IsListInterface(type, out groupType))
                return false;

            keyType = lookup.TypeArguments[0];
            valueType = lookup.TypeArguments[1];
            return true;
        }

        /// <summary>The position of the group with this key, or -1.</summary>
        private Slot EmitLookupIndex(Slot lookup, Slot key, SyntaxNode node)
        {
            IsLookup(lookup.Type, out ITypeSymbol keyType, out _, out ITypeSymbol groupType);
            Slot wanted = CopyToTemporary(ConvertTo(key, keyType));
            Sequence groups = new Sequence { Items = ListItems(lookup), Count = ListCount(lookup), ElementType = groupType };
            return EmitSearch(groups, false, group => EmitValueEquality(ReadGroupKey(group, keyType), wanted, keyType, node), node);
        }

        /// <summary><c>lookup[key]</c>, which has no values when no group has the key.</summary>
        private Slot EmitLookupGet(Slot lookup, Slot key, ITypeSymbol resultType, SyntaxNode node)
        {
            IsLookup(lookup.Type, out _, out ITypeSymbol valueType, out ITypeSymbol groupType);
            Slot position = CopyToTemporary(EmitLookupIndex(lookup, key, node));
            Slot result = NewSlot(resultType, "lookupValues");
            string missingLabel = NewLabel("lookupMissing");
            string endLabel = NewLabel("lookupEnd");
            _asm.JumpIfFalse(EmitBinaryOperator(position, IntConstant(0), _intType, "op_GreaterThanOrEqual", _boolType, node), missingLabel);
            Copy(ListElementGet(lookup, groupType, position), result);
            _asm.Jump(endLabel);
            _asm.MarkLabel(missingLabel);
            Copy(CreateList(valueType, IntConstant(0)), result);
            _asm.MarkLabel(endLabel);
            return result;
        }

        private Slot ReadGroupKey(Slot group, ITypeSymbol keyType)
        {
            Slot key = NewSlot(keyType, "groupKey");
            PushObjectArrayIndex(group, GroupKeyIndex, key);
            return MaybeCloneStruct(key);
        }

        private Query BuildJoin(LinqCall call, Query outer)
        {
            Query inner = SourceOf(call, 1);
            Selector outerKey = SelectorOf(call, 2);
            Selector innerKey = SelectorOf(call, 3);
            Selector combine = SelectorOf(call, 4);
            ITypeSymbol keyType = outerKey.ResultType;
            SyntaxNode node = call.Node;

            return new Query
            {
                ElementType = combine.ResultType,
                Each = body =>
                {
                    Sequence items = Collect(inner, node);
                    Sequence keys = EmitKeys(items, innerKey, node);

                    outer.Each(item =>
                    {
                        Slot key = CopyToTemporary(Call(outerKey, node, item));
                        Slot matches = call.Name == "GroupJoin" ? CreateList(items.ElementType, IntConstant(0)) : null;

                        EmitMatches(items, keys, key, keyType, node, match =>
                        {
                            if (matches == null)
                                body(Call(combine, node, item, match));
                            else
                                EmitSequencePush(matches, items.ElementType, match, node);
                        });

                        if (matches != null)
                            body(Call(combine, node, item, Rebox(matches, MakeListType(items.ElementType))));
                    });
                },
            };
        }

        /// <summary>Runs the body for each item with the same key. Null is not equal to null here.</summary>
        private void EmitMatches(Sequence items, Sequence keys, Slot key, ITypeSymbol keyType, SyntaxNode node, Action<Slot> emitBody)
        {
            string noKeyLabel = NewLabel("joinNoKey");

            if (!keyType.IsValueType || UdonTypeSystem.IsNullable(keyType, out _))
                _asm.JumpIfFalse(EmitIsNotNull(key, node), noKeyLabel);

            EmitCountedLoop(items.Count, node, index =>
                EmitWhen(EmitValueEquality(ItemAt(keys, index).Get(false), key, keyType, node), () => emitBody(ItemAt(items, index).Get(true))));

            _asm.MarkLabel(noKeyLabel);
        }

        #endregion
    }
}
