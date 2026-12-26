using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using BetterUdon.Editor;
using BetterUdon.Testing;

namespace BetterUdon.Tests
{
    /// <summary>Marks a public static method in HostTests/ that checks something a case cannot.</summary>
    [AttributeUsage(AttributeTargets.Method)]
    internal sealed class HostTestAttribute : Attribute { }

    internal static class Program
    {
        private sealed class Test
        {
            public string Name;
            public KnownBugAttribute KnownBug;

            /// <summary>Returns null when the test passes, otherwise what went wrong.</summary>
            public Func<string> Run;
        }

        public static CaseLibrary Cases { get; private set; }

        private static int Main(string[] args)
        {
            if (args.Contains("--help") || args.Contains("-h"))
            {
                Console.WriteLine("dotnet run --project Tests~ [-- [--list] [--asm] [--no-native] [text in the test name]...]");
                Console.WriteLine("dotnet run --project Tests~ -- --benchmark [--profile] [text in the benchmark name]...");
                return 0;
            }

            // The compiler knows the assemblies that are loaded, like in Unity, and this loads those of the .NET types.
            RuntimeHelpers.RunClassConstructor(typeof(ExternRegistry).TypeHandle);

            BehaviourCodeGenerator.UseNativeFunctions = !args.Contains("--no-native");
            string root = typeof(Program).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(a => a.Key == "TestRoot").Value;
            string[] filters = args.Where(a => !a.StartsWith("--")).ToArray();
            Stopwatch clock = Stopwatch.StartNew();

            try
            {
                if (args.Contains("--benchmark"))
                    return Benchmarks.Run(root, filters, args.Contains("--profile"));

                using (Cases = new CaseLibrary(Path.Combine(root, "Cases")))
                {
                    List<Test> tests = FindTests()
                        .Where(t => filters.Length == 0 || filters.Any(f => t.Name.IndexOf(f, StringComparison.OrdinalIgnoreCase) >= 0))
                        .OrderBy(t => t.Name, StringComparer.Ordinal).ToList();

                    if (tests.Count == 0)
                    {
                        Console.WriteLine("No test matches.");
                        return 2;
                    }

                    if (args.Contains("--list"))
                    {
                        tests.ForEach(t => Console.WriteLine(t.Name + (t.KnownBug == null ? "" : "  [known bug: " + t.KnownBug.Bug + "]")));
                        return 0;
                    }

                    if (args.Contains("--asm"))
                        PrintAssembly(tests);

                    return Report(tests, clock);
                }
            }
            catch (InvalidOperationException e)
            {
                Console.WriteLine(e.Message);
                return 2;
            }
        }

        private static int Report(List<Test> tests, Stopwatch clock)
        {
            int passed = 0, known = 0, failed = 0;

            foreach (Test test in tests)
            {
                string failure = test.Run();

                if (test.KnownBug == null && failure == null)
                {
                    passed++;
                    Console.WriteLine("pass       " + test.Name);
                }
                else if (test.KnownBug != null && failure != null && failure.Contains(test.KnownBug.FailsWith))
                {
                    known++;
                    Console.WriteLine($"known bug  {test.Name}  ({test.KnownBug.Bug})");
                }
                else
                {
                    failed++;
                    Console.WriteLine("FAIL       " + test.Name);
                    if (test.KnownBug != null)
                    {
                        Console.WriteLine(failure == null
                            ? $"    passes now: remove [KnownBug] if \"{test.KnownBug.Bug}\" is fixed"
                            : $"    known bug \"{test.KnownBug.Bug}\" should fail with \"{test.KnownBug.FailsWith}\", but:");
                    }

                    if (failure != null)
                        Console.WriteLine("    " + failure.Replace("\n", "\n    "));
                }
            }

            Console.WriteLine($"\n{passed} passed, {known} known bugs, {failed} failed ({clock.Elapsed.TotalSeconds:F1} s)");
            return failed == 0 ? 0 : 1;
        }

        private static IEnumerable<Test> FindTests()
        {
            foreach (Type type in Cases.Behaviours)
            {
                string prefix = Cases.FileOf(type) + "." + type.Name;
                ExpectCompileErrorAttribute rejection = type.GetCustomAttribute<ExpectCompileErrorAttribute>();

                if (rejection != null)
                {
                    yield return new Test { Name = prefix, KnownBug = type.GetCustomAttribute<KnownBugAttribute>(), Run = () => CheckRejected(type, rejection.Contains) };
                    continue;
                }

                foreach (MethodInfo method in type.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly)
                             .Where(m => m.Name.StartsWith("Test") && m.GetParameters().Length == 0 && m.ReturnType == typeof(void)))
                {
                    yield return new Test
                    {
                        Name = prefix + "." + method.Name,
                        KnownBug = method.GetCustomAttribute<KnownBugAttribute>() ?? type.GetCustomAttribute<KnownBugAttribute>(),
                        Run = () => CompareWithCSharp(type, method.Name),
                    };
                }
            }

            foreach (MethodInfo method in typeof(Program).Assembly.GetTypes().SelectMany(t => t.GetMethods(BindingFlags.Static | BindingFlags.Public))
                         .Where(m => m.GetCustomAttribute<HostTestAttribute>() != null))
            {
                yield return new Test
                {
                    Name = method.DeclaringType.Name + "." + method.Name,
                    KnownBug = method.GetCustomAttribute<KnownBugAttribute>(),
                    Run = () => Attempt(() => World.Unwrap(() => method.Invoke(null, null))),
                };
            }
        }

        private static string Attempt(Action action)
        {
            TestLog.Take();

            try
            {
                action();
                return null;
            }
            catch (Exception e)
            {
                return e is UdonException ? e.Message : e.ToString();
            }
        }

        private static string CheckRejected(Type type, string message)
        {
            BetterUdonCompileResult result = Cases.Compile(type, UdonOptimizationFlags.Recommended);
            if (result.Success)
                return "compiled, but should be rejected with: " + message;

            string errors = string.Join("\n", result.Diagnostics);
            return errors.Contains(message) ? null : "rejected with another message: " + errors;
        }

        private static string CompareWithCSharp(Type type, string eventName)
        {
            List<string> expected = null;
            string failure = Attempt(() => expected = Execute(new World(null), type, eventName));

            if (failure != null)
                return "the C# run failed: " + failure;
            if (expected.Count == 0)
                return "the test logs nothing, so there is nothing to compare";

            // The same failure at several levels is reported once.
            Dictionary<string, List<string>> failures = new Dictionary<string, List<string>>();

            foreach (UdonOptimizationFlags level in CaseLibrary.Levels)
            {
                List<string> actual = null;
                failure = Attempt(() => actual = Execute(new World(t => Cases.Compile(t, level)), type, eventName));

                if (failure == null && !expected.SequenceEqual(actual))
                    failure = "C#:   " + string.Join(" | ", expected) + "\nUdon: " + string.Join(" | ", actual);

                if (failure == null)
                    continue;

                if (!failures.TryGetValue(failure, out List<string> levels))
                    failures.Add(failure, levels = new List<string>());
                levels.Add(level.ToString());
            }

            return failures.Count == 0 ? null : string.Join("\n", failures.Select(f =>
                (f.Value.Count == CaseLibrary.Levels.Length ? "" : "optimization " + string.Join(", ", f.Value) + ":\n") + f.Key));
        }

        private const int MaxFrames = 1000;

        public static List<string> Execute(World world, Type type, string eventName)
        {
            UnityEngine.PlayerLoop.Reset();
            System.Threading.SynchronizationContext.SetSynchronizationContext(new UnityEngine.FrameContext());
            VRC.Udon.UdonBehaviour behaviour = world.Create(type);
            bool native = behaviour.Backend is NativeBackend;
            string start = native ? "Start" : "_start";

            if (behaviour.Backend.HasEvent(start))
                behaviour.Backend.RunEvent(start);

            if (!behaviour.Backend.HasEvent(eventName))
                throw new UdonException("no entry point '" + eventName + "'");

            behaviour.Backend.RunEvent(eventName);

            // Coroutines go on in the frames after that.
            if (!UnityEngine.PlayerLoop.RunFrames(MaxFrames))
                throw new UdonException($"something still waits after {MaxFrames} frames");

            return TestLog.Take();
        }

        private static void PrintAssembly(List<Test> tests)
        {
            foreach (Type type in Cases.Behaviours.Where(b => tests.Any(t => t.Name.StartsWith(Cases.FileOf(b) + "." + b.Name))))
            {
                BetterUdonCompileResult result = Cases.Compile(type, UdonOptimizationFlags.Recommended);
                Console.WriteLine($"# {type.Name}\n{result.Assembly ?? string.Join("\n", result.Diagnostics)}");
            }
        }
    }
}
