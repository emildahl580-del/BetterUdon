using System;
using BetterUdon.Editor;

namespace BetterUdon.Tests
{
    /// <summary>
    /// The behaviours of Cases/MultiplayerWaits.cs: values, owners, players and events that change while a coroutine
    /// or an async method waits.
    /// </summary>
    internal static class MultiplayerWaits
    {
        private static void Play(string typeName, string expected, Action<Network, Network.Player, Network.Player> test)
        {
            foreach (UdonOptimizationFlags level in CaseLibrary.Levels)
            {
                using (Network network = new Network(typeName, level))
                {
                    Network.Player ann = network.Join("Ann"), bob = network.Join("Bob");
                    network.Frames(3);
                    test(network, ann, bob);
                    string actual = network.TakeLog();

                    if (actual != expected)
                        throw new UdonException($"optimization {level}\nexpected: {expected}\nreceived: {actual}");
                }
            }
        }

        [HostTest]
        public static void NewOwnerGoesOn() => Play("WaitCountdown",
            "Bob: left 4 | Bob: left 3 | Bob: left 2 | Ann: saw 2 by Ann | Bob: saw 2 by Ann | Cid: left 2 | " +
            "Cid: saw 2 by Ann | Bob: owner Bob | Cid: owner Bob | Cid: left 1 | Cid: left 0 | " +
            "Bob: stopped at 0",
            (network, ann, bob) =>
            {
                network.Run(ann, "Begin");
                network.Frames(40);
                network.Join("Cid");
                network.Frames(3);
                network.Leave(ann);
                network.Frames(200);
            });

        [HostTest]
        public static void ArgumentsAfterAWait() => Play("WaitArguments",
            "Ann: in a1 | Ann: in b2 | Bob: in a1 | Bob: in b2 | Ann: out a1231 | Ann: out b9230 | " +
            "Bob: out a1231 | Bob: out b9230 | Ann: move 1 3 3 | Ann: move 2 8 6 | Bob: move 1 3 3 | " +
            "Bob: move 2 8 6",
            (network, ann, bob) =>
            {
                network.Run(ann, "Send");
                network.Frames(60);
            });

        [HostTest]
        public static void PlayersComeAndGo() => Play("WaitPlayers",
            "Ann: bye Bob from Ann 2 | Cid: bye Bob from Ann 2 | Ann: hello Ann True | Ann: hello Bob False | " +
            "Ann: bye Bob from Cid 2 | Cid: bye Bob from Cid 2 | Ann: hello Cid True | Cid: hello Ann True | " +
            "Cid: hello Bob False | Cid: hello Cid True",
            (network, ann, bob) =>
            {
                network.Join("Cid");
                network.Frames(2);
                network.Leave(bob);
                network.Frames(60);
            });

        [HostTest]
        public static void StructsAreReplaced() => Play("WaitStructs",
            "Bob: shine i010 1010 now i116 | Bob: shine i111 1011 now i116 | Bob: shine i116 1016 now i116 | " +
            "Bob: list i0 11 of 2 | Bob: list i1 12 of 1 | Bob: list new 1 of 1",
            (network, ann, bob) =>
            {
                network.Run(ann, "Begin");
                network.Frames(40);
                network.Run(bob, "Watch");
                network.Frames(3);
                network.Run(ann, "Replace");
                network.Frames(40);
                network.Run(bob, "Watch");
                network.Frames(40);
            });

        [HostTest]
        public static void EventsInsideACoroutine() => Play("WaitNested",
            "Bob: greet Bob | Bob: ping 1 depth 1 | Bob: blink 11 0 | Bob: round 1 mine True 1 | " +
            "Ann: greet Bob | Ann: ping 1 depth 1 | Ann: blink 11 0 | Bob: asked by Bob | " +
            "Bob: greeted Bob True | Bob: answer 1 1 | Bob: blink 11 1 | Bob: blink 11 2 | Ann: asked by Bob | " +
            "Ann: greeted Bob True | Ann: answer 1 1 | Ann: blink 11 1 | Ann: blink 11 2 | Bob: ping 1 depth 3 | " +
            "Bob: ping 2 depth 3 | Bob: blink 23 0 | Bob: round 2 mine True 2 | Ann: ping 1 depth 3 | " +
            "Ann: ping 2 depth 3 | Ann: blink 23 0 | Bob: answer 2 2 | Bob: answer 1 3 | Bob: blink 23 1 | " +
            "Bob: blink 23 2 | Ann: answer 2 2 | Ann: answer 1 3 | Ann: blink 23 1 | Ann: blink 23 2",
            (network, ann, bob) =>
            {
                network.Run(bob, "Play");
                network.Frames(40);
            });

        [HostTest]
        public static void AsyncSyncEvents() => Play("WaitEvents",
            "Bob: got 5 0 | Ann: sent | Bob: got 5 1 | Ann: sent | Bob: got 5 2 | Ann: sent | Bob: later 0 2 5 | " +
            "Bob: later 1 2 5 | Bob: later 2 2 5",
            (network, ann, bob) =>
            {
                network.Run(ann, "Send");
                network.Frames(2);
                network.Run(ann, "Send");
                network.Frames(40);
            });
    }
}
