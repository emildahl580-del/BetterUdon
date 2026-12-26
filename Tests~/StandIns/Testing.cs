using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("BetterUdon.Tests")]

namespace BetterUdon.Testing
{
    /// <summary>
    /// The test is expected to fail because of a compiler bug that is not fixed yet. The suite goes red when
    /// the test starts to pass, or fails in another way, so the marker has to be removed with the fix.
    /// </summary>
    [AttributeUsage(AttributeTargets.Method | AttributeTargets.Class)]
    public sealed class KnownBugAttribute : Attribute
    {
        /// <summary>Issue number or a short description.</summary>
        public string Bug { get; }

        /// <summary>Text that the failure must contain.</summary>
        public string FailsWith { get; }

        public KnownBugAttribute(string bug, string failsWith) { Bug = bug; FailsWith = failsWith; }
    }

    /// <summary>The class is valid C# that BetterUdon has to reject with this message.</summary>
    [AttributeUsage(AttributeTargets.Class)]
    public sealed class ExpectCompileErrorAttribute : Attribute
    {
        public string Contains { get; }
        public ExpectCompileErrorAttribute(string contains) { Contains = contains; }
    }

    /// <summary>
    /// Concrete behaviour types to assign to a field, for fields of a base type and for arrays. Other
    /// behaviour, GameObject and Transform fields are filled in without it.
    /// </summary>
    [AttributeUsage(AttributeTargets.Field)]
    public sealed class UseAttribute : Attribute
    {
        public Type[] Types { get; }
        public UseAttribute(params Type[] types) { Types = types; }
    }

    public static class TestLog
    {
        private static readonly List<string> _lines = new List<string>();

        public static void Write(object message) => _lines.Add(message == null ? "null" : message.ToString());

        internal static List<string> Take()
        {
            List<string> lines = new List<string>(_lines);
            _lines.Clear();
            return lines;
        }
    }
}
