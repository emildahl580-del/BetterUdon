using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace BetterUdon.Editor
{
    /// <summary>
    /// Methods with <c>yield</c> that return an <c>IEnumerator</c>: objects that run a part of a method at
    /// each <c>MoveNext</c>. Coroutines are made of these.
    ///
    /// An enumerator is an <c>object[]</c> with the address where its method goes on and the variables that
    /// the method still needs from there. All these methods together form one callable block, <c>MoveNext</c>.
    /// It jumps to the address, the code there takes the variables out of the array, and the next
    /// <c>yield return</c> puts them back. Any number of enumerators of one method can therefore exist.
    ///
    /// An address is only valid in the program that created the enumerator. Like a delegate, an enumerator
    /// names that program, and other programs ask it to run the next part.
    /// </summary>
    internal sealed partial class BehaviourCodeGenerator
    {
        private const int EnumeratorAddressIndex = 1;
        private const int EnumeratorDisposeIndex = 2;
        private const int EnumeratorOwnerIndex = 3;
        private const int EnumeratorCurrentIndex = 4;
        private const int EnumeratorVariablesIndex = 5;
        private const int EnumeratorSize = 6;

        private const string EnumeratorMarker = ClassMarkerPrefix + "System.Collections.IEnumerator";
        private const string MoveNextEvent = "__moveNext";

        /// <summary>A method that makes enumerators, for one set of type arguments and one kind of <c>this</c>.</summary>
        private sealed class EnumeratorMethod
        {
            public RecursiveBlock Description;
            public string StartLabel;

            /// <summary>A constant with the most variables that are stored at once. Known at the end.</summary>
            public Slot VariableCount;
        }

        /// <summary>A place where a method stops and later goes on.</summary>
        private sealed class Suspension
        {
            public EnumeratorMethod Method;
            public string ResumeLabel;

            /// <summary>Everything that the method has used so far, which is more than it still needs.</summary>
            public List<Slot> Variables;

            /// <summary>The variables are stored after the first line and read after the second one.</summary>
            public AssemblyBuilder.Line StoreAfter;
            public AssemblyBuilder.Line ReadAfter;
        }

        private readonly List<EnumeratorMethod> _enumeratorMethods = new List<EnumeratorMethod>();
        private readonly List<Suspension> _suspensions = new List<Suspension>();
        private readonly List<string> _enumeratorLabels = new List<string>();
        private int _enumeratorsCompiled;
        private CallableBlock _moveNext;
        private List<AssemblyBuilder.Line> _moveNextCode;
        private int _moveNextLocals;
        private string _enumeratorDoneLabel;
        private string _enumeratorEndLabel;
        private Slot _enumeratorDoneAddress;

        private static bool IsEnumerator(ITypeSymbol type)
        {
            return type?.OriginalDefinition.SpecialType == SpecialType.System_Collections_IEnumerator ||
                   type?.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerator_T;
        }

        /// <summary>True for a method whose calls only create an enumerator.</summary>
        private static bool MakesEnumerator(IMethodSymbol method) => IsEnumerator(method.ReturnType) && IsIterator(method);

        #region Creating

        /// <summary>Calls a method with <c>yield</c>. Its code runs later, with the arguments of now.</summary>
        private Slot CreateEnumerator(IMethodSymbol method, Slot instance, List<Slot> arguments, SyntaxNode node, out List<Slot> parameterSlots)
        {
            parameterSlots = null;
            RecursiveBlock description = DescribeBlock(method, instance);
            EnumeratorMethod enumerator = _enumeratorMethods.FirstOrDefault(other => other.Description.Key == description.Key &&
                SymbolEqualityComparer.Default.Equals(other.Description.Method.OriginalDefinition, method.OriginalDefinition));

            if (enumerator == null)
            {
                EnsureMoveNext();
                enumerator = new EnumeratorMethod { Description = description, StartLabel = NewLabel("enumeratorStart") };
                enumerator.VariableCount = _asm.AddSlot("__enumeratorVariables_" + _slotCounter++, "SystemInt32", _intType);
                enumerator.VariableCount.InitialValue = 0;
                enumerator.VariableCount.IsConstant = true;
                _enumeratorMethods.Add(enumerator);
                _enumeratorLabels.Add(enumerator.StartLabel);
            }

            List<Slot> values = new List<Slot>();

            // A struct is copied, because its method cannot change the variable it was called on.
            if (description.HasThis)
                values.Add(description.ThisIsStruct ? MaybeCloneStruct(instance) : instance);

            for (int i = 0; i < method.Parameters.Length; i++)
                values.Add(ConvertTo(arguments[i], Substitute(method.Parameters[i].Type)));

            foreach (ISymbol variable in description.Captures)
            {
                Slot box = FindLocal(variable);

                if (box == null || !_boxedTypes.ContainsKey(box))
                    AddError($"Unable to use '{variable.Name}' in '{method.Name}'.", node);
                else
                    values.Add(box);
            }

            Slot variables = NewSlot(_objectArrayType, "enumeratorVariables");
            _asm.Push(enumerator.VariableCount);
            _asm.Push(variables);
            Extern("SystemObjectArray.__ctor__SystemInt32__SystemObjectArray", "enumerator");
            enumerator.VariableCount.InitialValue = System.Math.Max((int)enumerator.VariableCount.InitialValue, values.Count);

            for (int i = 0; i < values.Count; i++)
                StoreStructField(variables, i, values[i]);

            Slot result = NewObjectArraySlot(EnumeratorSize, IsEnumerator(method.ReturnType)
                ? Substitute(method.ReturnType)
                : _model.Compilation.GetSpecialType(SpecialType.System_Collections_IEnumerator));
            StoreStructField(result, 0, ConstantSlot(_stringType, EnumeratorMarker));
            StoreStructField(result, EnumeratorAddressIndex, AddressOf(enumerator.StartLabel));
            StoreStructField(result, EnumeratorDisposeIndex, _enumeratorDoneAddress);
            StoreStructField(result, EnumeratorOwnerIndex, _udonThisSlot);
            StoreStructField(result, EnumeratorVariablesIndex, variables);

            if (GetEnumeratorItemType(method) is ITypeSymbol { IsValueType: true } itemType)
                StoreStructField(result, EnumeratorCurrentIndex, EmitDefaultValueSlot(itemType));

            return result;
        }

        private ITypeSymbol GetEnumeratorItemType(IMethodSymbol method) =>
            !method.IsAsync && method.ReturnType is INamedTypeSymbol { IsGenericType: true } type ? Substitute(type.TypeArguments[0]) : _objectType;

        private Slot AddressOf(string label)
        {
            Slot address = _asm.AddSlot("__addressOf_" + _slotCounter++, "SystemUInt32", _uintType);
            address.AddressLabel = label;
            return address;
        }

        #endregion

        #region Using

        /// <summary><c>MoveNext</c> and the other methods of an enumerator.</summary>
        private bool TryEmitEnumeratorMethod(IMethodSymbol method, InvocationExpressionSyntax invocation, out Slot result)
        {
            result = null;

            if (method.Name == "GetEnumerator" && method.Parameters.Length == 0 && method.DeclaringSyntaxReferences.IsEmpty)
            {
                AddError("Collections have no enumerator object. Use foreach, or a method with 'yield' that returns IEnumerator.", invocation);
                result = NewSlot(method.ReturnType, "bad");
                return true;
            }

            ITypeSymbol receiverType = invocation.Expression is MemberAccessExpressionSyntax access
                ? GetType(access.Expression)
                : invocation.Expression is MemberBindingExpressionSyntax ? _conditionalReceiver?.Type : null;

            if (!IsEnumerator(receiverType))
                return false;

            switch (method.Name)
            {
                case "MoveNext":
                    result = EmitMoveNext(EmitCallReceiver(invocation));
                    return true;

                case "Dispose":
                    EmitDisposeEnumerator(EmitCallReceiver(invocation));
                    return true;

                case "Reset":
                    AddError("'Reset' does not work on a method with 'yield', in C# neither. Call the method again.", invocation);
                    return true;

                default:
                    return false;
            }
        }

        private Slot EmitMoveNext(Slot enumerator)
        {
            return EmitByKind(enumerator, _boolType, SpecialType.System_Collections_IEnumerator, "MoveNext", () =>
            {
                EnsureMoveNext();
                return EmitBlockCall(_moveNext, new List<Slot> { enumerator });
            });
        }

        /// <summary>
        /// Uses an enumerator that a method with <c>yield</c> made with <paramref name="emitCompiled"/>, and calls
        /// the member of the interface on an object of a class that implements it.
        /// </summary>
        private Slot EmitByKind(Slot enumerator, ITypeSymbol resultType, SpecialType interfaceType, string member, System.Func<Slot> emitCompiled)
        {
            INamedTypeSymbol type = _model.Compilation.GetSpecialType(interfaceType);

            if (interfaceType == SpecialType.System_Collections_Generic_IEnumerator_T)
                type = type.Construct(resultType);

            if (!IsObjectInterface(type))
                return emitCompiled();

            Slot result = resultType == null ? null : NewSlot(resultType, "enumeratorResult");
            string objectLabel = NewLabel("enumeratorObject");
            string endLabel = NewLabel("enumeratorKindEnd");
            Slot marker = NewSlot(_objectType, "marker");
            PushObjectArrayIndex(enumerator, 0, marker);
            _asm.JumpIfFalse(EmitBoxedEquals(marker, ConstantSlot(_stringType, EnumeratorMarker)), objectLabel);
            Finish(emitCompiled());
            _asm.Jump(endLabel);
            _asm.MarkLabel(objectLabel);
            Finish(EmitVirtualCall(type.GetMembers(member).OfType<IMethodSymbol>().Single(), type, enumerator, new List<Slot>(), _currentNode));
            _asm.MarkLabel(endLabel);
            return result;

            void Finish(Slot value)
            {
                if (result != null)
                    Copy(value, result);
            }
        }

        /// <summary>Runs the <c>finally</c> blocks around the last <c>yield return</c>, and ends the enumerator.</summary>
        private void EmitDisposeEnumerator(Slot enumerator)
        {
            EmitByKind(enumerator, null, SpecialType.System_IDisposable, "Dispose", () =>
            {
                Slot address = NewSlot(_objectType, "enumeratorDispose");
                PushObjectArrayIndex(enumerator, EnumeratorDisposeIndex, address);
                StoreStructField(enumerator, EnumeratorAddressIndex, address);
                EnsureMoveNext();
                EmitBlockCall(_moveNext, new List<Slot> { enumerator });
                return null;
            });
        }

        private Slot ReadEnumeratorValue(Slot enumerator, IPropertySymbol current)
        {
            ITypeSymbol type = Substitute(current.Type);

            return EmitByKind(enumerator, type, current.ContainingType.OriginalDefinition.SpecialType, "get_Current", () =>
            {
                Slot value = NewSlot(type, "enumeratorCurrent");
                PushObjectArrayIndex(enumerator, EnumeratorCurrentIndex, value);
                return MaybeCloneStruct(value);
            });
        }

        /// <summary><c>value is IEnumerator</c></summary>
        private Slot EmitEnumeratorTest(Slot value, ITypeSymbol sourceType, ITypeSymbol targetType, SyntaxNode node)
        {
            if (IsAssignableTo(sourceType, targetType))
                return EmitIsNotNull(value, node);

            // The object does not know the type of its values.
            if (targetType is INamedTypeSymbol { IsGenericType: true } && (IsEnumerator(sourceType) || sourceType?.SpecialType == SpecialType.System_Object))
                AddError($"Whether a value is an '{targetType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)}' is not known at runtime. Use IEnumerator.", node);

            Slot result = NewSlot(_boolType, "isEnumerator");
            Copy(ConstantSlot(_boolType, false), result);

            if (IsAlwaysObject(sourceType))
                return EmitClassTest(value, sourceType, targetType, node);

            if (sourceType?.SpecialType != SpecialType.System_Object)
                return result;

            EmitWhen(EmitHasClassName(value, node), () =>
            {
                Slot marker = NewSlot(_objectType, "marker");
                PushObjectArrayIndex(value, 0, marker);
                Copy(EmitBoxedEquals(marker, ConstantSlot(_stringType, EnumeratorMarker)), result);

                if (IsObjectInterface(targetType))
                    EmitWhen(EmitLogicalNot(result), () => Copy(EmitClassTest(value, sourceType, targetType, node), result));
            });
            return result;
        }

        #endregion

        #region MoveNext

        private void EnsureMoveNext()
        {
            if (_moveNext != null)
                return;

            CallableBlock previousBlock = _currentBlock;
            _currentBlock = null;
            _moveNext = new CallableBlock { Label = NewLabel("moveNext") };
            _moveNext.ReturnAddress = NewSlot(_uintType, "moveNextReturnAddress");
            _moveNext.ParameterSlots.Add(NewSlot(_objectArrayType, "enumerator"));
            _moveNext.ReturnSlot = NewSlot(_boolType, "moveNextResult");
            _enumeratorDoneLabel = NewLabel("enumeratorDone");
            _enumeratorEndLabel = NewLabel("enumeratorEnd");
            _enumeratorDoneAddress = AddressOf(_enumeratorDoneLabel);
            _enumeratorLabels.Add(_enumeratorDoneLabel);

            _currentBlock = _moveNext;
            int start = _asm.Lines.Count;
            Slot enumerator = _moveNext.ParameterSlots[0];
            _asm.MarkLabel(_moveNext.Label);

            Slot owner = NewSlot(_objectType, "enumeratorOwner");
            PushObjectArrayIndex(enumerator, EnumeratorOwnerIndex, owner);
            string ownLabel = NewLabel("enumeratorOwn");
            _asm.JumpIfFalse(EmitBinaryOperator(owner, _udonThisSlot, _objectType, "op_Inequality", _boolType, null), ownLabel);
            EmitWriteBehaviourMember(owner, MoveNextEvent + "_enumerator", enumerator);
            _asm.Push(owner);
            _asm.Push(ConstantSlot(_stringType, MoveNextEvent));
            Extern($"{UdonReceiverType}.__SendCustomEvent__SystemString__SystemVoid", "enumerator of another behaviour");
            Copy(EmitReadBehaviourMember(owner, MoveNextEvent + "_result", _boolType, null), _moveNext.ReturnSlot);
            _asm.JumpIndirect(_moveNext.ReturnAddress, _moveNext.ReturnLabels);

            _asm.MarkLabel(ownLabel);
            Slot address = NewSlot(_uintType, "enumeratorAddress");
            PushObjectArrayIndex(enumerator, EnumeratorAddressIndex, address);
            _asm.JumpIndirect(address, _enumeratorLabels);

            // The end of the method, and every call after that.
            _asm.MarkLabel(_enumeratorDoneLabel);
            StoreStructField(enumerator, EnumeratorAddressIndex, _enumeratorDoneAddress);
            StoreStructField(enumerator, EnumeratorDisposeIndex, _enumeratorDoneAddress);
            StoreStructField(enumerator, EnumeratorVariablesIndex, ConstantSlot(_objectType, null));
            Copy(ConstantSlot(_boolType, false), _moveNext.ReturnSlot);
            _asm.MarkLabel(_enumeratorEndLabel);
            _asm.JumpIndirect(_moveNext.ReturnAddress, _moveNext.ReturnLabels);

            _moveNextCode = TakeLines(start);
            _moveNextLocals = _moveNext.Locals.Count;
            _currentBlock = previousBlock;
        }

        /// <summary>Compiles the methods that <c>MoveNext</c> does not have yet. False when there were none.</summary>
        private bool EmitPendingEnumerators()
        {
            bool any = _enumeratorsCompiled < _enumeratorMethods.Count;

            while (_enumeratorsCompiled < _enumeratorMethods.Count)
                EmitEnumeratorMethod(_enumeratorMethods[_enumeratorsCompiled++]);

            return any;
        }

        private void EmitEnumeratorMethod(EnumeratorMethod enumerator)
        {
            RecursiveBlock description = enumerator.Description;
            IMethodSymbol method = description.Method;
            Frame previousFrame = GetFrame();
            CallableBlock previousBlock = _currentBlock;
            int next = 0;

            _currentBlock = _moveNext;
            _typeParameterMaps.Clear();
            _typeParameterMaps.Add(description.TypeArguments);
            _methodsInProgress.Clear();
            _methodsInProgress.Add(method);
            _asm.MarkLabel(enumerator.StartLabel);

            Slot variables = NewSlot(_objectArrayType, "enumeratorVariables");
            PushObjectArrayIndex(_moveNext.ParameterSlots[0], EnumeratorVariablesIndex, variables);

            Slot ReadNext(ITypeSymbol type, string name)
            {
                Slot slot = NewSlot(type, name);
                PushObjectArrayIndex(variables, next++, slot);
                return slot;
            }

            _thisSlot = description.HasThis ? ReadNext(description.ThisType, "this") : _udonThisSlot;
            _thisIsStruct = description.ThisIsStruct;
            _remoteReceiver = description.RemoteType != null ? _thisSlot : null;
            _remoteType = description.RemoteType;

            ITypeSymbol itemType = GetEnumeratorItemType(method);
            IteratorContext context = new IteratorContext { ElementType = itemType, EndLabel = _enumeratorDoneLabel, Enumerator = enumerator };

            try
            {
                using (Slots.Scope scope = PushScope())
                {
                    foreach (IParameterSymbol parameter in method.OriginalDefinition.Parameters)
                        scope.Values[parameter] = ReadNext(parameter.Type, parameter.Name);

                    for (int i = 0; i < description.Captures.Count; i++)
                    {
                        Slot box = ReadNext(_objectArrayType, "box");
                        scope.Values[description.Captures[i]] = box;
                        _boxedTypes[box] = description.BoxedTypes[i] ?? _objectType;
                    }

                    foreach (IParameterSymbol parameter in method.OriginalDefinition.Parameters)
                        BoxIfCaptured(parameter);

                    _iteratorContexts.Push(context);

                    if (method.IsAsync)
                        EmitAsyncBody(enumerator);
                    else
                        EmitMethodBody(method, new ReturnContext { EndLabel = _enumeratorDoneLabel });

                    _iteratorContexts.Pop();
                }
            }
            finally
            {
                SetFrame(previousFrame);
                _currentBlock = previousBlock;
            }

            _asm.Jump(_enumeratorDoneLabel);

            // Only one method runs at a time, so a call in the next one does not have to save these.
            _moveNext.Locals.RemoveRange(_moveNextLocals, _moveNext.Locals.Count - _moveNextLocals);
        }

        /// <summary><c>yield return</c> in a method that makes enumerators.</summary>
        private void EmitEnumeratorYield(YieldStatementSyntax yield, IteratorContext context)
        {
            Slot enumerator = _moveNext.ParameterSlots[0];
            Slot value = EmitExpression(yield.Expression);

            if (value != null)
                StoreStructField(enumerator, EnumeratorCurrentIndex, ConvertTo(value, context.ElementType));

            bool hasCleanup = _cleanups.Count > _returns.Peek().Cleanups;
            string disposeLabel = hasCleanup ? NewLabel("enumeratorDispose") : _enumeratorDoneLabel;
            StoreStructField(enumerator, EnumeratorDisposeIndex, hasCleanup ? AddressOf(disposeLabel) : _enumeratorDoneAddress);
            EmitSuspend(context.Enumerator, "enumeratorResume", () => Copy(ConstantSlot(_boolType, true), _moveNext.ReturnSlot));

            if (!hasCleanup)
                return;

            // 'Dispose' goes on here instead.
            string bodyLabel = NewLabel("enumeratorBody");
            _asm.Jump(bodyLabel);
            _enumeratorLabels.Add(disposeLabel);
            _asm.MarkLabel(disposeLabel);
            _suspensions.Add(new Suspension
            {
                Method = context.Enumerator,
                ResumeLabel = disposeLabel,
                Variables = _suspensions[_suspensions.Count - 1].Variables,
                ReadAfter = _asm.Lines[_asm.Lines.Count - 1],
                StoreAfter = _suspensions[_suspensions.Count - 1].StoreAfter,
            });
            EmitCleanups(_returns.Peek().Cleanups);
            _asm.Jump(_enumeratorDoneLabel);
            _asm.MarkLabel(bodyLabel);
        }

        /// <summary>Leaves the method, and goes on below at the next <c>MoveNext</c>.</summary>
        private void EmitSuspend(EnumeratorMethod method, string name, System.Action emitLeave)
        {
            string resumeLabel = NewLabel(name);
            StoreStructField(_moveNext.ParameterSlots[0], EnumeratorAddressIndex, AddressOf(resumeLabel));
            Suspension suspension = new Suspension
            {
                Method = method,
                ResumeLabel = resumeLabel,
                Variables = _moveNext.Locals.ToList(),
                StoreAfter = _asm.Lines[_asm.Lines.Count - 1],
            };

            emitLeave();
            _asm.Jump(_enumeratorEndLabel);
            _enumeratorLabels.Add(resumeLabel);
            _asm.MarkLabel(resumeLabel);
            suspension.ReadAfter = _asm.Lines[_asm.Lines.Count - 1];
            _suspensions.Add(suspension);
        }

        private void FinishEnumerators()
        {
            if (_moveNext == null)
                return;

            _asm.Lines.AddRange(_moveNextCode);

            if (_enumeratorMethods.Count == 0)
                return;

            // The other programs that got an enumerator from this one come in here.
            Slot enumerator = GetParameterSlot(MoveNextEvent + "_enumerator", _objectArrayType);
            Slot result = GetParameterSlot(MoveNextEvent + "_result", _boolType);
            _asm.MarkEntryPoint(MoveNextEvent);
            Copy(EmitBlockCall(_moveNext, new List<Slot> { enumerator }), result);
            Halt();
        }

        /// <summary>A place where a method stops, with every place where it can go on from there.</summary>
        private sealed class SuspensionPoint
        {
            public List<Suspension> Suspensions;
            public List<Slot> Variables;
            public List<Slot> Saved = new List<Slot>();
            public Slot Array;
            public readonly HashSet<AssemblyBuilder.Line> Code = new HashSet<AssemblyBuilder.Line>();

            /// <summary>The last lines that read the variables. What is used after one of them has to be saved.</summary>
            public List<AssemblyBuilder.Line> Ends;
        }

        /// <summary>The code after a <c>yield</c> and the <c>finally</c> blocks around it read the same array.</summary>
        private List<SuspensionPoint> GetSuspensionPoints()
        {
            return _suspensions.GroupBy(suspension => suspension.StoreAfter).Select(group => new SuspensionPoint
            {
                Suspensions = group.ToList(),
                Variables = group.First().Variables,
                Ends = group.Select(suspension => suspension.ReadAfter).ToList(),
            }).ToList();
        }

        /// <summary>Replaces the code that stores and reads the variables of a method around a place where it stops.</summary>
        private void EmitSuspensionPoint(SuspensionPoint point, List<Slot> variables)
        {
            Slot enumerator = _moveNext.ParameterSlots[0];
            Slot count = point.Suspensions[0].Method.VariableCount;
            count.InitialValue = System.Math.Max((int)count.InitialValue, variables.Count);
            point.Array = point.Array ?? NewSlot(_objectArrayType, "enumeratorVariables");
            point.Saved = variables;
            _asm.Lines.RemoveAll(point.Code.Contains);
            point.Code.Clear();
            point.Ends.Clear();
            Insert(point.Suspensions[0].StoreAfter, i => StoreStructField(point.Array, i, variables[i]));

            foreach (Suspension suspension in point.Suspensions)
                point.Ends.Add(Insert(suspension.ReadAfter, i => PushObjectArrayIndex(point.Array, i, variables[i])));

            AssemblyBuilder.Line Insert(AssemblyBuilder.Line after, System.Action<int> emitMove)
            {
                int start = _asm.Lines.Count;
                PushObjectArrayIndex(enumerator, EnumeratorVariablesIndex, point.Array);

                for (int i = 0; i < variables.Count; i++)
                    emitMove(i);

                List<AssemblyBuilder.Line> code = TakeLines(start);
                _asm.Lines.InsertRange(_asm.Lines.IndexOf(after) + 1, code);
                point.Code.UnionWith(code);
                return code[code.Count - 1];
            }
        }

        #endregion
    }
}
