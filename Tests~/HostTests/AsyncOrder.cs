using System;
using System.Collections.Generic;
using System.Linq;
using BetterUdon.Editor;

namespace BetterUdon.Tests
{
    /// <summary>
    /// Compares compiled <c>async</c> methods with Unity. The other cases compare them with the .NET that runs the tests,
    /// which is newer and goes on in another order when several methods wait for the same task.
    /// </summary>
    internal static class AsyncOrder
    {
        /// <summary>Logged by a MonoBehaviour in the editor of Unity 2022.3.22f1, in play mode.</summary>
        private static readonly string[] _unity =
        {
            "1 begin", "1t in", "1t out", "1a", "1b", "1c", "1d", "1 end", "2 yield", "2 yield again", "3 delay 0",
            "3 completed", "3 empty", "4 yield", "4 yield again", "5 before", "5a got 1", "5b got 1", "5 after",
            "5 end", "6 inner", "6 inner end", "6 outer", "6 end", "7 True", "80", "81", "8 main", "80 again",
            "81 again", "8 end",
        };

        [HostTest]
        public static void CompiledProgramMatchesUnity()
        {
            Type type = Program.Cases.Behaviours.Single(candidate => candidate.Name == "AsyncReference");

            foreach (UdonOptimizationFlags level in CaseLibrary.Levels)
            {
                List<string> actual = Program.Execute(new World(t => Program.Cases.Compile(t, level)), type, "Reference");

                if (!actual.SequenceEqual(_unity))
                    throw new UdonException(level + "\nUnity: " + string.Join(" | ", _unity) + "\nUdon:  " + string.Join(" | ", actual));
            }
        }
    }
}
