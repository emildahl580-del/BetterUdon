using System.Collections.Generic;
using System.Linq;

namespace BetterUdon.Editor
{
    /// <summary>
    /// Events that arrive while another event of the same behaviour is still running.
    ///
    /// <c>SendCustomEvent</c>, <c>SetActive</c> and others can start an event in the middle of a method.
    /// It runs on the same heap, where it would overwrite the locals of the interrupted code: locals of
    /// different events share slots, and callable blocks exist only once. An event that finds another one
    /// running therefore saves those slots first, and puts them back when it ends.
    ///
    /// This is added to the optimized program, because only then is it known which slots hold a value
    /// that is still needed when such a call is made. Programs without any stay as they are.
    /// </summary>
    internal sealed partial class BehaviourCodeGenerator
    {
        private void ProtectFromNestedEvents()
        {
            HashSet<string> names = UdonAssemblyOptimizer.FindSlotsLiveAcrossEvents(_asm);
            List<Slot> saved = _asm.Slots.Where(slot => names.Contains(slot.Name) && slot.Reusable &&
                                                        slot != _recStack && slot != _recStackAddress).ToList();

            if (saved.Count == 0)
                return;

            EnsureRecursiveStack();

            Slot running = _asm.AddSlot("__eventRunning", "SystemBoolean", _boolType);
            running.InitialValue = false;
            Slot depth = _asm.AddSlot("__eventDepth", "SystemInt32", _intType);
            depth.InitialValue = 0;
            Slot returnAddress = NewSlot(_uintType, "eventReturnAddress");

            string saveLabel = NewLabel("eventSave");
            string exitLabel = NewLabel("eventExit");
            string outerLabel = NewLabel("eventOuter");
            List<string> bodyLabels = new List<string>();

            foreach (AssemblyBuilder.Line line in _asm.Lines.Where(line => line.Halt))
            {
                line.Halt = false;
                line.JumpTarget = exitLabel;
            }

            foreach (string entry in _asm.Lines.Where(line => line.EmitLabel).Select(line => line.Label).ToList())
            {
                string firstLabel = NewLabel("eventFirst");
                string bodyLabel = NewLabel("eventBody");
                bodyLabels.Add(bodyLabel);

                Slot address = _asm.AddSlot("__returnTo_" + _slotCounter++, "SystemUInt32", _uintType);
                address.AddressLabel = bodyLabel;

                int start = _asm.Lines.Count;
                _asm.JumpIfFalse(running, firstLabel);
                _asm.Copy(address, returnAddress);
                _asm.Jump(saveLabel);
                _asm.MarkLabel(firstLabel);
                _asm.Copy(ConstantSlot(_boolType, true), running);
                _asm.MarkLabel(bodyLabel);
                List<AssemblyBuilder.Line> prologue = TakeLines(start);
                _asm.Lines.InsertRange(_asm.Lines.FindIndex(line => line.EmitLabel && line.Label == entry) + 1, prologue);
            }

            _asm.MarkLabel(saveLabel);
            EmitEnsureStackCapacity(saved.Count + 1);

            foreach (Slot slot in saved)
            {
                _asm.Push(_recStack);
                _asm.Push(_recStackAddress);
                _asm.Push(slot);
                Extern("SystemObjectArray.__Set__SystemInt32_SystemObject__SystemVoid", "nested event");
                AddInPlace(_recStackAddress, "op_Addition");
            }

            AddInPlace(depth, "op_Addition");
            _asm.JumpIndirect(returnAddress, bodyLabels);

            _asm.MarkLabel(exitLabel);
            _asm.JumpIfFalse(EmitBinaryOperator(depth, IntConstant(0), _intType, "op_GreaterThan", _boolType, null), outerLabel);
            AddInPlace(depth, "op_Subtraction");
            Slot value = NewSlot(_objectType, "eventRestore");

            for (int i = saved.Count - 1; i >= 0; i--)
            {
                AddInPlace(_recStackAddress, "op_Subtraction");
                _asm.Push(_recStack);
                _asm.Push(_recStackAddress);
                _asm.Push(value);
                Extern("SystemObjectArray.__Get__SystemInt32__SystemObject", "nested event");
                _asm.Copy(value, saved[i]);
            }

            Halt();
            _asm.MarkLabel(outerLabel);
            _asm.Copy(ConstantSlot(_boolType, false), running);
            Halt();
        }

        private void AddInPlace(Slot counter, string operatorName)
        {
            _asm.Push(counter);
            _asm.Push(IntConstant(1));
            _asm.Push(counter);
            Extern(UdonExternSignatures.BuiltinOperator(_intType, operatorName, _intType, _intType, false), "counter");
        }
    }
}
