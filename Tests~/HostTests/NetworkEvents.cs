using System;
using BetterUdon.Editor;
using SyncType = VRC.SDKBase.Networking.SyncType;

namespace BetterUdon.Tests
{
    /// <summary>The behaviours of Cases/NetworkEvents.cs with several players, see Harness/Network.cs.</summary>
    internal static class NetworkEvents
    {
        private static void Check(string typeName, string eventName, string expected) => Multiplayer.Play(typeName, network =>
        {
            network.Join("Ann");
            Network.Player bob = network.Join("Bob");
            network.Deliver();
            network.TakeLog();
            network.Run(bob, eventName);
            Multiplayer.Expect(network, eventName, expected);
        });

        [HostTest]
        public static void NamedArguments() => Check("EventArguments", "SendNamed", "Bob: text | Bob: next | Bob: own 1 a | Ann: own 1 a");

        [HostTest]
        public static void AfterConditionalAccess() => Check("EventArguments", "SendConditional", "Bob: told 3 b | Ann: told 3 b");

        [HostTest]
        public static void WithUdonBehaviour() => Check("EventArguments", "SendUdonBehaviour",
            "Bob: own 5 d | Bob: told 6 e | Bob: told 7 f | Bob: told 8 g | Ann: own 5 d | Ann: told 6 e | Ann: told 7 f | Ann: told 8 g");

        [HostTest]
        public static void CallingPlayer() => Check("EventSender", "Send", "Bob: Bob True True | Bob: False True | Ann: Bob True True");

        [HostTest]
        public static void ParameterNamesThatLookTheSame() => Check("EventNames", "Send", "Bob: number 5 | Bob: text t | Bob: 1 3");

        [HostTest]
        public static void GenericBaseClass()
        {
            Check("EventGeneric", "SendFour", "Bob: got 4 4 | Ann: got 4 4");
            Check("EventGeneric", "Take", "Bob: owner Bob | Ann: owner Bob");
        }

        [HostTest]
        public static void OnlyOneDerivedClassHasTheMethod() => Check("EventInDerived", "Send", "Bob: special | Ann: special");

        [HostTest]
        public static void EventInsideItselfKeepsItsArguments() =>
            Check("EventInItself", "Take", "Bob: owner Bob | Ann: owner Ann | Ann: owner Bob | Bob: owner Ann");

        [HostTest]
        public static void BeforeTheFirstFrame() => Multiplayer.Play("EventWhileLoading", network =>
        {
            Network.Player ann = network.Join("Ann");
            network.Deliver();
            network.TakeLog();
            Network.Player bob = network.Join("Bob", start: false);

            network.Run(ann, "SendAdd");
            Multiplayer.Expect(network, "Ann adds", "Ann: 1 1 6 5 | Bob: 1 1 6 5");
            network.Run(ann, "SendReplace");
            network.Deliver();
            network.Start(bob);
            Multiplayer.Expect(network, "Bob's first frame", "Bob: start 1");
            network.Run(bob, "PrintStore");
            Multiplayer.Expect(network, "Bob kept everything", "Bob: 1 4 6 5");
        });

        [HostTest]
        public static void WritingBeforeTheFirstFrame() => Multiplayer.Play("EventWhileLoading", network =>
        {
            Network.Player ann = network.Join("Ann"), bob = network.Join("Bob", start: false);
            network.Run(ann, "SendReplace");
            network.Deliver();
            network.Start(bob);
            network.Deliver();
            network.TakeLog();
            network.Run(bob, "PrintStore");
            Multiplayer.Expect(network, "Bob kept the new list", "Bob: 0 4 6 5");
        });

        [HostTest]
        public static void EventsNeedASyncMode()
        {
            foreach ((string name, SyncType expected) in new[]
                { ("EventNeedsSync", SyncType.Continuous), ("EventNeedsSyncToSend", SyncType.Continuous), ("EventNeedsNothing", SyncType.None) })
            {
                Type type = System.Linq.Enumerable.Single(Program.Cases.Behaviours, t => t.Name == name);
                BetterUdonCompileResult program = Program.Cases.Compile(type, UdonOptimizationFlags.Recommended);
                SyncNeed need = BetterUdonSyncModes.GetNeed(program.SyncModeOverride, program.HasSyncedVariables, program.SyncNeedsContinuous);
                SyncType actual = BetterUdonSyncModes.Choose(need, SyncType.None, new (SyncNeed, SyncType)[0], out _);

                if (actual != expected)
                    throw new UdonException($"{name} on an object that is set to None: expected {expected}, received {actual}");
            }
        }
    }
}
