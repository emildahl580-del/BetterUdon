// Parts of VRCSDK3.dll and VRCSDKBase.dll, with the members under the types that declare them in SDK 3.10.6.
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace VRC.SDKBase
{
    /// <summary>Udon lists these members under <see cref="VRC.SDK3.Components.VRCPickup"/> only.</summary>
    public abstract class VRC_Pickup : Behaviour
    {
        public string InteractionText = "";
        public bool IsHeld { get; private set; } = true;
        public void Drop() { IsHeld = false; Debug.Log("[Pickup] drop"); }
    }
}

namespace VRC.SDK3.Components
{
    public class VRCPickup : VRC.SDKBase.VRC_Pickup { }

    public class VRCObjectPool : Behaviour
    {
        public GameObject[] Pool;
    }
}

namespace VRC.SDK3.Video.Components.Base
{
    public abstract class BaseVRCVideoPlayer : Behaviour
    {
        public abstract bool IsPlaying { get; }
        public abstract void Play();
    }
}

namespace VRC.SDK3.Video.Components
{
    /// <summary>Udon has no functions of this type, only those of the base class.</summary>
    public class VRCUnityVideoPlayer : Base.BaseVRCVideoPlayer
    {
        private bool _isPlaying;
        public override bool IsPlaying => _isPlaying;
        public override void Play() => _isPlaying = true;
    }
}

namespace VRC.SDK3.Persistence
{
    public static class PlayerData
    {
        public enum State { Unchanged, Added, Changed, Removed, Restored }

        public struct Info
        {
            public readonly string Key;
            public readonly State State;
            public Info(string key, State state) { Key = key; State = state; }
        }

        private static readonly Dictionary<string, int> _values = new Dictionary<string, int> { ["coins"] = 5, ["level"] = 2 };

        public static IEnumerable<string> GetKeys(VRC.SDKBase.VRCPlayerApi player) => _values.Keys.Select(k => k);
        public static bool TryGetInt(VRC.SDKBase.VRCPlayerApi player, string key, out int value) => _values.TryGetValue(key, out value);
    }
}

namespace VRC.SDK3.Data
{
    public readonly struct DataToken
    {
        private readonly object _value;
        public DataToken(int value) { _value = value; }
        public DataToken(string value) { _value = value; }
        public int Int => (int)_value;
        public string String => (string)_value;
        public static implicit operator DataToken(int value) => new DataToken(value);
        public static implicit operator DataToken(string value) => new DataToken(value);
        public static bool operator ==(in DataToken a, in DataToken b) => Equals(a._value, b._value);
        public static bool operator !=(in DataToken a, in DataToken b) => !Equals(a._value, b._value);
        public override bool Equals(object other) => other is DataToken token && Equals(_value, token._value);
        public override int GetHashCode() => _value?.GetHashCode() ?? 0;
        public override string ToString() => _value?.ToString();
    }

    public class DataList
    {
        private readonly List<DataToken> _items = new List<DataToken>();
        public int Count => _items.Count;
        public DataToken this[int index] { get => _items[index]; set => _items[index] = value; }
        public void Add(DataToken value) => _items.Add(value);
        public bool TryGetValue(int index, out DataToken value)
        {
            value = index < _items.Count ? _items[index] : default;
            return index < _items.Count;
        }
        public DataToken[] ToArray() => _items.ToArray();
    }
}
