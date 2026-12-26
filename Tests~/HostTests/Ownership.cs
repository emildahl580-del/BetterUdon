using System;

namespace BetterUdon.Tests
{
    /// <summary>The behaviours of Cases/Ownership.cs.</summary>
    internal static class Ownership
    {
        private static void Play(string typeName, Action<Network> test) => Multiplayer.Play(typeName, test);
        private static void Expect(Network network, string step, string expected)
        {
            network.Settle();
            Multiplayer.Expect(network, step, expected);
        }

        [HostTest]
        public static void EventsInTheMiddleOfAMethod() => Play("OwnNested", network =>
        {
            Network.Player ann = network.Join("Ann"), bob = network.Join("Bob"), bad = network.Join("Bad");
            network.Settle();
            network.TakeLog();
            network.Run(bob, "Take");
            Expect(network, "Bob takes it", "Bob: transferred Bob True | Bob: 1-2+3+ 6 Bob12 | Ann: transferred Bob False | Bad: transferred Bob False");
            network.Run(bad, "Take");
            Expect(network, "Bad may not", "Bad: refused Bad | Bad: 1-2-3- 6 Bad18");
            network.Run(bob, "Close");
            network.Run(ann, "Take");
            Expect(network, "Bob refuses", "Ann: transferred Ann True | Ann: 1-2+3+ 6 Bob12,Ann6 | Bob: refused Ann | Ann: transferred Bob False");
        });

        [HostTest]
        public static void OwnerLeaves() => Play("OwnTakeover", network =>
        {
            Network.Player ann = network.Join("Ann"), bob = network.Join("Bob"), cid = network.Join("Cid");
            network.Settle();
            network.TakeLog();
            network.Leave(ann);
            Expect(network, "Ann leaves", "Bob: Ann left True 2 2 | Cid: Ann left True 2 2 | Cid: turn 4 of 2");
            network.Run(cid, "Print");
            Expect(network, "Cid prints", "Cid: 4: Bob Cid");
            network.Leave(cid);
            Expect(network, "Cid leaves", "Bob: Cid left True 1 1");
            network.Run(network.Join("Dan"), "Print");
            network.Settle();
            network.TakeLog();
            network.Run(bob, "Print");
            Expect(network, "Bob prints", "Bob: 6: Bob Dan");
        });

        [HostTest]
        public static void CallbackThatTakesTheObject() => Play("OwnAnswer", network =>
        {
            Network.Player ann = network.Join("Ann");
            network.Join("Bob");
            network.Join("Cid");
            network.Run(ann, "Ask");
            Expect(network, "Ann asks", "Bob: [] -> [answer 1] | Bob: answered 1 2 | Ann: [] -> [answer 1] | Ann: points 1 | Cid: [] -> [answer 1] | Cid: points 1");
            network.Run(ann, "Ask");
            Expect(network, "Ann asks again", "Bob: [answer 1] -> [answer 3] | Bob: answered 3 4 | Ann: [answer 1] -> [answer 3] | Ann: points 4 | " +
                                              "Cid: [answer 1] -> [answer 3] | Cid: points 4");
        });

        /// <summary>What the owner wrote from another behaviour is not compared with what the next owner sends.</summary>
        [HostTest]
        public static void VariablesWrittenByAnotherBehaviour() => Play("OwnRemote", network =>
        {
            Network.Player ann = network.Join("Ann"), bob = network.Join("Bob");
            network.Run(ann, "On");
            Expect(network, "Ann switches it on", "Bob: lamp 1");
            network.Run(bob, "Off");
            Expect(network, "Bob switches it off", "Ann: lamp 0");
            network.Run(bob, "On");
            Expect(network, "Bob switches it on", "Ann: lamp 1");
            network.Run(ann, "Off");
            Expect(network, "Ann switches it off", "Bob: lamp 0");
        });

        [HostTest]
        public static void ValuesFromBeforeTheTransfer() => Play("OwnAtStart", network =>
        {
            network.Run(network.Join("Ann"), "Add");
            Expect(network, "Ann adds", "");
            network.Join("Bob", valuesFirst: true);
            Expect(network, "Bob joins", "Bob: level 1");
        });
    }
}
