using System;
using System.Collections.Generic;
using System.Linq;

namespace BetterUdon.Tests
{
    /// <summary>
    /// Checks the coroutines of the stand-ins against Unity itself, because everything else is compared with them.
    /// </summary>
    internal static class CoroutineTiming
    {
        /// <summary>
        /// Logged by a MonoBehaviour in the editor of Unity 2022.3.22f1, in play mode, with the frame first. The frames
        /// of the last nine lines were 41 to 43, because that script did more before them.
        /// </summary>
        private static readonly string[] _unity =
        {
            "0 1 before",
            "1 1 empty coroutine",
            "2 2 empty enumerator",
            "3 3 WaitUntil true",
            "4 4 WaitWhile false",
            "5 5 WaitForSeconds 0",
            "6 6 Realtime 0",
            "7 7 number",
            "8 8 text",
            "9 9 finished coroutine",
            "9 10a start",
            "10 10a middle",
            "11 10a end",
            "11 10 nested coroutine",
            "11 11a start",
            "12 11a middle",
            "13 11a end",
            "13 11 nested enumerator",
            "13 12i start",
            "14 12i middle",
            "14 12 stopped outer of StartCoroutine",
            "15 12i end",
            "17 13i start",
            "18 13i middle",
            "18 13 stopped outer of enumerator",
            "22 14 stopped",
            "23 15s start",
            "24 15s middle",
            "25 15s end",
            "25 15a went on",
            "29 20 A0",
            "29 20 B0",
            "29 20 C0",
            "30 20 A1",
            "30 20 B1",
            "30 20 C1",
            "31 20 A2",
            "31 20 B2",
            "31 20 C2",
        };

        [HostTest]
        public static void StandInsMatchUnity()
        {
            Type type = Program.Cases.Behaviours.Single(candidate => candidate.Name == "CoroutineReference");
            List<string> actual = Program.Execute(new World(null), type, "TestReference").Where(line => !line.StartsWith("[Error]")).ToList();

            if (!actual.SequenceEqual(_unity))
                throw new UdonException("Unity:     " + string.Join(" | ", _unity) + "\nstand-ins: " + string.Join(" | ", actual));
        }
    }
}
