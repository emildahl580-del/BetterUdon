using System;
using System.Collections.Generic;

namespace BetterUdon.Editor
{
    /// <summary>
    /// What to use instead of the parts of .NET and Unity that Udon does not have. An error that names the
    /// missing extern would not help anyone.
    /// </summary>
    internal static class UdonAlternatives
    {
        /// <summary>The start of an extern signature, and the error for it. The first match counts.</summary>
        private static readonly List<KeyValuePair<string, string>> _advice = new List<KeyValuePair<string, string>>
        {
            Entry("SystemCollectionsGenericLinkedList", "LinkedList<T> is not supported. Use List<T>, Queue<T> or Stack<T>."),
            Entry("SystemCollectionsGenericSorted", "Sorted collections are not supported. Use a List<T> and Sort, or loop over a dictionary with OrderBy."),
            Entry("SystemCollectionsGenericPriorityQueue", "PriorityQueue is not supported. Use a List<T> and Sort."),
            Entry("SystemCollectionsConcurrent", "Concurrent collections are not supported, and not needed: Udon runs one event at a time. Use Dictionary, Queue or List."),
            Entry("SystemCollectionsArrayList", "ArrayList is not supported. Use List<object>."),
            Entry("SystemCollectionsHashtable", "Hashtable is not supported. Use Dictionary<object, object>."),
            Entry("SystemSpan", "Span<T> is not supported. Use an array."),
            Entry("SystemReadOnlySpan", "ReadOnlySpan<T> is not supported. Use an array."),
            Entry("SystemMemory", "Memory<T> is not supported. Use an array."),
            Entry("SystemReadOnlyMemory", "ReadOnlyMemory<T> is not supported. Use an array."),
            Entry("SystemArraySegment", "ArraySegment<T> is not supported. Copy the part with array[start..end]."),
            Entry("SystemTuple", "Tuple is not supported. Use (int, string) instead of Tuple<int, string>."),
            Entry("SystemLazy", "Lazy<T> is not supported. Create the value when it is null: value ??= Create()."),
            Entry("SystemMathF.", "MathF is not supported. Use Mathf."),
            Entry("SystemHashCode.", "HashCode is not supported. Combine the numbers yourself: a * 31 + b."),
            Entry("SystemConsole.", "Console is not supported. Use Debug.Log."),
            Entry("SystemEnvironment.", "Environment is not supported. Use Time.time for time and \"\\n\" for a new line."),
            Entry("SystemStringComparer.", Comparers),
            Entry("SystemCollectionsGenericComparer", Comparers),
            Entry("SystemCollectionsGenericEqualityComparer", Comparers),
            Entry("SystemCollectionsIEnumerator.", _enumerators),
            Entry("SystemCollectionsGenericIEnumerator", _enumerators),
            Entry("SystemMulticastDelegate.", "The list of handlers of a delegate cannot be read. Keep them in a List<Action> instead."),
            Entry("SystemThreading", "Threads and tasks are not supported. Use SendCustomEventDelayedSeconds to go on later."),
            Entry("SystemIO", "Files and streams are not supported in VRChat."),
            Entry("SystemNet", "Network access is not supported. Use VRCStringDownloader or VRCImageDownloader."),
            Entry("SystemUri", "Uri is not supported. Use VRCUrl."),
            Entry("SystemReflection", "Reflection is not supported."),
            Entry("SystemActivator.", "Activator is not supported. Use new."),
            Entry("SystemGC.", "GC is not supported in VRChat."),
            Entry("SystemWeakReference", "WeakReference is not supported."),
            Entry("UnityEngineWaitFor", _coroutines),
            Entry("UnityEngineCoroutine", _coroutines),
            Entry("UnityEngineResources.", "Resources is not supported in VRChat. Use a public field for the asset."),
            Entry("UnityEngineSceneManagement", "Scenes cannot be loaded in VRChat."),
            Entry("UnityEnginePlayerPrefs.", "PlayerPrefs is not supported in VRChat. Use PlayerData."),
        };

        public const string Comparers = "Comparers are not supported. Pass a lambda to Sort, or change the keys, for example with ToLowerInvariant.";

        private const string _enumerators = "Enumerators cannot be used directly. Use foreach.";

        private const string _coroutines = "Coroutines are not supported. Use SendCustomEventDelayedSeconds or SendCustomEventDelayedFrames.";

        public static string GetAdvice(string signature)
        {
            if (signature == null)
                return null;

            if (signature.Contains("__StartCoroutine__") || signature.Contains("__StopCoroutine__") || signature.Contains("__StopAllCoroutines__"))
                return _coroutines;

            foreach (KeyValuePair<string, string> entry in _advice)
            {
                if (signature.StartsWith(entry.Key, StringComparison.Ordinal))
                    return entry.Value;
            }

            return null;
        }

        private static KeyValuePair<string, string> Entry(string start, string advice) => new KeyValuePair<string, string>(start, advice);
    }
}
