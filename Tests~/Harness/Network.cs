using System;
using System.Collections.Generic;
using System.Linq;
using BetterUdon.Editor;
using BetterUdon.Testing;
using UnityEngine;
using VRC.SDKBase;
using VRC.SDK3.UdonNetworkCalling;
using VRC.Udon;
using VRC.Udon.Common.Interfaces;

namespace BetterUdon.Tests
{
    /// <summary>
    /// Several players in one instance, each with their own copy of the scene. The rules come from
    /// UdonBehaviour and ClientSim in SDK 3.10.6 and from VRChat's networking documentation. What a player does takes
    /// effect at once for that player, and for the others when <see cref="Deliver"/> runs.
    /// </summary>
    internal sealed class Network : INetworkSimulation, IDisposable
    {
        public sealed class Player
        {
            public int Id;
            public string Name;
            public World World;
            public readonly Dictionary<string, int> Owners = new Dictionary<string, int>();
            public readonly Dictionary<int, VRCPlayerApi> Apis = new Dictionary<int, VRCPlayerApi>();
        }

        private const string Root = "Host";

        private readonly Type _type;
        private readonly UdonOptimizationFlags _level;
        private readonly List<Player> _players = new List<Player>();
        private readonly Queue<Action> _messages = new Queue<Action>();
        private readonly Dictionary<UdonBehaviour, BetterUdonCompileResult> _programs = new Dictionary<UdonBehaviour, BetterUdonCompileResult>();
        private readonly List<string> _log = new List<string>();
        private Player _current;
        private int _lastId;

        /// <summary>Whoever joins has the values before the first event of the program, which happens in VRChat too.</summary>
        public bool ValuesBeforeStart;

        /// <summary>Values arrive without OnDeserialization, as VRChat sometimes does for late joiners.</summary>
        public bool WithoutDeserialization;

        /// <summary>Everyone sends without OnPreSerialization, as when their object was never active.</summary>
        public bool WithoutPreSerialization;

        public Network(string typeName, UdonOptimizationFlags level)
        {
            _type = Program.Cases.Behaviours.Single(t => t.Name == typeName);
            _level = level;
            Networking.Simulation = this;
            PlayerLoop.Reset();
        }

        public void Dispose() => Networking.Simulation = null;

        /// <summary>What was logged since the last call, each line with the name of the player it was logged for.</summary>
        public string TakeLog()
        {
            string result = string.Join(" | ", _log);
            _log.Clear();
            return result;
        }

        #region What a test does

        /// <param name="start">False for a player whose behaviours have not had their first frame. Only network events
        /// run before that, because UdonBehaviour holds back all others until OnEnable and Start ran.</param>
        public Player Join(string name, bool start = true)
        {
            Player joined = new Player { Id = ++_lastId, Name = name };
            _players.Add(joined);

            foreach (Player player in _players)
            {
                player.Apis[joined.Id] = new VRCPlayerApi { displayName = name, playerId = joined.Id, isLocal = player == joined };
                joined.Apis[player.Id] = new VRCPlayerApi { displayName = player.Name, playerId = player.Id, isLocal = player == joined };
            }

            As(joined, () =>
            {
                BetterUdonCompileResult last = null;
                joined.World = new World(t => last = Program.Cases.Compile(t, _level), udon =>
                {
                    _programs[udon] = last;
                    string created = joined.World.Behaviours.Single(b => b.Value == udon).Key;
                    if (ValuesBeforeStart && _players[0] != joined)
                        Receive(joined, created, Collect(_players.Single(p => p.Id == _players[0].Owners[created]), created));
                }) { RunsOnEnable = start };
                joined.World.Create(_type, Root);
            });

            foreach (string name_ in joined.World.Behaviours.Keys)
                joined.Owners[name_] = _players[0] == joined ? joined.Id : _players[0].Owners[name_];

            if (start)
                Welcome(joined);

            return joined;
        }

        /// <summary>The first frame of a player who joined without <c>start</c>.</summary>
        public void Start(Player player)
        {
            RaiseOnAll(player, "_onEnable");
            Welcome(player);
        }

        private void Welcome(Player joined)
        {
            RaiseOnAll(joined, "_start");

            foreach (Player player in _players)
            {
                foreach (Player other in player == joined ? _players : new List<Player> { joined })
                    RaiseOnAll(player, "_onPlayerJoined", ("onPlayerJoinedPlayer", player.Apis[other.Id]));
            }

            // Someone who joins late gets the current values without the owner asking for it, but no old events.
            foreach (string behaviour in joined.World.Behaviours.Keys)
            {
                Player owner = _players.Single(p => p.Id == _players[0].Owners[behaviour]);
                if (owner != joined && !ValuesBeforeStart && VmOf(owner, behaviour).Program.SyncModes.Count > 0)
                    Serialize(owner, behaviour, new List<Player> { joined });
            }
        }

        public void Leave(Player left)
        {
            bool wasMaster = _players[0] == left;
            _players.Remove(left);

            foreach (Player player in _players)
            {
                RaiseOnAll(player, "_onPlayerLeft", ("onPlayerLeftPlayer", player.Apis[left.Id]));
                if (wasMaster)
                    RaiseOnAll(player, "_onMasterTransferred", ("onMasterTransferredNewMaster", player.Apis[_players[0].Id]));

                foreach (string behaviour in player.Owners.Where(o => o.Value == left.Id).Select(o => o.Key).ToList())
                    ChangeOwner(player, behaviour, _players[0].Id);
            }
        }

        /// <summary>Runs an event of the behaviour for one player only, such as a click.</summary>
        public void Run(Player player, string eventName) => As(player, () => player.World.Behaviours[Root].SendCustomEvent(eventName));

        public object Get(Player player, string variable) => player.World.Behaviours[Root].GetProgramVariable(variable);

        /// <summary>Everything that is on its way arrives, and what that causes too.</summary>
        public void Deliver()
        {
            for (int i = 0; _messages.Count > 0; i++)
            {
                if (i > 1000)
                    throw new UdonException("the players never stop sending");
                _messages.Dequeue()();
            }
        }

        /// <summary>Lets time pass for everyone, for what waits for a later frame.</summary>
        public void NextFrames()
        {
            if (!PlayerLoop.RunFrames(100))
                throw new UdonException("something waits for frames forever");
        }

        /// <summary>
        /// Runs frames for all players, and what is on its way arrives before the Update of each. The order in the
        /// client is not known. This is the harder one, because the clock of the delayed events is then a frame behind.
        /// </summary>
        public void Frames(int count)
        {
            for (int i = 0; i < count; i++)
            {
                PlayerLoop.BeforeUpdate(1, Deliver);
                PlayerLoop.RunFrames(1);
            }
        }

        /// <summary>Behaviours with continuous sync are sent all the time, without RequestSerialization.</summary>
        public void SendContinuous()
        {
            foreach (Player player in _players.ToList())
            {
                foreach (string behaviour in player.World.Behaviours.Keys.Where(b => player.Owners[b] == player.Id && ModeOf(player, b) == Networking.SyncType.Continuous).ToList())
                    Serialize(player, behaviour, _players.Where(p => p != player).ToList());
            }
        }

        #endregion

        #region What a program does

        public VRCPlayerApi LocalPlayer => _current?.Apis[_current.Id];
        public VRCPlayerApi Master => _current?.Apis[_players[0].Id];
        public VRCPlayerApi GetOwner(GameObject obj) => _current.Apis[_current.Owners[obj.name]];

        public void SetOwner(VRCPlayerApi newOwner, GameObject obj)
        {
            Player requester = _current;
            string name = obj.name;
            int previousId = requester.Owners[name];

            if (previousId == newOwner.playerId || !Allows(requester, name, requester.Id, newOwner.playerId))
                return;

            // The player who asks does not wait for the answer.
            ChangeOwner(requester, name, newOwner.playerId);
            Player previous = _players.Single(p => p.Id == previousId);

            _messages.Enqueue(() =>
            {
                bool allowed = previous == requester || Allows(previous, name, requester.Id, newOwner.playerId);
                foreach (Player player in _players)
                    ChangeOwner(player, name, allowed ? newOwner.playerId : previousId);
            });
        }

        public void RequestSerialization(UdonBehaviour behaviour)
        {
            Player sender = _current;
            string name = behaviour.gameObject.name;

            if (sender.Owners[name] == sender.Id && ModeOf(sender, name) == Networking.SyncType.Manual)
                _messages.Enqueue(() => Serialize(sender, name, _players.Where(p => p != sender).ToList()));
        }

        public Action AsNow(Action action)
        {
            Player player = _current;
            return () =>
            {
                if (player == null || _players.Contains(player))
                    As(player, action);
            };
        }

        public void SendEvent(UdonBehaviour behaviour, NetworkEventTarget target, string eventName, object[] parameters)
        {
            Player sender = _current;
            string name = behaviour.gameObject.name;
            NetworkCallingEntrypointMetadata call = _programs[behaviour].NetworkMetadata.SingleOrDefault(m => m.Name == eventName);

            if (ModeOf(sender, name) == Networking.SyncType.None)
                throw new UdonException($"network event '{eventName}' on a behaviour with sync mode None");
            if (!behaviour.Backend.HasEvent(eventName))
                throw new UdonException($"network event '{eventName}' does not exist");
            if (call == null && eventName.StartsWith("_"))
                throw new UdonException($"'{eventName}' may not be run remotely");
            if ((call?.Parameters.Length ?? 0) != parameters.Length)
                throw new UdonException($"'{eventName}' has {call?.Parameters.Length ?? 0} parameters, but {parameters.Length} were sent");

            for (int i = 0; i < parameters.Length; i++)
            {
                if (parameters[i] != null && parameters[i].GetType() != call.Parameters[i].Type)
                    throw new UdonException($"parameter {i} of '{eventName}' is {call.Parameters[i].Type.Name}, but {parameters[i].GetType().Name} was sent");
            }

            (string, object)[] arguments = parameters.Select((p, i) => (call.Parameters[i].Name, Copy(p ?? DefaultOf(call.Parameters[i].Type)))).ToArray();
            int owner = sender.Owners[name];

            foreach (Player receiver in _players)
            {
                if (target == NetworkEventTarget.Owner && receiver.Id != owner || target == NetworkEventTarget.Others && receiver == sender ||
                    target == NetworkEventTarget.Self && receiver != sender)
                    continue;

                void Run() => NetworkCalling.WithNetworkCallingContext(receiver.Apis[sender.Id], () => Raise(receiver, name, eventName, arguments));

                if (receiver == sender)
                    Run();
                else
                    _messages.Enqueue(Run);
            }
        }

        #endregion

        /// <summary>VRChat: a null arrives as the default value of the type.</summary>
        private static object DefaultOf(Type type) => type.IsValueType ? Activator.CreateInstance(type) : null;

        private static object Copy(object value) => value is Array array ? array.Clone() : value;

        private static UdonVm VmOf(Player player, string behaviour) => (UdonVm)player.World.Behaviours[behaviour].Backend;

        private Networking.SyncType ModeOf(Player player, string behaviour)
        {
            BetterUdonCompileResult program = _programs[player.World.Behaviours[behaviour]];
            SyncNeed need = BetterUdonSyncModes.GetNeed(program.SyncModeOverride, program.HasSyncedVariables, program.SyncNeedsContinuous);
            return BetterUdonSyncModes.Choose(need, Networking.SyncType.Unknown, new (SyncNeed, Networking.SyncType)[0], out _);
        }

        /// <summary>Runs something on one player's computer.</summary>
        private void As(Player player, Action action)
        {
            Player before = _current;
            CollectLog();
            _current = player;

            try
            {
                action();
            }
            finally
            {
                CollectLog();
                _current = before;
            }
        }

        private void CollectLog()
        {
            foreach (string line in TestLog.Take())
                _log.Add(_current?.Name + ": " + line);
        }

        private void RaiseOnAll(Player player, string eventName, params (string, object)[] arguments)
        {
            foreach (string behaviour in player.World.Behaviours.Keys)
                Raise(player, behaviour, eventName, arguments);
        }

        private bool Raise(Player player, string behaviour, string eventName, params (string, object)[] arguments)
        {
            UdonVm vm = VmOf(player, behaviour);
            if (!vm.HasEvent(eventName))
                return false;

            As(player, () =>
            {
                foreach ((string name, object value) in arguments)
                {
                    if (vm.HasVariable(name))
                        vm.SetVariable(name, Copy(value));
                }

                vm.RunEvent(eventName);
            });

            return true;
        }

        private bool Allows(Player player, string behaviour, int requester, int newOwner) =>
            !Raise(player, behaviour, "_onOwnershipRequest", ("onOwnershipRequestRequester", player.Apis[requester]),
                ("onOwnershipRequestNewOwner", player.Apis[newOwner])) ||
            (VmOf(player, behaviour).GetVariable("__returnValue") is bool answer
                ? answer
                : throw new UdonException("OnOwnershipRequest did not return a bool"));

        private void ChangeOwner(Player player, string behaviour, int owner)
        {
            if (player.Owners[behaviour] == owner)
                return;

            player.Owners[behaviour] = owner;
            Raise(player, behaviour, "_onOwnershipTransferred", ("onOwnershipTransferredPlayer", player.Apis[owner]));
        }

        private void Serialize(Player sender, string behaviour, List<Player> receivers)
        {
            if (sender.Owners[behaviour] != sender.Id)
                return;

            Dictionary<string, object> values = Collect(sender, behaviour);
            Raise(sender, behaviour, "_onPostSerialization", ("onPostSerializationResult", new VRC.Udon.Common.SerializationResult { success = true, byteCount = values.Count }));

            foreach (Player receiver in receivers)
            {
                _messages.Enqueue(() =>
                {
                    // Whoever took the object in the meantime keeps their own values.
                    if (receiver.Owners[behaviour] == receiver.Id)
                        return;

                    Receive(receiver, behaviour, values);

                    if (!WithoutDeserialization)
                        Raise(receiver, behaviour, "_onDeserialization", ("onDeserializationResult", new VRC.Udon.Common.DeserializationResult { sendTime = 1f }));
                });
            }
        }

        private void Receive(Player receiver, string behaviour, Dictionary<string, object> values) => As(receiver, () =>
        {
            foreach (KeyValuePair<string, object> value in values)
                VmOf(receiver, behaviour).SetVariable(value.Key, Copy(value.Value));
        });

        /// <summary>The values that a player sends.</summary>
        private Dictionary<string, object> Collect(Player sender, string behaviour)
        {
            if (!WithoutPreSerialization)
                Raise(sender, behaviour, "_onPreSerialization");

            UdonVm vm = VmOf(sender, behaviour);
            Dictionary<string, object> values = new Dictionary<string, object>();

            foreach (string name in vm.Program.SyncModes.Keys)
            {
                object value = vm.GetVariable(name);

                // VRChat: "If any of the synced arrays are left uninitialized - the behaviour will not sync!"
                if (value == null)
                    throw new UdonException($"'{name}' is null, so the behaviour does not sync");
                if (!UdonNetworkTypes.CanSync(value.GetType()))
                    throw new UdonException($"'{name}' holds a {value.GetType().Name}, which Udon cannot sync");
                if (value is Array array && array.Cast<object>().Contains(null))
                    throw new UdonException($"'{name}' contains null, so the behaviour does not sync");

                values.Add(name, Copy(value));
            }

            return values;
        }
    }
}
