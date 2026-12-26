using System;
using System.Collections.Generic;
using System.Linq;
using BetterUdon.Editor;

namespace BetterUdon.Tests
{
    /// <summary>
    /// The behaviours of Cases/LateJoiners.cs. UdonBehaviour drops OnDeserialization and OnPreSerialization until Start
    /// has run, but values, custom events and changes of variables do reach the program.
    /// </summary>
    internal static class LateJoiners
    {
        private static void Play(string typeName, Action<Network> test) => Multiplayer.Play(typeName, test);
        private static void Expect(Network network, string step, string expected)
        {
            network.Settle();
            Multiplayer.Expect(network, step, expected);
        }

        [HostTest]
        public static void InactiveObjectHearsAboutChanges() => Play("LateDoor", network =>
        {
            Network.Player ann = network.Join("Ann", inactive: true);
            network.Join("Bob", inactive: true);
            network.Run(ann, "Show");
            Expect(network, "Ann shows it", "Ann: start | Bob: visible True | Bob: start");
            network.Join("Cid", inactive: true);
            Expect(network, "Cid joins late", "Cid: visible True | Cid: start");
        });

        [HostTest]
        public static void InactiveObjectGetsStructs() => Play("LateStruct", network =>
        {
            Network.Player ann = network.Join("Ann");
            network.Settle();
            network.Run(ann, "Change");
            network.Settle();
            network.TakeLog();
            Network.Player bob = network.Join("Bob", inactive: true);
            Expect(network, "Bob joins late", "Bob: not started: ball 2");
            network.Run(bob, "Print");
            Expect(network, "Bob prints", "Bob: ball 2 3");
            network.Run(bob, "Activate");
            Expect(network, "Bob activates it", "Bob: enabled with ball | Bob: start with ball 3");
        });

        [HostTest]
        public static void ValuesBeforeStart()
        {
            Play("LateStruct", network =>
            {
                Network.Player ann = network.Join("Ann");
                network.Settle();
                network.Run(ann, "Change");
                network.Settle();
                network.TakeLog();
                network.Join("Bob", valuesFirst: true);
                Expect(network, "structs", "Bob: enabled with ball | Bob: start with ball 3 | Bob: ready: ball 2");
            });

            Play("LatePrepared", network =>
            {
                Network.Player ann = network.Join("Ann");
                network.Run(ann, "Add");
                network.Settle();
                network.TakeLog();
                Network.Player bob = network.Join("Bob", valuesFirst: true);
                Expect(network, "number", "Bob: start 5 | Bob: score 5 seen 1");
                network.Run(bob, "Add");
                Expect(network, "Bob adds", "Ann: score 10 seen 1");
            });
        }

        /// <summary>Loading can take many frames, and nothing may use what Start prepares before that.</summary>
        [HostTest]
        public static void StartLongAfterTheValues() => Play("LatePrepared", network =>
        {
            network.Run(network.Join("Ann"), "Add");
            network.Settle();
            network.TakeLog();
            Network.Player bob = network.Join("Bob", start: false, valuesFirst: true);
            UnityEngine.PlayerLoop.RunFrames(5);
            network.Start(bob);
            Expect(network, "Bob starts", "Bob: start 5 | Bob: score 5 seen 1");
        });

        [HostTest]
        public static void InterpolatedVariables() => Play("MultiSmooth", network =>
        {
            network.Run(network.Join("Ann"), "Move");
            network.Join("Bob", inactive: true);
            Expect(network, "Bob's object is inactive", "Bob: at 1");
            network.Join("Cid", valuesFirst: true);
            Expect(network, "Cid gets the value before Start", "Cid: at 1");
            network.Join("Dan");
            Expect(network, "Dan gets it after Start", "Dan: at 1");
        });

        [HostTest]
        public static void InactiveObjectSendsStructs() => Play("LateStruct", network =>
        {
            Network.Player ann = network.Join("Ann", inactive: true), bob = network.Join("Bob");
            Expect(network, "Bob keeps what the scene has", "Bob: enabled with box | Bob: start with box 1");
            network.Run(bob, "Print");
            Expect(network, "Bob prints", "Bob: box 1 1");
            network.Run(ann, "Change");
            Expect(network, "Ann changes it", "Bob: ready: ball 2");
            network.Run(ann, "Change");
            Expect(network, "Ann changes it again", "Bob: ready: ball 3");
        });

        [HostTest]
        public static void ObjectThatAnotherOneHides() => Play("LateManager", network =>
        {
            Network.Player ann = network.Join("Ann"), bob = network.Join("Bob");
            network.Settle();
            network.TakeLog();
            network.Run(ann, "Send");
            network.Settle();
            network.TakeLog();
            network.Run(bob, "Print");
            Expect(network, "Bob prints", "Bob: box 9 1");
            network.Run(bob, "Change");
            network.Settle();
            network.TakeLog();
            network.Run(ann, "Print");
            Expect(network, "Ann prints", "Ann: ball 10 3");
            network.Run(network.Join("Cid"), "Print");
            network.TakeLog();
            network.Settle();
            network.TakeLog();
        });

        private static readonly string[] _changes = { "Add", "Add", "Change", "Change", "Grow", "Reset", "AddRemotely", "Toggle" };

        /// <summary>
        /// Random changes, joins and leaves. Each one has arrived before the next, so everybody has to end up with the
        /// same values, and the callbacks have to have shown them.
        /// </summary>
        [HostTest]
        public static void RandomGamesInTurn() => PlayRandom(false);

        /// <summary>
        /// The same with messages on their way all the time, so players take the board from each other, and leave while
        /// they send. Then the last owner sends once more, because VRChat does not repeat what a player ignored.
        /// </summary>
        [HostTest]
        public static void RandomGamesAtOnce() => PlayRandom(true);

        /// <summary>For a longer search: GAMES=2000 SEED=1000 dotnet run --project Tests~ -- RandomGames</summary>
        private static int Setting(string name, int normal) =>
            int.TryParse(Environment.GetEnvironmentVariable(name), out int value) ? value : normal;

        private static void PlayRandom(bool atOnce)
        {
            int first = Setting("SEED", 1), games = Setting("GAMES", 40);

            foreach (UdonOptimizationFlags level in new[] { UdonOptimizationFlags.None, CaseLibrary.Levels.Last() })
            {
                for (int seed = first; seed < first + games; seed++)
                {
                    List<string> steps = new List<string>();

                    try
                    {
                        using (Network network = new Network("LateBoard", level, true))
                            PlayRandom(network, new Random(seed), atOnce, steps);
                    }
                    catch (UdonException e)
                    {
                        throw new UdonException($"optimization {level}, seed {seed}: {string.Join(", ", steps)}\n{e.Message}");
                    }
                }
            }
        }

        private static void PlayRandom(Network network, Random random, bool atOnce, List<string> steps)
        {
            int joined = 0;
            Join();

            for (int i = 0; i < 25; i++)
            {
                int choice = random.Next(10);
                network.WithoutDeserialization = !atOnce && random.Next(4) == 0;
                Network.Player player = network.Players[random.Next(network.Players.Count)];

                if (choice < 2 && network.Players.Count < 5)
                {
                    Join();
                }
                else if (choice == 2 && network.Players.Count > 1)
                {
                    steps.Add(player.Name + " leaves");
                    network.LeaveLater(player);
                }
                else
                {
                    string change = _changes[random.Next(_changes.Length)];
                    steps.Add(player.Name + "." + change);
                    network.Run(player, change);
                }

                if (!atOnce)
                {
                    Settle();
                    Compare();
                }

                for (int messages = random.Next(6); messages > 0; messages--)
                    network.DeliverOne(random);
                if (random.Next(3) == 0)
                    network.NextFrames();
            }

            Settle();
            network.Run(network.OwnerOnServer(), "Resend");
            Settle();
            Compare();

            void Join()
            {
                bool inactive = random.Next(3) == 0, valuesFirst = random.Next(3) == 0;
                steps.Add("P" + ++joined + " joins" + (inactive ? " inactive" : "") + (valuesFirst ? " with values first" : ""));
                network.Join("P" + joined, true, inactive, valuesFirst);
            }

            void Settle()
            {
                do
                    network.NextFrames();
                while (network.DeliverOne(random));
            }

            void Compare()
            {
                network.TakeLog();
                foreach (Network.Player player in network.Players)
                    network.Run(player, "Print");

                string[] states = network.TakeLog().Split(new[] { " | " }, StringSplitOptions.None);
                if (states.Any(s => s.Contains("but shows")) || states.Select(s => s.Substring(s.IndexOf(':'))).Distinct().Count() > 1)
                    throw new UdonException(string.Join("\n", states));
            }
        }
    }
}
