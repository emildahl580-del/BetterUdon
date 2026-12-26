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
        public int playerId { get; set; } = 1;
        public bool isLocal { get; set; } = true;
        public bool isMaster => Networking.Master == this;
        public bool IsOwner(GameObject obj) => Networking.IsOwner(this, obj);
    }

    public class VRCUrl
    {
        private readonly string _url;
        public static VRCUrl Empty { get; } = new VRCUrl("");
        public VRCUrl(string url) { _url = url; }
        public string Get() => _url;
        public override string ToString() => _url;
    }

    /// <summary>Several players in one instance. Without one, network calls are only logged.</summary>
    public interface INetworkSimulation
    {
        VRCPlayerApi LocalPlayer { get; }
        VRCPlayerApi Master { get; }
        VRCPlayerApi GetOwner(GameObject obj);
        void SetOwner(VRCPlayerApi player, GameObject obj);
        void RequestSerialization(VRC.Udon.UdonBehaviour behaviour);

        /// <summary>The same action, but run later as the player who runs now.</summary>
        Action AsNow(Action action);

        void SendEvent(VRC.Udon.UdonBehaviour behaviour, VRC.Udon.Common.Interfaces.NetworkEventTarget target, string eventName, object[] parameters);
    }

    public static class Networking
    {
        public enum SyncType { Unknown, None, Continuous, Manual }

        internal static INetworkSimulation Simulation;
        private static readonly VRCPlayerApi _local = new VRCPlayerApi();
        public static VRCPlayerApi LocalPlayer => Simulation?.LocalPlayer ?? _local;
        public static VRCPlayerApi Master => Simulation?.Master ?? _local;
        public static bool IsMaster => LocalPlayer == Master;
        public static VRCPlayerApi GetOwner(GameObject obj) => Simulation?.GetOwner(obj) ?? _local;
        public static bool IsOwner(GameObject obj) => GetOwner(obj) == LocalPlayer;
        public static bool IsOwner(VRCPlayerApi player, GameObject obj) => GetOwner(obj) == player;

        public static void SetOwner(VRCPlayerApi player, GameObject obj)
        {
            if (Simulation != null)
                Simulation.SetOwner(player, obj);
            else
                Debug.Log("[SetOwner] " + obj.name + " -> " + player.displayName);
        }
    }
}

namespace VRC.Udon.Common
{
    public struct DeserializationResult { public float sendTime, receiveTime; public bool isFromStorage; }
    public struct SerializationResult { public bool success; public int byteCount; }
}

namespace VRC.Udon.Common.Enums
{
    public enum EventTiming { Update, LateUpdate }
}

namespace VRC.Udon.Common.Interfaces
{
    using VRC.Udon.Common.Enums;

    public enum NetworkEventTarget { All, Owner, Others, Self }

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
    using VRC.SDKBase;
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

        /// <summary>
        /// The first OnEnable and Start run together, in the first frame in which the object is active. Until then
        /// only custom events, delayed events and changes of variables reach the program.
        /// </summary>
        public bool HasStarted = true;

        internal void Start()
        {
            if (HasStarted || !gameObject.activeInHierarchy)
                return;

            HasStarted = true;
            foreach (string name in new[] { "_onEnable", "_start" })
            {
                if (Backend.HasEvent(name))
                    Backend.RunEvent(name);
            }
        }

        public void SendCustomEvent(string eventName)
        {
            if (Backend.HasEvent(eventName))
                Backend.RunEvent(eventName);
            else if (!eventName.StartsWith("__"))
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

        internal override void ActiveChanged(bool active)
        {
            if (!HasStarted)
            {
                if (active)
                    PlayerLoop.NextFrame(AsNow(Start));
                return;
            }

            foreach (string name in active ? new[] { "OnEnable", "_onEnable" } : new[] { "OnDisable", "_onDisable" })
            {
                if (Backend != null && Backend.HasEvent(name))
                    Backend.RunEvent(name);
            }
        }

        // The delayed events of a program are recorded and not carried out. Those that the compiler adds do arrive.
        public void SendCustomEventDelayedSeconds(string eventName, float delaySeconds, EventTiming eventTiming = EventTiming.Update)
        {
            if (eventName.StartsWith("__"))
                PlayerLoop.DelayedEvent(0, Math.Max(delaySeconds, 0.001f), AsNow(() => SendCustomEvent(eventName)), 0);
            else
                Debug.Log("[Delayed] " + eventName + " in " + delaySeconds + " s");
        }

        public void SendCustomEventDelayedFrames(string eventName, int delayFrames, EventTiming eventTiming = EventTiming.Update)
        {
            if (eventName.StartsWith("__") && delayFrames == 1)
                PlayerLoop.DelayedEvent(1, 0f, AsNow(() => SendCustomEvent(eventName)), 1);
            else
                Debug.Log("[Delayed] " + eventName + " in " + delayFrames + " frames");
        }

        private static Action AsNow(Action action) => Networking.Simulation?.AsNow(action) ?? action;

        public void RequestSerialization()
        {
            if (Networking.Simulation != null)
                Networking.Simulation.RequestSerialization(this);
            else
                Debug.Log("[RequestSerialization]");
        }

        public void SendCustomNetworkEvent(NetworkEventTarget target, string eventName) => Send(target, eventName);
        public void SendCustomNetworkEvent(NetworkEventTarget target, string eventName, object parameter0) => Send(target, eventName, parameter0);
        public void SendCustomNetworkEvent(NetworkEventTarget target, string eventName, object parameter0, object parameter1) => Send(target, eventName, parameter0, parameter1);
        public void SendCustomNetworkEvent(NetworkEventTarget target, string eventName, object parameter0, object parameter1, object parameter2) => Send(target, eventName, parameter0, parameter1, parameter2);
        public void SendCustomNetworkEvent(NetworkEventTarget target, string eventName, object parameter0, object parameter1, object parameter2, object parameter3) => Send(target, eventName, parameter0, parameter1, parameter2, parameter3);
        public void SendCustomNetworkEvent(NetworkEventTarget target, string eventName, object parameter0, object parameter1, object parameter2, object parameter3, object parameter4) => Send(target, eventName, parameter0, parameter1, parameter2, parameter3, parameter4);
        public void SendCustomNetworkEvent(NetworkEventTarget target, string eventName, object parameter0, object parameter1, object parameter2, object parameter3, object parameter4, object parameter5) => Send(target, eventName, parameter0, parameter1, parameter2, parameter3, parameter4, parameter5);
        public void SendCustomNetworkEvent(NetworkEventTarget target, string eventName, object parameter0, object parameter1, object parameter2, object parameter3, object parameter4, object parameter5, object parameter6) => Send(target, eventName, parameter0, parameter1, parameter2, parameter3, parameter4, parameter5, parameter6);
        public void SendCustomNetworkEvent(NetworkEventTarget target, string eventName, object parameter0, object parameter1, object parameter2, object parameter3, object parameter4, object parameter5, object parameter6, object parameter7) => Send(target, eventName, parameter0, parameter1, parameter2, parameter3, parameter4, parameter5, parameter6, parameter7);

        private void Send(NetworkEventTarget target, string eventName, params object[] parameters)
        {
            if (Networking.Simulation != null)
                Networking.Simulation.SendEvent(this, target, eventName, parameters);
            else
                Debug.Log("[NetworkEvent] " + target + " " + eventName + "(" +
                          string.Join(", ", parameters.Select(p => p + ":" + p?.GetType().Name)) + ")");
        }
    }

    /// <summary>Which types Udon can sync and interpolate, as in SDK 3.10.6.</summary>
    public static class UdonNetworkTypes
    {
        private static readonly HashSet<Type> _smooth = new HashSet<Type>
        {
            typeof(byte), typeof(sbyte), typeof(short), typeof(ushort), typeof(int), typeof(uint),
            typeof(long), typeof(ulong), typeof(float), typeof(double),
            typeof(Vector2), typeof(Vector3), typeof(Quaternion),
        };

        private static readonly HashSet<Type> _others = new HashSet<Type>
        {
            typeof(bool), typeof(char), typeof(string), typeof(Vector4), typeof(Color), typeof(Color32), typeof(VRCUrl),
        };

        public static bool CanSync(Type type)
        {
            if (type.IsArray)
                type = type.GetElementType();

            return _smooth.Contains(type) || _others.Contains(type);
        }

        public static bool CanSyncLinear(Type type) => _smooth.Contains(type) || type == typeof(Color) || type == typeof(Color32);
        public static bool CanSyncSmooth(Type type) => _smooth.Contains(type);
    }
}

namespace VRC.SDK3.UdonNetworkCalling
{
    using VRC.SDKBase;
    using VRC.Udon.Common.Interfaces;

    [AttributeUsage(AttributeTargets.Method)]
    public sealed class NetworkCallableAttribute : Attribute
    {
        public int MaxEventsPerSecond { get; }
        public NetworkCallableAttribute(int maxEventsPerSecond = 5) { MaxEventsPerSecond = maxEventsPerSecond; }
    }

    /// <summary>Who sent the network event that runs now.</summary>
    public static class NetworkCalling
    {
        public static bool InNetworkCall { get; private set; }
        public static VRCPlayerApi CallingPlayer { get; private set; }

        public static void SendCustomNetworkEvent(IUdonEventReceiver udonBehaviour, NetworkEventTarget target, string eventName) => udonBehaviour.SendCustomNetworkEvent(target, eventName);
        public static void SendCustomNetworkEvent(IUdonEventReceiver udonBehaviour, NetworkEventTarget target, string eventName, object parameter0) => udonBehaviour.SendCustomNetworkEvent(target, eventName, parameter0);
        public static void SendCustomNetworkEvent(IUdonEventReceiver udonBehaviour, NetworkEventTarget target, string eventName, object parameter0, object parameter1) => udonBehaviour.SendCustomNetworkEvent(target, eventName, parameter0, parameter1);
        public static void SendCustomNetworkEvent(IUdonEventReceiver udonBehaviour, NetworkEventTarget target, string eventName, object parameter0, object parameter1, object parameter2) => udonBehaviour.SendCustomNetworkEvent(target, eventName, parameter0, parameter1, parameter2);
        public static void SendCustomNetworkEvent(IUdonEventReceiver udonBehaviour, NetworkEventTarget target, string eventName, object parameter0, object parameter1, object parameter2, object parameter3) => udonBehaviour.SendCustomNetworkEvent(target, eventName, parameter0, parameter1, parameter2, parameter3);
        public static void SendCustomNetworkEvent(IUdonEventReceiver udonBehaviour, NetworkEventTarget target, string eventName, object parameter0, object parameter1, object parameter2, object parameter3, object parameter4) => udonBehaviour.SendCustomNetworkEvent(target, eventName, parameter0, parameter1, parameter2, parameter3, parameter4);
        public static void SendCustomNetworkEvent(IUdonEventReceiver udonBehaviour, NetworkEventTarget target, string eventName, object parameter0, object parameter1, object parameter2, object parameter3, object parameter4, object parameter5) => udonBehaviour.SendCustomNetworkEvent(target, eventName, parameter0, parameter1, parameter2, parameter3, parameter4, parameter5);
        public static void SendCustomNetworkEvent(IUdonEventReceiver udonBehaviour, NetworkEventTarget target, string eventName, object parameter0, object parameter1, object parameter2, object parameter3, object parameter4, object parameter5, object parameter6) => udonBehaviour.SendCustomNetworkEvent(target, eventName, parameter0, parameter1, parameter2, parameter3, parameter4, parameter5, parameter6);
        public static void SendCustomNetworkEvent(IUdonEventReceiver udonBehaviour, NetworkEventTarget target, string eventName, object parameter0, object parameter1, object parameter2, object parameter3, object parameter4, object parameter5, object parameter6, object parameter7) => udonBehaviour.SendCustomNetworkEvent(target, eventName, parameter0, parameter1, parameter2, parameter3, parameter4, parameter5, parameter6, parameter7);

        public static int GetQueuedEvents(IUdonEventReceiver udonBehaviour, string eventName) => 0;
        public static int GetAllQueuedEvents() => 0;

        /// <summary>As in the SDK, an event that runs inside another one leaves nothing of the outer one behind.</summary>
        internal static void WithNetworkCallingContext(VRCPlayerApi player, Action action)
        {
            CallingPlayer = player;
            InNetworkCall = true;

            try
            {
                action();
            }
            finally
            {
                InNetworkCall = false;
                CallingPlayer = null;
            }
        }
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
