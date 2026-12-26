using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace BetterUdon.Editor
{
    /// <summary>
    /// Callable blocks: code that is compiled once and called, instead of being inlined.
    ///
    /// Methods that call themselves and the delegate dispatchers are blocks. A call stores the
    /// arguments and the return address in the block's slots and jumps; the block returns with
    /// <c>JUMP_INDIRECT</c>. Re-entering a block would overwrite its locals, so a call from inside a block
    /// saves the slots allocated so far on a manual heap stack and restores them afterwards. That is only
    /// needed when the called block can lead back to the caller, which is known once everything has been
    /// compiled; the other saves are removed again.
    /// </summary>
    internal sealed partial class BehaviourCodeGenerator
    {
        private sealed class CallableBlock
        {
            public string Label;
            public Slot ReturnSlot;
            public Slot ReturnAddress;
            public readonly List<Slot> ParameterSlots = new List<Slot>();

            /// <summary>The positions of ref and out parameters in <see cref="ParameterSlots"/>.</summary>
            public readonly List<int> ReferenceParameters = new List<int>();

            /// <summary>The first parameter is a struct whose method runs, so it is not copied.</summary>
            public bool ChangesFirstParameter;

            /// <summary>Slots allocated while the block was compiled.</summary>
            public readonly List<Slot> Locals = new List<Slot>();

            /// <summary>Where the block can return to, for the optimizer.</summary>
            public readonly List<string> ReturnLabels = new List<string>();
        }

        /// <summary>A call from one block to another, with the code that saves and restores the caller.</summary>
        private sealed class NestedCall
        {
            public CallableBlock Caller;
            public CallableBlock Callee;
            public readonly List<AssemblyBuilder.Line> FrameCode = new List<AssemblyBuilder.Line>();

            /// <summary>The part of the frame code that saves and restores each slot.</summary>
            public readonly List<(Slot Slot, List<AssemblyBuilder.Line> Code)> SlotCode = new List<(Slot, List<AssemblyBuilder.Line>)>();
        }

        /// <summary>One compiled version of a method that calls itself.</summary>
        private sealed class RecursiveBlock
        {
            public CallableBlock Block;
            public IMethodSymbol Method;
            public string Key;
            public Dictionary<ITypeParameterSymbol, ITypeSymbol> TypeArguments;

            /// <summary>The first parameter is the object or behaviour that the method is called on.</summary>
            public bool HasThis;
            public bool ThisIsStruct;
            public ITypeSymbol ThisType;

            /// <summary>The type of the other behaviour that the method is called on, or null.</summary>
            public ITypeSymbol RemoteType;

            /// <summary>
            /// Variables of the enclosing method that a local function uses. They follow the parameters of the
            /// method and are passed like ref parameters.
            /// </summary>
            public List<ISymbol> Captures;

            /// <summary>The types of the captured variables that are in a box, otherwise null.</summary>
            public List<ITypeSymbol> BoxedTypes;
        }

        /// <summary>
        /// Methods that turned out to call themselves. That is only known halfway through inlining them, so
        /// the behaviour is then compiled again with the methods in this set.
        /// </summary>
        private readonly HashSet<IMethodSymbol> _methodsThatRecurse;

        /// <summary>True when the behaviour has to be compiled again with the larger set of recursive methods.</summary>
        public bool FoundRecursion { get; private set; }

        private readonly Dictionary<IMethodSymbol, List<RecursiveBlock>> _recursiveBlocks =
            new Dictionary<IMethodSymbol, List<RecursiveBlock>>(SymbolEqualityComparer.Default);

        /// <summary>Recursive methods that were called but not compiled yet.</summary>
        private readonly Queue<RecursiveBlock> _pendingRecursiveBlocks = new Queue<RecursiveBlock>();

        private readonly List<NestedCall> _nestedCalls = new List<NestedCall>();

        private Slot _recStack;
        private Slot _recStackAddress;
        private CallableBlock _currentBlock;

        private bool IsRecursiveMethod(IMethodSymbol method)
        {
            return _methodsThatRecurse.Contains(method.OriginalDefinition) ||
                   method.GetAttributes().Any(a => a.AttributeClass?.Name == "RecursiveMethodAttribute");
        }

        private void ReportRecursion(IMethodSymbol method)
        {
            _methodsThatRecurse.Add(method.OriginalDefinition);
            FoundRecursion = true;
        }

        /// <summary>How many saved values the calls that are waiting for each other can have.</summary>
        private const int MaxRecursionStack = 1000000;

        private void EnsureRecursiveStack()
        {
            if (_recStack != null)
                return;

            CallableBlock current = _currentBlock;
            _currentBlock = null;

            _recStack = NewSlot(_model.Compilation.CreateArrayTypeSymbol(_objectType), "recStack");
            _recStack.InitialValue = new object[128];

            _recStackAddress = NewSlot(_intType, "recStackAddress");
            _recStackAddress.InitialValue = 0;

            _currentBlock = current;
        }

        /// <summary>
        /// What the code of a method depends on, besides its arguments. The type parameters of the method have
        /// to be known already.
        /// </summary>
        private RecursiveBlock DescribeBlock(IMethodSymbol method, Slot instance)
        {
            RecursiveBlock recursive = new RecursiveBlock
            {
                Method = method,
                TypeArguments = new Dictionary<ITypeParameterSymbol, ITypeSymbol>(SymbolEqualityComparer.Default),
                HasThis = instance != null && instance != _udonThisSlot && !HasNoInstance(method),
                Captures = method.MethodKind == MethodKind.LocalFunction || method.MethodKind == MethodKind.AnonymousFunction ? GetLambdaCaptures(method.OriginalDefinition) : new List<ISymbol>(),
                BoxedTypes = new List<ITypeSymbol>(),
            };

            if (recursive.HasThis)
            {
                recursive.ThisIsStruct = method.MethodKind == MethodKind.LocalFunction || method.MethodKind == MethodKind.AnonymousFunction
                    ? _thisIsStruct
                    : UdonTypeSystem.HasLayout(Substitute(method.ContainingType));
                recursive.RemoteType = instance == _remoteReceiver ? _remoteType : null;
                recursive.ThisType = recursive.RemoteType ?? Substitute(method.ContainingType);
            }

            foreach (ITypeParameterSymbol parameter in method.OriginalDefinition.TypeParameters.Concat(GetTypeParametersAround(method.OriginalDefinition)))
                recursive.TypeArguments[parameter] = Substitute(parameter);

            foreach (ISymbol variable in recursive.Captures)
                recursive.BoxedTypes.Add(FindLocal(variable) is Slot slot && _boxedTypes.TryGetValue(slot, out ITypeSymbol type) ? type : null);

            recursive.Key = string.Join("|", recursive.TypeArguments.Values.Select(type => type.ToDisplayString())) + "|" +
                            recursive.ThisType?.ToDisplayString() + "|" + (recursive.RemoteType != null) + "|" +
                            string.Join("|", recursive.BoxedTypes.Select(type => type?.ToDisplayString()));
            return recursive;
        }

        /// <summary>Finds or creates the block for a call to a recursive method.</summary>
        private RecursiveBlock GetRecursiveBlock(IMethodSymbol method, Slot instance)
        {
            RecursiveBlock recursive = DescribeBlock(method, instance);

            if (!_recursiveBlocks.TryGetValue(method.OriginalDefinition, out List<RecursiveBlock> blocks))
            {
                blocks = new List<RecursiveBlock>();
                _recursiveBlocks.Add(method.OriginalDefinition, blocks);
            }

            RecursiveBlock existing = blocks.FirstOrDefault(other => other.Key == recursive.Key);

            if (existing != null)
                return existing;

            CreateRecursiveBlock(recursive);
            blocks.Add(recursive);
            _pendingRecursiveBlocks.Enqueue(recursive);
            return recursive;
        }

        /// <summary>
        /// Creates the label and the slots of a block. They have to exist before it is compiled, because it
        /// can be called before that.
        /// </summary>
        private void CreateRecursiveBlock(RecursiveBlock recursive)
        {
            IMethodSymbol method = recursive.Method;
            CallableBlock block = new CallableBlock { ChangesFirstParameter = recursive.HasThis && recursive.ThisIsStruct };
            CallableBlock current = _currentBlock;
            _currentBlock = null;

            block.Label = "__method_" + UdonTypeSystem.Sanitize(method.Name) + "_" + (_labelCounter++);
            block.ReturnAddress = NewSlot(_uintType, "recReturnAddress");

            if (recursive.HasThis)
                block.ParameterSlots.Add(NewSlot(recursive.ThisType, "recThis"));

            foreach (IParameterSymbol parameter in method.Parameters)
            {
                if (IsReference(parameter))
                    block.ReferenceParameters.Add(block.ParameterSlots.Count);

                block.ParameterSlots.Add(NewSlot(parameter.Type, "recParam"));
            }

            for (int i = 0; i < recursive.Captures.Count; i++)
            {
                if (recursive.BoxedTypes[i] == null)
                    block.ReferenceParameters.Add(block.ParameterSlots.Count);

                ITypeSymbol type = recursive.Captures[i] is ILocalSymbol local ? local.Type : ((IParameterSymbol)recursive.Captures[i]).Type;
                block.ParameterSlots.Add(NewSlot(recursive.BoxedTypes[i] == null ? type : _objectArrayType, "recCapture"));
            }

            if (!method.ReturnsVoid)
                block.ReturnSlot = NewSlot(method.ReturnType, "recRet");

            _currentBlock = current;
            recursive.Block = block;
        }

        /// <summary>Compiles the method body once, as a block reached by <c>JUMP</c>.</summary>
        private void EmitRecursiveBlock(RecursiveBlock recursive)
        {
            CallableBlock block = recursive.Block;
            IMethodSymbol method = recursive.Method;
            IMethodSymbol definition = method.OriginalDefinition;
            int next = 0;

            _asm.MarkLabel(block.Label);

            Frame previousFrame = GetFrame();
            CallableBlock previousBlock = _currentBlock;

            _currentBlock = block;
            _typeParameterMaps.Clear();
            _typeParameterMaps.Add(recursive.TypeArguments);
            _methodsInProgress.Clear();
            _thisSlot = recursive.HasThis ? block.ParameterSlots[next++] : _udonThisSlot;
            _thisIsStruct = recursive.ThisIsStruct;
            _remoteReceiver = recursive.RemoteType != null ? _thisSlot : null;
            _remoteType = recursive.RemoteType;

            ReturnContext returnContext = new ReturnContext { EndLabel = NewLabel("recEnd") };

            if (!method.ReturnsVoid)
            {
                returnContext.ReturnSlot = block.ReturnSlot;

                // A frame push happens before the first return of this invocation, so the return slot
                // must already hold a valid (default) value rather than null.
                EmitDefaultValue(block.ReturnSlot, block.ReturnSlot.Type);
            }

            try
            {
                using (Slots.Scope scope = PushScope())
                {
                    int firstCapture = next + method.Parameters.Length;

                    for (int i = 0; i < recursive.Captures.Count; i++)
                    {
                        Slot slot = block.ParameterSlots[firstCapture + i];
                        scope.Values[recursive.Captures[i]] = slot;

                        if (recursive.BoxedTypes[i] != null)
                            _boxedTypes[slot] = recursive.BoxedTypes[i];
                    }

                    List<Slot> boxes = new List<Slot>();

                    for (int i = 0; i < method.Parameters.Length; i++)
                    {
                        IParameterSymbol parameter = definition.Parameters[i];
                        scope.Values[parameter] = block.ParameterSlots[next + i];
                        BoxIfCaptured(parameter);
                        boxes.Add(FindLocal(parameter));
                    }

                    EmitMethodBody(method, returnContext);
                    _asm.MarkLabel(returnContext.EndLabel);

                    // The caller reads the new values of ref parameters from the slots.
                    for (int i = 0; i < boxes.Count; i++)
                    {
                        if (IsReference(definition.Parameters[i]) && _boxedTypes.ContainsKey(boxes[i]))
                            Copy(LocalLValue(boxes[i]).Get(false), block.ParameterSlots[next + i]);
                    }
                }
            }
            finally
            {
                SetFrame(previousFrame);
                _currentBlock = previousBlock;
            }

            _asm.JumpIndirect(block.ReturnAddress, block.ReturnLabels);
        }

        /// <summary>
        /// Calls a recursive method. The caller may be a normal method or another block; in the latter case the
        /// caller's live frame is saved and restored around the call, so direct and mutual recursion share the
        /// same mechanism.
        /// </summary>
        /// <param name="references">The values of the parameters after the call, for ref and out parameters.</param>
        private Slot EmitRecursiveCall(IMethodSymbol method, Slot instance, List<Slot> arguments, out List<Slot> references)
        {
            RecursiveBlock recursive = GetRecursiveBlock(method, instance);
            List<Slot> captured = recursive.Captures.Select(FindLocal).ToList();
            List<Slot> all = new List<Slot>();

            if (recursive.HasThis)
                all.Add(instance);

            for (int i = 0; i < method.Parameters.Length; i++)
                all.Add(i < arguments.Count ? arguments[i] : EmitDefaultValueSlot(Substitute(method.Parameters[i].Type)));

            all.AddRange(captured.Select((slot, i) => slot ?? EmitDefaultValueSlot(recursive.Block.ParameterSlots[all.Count + i].Type)));

            int firstCapture = all.Count - captured.Count;
            Slot result = EmitBlockCall(recursive.Block, all);

            for (int i = 0; i < captured.Count; i++)
            {
                if (captured[i] != null && recursive.BoxedTypes[i] == null)
                    Copy(all[firstCapture + i], captured[i]);
            }

            references = all.GetRange(recursive.HasThis ? 1 : 0, method.Parameters.Length);
            return result;
        }

        /// <summary>Calls a block whose first parameter is the object, unless <paramref name="instance"/> is null.</summary>
        private Slot EmitBlockCall(CallableBlock block, Slot instance, List<Slot> arguments)
        {
            if (instance == null)
                return EmitBlockCall(block, arguments);

            List<Slot> all = arguments.Prepend(instance).ToList();
            Slot result = EmitBlockCall(block, all);

            foreach (int i in block.ReferenceParameters)
                arguments[i - 1] = all[i];

            return result;
        }

        /// <summary>
        /// Calls a block. The entries of <paramref name="arguments"/> for ref and out parameters are replaced
        /// by the values that the parameters have at the end of the call.
        /// </summary>
        private Slot EmitBlockCall(CallableBlock block, List<Slot> arguments)
        {
            CallableBlock caller = _currentBlock;
            NestedCall nested = null;
            List<Slot> frame = null;

            // Everything the caller's block has used so far is live at this point and has to survive
            // re-entry. Parameters, the return slot and the return address belong to the frame even though
            // they were allocated up front.
            if (caller != null)
            {
                frame = new List<Slot> { caller.ReturnAddress };

                if (caller.ReturnSlot != null)
                    frame.Add(caller.ReturnSlot);

                frame.AddRange(caller.ParameterSlots);
                frame.AddRange(caller.Locals);

                nested = new NestedCall { Caller = caller, Callee = block };
                _nestedCalls.Add(nested);

                EnsureRecursiveStack();
                int start = BeginFrameCode();
                EmitEnsureStackCapacity(frame.Count + 1);

                foreach (Slot slot in frame)
                {
                    int first = _asm.Lines.Count;
                    EmitPushFrameValue(slot);
                    nested.SlotCode.Add((slot, TakeCopy(first)));
                }

                EndFrameCode(nested, start);
            }

            // An argument can be a parameter of the same block, so all of them are read before any is written.
            List<Slot> values = new List<Slot>();

            for (int i = 0; i < block.ParameterSlots.Count && i < arguments.Count; i++)
                values.Add(Hold(ConvertTo(arguments[i], block.ParameterSlots[i].Type, i > 0 || !block.ChangesFirstParameter), caller == block));

            for (int i = 0; i < values.Count; i++)
                Copy(values[i], block.ParameterSlots[i]);

            string returnLabel = NewLabel("recCallReturn");
            Slot address = _asm.AddSlot("__returnTo_" + _slotCounter++, "SystemUInt32", _uintType);
            address.AddressLabel = returnLabel;
            block.ReturnLabels.Add(returnLabel);

            Copy(address, block.ReturnAddress);
            _asm.Jump(block.Label);
            _asm.MarkLabel(returnLabel);

            // Read the result before restoring the frame: a self-call's return slot is part of it.
            Slot result = null;
            if (block.ReturnSlot != null)
            {
                result = NewSlot(block.ReturnSlot.Type, "recResult");
                Copy(block.ReturnSlot, result);
            }

            foreach (int i in block.ReferenceParameters)
            {
                arguments[i] = NewSlot(block.ParameterSlots[i].Type, "recReference");
                Copy(block.ParameterSlots[i], arguments[i]);
            }

            if (frame != null)
            {
                int start = BeginFrameCode();

                for (int i = frame.Count - 1; i >= 0; i--)
                {
                    int first = _asm.Lines.Count;
                    EmitPopFrameValue(frame[i]);
                    nested.SlotCode[i].Code.AddRange(TakeCopy(first));
                }

                EndFrameCode(nested, start);
            }

            return result;
        }

        /// <summary>The temporaries that move a frame do not belong to the frame.</summary>
        private int BeginFrameCode()
        {
            _currentBlock = null;
            return _asm.Lines.Count;
        }

        private void EndFrameCode(NestedCall nested, int start)
        {
            _currentBlock = nested.Caller;
            nested.FrameCode.AddRange(_asm.Lines.Skip(start));
        }

        private List<AssemblyBuilder.Line> TakeCopy(int start) => _asm.Lines.GetRange(start, _asm.Lines.Count - start);

        /// <summary>
        /// Drops the saves around calls that cannot lead back to the block they are in, and in the other calls those
        /// of values that are not used after the call.
        /// </summary>
        private void RemoveUnneededFrames()
        {
            if (_nestedCalls.Count == 0 && _suspensions.Count == 0)
                return;

            ILookup<CallableBlock, CallableBlock> callees = _nestedCalls.ToLookup(call => call.Caller, call => call.Callee);
            Dictionary<CallableBlock, HashSet<CallableBlock>> reachable = new Dictionary<CallableBlock, HashSet<CallableBlock>>();
            List<NestedCall> kept = new List<NestedCall>();

            foreach (NestedCall call in _nestedCalls)
            {
                if (!reachable.TryGetValue(call.Callee, out HashSet<CallableBlock> reached))
                {
                    reached = new HashSet<CallableBlock> { call.Callee };
                    Queue<CallableBlock> open = new Queue<CallableBlock>(reached);

                    while (open.Count > 0)
                    {
                        foreach (CallableBlock next in callees[open.Dequeue()])
                        {
                            if (reached.Add(next))
                                open.Enqueue(next);
                        }
                    }

                    reachable.Add(call.Callee, reached);
                }

                if (reached.Contains(call.Caller))
                {
                    kept.Add(call);
                    continue;
                }

                foreach (AssemblyBuilder.Line line in call.FrameCode)
                    line.Removed = true;
            }

            _asm.Lines.RemoveAll(line => line.Removed);
            EmitNeededSaves(kept);

            if (kept.Count == 0)
            {
                _asm.MutableSlots.RemoveAll(slot => slot == _recStack || slot == _recStackAddress);
                _recStack = null;
                _recStackAddress = null;
            }
        }

        /// <summary>
        /// Saves the values that are used after a call that can come back here, and those that a method uses after a
        /// 'yield' or 'await'. Both are found together, because each save is a use before the other.
        /// </summary>
        private void EmitNeededSaves(List<NestedCall> calls)
        {
            if (calls.Count == 0 && _suspensions.Count == 0)
                return;

            List<SuspensionPoint> points = GetSuspensionPoints();

            // Starts without any saves and adds those of values that are used after a call. A save is itself a use, so it
            // can make the value needed after an earlier call too.
            HashSet<AssemblyBuilder.Line> dropped = new HashSet<AssemblyBuilder.Line>(calls.SelectMany(call => call.FrameCode));
            bool changed = true;

            while (changed)
            {
                changed = false;
                HashSet<AssemblyBuilder.Line> ends = new HashSet<AssemblyBuilder.Line>(calls.Select(call => call.FrameCode[call.FrameCode.Count - 1]));
                ends.UnionWith(points.SelectMany(point => point.Ends));
                Dictionary<AssemblyBuilder.Line, HashSet<string>> live = UdonAssemblyOptimizer.FindLiveSlotsAfter(_asm, ends, dropped);

                // The program could not be analysed.
                if (live == null)
                {
                    points.ForEach(point => EmitSuspensionPoint(point, point.Variables));
                    return;
                }

                foreach (SuspensionPoint point in points)
                {
                    List<Slot> variables = point.Variables.Where(slot => point.Saved.Contains(slot) ||
                        point.Ends.Any(end => live.TryGetValue(end, out HashSet<string> used) && used.Contains(slot.Name))).ToList();

                    if (variables.Count == point.Saved.Count)
                        continue;

                    EmitSuspensionPoint(point, variables);
                    changed = true;
                }

                foreach (NestedCall call in calls)
                {
                    if (!live.TryGetValue(call.FrameCode[call.FrameCode.Count - 1], out HashSet<string> needed))
                        continue;

                    foreach ((Slot slot, List<AssemblyBuilder.Line> code) in call.SlotCode)
                    {
                        if (!needed.Contains(slot.Name) || !dropped.Contains(code[0]))
                            continue;

                        dropped.ExceptWith(code);
                        changed = true;
                    }
                }
            }

            foreach (AssemblyBuilder.Line line in calls.SelectMany(call => call.SlotCode).SelectMany(saved => saved.Code).Where(dropped.Contains))
                line.Removed = true;

            _asm.Lines.RemoveAll(line => line.Removed);
        }

        private void EmitPushFrameValue(Slot value)
        {
            // Structs are saved by reference. The code that runs next gives its own struct variables new
            // arrays before it writes to them, and a slot that was not assigned yet may still hold any
            // value of an earlier event, which cannot be copied as a struct.
            _asm.Push(_recStack);
            _asm.Push(_recStackAddress);
            _asm.Push(value);
            Extern(UdonExternSignatures.ArraySet(_objectArrayType), "saved frame");

            AddInPlace(_recStackAddress, "op_Addition");
        }

        private void EmitPopFrameValue(Slot target)
        {
            AddInPlace(_recStackAddress, "op_Subtraction");
            _asm.Push(_recStack);
            _asm.Push(_recStackAddress);
            _asm.Push(target);
            Extern(UdonExternSignatures.ArrayGet(_objectArrayType), "saved frame");
        }

        /// <summary>Doubles the manual stack when it is too small for the next frame.</summary>
        private void EmitEnsureStackCapacity(int count)
        {
            Slot needed = EmitBinaryOperator(_recStackAddress, IntConstant(count), _intType, "op_Addition", _intType, null);
            Slot capacity = ArrayLength(_recStack);
            Slot full = EmitBinaryOperator(needed, capacity, _intType, "op_GreaterThanOrEqual", _boolType, null);

            string enough = NewLabel("recStackEnough");
            _asm.JumpIfFalse(full, enough);

            // A method that never stops calling itself would use up all memory.
            string allowed = NewLabel("recStackAllowed");
            _asm.JumpIfFalse(EmitBinaryOperator(needed, IntConstant(MaxRecursionStack), _intType, "op_GreaterThan", _boolType, null), allowed);
            EmitFailure(ConstantSlot(_stringType, "StackOverflowException: A method keeps calling itself."));
            _asm.MarkLabel(allowed);

            // Grow past what this frame needs: doubling a small stack is not enough for a method with
            // hundreds of live slots.
            Slot newCapacity = EmitBinaryOperator(needed, IntConstant(2), _intType, "op_Multiply", _intType, null);
            Slot newStack = NewSlot(_objectArrayType, "recStackNew");

            _asm.Push(newCapacity);
            _asm.Push(newStack);
            Extern("SystemObjectArray.__ctor__SystemInt32__SystemObjectArray", "recursion stack allocation");

            _asm.Push(_recStack);
            _asm.Push(newStack);
            _asm.Push(capacity);
            Extern("SystemArray.__Copy__SystemArray_SystemArray_SystemInt32__SystemVoid", "recursion stack copy");

            Copy(newStack, _recStack);
            _asm.MarkLabel(enough);
        }

        /// <summary>Starts a recursive method from an entry point.</summary>
        private void EmitRecursiveEntryPoint(IMethodSymbol method, List<Slot> arguments, Slot returnSlot)
        {
            Slot value = InlineMethod(method, _udonThisSlot, arguments, null);

            if (returnSlot != null && value != null)
                Copy(ConvertTo(value, returnSlot.Type), returnSlot);
        }
    }
}
