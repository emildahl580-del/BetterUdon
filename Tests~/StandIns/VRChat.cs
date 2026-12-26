// The parts of the VRChat SDK that the compiler, the runtime package and the test cases refer to.
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace VRC.SDKBase
{
    public class VRCPlayerApi
    {
        public string displayName { get; set; } = "Local player";
    }

    public static class Networking
    {
        private static readonly VRCPlayerApi _local = new VRCPlayerApi();
        public static VRCPlayerApi LocalPlayer => _local;
        public static void SetOwner(VRCPlayerApi player, GameObject obj) =>
            Debug.Log("[SetOwner] " + obj.name + " -> " + player.displayName);
    }
}

namespace VRC.Udon.Common
{
    public struct DeserializationResult { public float sendTime; public bool isFromStorage; }
    public struct SerializationResult { public bool success; public int byteCount; }
}

namespace VRC.Udon.Common.Enums
{
    public enum EventTiming { Update, LateUpdate }
}

namespace VRC.Udon.Common.Interfaces
{
    using VRC.Udon.Common.Enums;

    public enum NetworkEventTarget { All, Owner }

    public interface IUdonEventReceiver
    {
        void SendCustomEvent(string eventName);
        void SendCustomEventDelayedSeconds(string eventName, float delaySeconds, EventTiming eventTiming = EventTiming.Update);
        void SendCustomEventDelayedFrames(string eventName, int delayFrames, EventTiming eventTiming = EventTiming.Update);
        object GetProgramVariable(string symbolName);
        void SetProgramVariable(string symbolName, object value);
        void RequestSerialization();
        void SendCustomNetworkEvent(NetworkEventTarget target, string eventName);
        void SendCustomNetworkEvent(NetworkEventTarget target, string eventName, object parameter0);
        void SendCustomNetworkEvent(NetworkEventTarget target, string eventName, object parameter0, object parameter1);
        void SendCustomNetworkEvent(NetworkEventTarget target, string eventName, object parameter0, object parameter1, object parameter2);
        void SendCustomNetworkEvent(NetworkEventTarget target, string eventName, object parameter0, object parameter1, object parameter2, object parameter3);
        void SendCustomNetworkEvent(NetworkEventTarget target, string eventName, object parameter0, object parameter1, object parameter2, object parameter3, object parameter4);
        void SendCustomNetworkEvent(NetworkEventTarget target, string eventName, object parameter0, object parameter1, object parameter2, object parameter3, object parameter4, object parameter5);
        void SendCustomNetworkEvent(NetworkEventTarget target, string eventName, object parameter0, object parameter1, object parameter2, object parameter3, object parameter4, object parameter5, object parameter6);
        void SendCustomNetworkEvent(NetworkEventTarget target, string eventName, object parameter0, object parameter1, object parameter2, object parameter3, object parameter4, object parameter5, object parameter6, object parameter7);
    }
}

namespace VRC.Udon
{
    using VRC.Udon.Common.Enums;
    using VRC.Udon.Common.Interfaces;

    /// <summary>What a stand-in <see cref="UdonBehaviour"/> runs: a Udon program, or the plain C# object.</summary>
    public interface IBehaviourBackend
    {
        bool HasEvent(string eventName);
        void RunEvent(string eventName);
        bool HasVariable(string symbolName);
        object GetVariable(string symbolName);
        void SetVariable(string symbolName, object value);
    }

    public class UdonBehaviour : Behaviour, IUdonEventReceiver
    {
        public IBehaviourBackend Backend;

        public void SendCustomEvent(string eventName)
        {
            if (Backend.HasEvent(eventName))
                Backend.RunEvent(eventName);
            else
                Debug.Log("[Udon] no event '" + eventName + "'");
        }

        public object GetProgramVariable(string symbolName) =>
            Backend.HasVariable(symbolName) ? Backend.GetVariable(symbolName) : null;

        public void SetProgramVariable(string symbolName, object value)
        {
            if (Backend.HasVariable(symbolName))
                Backend.SetVariable(symbolName, value);
            else
                Debug.Log("[Udon] no variable '" + symbolName + "'");
        }

        // There are no frames and no network here, so these calls are recorded and not carried out.
        public void SendCustomEventDelayedSeconds(string eventName, float delaySeconds, EventTiming eventTiming = EventTiming.Update) =>
            Debug.Log("[Delayed] " + eventName + " in " + delaySeconds + " s");
        public void SendCustomEventDelayedFrames(string eventName, int delayFrames, EventTiming eventTiming = EventTiming.Update) =>
            Debug.Log("[Delayed] " + eventName + " in " + delayFrames + " frames");
        public void RequestSerialization() => Debug.Log("[RequestSerialization]");

        public void SendCustomNetworkEvent(NetworkEventTarget target, string eventName) => Send(target, eventName);
        public void SendCustomNetworkEvent(NetworkEventTarget target, string eventName, object parameter0) => Send(target, eventName, parameter0);
        public void SendCustomNetworkEvent(NetworkEventTarget target, string eventName, object parameter0, object parameter1) => Send(target, eventName, parameter0, parameter1);
        public void SendCustomNetworkEvent(NetworkEventTarget target, string eventName, object parameter0, object parameter1, object parameter2) => Send(target, eventName, parameter0, parameter1, parameter2);
        public void SendCustomNetworkEvent(NetworkEventTarget target, string eventName, object parameter0, object parameter1, object parameter2, object parameter3) => Send(target, eventName, parameter0, parameter1, parameter2, parameter3);
        public void SendCustomNetworkEvent(NetworkEventTarget target, string eventName, object parameter0, object parameter1, object parameter2, object parameter3, object parameter4) => Send(target, eventName, parameter0, parameter1, parameter2, parameter3, parameter4);
        public void SendCustomNetworkEvent(NetworkEventTarget target, string eventName, object parameter0, object parameter1, object parameter2, object parameter3, object parameter4, object parameter5) => Send(target, eventName, parameter0, parameter1, parameter2, parameter3, parameter4, parameter5);
        public void SendCustomNetworkEvent(NetworkEventTarget target, string eventName, object parameter0, object parameter1, object parameter2, object parameter3, object parameter4, object parameter5, object parameter6) => Send(target, eventName, parameter0, parameter1, parameter2, parameter3, parameter4, parameter5, parameter6);
        public void SendCustomNetworkEvent(NetworkEventTarget target, string eventName, object parameter0, object parameter1, object parameter2, object parameter3, object parameter4, object parameter5, object parameter6, object parameter7) => Send(target, eventName, parameter0, parameter1, parameter2, parameter3, parameter4, parameter5, parameter6, parameter7);

        private static void Send(NetworkEventTarget target, string eventName, params object[] parameters) =>
            Debug.Log("[NetworkEvent] " + target + " " + eventName + "(" +
                      string.Join(", ", parameters.Select(p => p + ":" + p?.GetType().Name)) + ")");
    }

    /// <summary>Which types Udon can sync. Written from VRChat's documentation, not read from the SDK.</summary>
    public static class UdonNetworkTypes
    {
        private static readonly HashSet<Type> _numeric = new HashSet<Type>
        {
            typeof(byte), typeof(sbyte), typeof(short), typeof(ushort), typeof(int), typeof(uint),
            typeof(long), typeof(ulong), typeof(float), typeof(double),
        };

        private static readonly HashSet<Type> _vectors = new HashSet<Type>
        {
            typeof(Vector2), typeof(Vector3), typeof(Vector4), typeof(Quaternion), typeof(Color), typeof(Color32),
        };

        public static bool CanSync(Type type)
        {
            if (type.IsArray)
                type = type.GetElementType();

            return type == typeof(bool) || type == typeof(char) || type == typeof(string) || CanSyncLinear(type);
        }

        public static bool CanSyncLinear(Type type) => _numeric.Contains(type) || _vectors.Contains(type);
        public static bool CanSyncSmooth(Type type) => CanSyncLinear(type);
    }
}

namespace VRC.SDK3.UdonNetworkCalling
{
    [AttributeUsage(AttributeTargets.Method)]
    public sealed class NetworkCallableAttribute : Attribute
    {
        public int MaxEventsPerSecond { get; }
        public NetworkCallableAttribute(int maxEventsPerSecond = 0) { MaxEventsPerSecond = maxEventsPerSecond; }
    }

    public sealed class NetworkCallingParameterMetadata
    {
        public string Name { get; }
        public Type Type { get; }
        public NetworkCallingParameterMetadata(string name, Type type) { Name = name; Type = type; }
    }

    public sealed class NetworkCallingEntrypointMetadata
    {
        public string Name { get; }
        public NetworkCallableAttribute Attribute { get; }
        public NetworkCallingParameterMetadata[] Parameters { get; }

        public NetworkCallingEntrypointMetadata(string name, NetworkCallableAttribute attribute, NetworkCallingParameterMetadata[] parameters)
        {
            Name = name;
            Attribute = attribute;
            Parameters = parameters;
        }
    }
}
