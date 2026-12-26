using System;
using System.Collections.Generic;
using System.Linq;
using BetterUdon;
using BetterUdon.Testing;
using UnityEngine;

public struct CollItem
{
    public int Id;
    public string Name;
}

public class CollSets : BetterUdonBehaviour
{
    private static string Text(IEnumerable<int> values) => string.Join(",", values);

    public void TestCombining()
    {
        var set = new HashSet<int> { 1, 2, 3 };
        set.UnionWith(new[] { 3, 4, 4 });
        Debug.Log(Text(set));
        set.ExceptWith(new List<int> { 1, 9 });
        Debug.Log(Text(set));
        set.IntersectWith(new[] { 4, 2, 7 });
        Debug.Log(Text(set));
        set.SymmetricExceptWith(new[] { 2, 8 });
        Debug.Log(set.Count + " " + set.Contains(2) + set.Contains(4) + set.Contains(8));
    }

    public void TestWithItself()
    {
        var set = new HashSet<int> { 1, 2, 3 };
        set.UnionWith(set);
        set.IntersectWith(set);
        Debug.Log(set.Count + " " + set.SetEquals(set) + set.IsSubsetOf(set) + set.IsProperSubsetOf(set));
        set.ExceptWith(set.Where(x => x > 1));
        Debug.Log(set.Count);
        set.ExceptWith(set);
        Debug.Log(set.Count);
    }

    public void TestComparing()
    {
        var set = new HashSet<string> { "a", "b" };
        var same = new[] { "b", "a", "b" };
        var more = new List<string> { "a", "b", "c" };
        Debug.Log(set.SetEquals(same) + " " + set.SetEquals(more));
        Debug.Log(set.Overlaps(more) + " " + set.Overlaps(new[] { "z" }));
        Debug.Log(set.IsSubsetOf(same) + " " + set.IsProperSubsetOf(same) + " " + set.IsProperSubsetOf(more));
        Debug.Log(set.IsSupersetOf(same) + " " + set.IsProperSupersetOf(same) + " " + set.IsSupersetOf(more) + " " +
                  set.IsProperSupersetOf(new[] { "a" }));
    }

    public void TestRemoving()
    {
        var set = new HashSet<int>(Enumerable.Range(1, 6));
        int limit = 4;
        Debug.Log(set.RemoveWhere(x => x > limit) + " " + Text(set));
        Debug.Log(set.Remove(4) + " " + set.Remove(4) + " " + Text(set) + " " + set.Add(3));
        var copy = new int[6];
        set.CopyTo(copy);
        Debug.Log(Text(copy));
        set.CopyTo(copy, 3, 2);
        Debug.Log(Text(copy));
    }
}

public class CollQueues : BetterUdonBehaviour
{
    public void TestTry()
    {
        var queue = new Queue<int>(new[] { 4, 5 });
        Debug.Log(queue.TryPeek(out int value) + " " + value + " " + queue.Count);
        Debug.Log(queue.TryDequeue(out value) + " " + value + " " + queue.Count);
        queue.Enqueue(6);
        while (queue.TryDequeue(out int next))
            Debug.Log(next);
        Debug.Log(queue.TryDequeue(out value) + " " + value + queue.TryPeek(out value) + value);

        var stack = new Stack<string>();
        stack.Push("a");
        stack.Push("b");
        Debug.Log(stack.TryPeek(out string top) + top + stack.TryPop(out top) + top + stack.TryPop(out top) + top);
        Debug.Log(stack.TryPop(out top) + " " + (top == null));
    }

    public void TestOrder()
    {
        var stack = new Stack<int>(new[] { 1, 2, 3 });
        Debug.Log(string.Join(",", stack.ToArray()));
        var array = new int[5];
        stack.CopyTo(array, 1);
        Debug.Log(string.Join(",", array));
        Debug.Log(string.Join(",", new List<int>(stack)) + " " + string.Join(",", new Stack<int>(stack)));
        var queue = new Queue<int>(stack);
        queue.CopyTo(array, 0);
        Debug.Log(string.Join(",", array) + " " + queue.Peek());
    }

    public void TestStructs()
    {
        var queue = new Queue<CollItem>();
        var item = new CollItem { Id = 1, Name = "a" };
        queue.Enqueue(item);
        item.Id = 2;
        queue.Enqueue(item);
        CollItem peeked = queue.Peek();
        peeked.Id = 7;
        Debug.Log(queue.Peek().Id + " " + queue.Dequeue().Id + " " + queue.Dequeue().Id + " " + queue.TryDequeue(out item) + item.Id);
    }

    public void TestEmptyQueue()
    {
        var queue = new Queue<int>();
        Debug.Log("before");
        Debug.Log(queue.Dequeue());
    }

    public void TestEmptyStack()
    {
        var stack = new Stack<int>();
        stack.Push(1);
        stack.Pop();
        Debug.Log(stack.Pop());
    }

    public void TestEmptyPeek() => Debug.Log(new Stack<string>().Peek());
}

public class CollMaps : BetterUdonBehaviour
{
    private readonly Dictionary<string, int> _scores = new Dictionary<string, int> { { "a", 1 } };

    public void TestMethods()
    {
        Debug.Log(_scores.TryAdd("a", 5) + " " + _scores.TryAdd("b", 2) + " " + _scores["a"]);
        Debug.Log(_scores.GetValueOrDefault("c", 9) + " " + _scores.GetValueOrDefault("c") + " " + _scores.GetValueOrDefault("b", 9));
        Debug.Log(_scores.ContainsValue(2) + " " + _scores.ContainsValue(7));
        Debug.Log(_scores.Remove("a", out int removed) + " " + removed + " " + _scores.Remove("a", out removed) + " " + removed);
        Debug.Log(_scores.Count + " " + _scores.TryGetValue("b", out _) + _scores.Remove("zz") + _scores.Remove("b") + _scores.Count);
    }

    public void TestCopies()
    {
        var copy = new Dictionary<string, int>(_scores) { ["z"] = 3 };
        copy["a"] = 8;
        Debug.Log(_scores.Count + " " + _scores["a"] + " " + copy.Count + " " + copy["a"] + copy["z"]);
        var filtered = new Dictionary<string, int>(copy.Where(entry => entry.Value > 5));
        Debug.Log(filtered.Count + " " + filtered["a"]);
        var structs = new Dictionary<int, CollItem> { [1] = new CollItem { Id = 1 } };
        var structCopy = new Dictionary<int, CollItem>(structs);
        structCopy[1] = new CollItem { Id = 5 };
        Debug.Log(structs[1].Id + " " + structCopy[1].Id);
    }

    public void TestRemovingInTheMiddle()
    {
        var names = new Dictionary<int, string>();
        for (int i = 0; i < 5; i++)
            names.Add(i, "n" + i);
        names.Remove(1);
        names.Remove(4);
        names.Remove(0);
        Debug.Log(string.Join(",", names.Keys) + " " + string.Join(",", names.Values));
    }

    public void TestMissingKey()
    {
        Debug.Log("before");
        Debug.Log(_scores["nobody"]);
    }

    public void TestMissingKeyChange() => _scores["nobody"] += 1;

    public void TestDuplicateKey() => _scores.Add("a", 2);

    public void TestDuplicateInitializer()
    {
        var replaced = new Dictionary<int, int> { [1] = 1, [1] = 2 };
        Debug.Log(replaced[1]);
        var twice = new Dictionary<int, int> { { 1, 1 }, { 1, 2 } };
        Debug.Log(twice.Count);
    }
}

public class CollLists : BetterUdonBehaviour
{
    public void TestSources()
    {
        var stack = new Stack<int>(new[] { 1, 2 });
        var list = new List<object>(new[] { "a", "b" });
        list.AddRange(new List<string> { "c" });
        Debug.Log(string.Join(",", list));
        var numbers = new List<int> { 9 };
        numbers.AddRange(stack);
        numbers.InsertRange(1, numbers);
        Debug.Log(string.Join(",", numbers));
        var map = new List<KeyValuePair<int, string>>(new Dictionary<int, string> { [1] = "x" });
        Debug.Log(map[0].Value);
        Debug.Log(string.Concat(list) + string.Concat(list.Where(x => x != null)) + string.Concat("a b c".Split(' ').Reverse()));
    }

    public void TestCopyTo()
    {
        var list = new List<int> { 1, 2, 3 };
        var array = new int[5];
        list.CopyTo(array);
        list.CopyTo(array, 2);
        Debug.Log(string.Join(",", array));
        list.CopyTo(1, array, 0, 2);
        Debug.Log(string.Join(",", array));
    }

    public void TestInsertAtTheEnds()
    {
        var list = new List<int> { 1, 2, 3 };
        list.Insert(3, 4);
        list.Insert(0, 0);
        list.RemoveAt(4);
        list.RemoveAt(0);
        Debug.Log(string.Join(",", list) + " " + list.Remove(2) + list.Remove(2) + list.Count);
    }

    public void TestRemoveBeyond()
    {
        var list = new List<int> { 1 };
        list.RemoveAt(1);
        Debug.Log(list.Count);
    }

    public void TestRemoveNegative() => new List<int> { 1 }.RemoveAt(-1);

    public void TestInsertBeyond() => new List<int> { 1 }.Insert(3, 1);
}
