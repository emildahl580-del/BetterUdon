using System;
using BetterUdon.Editor;
using SyncType = VRC.SDKBase.Networking.SyncType;

namespace BetterUdon.Tests
{
    /// <summary>
    /// The behaviours of Cases/SyncedVariables.cs with several players, mostly in the orders of events that VRChat
    /// does not promise to avoid.
    /// </summary>
    internal static class SyncedVariables
    {
        private static void Play(string typeName, Action<Network> test)
        {
            foreach (UdonOptimizationFlags level in CaseLibrary.Levels)
            {
                try
                {
                    UnityEngine.PlayerLoop.Reset();
                    using (Network network = new Network(typeName, level))
                        test(network);
                }
                catch (UdonException e)
                {
                    throw new UdonException($"optimization {level}:\n{e.Message}");
                }
            }
        }

        private static void Expect(Network network, string step, string expected)
        {
            network.Deliver();
            network.NextFrames();
            string actual = network.TakeLog();
            if (actual != expected)
                throw new UdonException($"{step}\nexpected: {expected}\nreceived: {actual}");
        }

        private static Network.Player JoinAndChange(Network network)
        {
            Network.Player ann = network.Join("Ann");
            network.Run(ann, "Change");
            network.Deliver();
            network.TakeLog();
            return ann;
        }

        /// <summary>The program is not told about values that arrive before its first event.</summary>
        [HostTest]
        public static void ValuesBeforeStart() => Play("SyncedLateStruct", network =>
        {
            JoinAndChange(network);
            network.ValuesBeforeStart = true;
            Network.Player bob = network.Join("Bob");
            Expect(network, "Bob joins", "Bob: start 9 fast 3 | Bob: changed 9 fast | Bob: score 1");
            network.Run(bob, "Print");
            Expect(network, "Bob prints", "Bob: 9 fast 1 3");
        });

        [HostTest]
        public static void ValuesBeforeEnable() => Play("SyncedLateEnable", network =>
        {
            JoinAndChange(network);
            network.ValuesBeforeStart = true;
            network.Join("Bob");
            Expect(network, "Bob joins", "Bob: enable 9");
        });

        [HostTest]
        public static void OnChangeAfterAnEarlyReturnInStart() => Play("SyncedLateReturn", network =>
        {
            JoinAndChange(network);
            network.ValuesBeforeStart = true;
            network.Join("Bob");
            Expect(network, "Bob joins", "Bob: score 10");
        });

        [HostTest]
        public static void ValuesWithoutDeserialization() => Play("SyncedLateStruct", network =>
        {
            Network.Player ann = JoinAndChange(network);
            network.WithoutDeserialization = true;
            Network.Player bob = network.Join("Bob");
            Expect(network, "Bob joins", "Bob: start 5 slow 1 | Bob: changed 9 fast | Bob: score 1");
            network.Run(bob, "Print");
            Expect(network, "Bob prints", "Bob: 9 fast 1 3");
            network.WithoutDeserialization = false;
            network.Run(ann, "Change");
            Expect(network, "Ann changes the score again", "Bob: score 2");
        });

        /// <summary>The structs of someone whose program never ran OnPreSerialization are not in what they send.</summary>
        [HostTest]
        public static void StructsThatWereNotSent() => Play("SyncedLateStruct", network =>
        {
            network.WithoutPreSerialization = true;
            network.Join("Ann");
            Network.Player bob = network.Join("Bob");
            network.Deliver();
            network.TakeLog();
            network.Run(bob, "Print");
            Expect(network, "Bob prints", "Bob: 5 slow 0 1");
        });

        [HostTest]
        public static void VariablesSetToNull() => Play("SyncedNulls", network =>
        {
            Network.Player ann = network.Join("Ann"), bob = network.Join("Bob");
            network.Run(ann, "Clear");
            network.Deliver();
            network.Run(bob, "Print");
            Expect(network, "Bob prints", "Bob: [] 0 [b] [] 2 True");
        });

        [HostTest]
        public static void StructFieldsWithSimilarNames() => Play("SyncedNames", network =>
        {
            Network.Player ann = network.Join("Ann"), bob = network.Join("Bob");
            network.Run(ann, "Change");
            network.Deliver();
            network.Run(bob, "Print");
            Expect(network, "Bob prints", "Bob: 1 2 2 78 3 4");
        });

        [HostTest]
        public static void ArrayInStruct() => Play("SyncedArrayInStruct", network =>
        {
            Network.Player ann = network.Join("Ann"), bob = network.Join("Bob");
            network.Run(ann, "Change");
            network.Deliver();
            network.Run(bob, "Print");
            Expect(network, "Bob prints", "Bob: red 2 2");
        });

        /// <summary>The SDK does not build a world with VRCObjectSync next to manual sync.</summary>
        [HostTest]
        public static void SyncModeNextToObjectSync()
        {
            foreach ((int mode, bool synced, bool continuous, bool manual, SyncType current, SyncType expected) in new[]
            {
                (0, true, false, false, SyncType.Unknown, SyncType.Continuous),
                (0, true, false, false, SyncType.Manual, SyncType.Continuous),
                (0, true, true, false, SyncType.Unknown, SyncType.Continuous),
                (0, true, false, true, SyncType.Unknown, SyncType.Manual),
                (0, false, false, false, SyncType.Manual, SyncType.Continuous),
                (0, false, false, false, SyncType.None, SyncType.None),
                (1, false, false, false, SyncType.Manual, SyncType.None),
                (2, false, false, false, SyncType.Manual, SyncType.Continuous),
                (4, true, false, false, SyncType.Continuous, SyncType.Manual),
            })
            {
                SyncNeed need = BetterUdonSyncModes.WithObjectSync(BetterUdonSyncModes.GetNeed(mode, synced, continuous), current, mode, manual);
                SyncType chosen = BetterUdonSyncModes.Choose(need, current, new (SyncNeed, SyncType)[0], out bool conflict);

                if (chosen != expected || conflict)
                    throw new UdonException($"override {mode}, synced {synced}, continuous {continuous}, manual {manual}, now {current}: {chosen}");
            }
        }

        [HostTest]
        public static void OnChangeWithInheritanceAndSetters() => Play("SyncedShape", network =>
        {
            Network.Player ann = network.Join("Ann");
            network.Join("Bob");
            network.Deliver();
            network.TakeLog();
            network.Run(ann, "Change");
            Expect(network, "Ann changes everything", "Bob: base color | Bob: color 9 | Bob: base height 2 | Bob: height 2 | Bob: stats 2 | " +
                "Bob: nested 5 4 | Bob: done 2 | Bob: turn 0 -> 1 | Bob: loud 1 -> 2 | Bob: arrived 2");
            network.Run(ann, "ChangeStats");
            Expect(network, "Ann changes an element", "Bob: stats 2 | Bob: nested 7 6 | Bob: done 2 | Bob: loud 2 -> 3 | Bob: arrived 3");
        });

        [HostTest]
        public static void OwnChangesAreNotReportedLater() => Play("SyncedScoreKeeper", network =>
        {
            Network.Player ann = network.Join("Ann"), bob = network.Join("Bob");
            network.Deliver();
            network.NextFrames();
            network.TakeLog();
            network.Run(ann, "Count");
            Expect(network, "Ann counts", "Bob: count 5 | Bob: title ");
            network.Run(bob, "Rename");
            Expect(network, "Bob renames", "Ann: title new");
        });
    }
}
