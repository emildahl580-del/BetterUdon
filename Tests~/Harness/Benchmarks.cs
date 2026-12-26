using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using BetterUdon.Editor;

namespace BetterUdon.Tests
{
    /// <summary>
    /// Counts what the programs in Benchmarks/ execute. The counts are the same on every machine, so two versions
    /// of the compiler can be compared exactly. They are not times: in Udon an extern costs more than a push.
    /// </summary>
    internal static class Benchmarks
    {
        public static int Run(string root, string[] filters, bool profile)
        {
            int failures = 0;
            long totalInstructions = 0, totalExterns = 0, totalWords = 0, totalHeap = 0;

            using (CaseLibrary library = new CaseLibrary(Path.Combine(root, "Benchmarks")))
            {
                Console.WriteLine($"{"",-36} {"instructions",12} {"externs",9} {"code words",11} {"heap",6}   instructions without optimizer");

                foreach ((Type type, MethodInfo method) in library.Behaviours
                             .SelectMany(t => t.GetMethods().Where(m => m.Name.StartsWith("Bench")).Select(m => (t, m))))
                {
                    string name = type.Name + "." + method.Name;
                    if (filters.Length > 0 && !filters.Any(f => name.IndexOf(f, StringComparison.OrdinalIgnoreCase) >= 0))
                        continue;

                    try
                    {
                        List<string> expected = Program.Execute(new World(null), type, method.Name);
                        Measure(library, type, method.Name, UdonOptimizationFlags.None, expected);
                        long unoptimized = UdonVm.Instructions;

                        UdonVm.Profile = profile ? new Dictionary<(UdonProgram, int), long>() : null;
                        BetterUdonCompileResult compiled = Measure(library, type, method.Name, UdonOptimizationFlags.Recommended, expected);
                        UdonProgram program = new UdonProgram(compiled.Assembly, compiled.HeapSize);
                        long words = program.Code.Sum(i => i.Op == "NOP" || i.Op == "POP" || i.Op == "COPY" ? 1 : 2);

                        Console.WriteLine($"{name,-36} {UdonVm.Instructions,12} {UdonVm.ExternCalls,9} {words,11} {compiled.HeapSize,6}   {unoptimized}");
                        totalInstructions += UdonVm.Instructions;
                        totalExterns += UdonVm.ExternCalls;
                        totalWords += words;
                        totalHeap += compiled.HeapSize;

                        if (profile)
                            PrintProfile();
                    }
                    catch (UdonException e)
                    {
                        failures++;
                        Console.WriteLine($"{name,-36} FAIL {e.Message}");
                    }
                }
            }

            Console.WriteLine($"{"total",-36} {totalInstructions,12} {totalExterns,9} {totalWords,11} {totalHeap,6}");
            return failures == 0 ? 0 : 1;
        }

        private static BetterUdonCompileResult Measure(
            CaseLibrary library, Type type, string method, UdonOptimizationFlags level, List<string> expected)
        {
            World world = new World(t => library.Compile(t, level));
            UdonVm.Instructions = UdonVm.ExternCalls = 0;
            List<string> actual = Program.Execute(world, type, method);

            if (!expected.SequenceEqual(actual))
                throw new UdonException($"at {level}, C# logs {string.Join(" | ", expected)} but Udon {string.Join(" | ", actual)}");

            return library.Compile(type, level);
        }

        /// <summary>Prints the instructions that ran, each with how often.</summary>
        private static void PrintProfile()
        {
            foreach (KeyValuePair<(UdonProgram Program, int Index), long> entry in UdonVm.Profile.OrderBy(e => e.Key.Item2))
            {
                UdonProgram.Instruction instruction = entry.Key.Program.Code[entry.Key.Index];
                uint address = entry.Key.Program.IndexOfAddress.First(a => a.Value == entry.Key.Index).Key;
                Console.WriteLine($"    {entry.Value,8}  0x{address:X8}  {instruction.Op} {instruction.Operand}");
            }

            UdonVm.Profile = null;
        }
    }
}
