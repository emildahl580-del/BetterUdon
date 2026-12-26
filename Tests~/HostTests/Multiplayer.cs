using System;
using System.Linq;
using BetterUdon.Editor;
using SyncType = VRC.SDKBase.Networking.SyncType;

namespace BetterUdon.Tests
{
    /// <summary>The behaviours of Cases/Multiplayer.cs with several players, see Harness/Network.cs.</summary>
    internal static class Multiplayer
    {
        internal static void Play(string typeName, Action<Network> test)
        {
            foreach (UdonOptimizationFlags level in CaseLibrary.Levels)
            {
                try
                {
                    using (Network network = new Network(typeName, level))
                        test(network);
                }
                catch (UdonException e)
                {
                    throw new UdonException($"optimization {level}:\n{e.Message}");
                }
            }
        }

        internal static void Expect(Network network, string step, string expected)
        {
            network.Deliver();
            string actual = network.TakeLog();
            if (actual != expected)
                throw new UdonException($"{step}\nexpected: {expected}\nreceived: {actual}");
        }

        /// <summary>A callback runs for the players who receive another value, and only for that variable.</summary>
        [HostTest]
        public static void OnChangeOnlyRunsForTheChangedVariable() => Play("MultiCounter", network =>
        {
            Network.Player ann = network.Join("Ann"), bob = network.Join("Bob");
            network.Deliver();
            network.TakeLog();

            network.Run(ann, "Click");
            Expect(network, "Ann clicks", "Bob: count 1");
            network.Run(bob, "Click");
            Expect(network, "Bob clicks", "Ann: count 2");
            network.Run(bob, "Rename");
            Expect(network, "Bob renames", "Ann: title round 2");
            network.Run(bob, "Resend");
            Expect(network, "Bob sends the same again", "");
            network.Run(ann, "ChangeAlone");
            network.Run(bob, "Resend");
            Expect(network, "Bob overwrites what Ann changed without owning it", "Ann: count 2");

            Network.Player cid = network.Join("Cid");
            Expect(network, "Cid joins late", "Cid: count 2 | Cid: title round 2");
            network.Run(cid, "Print");
            Expect(network, "Cid prints", "Cid: 2 round 2");
        });

        [HostTest]
        public static void OnChangeWithTheSameNameAsInTheBase() => Play("MultiScoreWithSameName", network =>
        {
            Network.Player ann = network.Join("Ann"), bob = network.Join("Bob");
            network.Deliver();
            network.TakeLog();

            network.Run(ann, "ChangeOwn");
            Expect(network, "Ann changes her own variable", "Bob: own 10");
            network.Run(ann, "ChangeBase");
            Expect(network, "Ann changes the one of the base", "Bob: base 1");
        });

        /// <summary>VRChat does not send a behaviour at all while a synced variable is null.</summary>
        [HostTest]
        public static void NothingSyncedIsNull() => Play("MultiEmpty", network =>
        {
            Network.Player ann = network.Join("Ann"), bob = network.Join("Bob");
            network.Run(ann, "Send");
            Expect(network, "Ann sends variables that were never set", "");
            network.Run(ann, "Deal");
            network.Deliver();
            network.Run(bob, "Print");
            Expect(network, "Bob prints", "Bob: 2 [] ace True True 2 True");
        });

        /// <summary>The setter still sees the old value, like with FieldChangeCallback in UdonSharp.</summary>
        [HostTest]
        public static void OnChangeSetterSeesTheOldValue() => Play("MultiSetter", network =>
        {
            Network.Player ann = network.Join("Ann"), bob = network.Join("Bob");
            network.Run(ann, "Hit");
            Expect(network, "Ann is hit", "Ann: 100 -> 70 in round 0 | Bob: 100 -> 70 in round 1");
            if (!Equals(network.Get(bob, "health"), 70))
                throw new UdonException("Bob has " + network.Get(bob, "health"));
        });

        [HostTest]
        public static void InheritedOnChange() => Play("MultiDerived", network =>
        {
            Network.Player ann = network.Join("Ann");
            network.Join("Bob");
            network.Run(ann, "Change");
            Expect(network, "Ann changes both", "Bob: derived 3 | Bob: speed 1.5");
        });

        [HostTest]
        public static void OnChangeOfStructs() => Play("MultiStructChange", network =>
        {
            Network.Player ann = network.Join("Ann");
            network.Join("Bob");
            network.Deliver();
            network.TakeLog();
            network.Run(ann, "ChangeOther");
            Expect(network, "another variable", "");
            network.Run(ann, "ChangeCard");
            Expect(network, "struct", "Bob: card king");
            network.Run(ann, "ChangeHand");
            Expect(network, "array", "Bob: hand 1");
            network.Run(ann, "ChangeInHand");
            Expect(network, "element", "Bob: hand 1");
            network.Run(ann, "ChangeOther");
            Expect(network, "another variable again", "");
        });

        [HostTest]
        public static void PrivateVariables() => Play("MultiPrivate", network =>
        {
            Network.Player ann = network.Join("Ann"), bob = network.Join("Bob");
            network.Run(ann, "Change");
            network.Deliver();
            network.Run(bob, "Print");
            Expect(network, "Bob prints", "Bob: 10 hi queen");
        });

        [HostTest]
        public static void OwnershipRequests() => Play("MultiOwner", network =>
        {
            Network.Player ann = network.Join("Ann"), bob = network.Join("Bob");
            network.Deliver();
            network.TakeLog();

            network.Run(bob, "Take");
            Expect(network, "Bob takes it", "Bob: Bob asks for Bob | Bob: owner is Bob (me) | Bob: mine: True | " +
                                            "Ann: Bob asks for Bob | Ann: owner is Bob");
            network.Run(bob, "LockSecretly");
            network.Run(ann, "Take");
            Expect(network, "Bob refuses", "Ann: Ann asks for Ann | Ann: owner is Ann (me) | Ann: mine: True | " +
                                           "Bob: Ann asks for Ann | Ann: owner is Bob");
            network.Run(bob, "Lock");
            network.Deliver();
            network.Run(ann, "Take");
            Expect(network, "Ann knows that it is locked", "Ann: Ann asks for Ann | Ann: mine: False");
        });

        /// <summary>other.TakeOwnership() is about the object of the other behaviour.</summary>
        [HostTest]
        public static void OwnershipOfAnotherBehaviour() => Play("MultiOwner", network =>
        {
            Network.Player ann = network.Join("Ann"), bob = network.Join("Bob");
            network.Run(bob, "TakeChild");
            Expect(network, "Bob takes the child", "Bob: False True | Ann: child 8");
            network.Run(ann, "PrintChild");
            Expect(network, "Ann prints", "Ann: 8 Bob");
        });

        [HostTest]
        public static void EventTargets() => Play("MultiEvents", network =>
        {
            network.Join("Ann");
            Network.Player bob = network.Join("Bob");
            network.Join("Cid");
            network.Run(bob, "PingAll");
            Expect(network, "all", "Bob: ping | Ann: ping | Cid: ping");
            network.Run(bob, "PingOwner");
            Expect(network, "owner", "Ann: ping");
            network.Run(bob, "PingOthers");
            Expect(network, "others", "Ann: ping | Cid: ping");
            network.Run(bob, "PingSelf");
            Expect(network, "self", "Bob: ping");
        });

        [HostTest]
        public static void EventsWithParameters() => Play("MultiEvents", network =>
        {
            network.Join("Ann");
            Network.Player bob = network.Join("Bob");
            network.Run(bob, "AddAll");
            network.Run(bob, "AddAll");
            Expect(network, "twice", "Bob: Bob 5 | Bob: was 0 | Bob: Bob 10 | Bob: was 5 | Ann: Bob 5 | Ann: Bob 10");
            network.Join("Cid");
            Expect(network, "Cid joins late and gets no old events", "");
            network.Run(bob, "SendEight");
            Expect(network, "eight", "Ann: True 2 3 4.5 5 6 7 True | Cid: True 2 3 4.5 5 6 7 True");
            network.Run(bob, "ShoutToOthers");
            Expect(network, "a captured parameter", "Ann: hoho! | Cid: hoho!");
            network.Run(bob, "Count");
            Expect(network, "an event that sends itself", "Bob: 0 0 | Bob: 1 10 | Bob: 2 20");
        });

        [HostTest]
        public static void PlayersComeAndGo() => Play("MultiPlayers", network =>
        {
            Network.Player ann = network.Join("Ann");
            Expect(network, "Ann joins", "Ann: joined Ann");
            network.Run(ann, "Next");
            Expect(network, "Ann alone", "Ann: sending | Ann: sent True");
            Network.Player bob = network.Join("Bob");
            Expect(network, "Bob joins", "Ann: joined Ann,Bob | Bob: joined Ann | Bob: joined Ann,Bob | Ann: sending | Ann: sent True | Bob: round 2 False");
            network.Leave(ann);
            Expect(network, "Ann leaves", "Bob: left Bob | Bob: master Bob True");
            network.Run(bob, "Next");
            network.Join("Cid");
            network.Deliver();
            if (!network.TakeLog().EndsWith("Cid: round 3 False"))
                throw new UdonException("Cid did not get Bob's values");
        });

        [HostTest]
        public static void ContinuousSync() => Play("MultiSmooth", network =>
        {
            Network.Player ann = network.Join("Ann");
            network.Join("Bob");
            network.Deliver();
            network.TakeLog();
            network.Run(ann, "Move");
            network.SendContinuous();
            Expect(network, "Ann moves", "Bob: at 1");
        });

        [HostTest]
        public static void OnChangeOfArrays() => Play("MultiArrayChange", network =>
        {
            Network.Player ann = network.Join("Ann"), bob = network.Join("Bob");
            network.Deliver();
            network.TakeLog();
            network.Run(ann, "Next");
            Expect(network, "another variable", "");
            network.Run(ann, "Place");
            Expect(network, "one element", "Bob: 2,1 -> 2,9");
            network.Run(ann, "Grow");
            Expect(network, "longer", "Bob: 2,9 -> 3,9");
            network.Run(ann, "Draw");
            Expect(network, "struct", "Bob: [] -> [ten] turn 2");
            network.Run(bob, "Print");
            Expect(network, "Bob prints", "Bob: 3 ten");
            network.Run(network.Join("Cid"), "Print");
            Expect(network, "Cid is not up to date yet", "Cid: 2  | Cid: 2,1 -> 3,9 | Cid: [] -> [ten] turn 2");
        });

        [HostTest]
        public static void EveryType() => Play("MultiAllTypes", network =>
        {
            Network.Player ann = network.Join("Ann"), bob = network.Join("Bob");
            network.Run(ann, "Change");
            network.Deliver();
            network.Run(bob, "Print");
            Expect(network, "Bob prints", "Bob: True x 200 -5 -300 60000 4000000000 -5000000000 18000000000000000000 0.1 2 4 1 0.5 9 3 3 abc");
        });

        [HostTest]
        public static void EventsOfOtherClasses() => Play("MultiCallDerived", network =>
        {
            Network.Player ann = network.Join("Ann");
            network.Join("Bob");
            network.Run(ann, "GiveAll");
            Expect(network, "inherited", "Ann: total 4 | Bob: total 4");
            network.Run(ann, "TellOther");
            Expect(network, "another behaviour", "Ann: Host.other hi hearts | Bob: Host.other hi hearts");
            network.Run(ann, "OtherTells");
            Expect(network, "sent by another behaviour", "Ann: Host.other yo none | Bob: Host.other yo none");
            network.Run(ann, "DirectCall");
            Expect(network, "called directly", "Ann: total 5");
            network.Run(ann, "SendFactorial");
            Expect(network, "recursive", "Bob: 120");
        });

        /// <summary>The script for a test in VRChat finds nothing wrong here, whoever clicks and whoever joins late.</summary>
        [HostTest]
        public static void ScriptForTwoClients() => Play("MultiplayerCheck", network =>
        {
            Network.Player ann = network.Join("Ann"), bob = network.Join("Bob");
            network.Deliver();
            network.TakeLog();

            for (int i = 0; i < 4; i++)
            {
                network.Run(i % 2 == 0 ? ann : bob, "_interact");
                network.Deliver();
            }

            string log = network.TakeLog();
            if (log.Contains("WRONG") || !log.Contains("arrived 3, changes 2, events 4"))
                throw new UdonException(log);

            network.Join("Cid");
            network.Deliver();
            log = network.TakeLog();
            if (log.Contains("WRONG") || !log.Contains("Cid: clicks 4\nowner Bob\narrived 1, changes 1, events 0"))
                throw new UdonException(log);
        });

        /// <summary>UdonBehaviour gives every synced behaviour of a GameObject the mode that was set last.</summary>
        [HostTest]
        public static void SyncModesOfOneObject()
        {
            SyncNeed[] needs = { SyncNeed.Any, SyncNeed.None, SyncNeed.Events, SyncNeed.Continuous, SyncNeed.Manual };

            foreach (SyncNeed first in needs)
            {
                foreach (SyncNeed second in needs)
                {
                    (SyncNeed Need, SyncType Mode)[] all = { (first, SyncType.Continuous), (second, SyncType.Continuous) };
                    bool conflict = false;

                    // Twice, because the editor does this again on every change.
                    for (int i = 0; i < 4 && !conflict; i++)
                    {
                        SyncType mode = BetterUdonSyncModes.Choose(all[i % 2].Need, all[i % 2].Mode, new[] { all[1 - i % 2] }, out conflict);
                        all[i % 2].Mode = mode;
                        if (mode != SyncType.None && all[1 - i % 2].Mode != SyncType.None)
                            all[1 - i % 2].Mode = mode;
                    }

                    bool expectConflict = first == SyncNeed.Manual && second == SyncNeed.Continuous || first == SyncNeed.Continuous && second == SyncNeed.Manual;
                    bool right = conflict || all.All(b => b.Need == SyncNeed.Any || b.Mode.ToString() == b.Need.ToString() ||
                                                          b.Need == SyncNeed.Events && b.Mode != SyncType.None);
                    if (conflict != expectConflict || !right)
                        throw new UdonException($"{first} and {second} became {all[0].Mode} and {all[1].Mode}, conflict: {conflict}");
                }
            }
        }
    }
}
