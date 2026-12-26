// UnityEditor and VRChat editor types that the compiler sources mention.
using System;
using System.Collections.Generic;
using System.Linq;
using BetterUdon.Tests;

namespace UnityEngine
{
    internal enum TextAnchor { MiddleLeft }
    internal struct Rect
    {
        public float x, y, width, height;
        public Rect(float x, float y, float width, float height) { this.x = x; this.y = y; this.width = width; this.height = height; }
    }
    internal sealed class RectOffset { public RectOffset(int left, int right, int top, int bottom) { } }
    internal sealed class GUIStyleState { public Color textColor; }
    internal sealed class GUIStyle
    {
        public TextAnchor alignment;
        public RectOffset padding;
        public GUIStyleState normal = new GUIStyleState();
        public GUIStyle() { }
        public GUIStyle(GUIStyle other) { }
    }
    internal static class GUI { public static void Label(Rect position, string text, GUIStyle style) { } }
}

namespace UnityEditor
{
    using UnityEngine;

    internal enum MessageType { Warning }
    internal static class EditorStyles { public static GUIStyle miniLabel = new GUIStyle(), miniBoldLabel = new GUIStyle(); }
    internal static class EditorGUI { public static void DrawRect(Rect rect, Color color) { } }
    internal static class EditorGUILayout
    {
        public static Rect GetControlRect(bool hasLabel, float height) => default;
        public static void LabelField(string label, GUIStyle style) { }
        public static void HelpBox(string message, MessageType type) { }
    }
    internal static class EditorUserBuildSettings { public static string[] activeScriptCompilationDefines => Array.Empty<string>(); }
}

namespace BetterUdon.Editor
{
    /// <summary>Only the numbers that the complexity bar reads.</summary>
    internal sealed class BetterUdonProgramAsset
    {
        public int SlotCount, GenericInstantiationCount, InstructionWordCount, UnoptimizedSlotCount, ProgramSymbolCount;
        public static bool operator ==(BetterUdonProgramAsset a, object b) => ReferenceEquals(a, b);
        public static bool operator !=(BetterUdonProgramAsset a, object b) => !ReferenceEquals(a, b);
        public override bool Equals(object other) => ReferenceEquals(this, other);
        public override int GetHashCode() => 0;
    }
}

namespace VRC.Udon.Graph
{
    internal sealed class UdonNodeParameter { public string name; public Type type; }

    internal sealed class UdonNodeDefinition
    {
        public string fullName;
        public List<UdonNodeParameter> Inputs = new List<UdonNodeParameter>();
        public List<UdonNodeParameter> Outputs = new List<UdonNodeParameter>();
    }
}

namespace VRC.Udon.EditorBindings
{
    using VRC.Udon.Graph;

    internal sealed class UdonEditorInterface
    {
        // Every event of SDK 3.10.6, with the types and names of the arguments that the node definitions give.
        private static readonly string[] _events =
        {
            "Custom(System.String EventName, System.Int32 MaxEventsPerSecond)",
            "FixedUpdate()",
            "InputDrop(System.Boolean boolValue, VRC.Udon.Common.UdonInputEventArgs args)",
            "InputGrab(System.Boolean boolValue, VRC.Udon.Common.UdonInputEventArgs args)",
            "InputJump(System.Boolean boolValue, VRC.Udon.Common.UdonInputEventArgs args)",
            "InputLookHorizontal(System.Single floatValue, VRC.Udon.Common.UdonInputEventArgs args)",
            "InputLookVertical(System.Single floatValue, VRC.Udon.Common.UdonInputEventArgs args)",
            "InputMoveHorizontal(System.Single floatValue, VRC.Udon.Common.UdonInputEventArgs args)",
            "InputMoveVertical(System.Single floatValue, VRC.Udon.Common.UdonInputEventArgs args)",
            "InputUse(System.Boolean boolValue, VRC.Udon.Common.UdonInputEventArgs args)",
            "Interact()",
            "LateUpdate()",
            "MidiControlChange(System.Int32 channel, System.Int32 number, System.Int32 value)",
            "MidiNoteOff(System.Int32 channel, System.Int32 number, System.Int32 velocity)",
            "MidiNoteOn(System.Int32 channel, System.Int32 number, System.Int32 velocity)",
            "OnAnimatorIK(System.Int32 layerIndex)",
            "OnAnimatorMove()",
            "OnAsyncGpuReadbackComplete(VRC.SDK3.Rendering.VRCAsyncGPUReadbackRequest request)",
            "OnAvatarChanged(VRC.SDKBase.VRCPlayerApi player)",
            "OnAvatarEyeHeightChanged(VRC.SDKBase.VRCPlayerApi player, System.Single prevEyeHeightAsMeters)",
            "OnBecameInvisible()",
            "OnBecameVisible()",
            "OnCollisionEnter(UnityEngine.Collision other)",
            "OnCollisionEnter2D(UnityEngine.Collision2D other)",
            "OnCollisionExit(UnityEngine.Collision other)",
            "OnCollisionExit2D(UnityEngine.Collision2D other)",
            "OnCollisionStay(UnityEngine.Collision other)",
            "OnCollisionStay2D(UnityEngine.Collision2D other)",
            "OnContactEnter(VRC.Dynamics.ContactEnterInfo contactInfo)",
            "OnContactExit(VRC.Dynamics.ContactExitInfo contactInfo)",
            "OnControllerColliderHit(UnityEngine.ControllerColliderHit hit)",
            "OnControllerColliderHitPlayer(VRC.SDK3.ControllerColliderPlayerHit hit)",
            "OnDeserialization(VRC.Udon.Common.DeserializationResult result)",
            "OnDestroy()",
            "OnDisable()",
            "OnDroneTriggerEnter(VRC.SDKBase.VRCDroneApi drone)",
            "OnDroneTriggerExit(VRC.SDKBase.VRCDroneApi drone)",
            "OnDroneTriggerStay(VRC.SDKBase.VRCDroneApi drone)",
            "OnDrop()",
            "OnEnable()",
            "OnImageLoadError(VRC.SDK3.Image.IVRCImageDownload IVRCImageDownload)",
            "OnImageLoadSuccess(VRC.SDK3.Image.IVRCImageDownload IVRCImageDownload)",
            "OnInputMethodChanged(VRC.SDKBase.VRCInputMethod inputMethod)",
            "OnJointBreak(System.Single breakForce)",
            "OnJointBreak2D(UnityEngine.Joint2D brokenJoint)",
            "OnLanguageChanged(System.String language)",
            "OnListAvailableProducts(VRC.Economy.IProduct[] result)",
            "OnListProductOwners(VRC.Economy.IProduct result, System.String[] owners)",
            "OnListPurchases(VRC.Economy.IProduct[] result, VRC.SDKBase.VRCPlayerApi player)",
            "OnMasterTransferred(VRC.SDKBase.VRCPlayerApi newMaster)",
            "OnMouseDown()",
            "OnMouseDrag()",
            "OnMouseEnter()",
            "OnMouseExit()",
            "OnMouseOver()",
            "OnMouseUp()",
            "OnMouseUpAsButton()",
            "OnOwnershipRequest(VRC.SDKBase.VRCPlayerApi requester, VRC.SDKBase.VRCPlayerApi newOwner)",
            "OnOwnershipTransferred(VRC.SDKBase.VRCPlayerApi player)",
            "OnParticleCollision(UnityEngine.GameObject other)",
            "OnParticleTrigger()",
            "OnPersistenceUsageUpdated()",
            "OnPhysBoneGrabbed(VRC.Dynamics.PhysBoneGrabbedInfo physBoneInfo)",
            "OnPhysBonePosed(VRC.Dynamics.PhysBonePosedInfo physBoneInfo)",
            "OnPhysBoneReleased(VRC.Dynamics.PhysBoneReleasedInfo physBoneInfo)",
            "OnPhysBoneUnPosed(VRC.Dynamics.PhysBoneUnPosedInfo physBoneInfo)",
            "OnPickup()",
            "OnPickupUseDown()",
            "OnPickupUseUp()",
            "OnPlayerCollisionEnter(VRC.SDKBase.VRCPlayerApi player)",
            "OnPlayerCollisionExit(VRC.SDKBase.VRCPlayerApi player)",
            "OnPlayerCollisionStay(VRC.SDKBase.VRCPlayerApi player)",
            "OnPlayerDataStorageExceeded(VRC.SDKBase.VRCPlayerApi player)",
            "OnPlayerDataStorageWarning(VRC.SDKBase.VRCPlayerApi player)",
            "OnPlayerDataUpdated(VRC.SDKBase.VRCPlayerApi player, VRC.SDK3.Persistence.PlayerData+Info[] infos)",
            "OnPlayerJoined(VRC.SDKBase.VRCPlayerApi player)",
            "OnPlayerLeft(VRC.SDKBase.VRCPlayerApi player)",
            "OnPlayerObjectStorageExceeded(VRC.SDKBase.VRCPlayerApi player)",
            "OnPlayerObjectStorageWarning(VRC.SDKBase.VRCPlayerApi player)",
            "OnPlayerParticleCollision(VRC.SDKBase.VRCPlayerApi player)",
            "OnPlayerRespawn(VRC.SDKBase.VRCPlayerApi player)",
            "OnPlayerRestored(VRC.SDKBase.VRCPlayerApi player)",
            "OnPlayerSuspendChanged(VRC.SDKBase.VRCPlayerApi player)",
            "OnPlayerTriggerEnter(VRC.SDKBase.VRCPlayerApi player)",
            "OnPlayerTriggerExit(VRC.SDKBase.VRCPlayerApi player)",
            "OnPlayerTriggerStay(VRC.SDKBase.VRCPlayerApi player)",
            "OnPostRender()",
            "OnPostSerialization(VRC.Udon.Common.SerializationResult result)",
            "OnPreCull()",
            "OnPreRender()",
            "OnPreSerialization()",
            "OnProductEvent(VRC.Economy.IProduct result, VRC.SDKBase.VRCPlayerApi player)",
            "OnPurchaseConfirmed(VRC.Economy.IProduct result, VRC.SDKBase.VRCPlayerApi player, System.Boolean purchasedNow)",
            "OnPurchaseConfirmedMultiple(VRC.Economy.IProduct result, VRC.SDKBase.VRCPlayerApi player, System.Boolean purchasedNow, System.Int32 quantity)",
            "OnPurchaseExpired(VRC.Economy.IProduct result, VRC.SDKBase.VRCPlayerApi player)",
            "OnPurchasesLoaded(VRC.Economy.IProduct[] result, VRC.SDKBase.VRCPlayerApi player)",
            "OnRenderImage(UnityEngine.RenderTexture src, UnityEngine.RenderTexture dest)",
            "OnRenderObject()",
            "OnScreenUpdate(VRC.SDK3.Platform.ScreenUpdateData data)",
            "OnSpawn()",
            "OnStationEntered(VRC.SDKBase.VRCPlayerApi player)",
            "OnStationExited(VRC.SDKBase.VRCPlayerApi player)",
            "OnStringLoadError(VRC.SDK3.StringLoading.IVRCStringDownload IVRCStringDownload)",
            "OnStringLoadSuccess(VRC.SDK3.StringLoading.IVRCStringDownload IVRCStringDownload)",
            "OnTransformChildrenChanged()",
            "OnTransformParentChanged()",
            "OnTriggerEnter(UnityEngine.Collider other)",
            "OnTriggerEnter2D(UnityEngine.Collider2D other)",
            "OnTriggerExit(UnityEngine.Collider other)",
            "OnTriggerExit2D(UnityEngine.Collider2D other)",
            "OnTriggerStay(UnityEngine.Collider other)",
            "OnTriggerStay2D(UnityEngine.Collider2D other)",
            "OnVariableChange(System.String name, System.Object newValue, System.Object oldValue)",
            "OnVideoEnd()",
            "OnVideoError(VRC.SDK3.Components.Video.VideoError videoError)",
            "OnVideoLoop()",
            "OnVideoReady()",
            "OnVideoStart()",
            "OnVRCCameraSettingsChanged(VRC.SDK3.Rendering.VRCCameraSettings camera)",
            "OnVRCPlusMassGift(VRC.SDKBase.VRCPlayerApi gifter, System.Int32 numGifts)",
            "OnVRCQualitySettingsChanged()",
            "OnWillRenderObject()",
            "PostLateUpdate()",
            "Start()",
            "Update()",
        };

        public IEnumerable<UdonNodeDefinition> GetNodeDefinitions() =>
            ExternRegistry.All.Select(e => Definition(e.Signature, e.InputCount, OutputsOf(e)))
                .Concat(GetNodeDefinitions("Event_"));

        public IEnumerable<UdonNodeDefinition> GetNodeDefinitions(string prefix)
        {
            if (prefix != "Event_")
                throw new NotSupportedException(prefix);

            return _events.Select(e => e.TrimEnd(')').Split('(')).Select(e => new UdonNodeDefinition
            {
                fullName = prefix + e[0],
                Outputs = e[1].Split(new[] { ", " }, StringSplitOptions.RemoveEmptyEntries).Select(o => o.Split(' '))
                    .Select(o => new UdonNodeParameter { type = FindType(o[0]), name = o[1] }).ToList(),
            });
        }

        /// <summary>Like the SDK, this lists ref and out parameters twice: here and as inputs.</summary>
        private static IEnumerable<string> OutputsOf(Extern function) =>
            Enumerable.Range(0, function.InputCount).Where(i => function.WritesBack[i]).Select(i => "output" + i)
                .Concat(function.HasOutput ? new[] { "result" } : new string[0]);

        /// <summary>Null for a type that has no stand-in.</summary>
        private static Type FindType(string name) =>
            AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType(name)).FirstOrDefault(t => t != null);

        private static UdonNodeDefinition Definition(string name, int inputs, IEnumerable<string> outputs) => new UdonNodeDefinition
        {
            fullName = name,
            Inputs = Enumerable.Range(0, inputs).Select(i => new UdonNodeParameter { name = "input" + i }).ToList(),
            Outputs = outputs.Select(o => new UdonNodeParameter { name = o }).ToList(),
        };
    }
}

namespace VRC.Udon.Editor
{
    internal sealed class UdonEditorManager
    {
        public static readonly UdonEditorManager Instance = new UdonEditorManager();
        public void GetNodeRegistries() { }
    }
}
