using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using BetterUdon.Editor;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace BetterUdon.Tests
{
    /// <summary>The files in Cases/, compiled once as ordinary C# and on demand by BetterUdon.</summary>
    internal sealed class CaseLibrary : IDisposable
    {
        public static readonly UdonOptimizationFlags[] Levels =
        {
            UdonOptimizationFlags.None, UdonOptimizationFlags.Peephole, UdonOptimizationFlags.DeadCode,
            UdonOptimizationFlags.CopyPropagation, UdonOptimizationFlags.SlotReuse, UdonOptimizationFlags.Recommended,
        };

        private readonly string _workspace = Path.Combine(Path.GetTempPath(), "BetterUdonTests-" + Guid.NewGuid().ToString("N"));
        private readonly Dictionary<Type, string> _files = new Dictionary<Type, string>();
        private readonly Dictionary<(string, UdonOptimizationFlags), List<BetterUdonCompileResult>> _compiled =
            new Dictionary<(string, UdonOptimizationFlags), List<BetterUdonCompileResult>>();

        public IEnumerable<Type> Behaviours => _files.Keys;
        public string FileOf(Type type) => Path.GetFileNameWithoutExtension(_files[type]);

        public CaseLibrary(string directory)
        {
            string[] paths = Directory.GetFiles(directory, "*.cs", SearchOption.AllDirectories).OrderBy(p => p, StringComparer.Ordinal).ToArray();

            // C# 9 is what Unity 2022.3 accepts.
            CSharpParseOptions options = new CSharpParseOptions(LanguageVersion.CSharp9);
            List<SyntaxTree> trees = paths.Select(p => CSharpSyntaxTree.ParseText(ReadCase(p), options, p)).ToList();
            IEnumerable<MetadataReference> references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES"))
                .Split(Path.PathSeparator).Select(p => MetadataReference.CreateFromFile(p));
            CSharpCompilation compilation = CSharpCompilation.Create("BetterUdonCases", trees, references,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

            using (MemoryStream stream = new MemoryStream())
            {
                Microsoft.CodeAnalysis.Emit.EmitResult emitted = compilation.Emit(stream);
                if (!emitted.Success)
                    throw new InvalidOperationException("The test cases are not valid C#:\n" + string.Join("\n",
                        emitted.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)));

                Assembly assembly = Assembly.Load(stream.ToArray());

                foreach (Type type in assembly.GetTypes().Where(t => typeof(BetterUdonBehaviour).IsAssignableFrom(t)))
                {
                    string declaredIn = compilation.GetTypeByMetadataName(type.FullName).DeclaringSyntaxReferences[0].SyntaxTree.FilePath;
                    _files.Add(type, declaredIn);
                }
            }

            // The compiler reads every script of a project. One project per file keeps cases independent.
            foreach (string path in paths)
            {
                Directory.CreateDirectory(ProjectOf(path));
                File.Copy(path, Path.Combine(ProjectOf(path), Path.GetFileName(path)));
            }

            // The compiler references whatever is loaded, as it does in the Unity editor.
            foreach (string name in new[] { "System.Runtime", "System.Collections", "System.Linq", "netstandard" })
                Assembly.Load(name);
        }

        /// <summary>The timer of .NET knows nothing of the frames here, so the C# side uses another one.</summary>
        private static string ReadCase(string path) => File.ReadAllText(path).Replace("Task.Delay(", "UnityEngine.PlayerLoop.Delay(");

        private string ProjectOf(string path) => Path.Combine(_workspace, Path.GetFileNameWithoutExtension(path));

        public BetterUdonCompileResult Compile(Type type, UdonOptimizationFlags level)
        {
            if (!_files.TryGetValue(type, out string path))
                throw new InvalidOperationException(type + " is not declared in Cases/");

            if (!_compiled.TryGetValue((path, level), out List<BetterUdonCompileResult> results))
            {
                UnityEngine.Application.dataPath = ProjectOf(path);
                results = BetterUdonCompiler.CompileFile(Path.Combine(ProjectOf(path), Path.GetFileName(path)), level);
                _compiled.Add((path, level), results);
            }

            // A compiler crash is reported once, under the name of the file.
            return results.FirstOrDefault(r => r.ClassName == type.Name) ?? results.Last();
        }

        public void Dispose() => Directory.Delete(_workspace, true);
    }
}
