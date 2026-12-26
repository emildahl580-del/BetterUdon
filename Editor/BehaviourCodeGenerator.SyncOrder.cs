using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;

namespace BetterUdon.Editor
{
    /// <summary>
    /// Makes structs and <c>OnChange</c> independent of the order in which VRChat does things.
    ///
    /// UdonBehaviour refuses <c>_onDeserialization</c> until the program has started, so whoever joins late, or whose
    /// object is still inactive, gets values that no event tells about. VRChat is also known to leave the event out
    /// for late joiners. <c>_onVarChange_</c> is raised in both cases. It takes a note, and what
    /// <c>_onDeserialization</c> would have done happens after Start or in the next frame, unless that event came.
    ///
    /// Structs are only unpacked if the sender packed them, which <c>__sync_version</c> tells. A sender whose object
    /// was never active sends mirrors that are still empty. The version also differs in everything that is sent, so
    /// one <c>_onVarChange_</c> event is enough for all structs.
    /// </summary>
    internal sealed partial class BehaviourCodeGenerator
    {
        // Two underscores keep these out of reach of network events and of the names in user code.
        private const string UnpackEvent = "__syncUnpack";
        private const string ArrivedEvent = "__syncArrived";

        private Slot _syncVersion;
        private Slot _arrivalNoted;
        private Slot _structsArrived;

        private bool NotesArrivals => HasSyncedStructs || _syncedCallbacks.Any(callback => callback.Changed != null);

        /// <summary>Synced variables that can become null, except structs, whose mirrors never do.</summary>
        private IEnumerable<KeyValuePair<ISymbol, Slot>> NullableSyncedFields =>
            _fieldSlots.Where(pair => pair.Value.SyncMode != null && pair.Key is IFieldSymbol field && GetEmptySyncValue(field.Type) != null);

        private bool NeedsPreSerialization => HasSyncedStructs || NullableSyncedFields.Any();

        private Slot ArrivalNoted => _arrivalNoted ?? (_arrivalNoted = AddFlag("__arrivalNoted"));
        private Slot StructsArrived => _structsArrived ?? (_structsArrived = AddFlag("__structsArrived"));

        private Slot AddFlag(string name)
        {
            Slot flag = _asm.AddSlot(name, "SystemBoolean", _boolType);
            flag.InitialValue = false;
            flag.IsField = true;
            return flag;
        }

        private void SetFlag(Slot flag, bool value) => _asm.Copy(ConstantSlot(_boolType, value), flag);

        #region Sending

        private void EmitBeforeSerialization()
        {
            foreach (KeyValuePair<ISymbol, Slot> pair in NullableSyncedFields.ToList())
            {
                ITypeSymbol type = ((IFieldSymbol)pair.Key).Type;
                ReplaceNullLeaf(pair.Value, type);

                if (type is IArrayTypeSymbol array && GetEmptySyncValue(array.ElementType) != null)
                    EmitReplaceNullElements(pair.Value, array);
            }

            EmitPackSyncedStructs();
        }

        private void EmitReplaceNullElements(Slot items, IArrayTypeSymbol type)
        {
            string end = NewLabel("syncElementsEnd"), condition = NewLabel("syncElementsCondition");
            Slot length = ArrayLength(items);

            if (HasNativeSearch(type.ElementType))
            {
                Slot found = EmitNativeSearch(items, length, type.ElementType, ConstantSlot(type.ElementType, null));
                _asm.JumpIfFalse(EmitBinaryOperator(found, IntConstant(0), _intType, "op_GreaterThanOrEqual", _boolType, null), end);
            }

            Slot index = NewSlot(_intType, "syncIndex");
            Copy(IntConstant(0), index);
            _asm.MarkLabel(condition);
            _asm.JumpIfFalse(EmitBinaryOperator(index, length, _intType, "op_LessThan", _boolType, null), end);
            ArrayElementLValue element = new ArrayElementLValue(this, items, index, type, type.ElementType);
            Slot value = NewSlot(type.ElementType, "syncValue");
            Copy(element.Get(false), value);
            ReplaceNullLeaf(value, type.ElementType);
            element.Set(value);
            Copy(EmitBinaryOperator(index, IntConstant(1), _intType, "op_Addition", _intType, null), index);
            _asm.Jump(condition);
            _asm.MarkLabel(end);
        }

        /// <summary>Counts from 1 to 255 and starts again. 0 means that nothing was packed yet.</summary>
        private void EmitNextSyncVersion()
        {
            Slot version = NewSlot(_intType, "syncVersion");
            Copy(EmitConversion(_syncVersion, _syncVersion.Type, _intType), version);
            string noOverflow = NewLabel("syncVersionFits");
            _asm.JumpIfFalse(EmitBinaryOperator(version, IntConstant(255), _intType, "op_Equality", _boolType, null), noOverflow);
            Copy(IntConstant(0), version);
            _asm.MarkLabel(noOverflow);
            Slot next = EmitBinaryOperator(version, IntConstant(1), _intType, "op_Addition", _intType, null);
            _asm.Copy(EmitConversion(next, _intType, _syncVersion.Type), _syncVersion);
        }

        #endregion

        #region Receiving

        /// <summary>What <c>_onDeserialization</c> does before the code of the user.</summary>
        private void EmitArrivedValues()
        {
            if (NotesArrivals)
                SetFlag(ArrivalNoted, false);
            if (HasSyncedStructs)
                SetFlag(StructsArrived, false);

            EmitUnpackSyncedStructs();
            EmitSyncedCallbacks();
        }

        /// <summary>Part of the <c>_onVarChange_</c> events. Not every variable has its new value there.</summary>
        private void EmitArrivalNote()
        {
            string noted = NewLabel("arrivalNoted");
            _asm.JumpIfFalse(EmitNot(ArrivalNoted), noted);
            SetFlag(ArrivalNoted, true);
            _asm.Push(_udonThisSlot);
            _asm.Push(ConstantSlot(_stringType, ArrivedEvent));
            _asm.Push(IntConstant(1));
            _asm.Push(UpdateTiming());
            Extern($"{UdonReceiverType}.__SendCustomEventDelayedFrames__SystemString_SystemInt32_{EventTimingType}__SystemVoid", "arrival of synced values");
            _asm.MarkLabel(noted);
        }

        /// <summary>In front of OnEnable and Start, which would find the old structs otherwise.</summary>
        private void EmitUnpackBeforeStart()
        {
            if (HasSyncedStructs)
                EmitRunIf(StructsArrived, UnpackEvent);
        }

        /// <summary>Callbacks wait until Start is done, because they can use what it prepares.</summary>
        private void EmitCallbacksAfterStart()
        {
            if (NotesArrivals)
                EmitRunIf(ArrivalNoted, ArrivedEvent);
        }

        private void EmitRunIf(Slot flag, string eventName)
        {
            string skip = NewLabel("nothingArrived");
            _asm.JumpIfFalse(flag, skip);
            _asm.Push(_udonThisSlot);
            _asm.Push(ConstantSlot(_stringType, eventName));
            Extern($"{UdonReceiverType}.__SendCustomEvent__SystemString__SystemVoid", "arrival of synced values");
            _asm.MarkLabel(skip);
        }

        private void EmitArrivalEvents()
        {
            if (!NotesArrivals)
                return;

            if (HasSyncedStructs)
            {
                // UdonBehaviour writes the old value to the first variable of the program if this one does not exist.
                _asm.AddSlot("_old_" + _syncVersion.Name, _syncVersion.UdonType, _syncVersion.Type).IsParameter = true;
                BeginEvent("_onVarChange_" + _syncVersion.Name);
                SetFlag(StructsArrived, true);
                EmitArrivalNote();
                Halt();

                BeginEvent(UnpackEvent);
                EmitUnpackArrived();
                Halt();
            }

            BeginEvent(ArrivedEvent);
            string end = NewLabel("arrivedEnd");
            _asm.JumpIfFalse(ArrivalNoted, end);
            SetFlag(ArrivalNoted, false);

            if (HasSyncedStructs)
                EmitUnpackArrived();

            if (_syncedCallbacks.Count > 0)
            {
                // The owner gets nothing from the network, so another behaviour has set the variable. That is
                // forgotten here, or it would count as a change when something else arrives later.
                Slot isOwner = NewSlot(_boolType, "syncIsOwner");
                _asm.Push(_asm.Slots.First(slot => slot.Name == "__gameObject"));
                _asm.Push(isOwner);
                Extern("VRCSDKBaseNetworking.__IsOwner__UnityEngineGameObject__SystemBoolean", "arrival of synced values");
                string notOwner = NewLabel("arrivedFromOwner");
                _asm.JumpIfFalse(isOwner, notOwner);

                foreach (SyncedCallback callback in _syncedCallbacks.Where(callback => callback.Changed != null))
                    SetFlag(callback.Changed, false);

                _asm.Jump(end);
                _asm.MarkLabel(notOwner);
                EmitSyncedCallbacks();
            }

            _asm.MarkLabel(end);
            Halt();
        }

        private void EmitUnpackArrived()
        {
            string end = NewLabel("structsUnpacked");
            _asm.JumpIfFalse(StructsArrived, end);
            SetFlag(StructsArrived, false);
            EmitUnpackSyncedStructs();
            _asm.MarkLabel(end);
        }

        private void BeginEvent(string name)
        {
            _asm.MarkEntryPoint(name);
            _exportedEntryPoints.Add(name);
        }

        #endregion
    }
}
