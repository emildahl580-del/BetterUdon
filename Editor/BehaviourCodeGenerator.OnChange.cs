using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;

namespace BetterUdon.Editor
{
    /// <summary>
    /// <c>[BetterUdonSynced(OnChange = ...)]</c>: a method or property setter that runs when another value
    /// arrives, like <c>FieldChangeCallback</c> in UdonSharp.
    ///
    /// UdonBehaviour raises <c>_onVarChange_name</c> when it writes another value into a variable, one variable
    /// at a time. The event only takes a note here. The callbacks run in <c>_onDeserialization</c>, where every
    /// variable has its new value and the structs are unpacked. Structs are compared while they are unpacked.
    /// </summary>
    internal sealed partial class BehaviourCodeGenerator
    {
        private static bool IsSameField(IFieldSymbol a, IFieldSymbol b) => SymbolEqualityComparer.Default.Equals(a, b);

        private SyncedCallback AddSyncedCallback(IFieldSymbol field, IMethodSymbol method, IPropertySymbol property)
        {
            SyncedCallback callback = new SyncedCallback { Field = field, Method = method, Property = property };
            _syncedCallbacks.Add(callback);

            // An interpolated variable moves a little every frame, so every arrival counts as a change.
            if (GetSyncMode(field) != "none")
                return callback;

            string name = HeapName(field);
            callback.Changed = _asm.AddSlot("__changed_" + name, "SystemBoolean", _boolType);
            callback.Changed.InitialValue = false;
            callback.Changed.IsField = true;
            callback.ByOwner = AddFlag("__changedByOwner_" + name);
            callback.Previous = _asm.AddSlot("__previous_" + name, _fieldSlots[field].UdonType, _fieldSlots[field].Type);
            callback.Previous.IsField = true;
            return callback;
        }

        /// <summary>The events that note a change. They keep the oldest value since the last callback.</summary>
        private void EmitChangeDetection()
        {
            foreach (SyncedCallback callback in _syncedCallbacks)
            {
                if (IsSyncedStructField(callback.Field))
                    continue;

                string name = HeapName(callback.Field);
                Slot old = _asm.AddSlot("_old_" + name, _fieldSlots[callback.Field].UdonType, _fieldSlots[callback.Field].Type);
                old.IsParameter = true;

                _asm.MarkEntryPoint("_onVarChange_" + name);
                _exportedEntryPoints.Add("_onVarChange_" + name);

                string end = NewLabel("changeNoted"), local = NewLabel("changeByOwner");

                if (callback.Changed == null)
                {
                    // After Start, _onDeserialization reports every arrival of an interpolated variable.
                    _asm.JumpIfFalse(EmitNot(HasStarted), local);
                    _asm.JumpIfFalse(EmitNot(EmitIsOwner()), local);
                }
                else
                {
                    Slot isOwner = EmitIsOwner();

                    // What the owner wrote does not count as the old value for what the next owner sends.
                    string isNew = NewLabel("changeIsNew");
                    _asm.JumpIfFalse(callback.Changed, isNew);
                    _asm.JumpIfFalse(callback.ByOwner, end);
                    _asm.MarkLabel(isNew);
                    _asm.Copy(old, callback.Previous);
                    _asm.Copy(isOwner, callback.ByOwner);
                    SetFlag(callback.Changed, true);
                    _asm.MarkLabel(end);
                }

                EmitArrivalNote();
                _asm.MarkLabel(local);
                Halt();
            }
        }

        private void EmitSyncedCallbacks()
        {
            foreach (SyncedCallback callback in _syncedCallbacks)
            {
                Slot field = _fieldSlots[callback.Field];
                string skip = NewLabel("unchanged");
                Slot changed = null;

                if (callback.Changed != null)
                {
                    changed = EmitHasChanged(callback, field);
                    _asm.JumpIfFalse(changed, skip);
                }

                if (callback.Property != null)
                    EmitChangeSetter(callback, field);
                else
                    InlineMethod(callback.Method, _udonThisSlot, new List<Slot>(), null);

                _asm.MarkLabel(skip);
            }
        }

        private Slot EmitHasChanged(SyncedCallback callback, Slot field)
        {
            Slot result = NewSlot(_boolType, "syncChanged");
            _asm.Copy(callback.Changed, result);
            _asm.Copy(ConstantSlot(_boolType, false), callback.Changed);

            if (IsSyncedStructField(callback.Field))
                return result;

            string end = NewLabel("changeChecked");

            if (!(callback.Field.Type is IArrayTypeSymbol))
            {
                // Another behaviour can have written a value that the network took back.
                _asm.JumpIfFalse(result, end);
                _asm.Copy(EmitNot(EmitObjectEquals(callback.Previous, field)), result);
                _asm.MarkLabel(end);
                return result;
            }

            // The event tells arrays apart, not their elements. Without an event the client may have written
            // into the array itself, so that counts as a change.
            string known = NewLabel("changeKnown");
            _asm.JumpIfFalse(EmitNot(result), known);
            _asm.Copy(ConstantSlot(_boolType, true), result);
            _asm.Copy(field, callback.Previous);
            _asm.Jump(end);
            _asm.MarkLabel(known);
            _asm.Copy(EmitArraysDiffer(callback.Previous, field, (IArrayTypeSymbol)callback.Field.Type), result);
            _asm.MarkLabel(end);
            return result;
        }

        private Slot EmitArraysDiffer(Slot a, Slot b, IArrayTypeSymbol type)
        {
            Slot result = NewSlot(_boolType, "syncDiffer");
            Slot lengthA = NewSlot(_intType, "syncLengthA"), lengthB = NewSlot(_intType, "syncLengthB");
            Copy(IntConstant(int.MaxValue), lengthA);
            ClampLengthToArray(lengthA, a);
            Copy(IntConstant(int.MaxValue), lengthB);
            ClampLengthToArray(lengthB, b);
            Copy(EmitBinaryOperator(lengthA, lengthB, _intType, "op_Inequality", _boolType, null), result);

            Slot index = NewSlot(_intType, "syncIndex");
            Copy(IntConstant(0), index);
            string condition = NewLabel("syncDifferCondition"), end = NewLabel("syncDifferEnd");

            _asm.MarkLabel(condition);
            _asm.JumpIfFalse(EmitNot(result), end);
            _asm.JumpIfFalse(EmitBinaryOperator(index, lengthB, _intType, "op_LessThan", _boolType, null), end);
            Slot elementA = new ArrayElementLValue(this, a, index, type, type.ElementType).Get(false);
            Slot elementB = new ArrayElementLValue(this, b, index, type, type.ElementType).Get(false);
            _asm.Copy(EmitNot(EmitObjectEquals(elementA, elementB)), result);
            Copy(EmitBinaryOperator(index, IntConstant(1), _intType, "op_Addition", _intType, null), index);
            _asm.Jump(condition);
            _asm.MarkLabel(end);
            return result;
        }

        /// <summary>
        /// The setter finds the old value in the variable and stores the new one, as when C# calls it. If it
        /// leaves the variable alone, the new value is stored anyway: it is what the other players have.
        /// </summary>
        private void EmitChangeSetter(SyncedCallback callback, Slot field)
        {
            Slot arrived = NewSlot(callback.Field.Type, "syncArrived");
            _asm.Copy(field, arrived);

            if (callback.Previous != null)
                _asm.Copy(callback.Previous, field);

            InlineMethod(callback.Property.SetMethod, _udonThisSlot, new List<Slot> { MaybeCloneStruct(arrived) }, null);

            if (callback.Previous == null)
                return;

            string stored = NewLabel("syncStored");
            _asm.JumpIfFalse(EmitObjectEquals(field, callback.Previous), stored);
            _asm.Copy(arrived, field);
            _asm.MarkLabel(stored);
        }

        private Slot EmitObjectEquals(Slot a, Slot b)
        {
            Slot result = NewSlot(_boolType, "syncEquals");
            _asm.Push(a);
            _asm.Push(b);
            _asm.Push(result);
            Extern("SystemObject.__Equals__SystemObject_SystemObject__SystemBoolean", "comparison of a synced variable");
            return result;
        }

        private Slot EmitNot(Slot value)
        {
            Slot result = NewSlot(_boolType, "syncNot");
            _asm.Push(value);
            _asm.Push(result);
            Extern("SystemBoolean.__op_UnaryNegation__SystemBoolean__SystemBoolean", "comparison of a synced variable");
            return result;
        }
    }
}
