using System.IO;
using System.Linq;
using BetterUdon.Editor;

namespace BetterUdon.Tests
{
    /// <summary>
    /// The case files are part of this program, so their types always exist. In Unity a script can be compiled
    /// to Udon before its class has been loaded.
    /// </summary>
    internal static class NewScripts
    {
        [HostTest]
        public static void ArrayOfBehavioursThatAreNotLoaded()
        {
            string folder = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
            string before = UnityEngine.Application.dataPath;
            Directory.CreateDirectory(folder);

            try
            {
                UnityEngine.Application.dataPath = folder;
                string file = Path.Combine(folder, "NotLoaded.cs");
                File.WriteAllText(file, "public class NotLoaded : BetterUdon.BetterUdonBehaviour { public NotLoaded[] others;" +
                                        " void Start() { others = new NotLoaded[2]; others[0] = this; others[1] = others[0]; } }");
                BetterUdonCompileResult result = BetterUdonCompiler.CompileFile(file, UdonOptimizationFlags.None).Single();

                if (result.Diagnostics.Count > 0)
                    throw new UdonException(string.Join("\n", result.Diagnostics.Select(d => d.Message)));
            }
            finally
            {
                UnityEngine.Application.dataPath = before;
                Directory.Delete(folder, true);
            }
        }
    }
}
