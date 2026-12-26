using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace BetterUdon.Editor
{
    /// <summary>
    /// Callable blocks: code that is compiled once and called, instead of being inlined.
    ///
    /// Methods marked <c>[RecursiveMethod]</c> and the delegate dispatchers are blocks. A call stores the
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

            /// <summary>Slots allocated while the block was compiled.</summary>
            public readonly List<Slot> Locals = new List<Slot>();

            /// <summary>Where the block can return to, for the optimizer.</summary>
            public readonly List<string> ReturnLabels = new List<string>();

            public bool Emitted;
        }

        /// <summary>A call from one block to another, with the code that saves and restores the caller.</summary>
        private sealed class NestedCall
        {
            public CallableBlock Caller;
            public CallableBlock Callee;
            public readonly List<AssemblyBuilder.Line> FrameCode = new List<AssemblyBuilder.Line>();
        }

        private readonly Dictionary<IMethodSymbol, CallableBlock> _recursiveMethods =
            new Dictionary<IMethodSymbol, CallableBlock>(SymbolEqualityComparer.Default);

        /// <summary>Recursive methods of other types that were called but not compiled yet.</summary>
        private readonly Queue<IMethodSymbol> _pendingRecursiveBlocks = new Queue<IMethodSymbol>();

        private readonly List<NestedCall> _nestedCalls = new List<NestedCall>();

        private Slot _recStack;
        private Slot _recStackAddress;
        private CallableBlock _currentBlock;

        private static bool IsRecursiveMethod(IMethodSymbol method)
        {
            return method.GetAttributes().Any(a => a.AttributeClass?.Name == "RecursiveMethodAttribute");
        }

        private CallableBlock GetRecursiveInfo(IMethodSymbol method)
        {
            if (!_recursiveMethods.TryGetValue(method, out CallableBlock info))
            {
                info = new CallableBlock();
                _recursiveMethods.Add(method, info);
            }

            return info;
        }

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

        /// <summary>Assigns labels to every recursive method before any code is emitted.</summary>
        private void PrepareRecursiveMethods(List<IMethodSymbol> methods)
        {
            List<IMethodSymbol> recursive = methods.Where(IsRecursiveMethod).ToList();

            foreach (IMethodSymbol method in recursive)
                PrepareRecursiveMethod(method);
        }

        private void PrepareRecursiveMethod(IMethodSymbol method)
        {
            if (method.IsGenericMethod || method.ContainingType.IsGenericType)
            {
                AddError($"'{method.Name}' cannot be a [RecursiveMethod] because generic methods are not supported.",
                    method.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax());
                return;
            }

            CallableBlock info = GetRecursiveInfo(method);
            CallableBlock current = _currentBlock;
            _currentBlock = null;

            info.Label = "__method_" + UdonTypeSystem.Sanitize(method.Name) + "_" + (_labelCounter++);
            info.ReturnAddress = NewSlot(_uintType, "recReturnAddress");

            // Parameters and the return slot are part of the method's frame, but they have to
            // exist before any block is emitted: a mutually recursive call can target a method
            // whose block has not been compiled yet.
            if (UdonTypeSystem.IsUserClass(method.ContainingType) && !method.IsStatic)
                info.ParameterSlots.Add(NewSlot(method.ContainingType, "recThis"));

            foreach (IParameterSymbol parameter in method.Parameters)
            {
                if (IsReference(parameter))
                    info.ReferenceParameters.Add(info.ParameterSlots.Count);

                info.ParameterSlots.Add(NewSlot(parameter.Type, "recParam"));
            }

            if (!method.ReturnsVoid)
                info.ReturnSlot = NewSlot(method.ReturnType, "recRet");

            _currentBlock = current;
        }

        private void EmitRecursiveMethodBlocks(List<IMethodSymbol> methods)
        {
            foreach (IMethodSymbol method in methods.Where(IsRecursiveMethod))
                EmitRecursiveBlock(method);
        }

        /// <summary>Compiles the method body once, as a block reached by <c>JUMP</c>.</summary>
        private void EmitRecursiveBlock(IMethodSymbol method)
        {
            CallableBlock info = GetRecursiveInfo(method);

            if (info.Emitted)
                return;

            info.Emitted = true;
            _asm.MarkLabel(info.Label);

            CallableBlock previousBlock = _currentBlock;
            Slot previousThis = _thisSlot;
            bool previousThisIsStruct = _thisIsStruct;
            int firstParameter = info.ParameterSlots.Count - method.Parameters.Length;
            _currentBlock = info;

            if (firstParameter > 0)
            {
                _thisSlot = info.ParameterSlots[0];
                _thisIsStruct = true;
            }

            ReturnContext returnContext = new ReturnContext { EndLabel = NewLabel("recEnd") };

            if (!method.ReturnsVoid)
            {
                returnContext.ReturnSlot = info.ReturnSlot;

                // A frame push happens before the first return of this invocation, so the return slot
                // must already hold a valid (default) value rather than null.
                EmitDefaultValue(info.ReturnSlot, method.ReturnType);
            }

            try
            {
                using (PushScope())
                {
                    for (int i = 0; i < method.Parameters.Length; i++)
                    {
                        _scopes[_scopes.Count - 1][method.Parameters[i]] = info.ParameterSlots[firstParameter + i];
                        BoxIfCaptured(method.Parameters[i]);
                    }

                    EmitMethodBody(method, returnContext);
                }
            }
            finally
            {
                _thisSlot = previousThis;
                _thisIsStruct = previousThisIsStruct;
                _currentBlock = previousBlock;
            }

            _asm.MarkLabel(returnContext.EndLabel);
            _asm.JumpIndirect(info.ReturnAddress, info.ReturnLabels);
        }

        /// <summary>
        /// Emits a call to a recursive method. The caller may be a normal method or another recursive
        /// block; in the latter case the caller's live frame is saved and restored around the call, so
        /// direct and mutual recursion share the same mechanism.
        /// </summary>
        /// <param name="instance">The object whose class declares the method, null for a static or own method.</param>
        private Slot EmitRecursiveCall(IMethodSymbol method, Slot instance, List<Slot> arguments, SyntaxNode node)
        {
            CallableBlock info = GetRecursiveInfo(method);

            // Methods of other types are found by their first call.
            if ((method.IsStatic || instance != null) && string.IsNullOrEmpty(info.Label))
            {
                PrepareRecursiveMethod(method);

                if (!string.IsNullOrEmpty(info.Label))
                    _pendingRecursiveBlocks.Enqueue(method);
            }

            if (string.IsNullOrEmpty(info.Label))
            {
                AddError($"'{method.Name}' is marked [RecursiveMethod] but cannot be compiled as a recursive " +
                         "method here. Recursive methods must be non-generic, and either static or declared on " +
                         "the behaviour itself or on a class.", node);
                return method.ReturnsVoid ? null : NewSlot(method.ReturnType, "bad");
            }

            return EmitBlockCall(info, instance, arguments);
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
                    EmitPushFrameValue(slot);

                EndFrameCode(nested, start);
            }

            // An argument can be a parameter of the same block, so all of them are read before any is written.
            List<Slot> values = new List<Slot>();

            for (int i = 0; i < block.ParameterSlots.Count && i < arguments.Count; i++)
                values.Add(Hold(ConvertTo(arguments[i], block.ParameterSlots[i].Type), caller == block));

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
                    Copy(EmitPopFrameValue(frame[i].Type), frame[i]);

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

        /// <summary>Drops the saves around calls that cannot lead back to the block they are in.</summary>
        private void RemoveUnneededFrames()
        {
            if (_nestedCalls.Count == 0)
                return;

            ILookup<CallableBlock, CallableBlock> callees = _nestedCalls.ToLookup(call => call.Caller, call => call.Callee);
            Dictionary<CallableBlock, HashSet<CallableBlock>> reachable = new Dictionary<CallableBlock, HashSet<CallableBlock>>();
            bool anyFrame = false;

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
                    anyFrame = true;
                    continue;
                }

                foreach (AssemblyBuilder.Line line in call.FrameCode)
                    line.Removed = true;
            }

            _asm.Lines.RemoveAll(line => line.Removed);

            if (!anyFrame)
            {
                _asm.MutableSlots.RemoveAll(slot => slot == _recStack || slot == _recStackAddress);
                _recStack = null;
                _recStackAddress = null;
            }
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

            Slot next = EmitBinaryOperator(_recStackAddress, IntConstant(1), _intType, "op_Addition", _intType, null);
            Copy(next, _recStackAddress);
        }

        private Slot EmitPopFrameValue(ITypeSymbol type)
        {
            Slot previous = EmitBinaryOperator(_recStackAddress, IntConstant(1), _intType, "op_Subtraction", _intType, null);
            Copy(previous, _recStackAddress);

            ArrayElementLValue element = new ArrayElementLValue(this, _recStack, _recStackAddress, _objectArrayType, _objectType);
            Slot raw = element.Get(false);

            Slot typed = NewSlot(type, "recPop");
            Copy(raw, typed);
            return typed;
        }

        /// <summary>Doubles the manual stack when it is too small for the next frame.</summary>
        private void EmitEnsureStackCapacity(int count)
        {
            Slot needed = EmitBinaryOperator(_recStackAddress, IntConstant(count), _intType, "op_Addition", _intType, null);
            Slot capacity = ArrayLength(_recStack);
            Slot full = EmitBinaryOperator(needed, capacity, _intType, "op_GreaterThanOrEqual", _boolType, null);

            string enough = NewLabel("recStackEnough");
            _asm.JumpIfFalse(full, enough);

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

        /// <summary>Raises a recursive method as an entry point (trampoline into its block).</summary>
        private void EmitRecursiveEntryPointTrampoline(IMethodSymbol method)
        {
            CallableBlock info = GetRecursiveInfo(method);

            EmitBlockCall(info, new List<Slot>());
            Halt();
        }
    }
}
