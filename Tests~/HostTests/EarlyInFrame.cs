using System;
using System.Collections.Generic;
using System.Linq;
using BetterUdon.Editor;
using UnityEngine;

namespace BetterUdon.Tests
{
    /// <summary>
    /// Coroutines that start before VRChat moves the clock of its delayed events on: in FixedUpdate, a trigger or
    /// whatever the network does before Update.
    /// </summary>
    internal static class EarlyInFrame
    {
        [HostTest]
        public static void CoroutinesGoOn()
        {
            foreach (string start in new[] { "OneFrame", "Seconds", "SameSeconds", "Condition", "Mixed", "StoppedBefore", "OneThrows" })
            {
                string expected = Run(new World(null), start);

                foreach (UdonOptimizationFlags level in CaseLibrary.Levels)
                {
                    string actual = Run(new World(t => Program.Cases.Compile(t, level)), start);
                    if (actual != expected)
                        throw new UdonException($"{start}, optimization {level}\nC#:   {expected}\nUdon: {actual}");
                }
            }
        }

        private static string Run(World world, string start)
        {
            PlayerLoop.Reset();
            Testing.TestLog.Take();
            Type type = Program.Cases.Behaviours.Single(candidate => candidate.Name == "EarlyCoroutines");
            VRC.Udon.UdonBehaviour behaviour = world.Create(type);

            // Twice, because the second one finds what the first one left behind.
            PlayerLoop.BeforeUpdate(1, () => behaviour.SendCustomEvent(start));
            PlayerLoop.BeforeUpdate(40, () => behaviour.SendCustomEvent(start));

            if (!PlayerLoop.RunFrames(1000))
                throw new UdonException(start + ": something still waits after 1000 frames");

            return string.Join(" | ", Testing.TestLog.Take());
        }
    }
}
