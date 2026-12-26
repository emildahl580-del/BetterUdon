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
    internal sealed class UdonNodeParameter { public string name; }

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
        // Name of the C# method, then the names of the arguments that Udon passes.
        private static readonly string[][] _events =
        {
            new[] { "Start" }, new[] { "Update" }, new[] { "LateUpdate" }, new[] { "FixedUpdate" },
            new[] { "OnEnable" }, new[] { "OnDisable" }, new[] { "Interact" },
            new[] { "OnPlayerJoined", "player" }, new[] { "OnPlayerLeft", "player" },
            new[] { "OnOwnershipRequest", "requester", "newOwner" }, new[] { "OnOwnershipTransferred", "player" },
            new[] { "OnMasterTransferred", "newMaster" },
            new[] { "OnPreSerialization" }, new[] { "OnPostSerialization", "result" },
            new[] { "OnDeserialization", "result" },
        };

        public IEnumerable<UdonNodeDefinition> GetNodeDefinitions() =>
            ExternRegistry.All.Select(e => Definition(e.Signature, e.InputCount, OutputsOf(e)))
                .Concat(GetNodeDefinitions("Event_"));

        public IEnumerable<UdonNodeDefinition> GetNodeDefinitions(string prefix)
        {
            if (prefix != "Event_")
                throw new NotSupportedException(prefix);

            return _events.Select(e => Definition(prefix + e[0], 0, e.Skip(1)));
        }

        /// <summary>Like the SDK, this lists ref and out parameters twice: here and as inputs.</summary>
        private static IEnumerable<string> OutputsOf(Extern function) =>
            Enumerable.Range(0, function.InputCount).Where(i => function.WritesBack[i]).Select(i => "output" + i)
                .Concat(function.HasOutput ? new[] { "result" } : new string[0]);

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
