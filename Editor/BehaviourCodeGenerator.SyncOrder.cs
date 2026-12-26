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
        private const string PackEvent = "__syncPack";

        private Slot _syncVersion;
        private Slot _arrivalNoted;
        private Slot _structsArrived;
        private Slot _hasStarted;
        private Slot _packCount;

        private bool NotesArrivals => HasSyncedStructs || _syncedCallbacks.Any(callback => callback.Changed != null);

        /// <summary>Synced variables that can become null, except structs, whose mirrors never do.</summary>
        private IEnumerable<KeyValuePair<ISymbol, Slot>> NullableSyncedFields =>
            _fieldSlots.Where(pair => pair.Value.SyncMode != null && pair.Key is IFieldSymbol field && GetEmptySyncValue(field.Type) != null);

        private bool NeedsPreSerialization => HasSyncedStructs || NullableSyncedFields.Any();

        private Slot ArrivalNoted => _arrivalNoted ?? (_arrivalNoted = AddFlag("__arrivalNoted"));
        private Slot HasStarted => _hasStarted ?? (_hasStarted = AddFlag("__syncStarted"));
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

        /// <summary>
        /// A number that nobody has sent before: how often this player has packed, with the player in the last ten bits.
        /// Counting on from the number that arrived last is not enough. A late joiner gets values that nobody else
        /// does, so two players could send the same number. 0 means that nothing was packed yet.
        /// </summary>
        private void EmitNextSyncVersion()
        {
            Slot player = NewSlot(_model.Compilation.GetTypeByMetadataName("VRC.SDKBase.VRCPlayerApi"), "syncPlayer");
            _asm.Push(player);
            Extern("VRCSDKBaseNetworking.__get_LocalPlayer__VRCSDKBaseVRCPlayerApi", "Networking.LocalPlayer");
            Slot sender = NewSlot(_intType, "syncSender");
            _asm.Push(player);
            _asm.Push(sender);
            Extern("VRCSDKBaseVRCPlayerApi.__get_playerId__SystemInt32", "playerId");

            if (_packCount == null)
            {
                _packCount = _asm.AddSlot("__syncCount", "SystemInt32", _intType);
                _packCount.InitialValue = 0;
                _packCount.IsField = true;
            }

            Copy(Combine(_packCount, "op_Addition", 1024), _packCount);
            Copy(EmitBinaryOperator(_packCount, Combine(sender, "op_BitwiseAnd", 1023), _intType, "op_BitwiseOr", _intType, null), _syncVersion);

            Slot Combine(Slot value, string operatorName, int number) =>
                EmitBinaryOperator(value, IntConstant(number), _intType, operatorName, _intType, null);
        }

        /// <summary>
        /// UdonBehaviour also refuses <c>_onPreSerialization</c> until the program has started. An object that is
        /// inactive in the scene can be changed and sent by its own events and by other behaviours all the same, so its
        /// structs are packed when serialization is requested. Udon ignores the event if a program does not have it.
        /// </summary>
        private void EmitPackBeforeStart(Slot receiver)
        {
            if (receiver == _udonThisSlot && !HasSyncedStructs)
                return;

            string end = NewLabel("syncPacksLater");

            if (receiver == _udonThisSlot)
                _asm.JumpIfFalse(EmitNot(HasStarted), end);

            EmitSendEvent(receiver, PackEvent);
            _asm.MarkLabel(end);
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
            EmitSendArrived(false);
            _asm.MarkLabel(noted);
        }

        private void EmitSendArrived(bool later)
        {
            _asm.Push(_udonThisSlot);
            _asm.Push(ConstantSlot(_stringType, ArrivedEvent));
            _asm.Push(later ? ConstantSlot(_floatType, 1f) : IntConstant(1));
            _asm.Push(UpdateTiming());
            Extern($"{UdonReceiverType}.__SendCustomEventDelayed" + (later ? "Seconds__SystemString_SystemSingle_" : "Frames__SystemString_SystemInt32_") +
                   EventTimingType + "__SystemVoid", "arrival of synced values");
        }

        /// <summary>In front of OnEnable and Start, which would find the old structs otherwise.</summary>
        private void EmitUnpackBeforeStart()
        {
            if (NotesArrivals)
                SetFlag(HasStarted, true);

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
            EmitSendEvent(_udonThisSlot, eventName);
            _asm.MarkLabel(skip);
        }

        private void EmitSendEvent(Slot receiver, string eventName)
        {
            _asm.Push(receiver);
            _asm.Push(ConstantSlot(_stringType, eventName));
            Extern($"{UdonReceiverType}.__SendCustomEvent__SystemString__SystemVoid", "synced values");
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

                BeginEvent(PackEvent);
                string packsLater = NewLabel("syncPacksLater"), packs = NewLabel("syncPacks");
                _asm.JumpIfFalse(EmitNot(HasStarted), packsLater);
                EmitJumpIfOwner(packs);
                Halt();
                _asm.MarkLabel(packs);
                EmitPackSyncedStructs();
                _asm.MarkLabel(packsLater);
                Halt();
            }

            BeginEvent(ArrivedEvent);
            string end = NewLabel("arrivedEnd"), ready = NewLabel("arrivedReady");
            _asm.JumpIfFalse(ArrivalNoted, end);

            // Start comes soon for an active object, and the callbacks after it. This asks again, because the object
            // can still become inactive before that. Nothing waits for Start on an inactive one: a callback may be
            // what activates it.
            _asm.JumpIfFalse(EmitNot(HasStarted), ready);
            Slot isActive = NewSlot(_boolType, "syncIsActive");
            _asm.Push(_asm.Slots.First(slot => slot.Name == "__gameObject"));
            _asm.Push(isActive);
            Extern("UnityEngineGameObject.__get_activeInHierarchy__SystemBoolean", "arrival of synced values");
            _asm.JumpIfFalse(isActive, ready);
            EmitSendArrived(true);
            Halt();
            _asm.MarkLabel(ready);
            SetFlag(ArrivalNoted, false);

            if (HasSyncedStructs)
                EmitUnpackArrived();

            EmitSyncedCallbacks();

            _asm.MarkLabel(end);
            Halt();
        }

        /// <summary>
        /// The owner gets nothing from the network, so another behaviour of this player has set the variable. A note
        /// about that would still be there when another player becomes the owner, with an old value to compare with.
        /// </summary>
        private void EmitJumpIfOwner(string label)
        {
            Slot isOwner = NewSlot(_boolType, "syncIsOwner");
            _asm.Push(_asm.Slots.First(slot => slot.Name == "__gameObject"));
            _asm.Push(isOwner);
            Extern("VRCSDKBaseNetworking.__IsOwner__UnityEngineGameObject__SystemBoolean", "arrival of synced values");
            _asm.JumpIfFalse(EmitNot(isOwner), label);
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
