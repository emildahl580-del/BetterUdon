using System;
using System.Collections.Generic;
using System.Collections;
using System.Linq;
using BetterUdon;
using BetterUdon.Testing;
using UnityEngine;

public class SeqTree
{
    public int Value;
    public List<SeqTree> Children = new List<SeqTree>();
    public SeqTree(int value) { Value = value; }
    public IEnumerable<int> Path(int steps) { for (int i = 0; i < steps; i++) yield return Value + i; }
    public IEnumerable<int> ChildValues => Children.Select(child => child.Value);
    public void Collect(List<int> values) { values.Add(Value); }
}

public class SeqBag : IEnumerable<string>
{
    private List<string> _items = new List<string>();
    public void Add(string item) => _items.Add(item);
    public IEnumerator<string> GetEnumerator() { foreach (string item in _items) yield return item + "!"; }
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

public class SeqNames : IEnumerable<string>
{
    private List<string> _items = new List<string> { "a", "b" };
    public IEnumerator<string> GetEnumerator() => _items.GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

public static class SeqExtensions
{
    public static IEnumerable<T> Every<T>(this IEnumerable<T> items, int step)
    {
        int i = 0;
        foreach (T item in items) if (i++ % step == 0) yield return item;
    }

    public static float Total(this IReadOnlyList<float> values) { float total = 0; for (int i = 0; i < values.Count; i++) total += values[i]; return total; }
}

public class SeqIterators : BetterUdonBehaviour
{
    private int _calls;

    private IEnumerable<int> Count(int from, int to = 3) { _calls++; for (int i = from; i <= to; i++) yield return i; }
    private IEnumerable<int> Doubled(int to) { foreach (int x in Count(1, to)) yield return x * 2; yield return -1; }
    private IEnumerable<int> Forever() { int i = 0; while (true) yield return i++; }
    private IEnumerable<int> Stops(bool early) { yield return 1; if (early) yield break; yield return 2; }

    public void TestNested()
    {
        foreach (int x in Doubled(3)) Debug.Log(x);
        foreach (int x in Count(1)) foreach (int y in Count(x, 2)) Debug.Log(x + "," + y);
        Debug.Log(_calls);
    }

    public void TestWithLinq()
    {
        Debug.Log(Count(1, 5).Where(x => x % 2 == 1).Sum() + Doubled(2).Count());
        foreach (int x in Forever().Select(x => x * x).Skip(2).Take(3)) Debug.Log(x);
        Debug.Log(Forever().First(x => x > 6) + " " + Stops(true).Concat(Stops(false)).Count());
        List<int> list = new List<int>(Count(2, 4));
        list.AddRange(Count(7, 8));
        Debug.Log(string.Join(",", list) + string.Join(",", list.Every(2)) + string.Join(",", new[] { "a", "b", "c" }.Every(2)));
    }

    public void TestVariable()
    {
        int to = 2;
        var numbers = Count(1, to);
        to = 5;
        foreach (int x in numbers) Debug.Log(x);
        foreach (int x in numbers) Debug.Log(x);
        Debug.Log(_calls);
    }

    public void TestObjects()
    {
        SeqTree tree = new SeqTree(5);
        tree.Children.Add(new SeqTree(8));
        tree.Children.Add(new SeqTree(9));
        foreach (int x in tree.Path(2)) Debug.Log(x + _calls);
        foreach (int x in tree.ChildValues) Debug.Log(x);
        foreach (int x in tree.Children.SelectMany(child => child.Path(2))) Debug.Log(x);
        Debug.Log(tree.ChildValues.Max());
    }

    public void TestOwnCollection()
    {
        SeqBag bag = new SeqBag { "x", "y" };
        foreach (string text in bag) Debug.Log(text);
        foreach (string text in new SeqNames()) Debug.Log(text);
        Debug.Log(bag.Select(text => text.Length).Sum() + bag.Last());
    }

    public void TestLocalFunction()
    {
        int step = 3;
        IEnumerable<int> Steps() { for (int i = 0; i < 9; i += step) yield return i; }
        foreach (int x in Steps()) Debug.Log(x);
        Debug.Log(Steps().Sum());
    }
}

public class SeqOther : BetterUdonBehaviour
{
    public int start = 4;
    public List<int> items = new List<int> { 7, 8 };
    public IEnumerable<int> Numbers() { yield return start; yield return start + 1; }
    public IEnumerable<int> Big => items.Where(x => x > start);
}

public class SeqAcross : BetterUdonBehaviour
{
    public int start = 100;
    public SeqOther other;

    public void TestAcross()
    {
        foreach (int x in other.Numbers()) Debug.Log(x + start);
        other.start = 7;
        foreach (int x in other.Big) Debug.Log(x);
        Debug.Log(other.Numbers().Sum() + other.items.Select(x => x + other.start).Sum());
    }
}

public class SeqLoops : BetterUdonBehaviour
{
    public void TestCollections()
    {
        foreach (int x in new HashSet<int> { 3, 1, 3 }) Debug.Log(x);
        Queue<string> queue = new Queue<string>();
        queue.Enqueue("a"); queue.Enqueue("b"); queue.Enqueue("c"); queue.Dequeue();
        foreach (string x in queue) Debug.Log(x);
        Stack<Vector3> stack = new Stack<Vector3>();
        stack.Push(new Vector3(1, 2, 3)); stack.Push(new Vector3(4, 5, 6));
        foreach (Vector3 x in stack) Debug.Log(x.x);
        foreach (Transform child in transform) Debug.Log(child.name);
        Debug.Log(transform.Cast<Transform>().Count(child => child.childCount == 0));
    }
}

public class SeqInterfaces : BetterUdonBehaviour
{
    private readonly List<int> _items = new List<int> { 1, 2, 3 };
    private readonly Dictionary<string, int> _scores = new Dictionary<string, int> { ["a"] = 1 };
    public IReadOnlyList<int> Items => _items;
    public IReadOnlyDictionary<string, int> Scores => _scores;
    private IEnumerable<int> _stored;
    private IList<string> _names = new List<string>();

    private int Sum(IEnumerable<int> values) { int sum = 0; foreach (int value in values) sum += value; return sum; }
    private void Fill(ICollection<int> target) { target.Add(9); target.Remove(1); }
    private IEnumerable<int> Pick(bool array) { if (array) return new[] { 5, 6 }; return _items; }
    private IEnumerable<int> Evens() => _items.Where(x => x % 2 == 0).ToList();

    public void TestLists()
    {
        Debug.Log(Items.Count + Items[1]);
        _items.Add(4);
        Debug.Log(Items.Count + " " + Sum(_items) + " " + Sum(new[] { 1, 2 }) + " " + Sum(new HashSet<int> { 5 }) + " " + Sum(new Queue<int>()));
        Fill(_items);
        Debug.Log(string.Join(",", Items) + Items.Contains(9) + Items.Max());
        _stored = _items;
        _items.Add(100);
        Debug.Log(_stored.Last() + _stored.Count());
        _names.Add("x"); _names.Insert(0, "y"); _names[1] = "z";
        Debug.Log(_names.Count + _names[0] + _names[1] + _names.IndexOf("z") + _names.Contains("q"));
        foreach (int x in Pick(true)) Debug.Log(x);
        foreach (int x in Pick(false)) Debug.Log(x);
        Debug.Log(Sum(Evens()));
    }

    public void TestArrays()
    {
        float[] values = { 1, 2.5f };
        IReadOnlyList<float> view = values;
        values[0] = 10;
        Debug.Log(view[0] + " " + view.Count + " " + view.Total() + " " + values.Total());
        IList<float> list = values;
        list[1] = 3;
        Debug.Log(values[1]);
        int[] none = null;
        IEnumerable<int> missing = none;
        Debug.Log(missing == null);
        IEnumerable<char> letters = "hey";
        Debug.Log(letters.Count());
        IEnumerable<object> objects = new[] { "a", "b" };
        foreach (object item in objects) Debug.Log(item);
        Func<int[], IEnumerable<int>> convert = x => x;
        Debug.Log(convert(new[] { 4, 4 }).Distinct().Count());
        List<IEnumerable<int>> all = new List<IEnumerable<int>> { new[] { 1 }, _items };
        Debug.Log(all.Sum(part => part.Count()));
    }

    public void TestMapsAndSets()
    {
        Debug.Log(Scores["a"] + " " + Scores.Count + Scores.ContainsKey("b"));
        foreach (var pair in Scores) Debug.Log(pair.Key + pair.Value);
        foreach (string key in Scores.Keys) Debug.Log(key);
        Debug.Log(Scores.Values.Sum() + Scores.Keys.First());
        IDictionary<string, int> scores = _scores;
        scores["b"] = 4;
        Debug.Log(scores.Count + " " + scores.TryGetValue("b", out int b) + b + scores.Remove("a") + _scores.Count);
        scores.Clear();
        Debug.Log(_scores.Count);
        ISet<int> set = new HashSet<int>();
        Debug.Log(set.Add(1) + " " + set.Add(1) + set.Count + set.Contains(1));
    }
}

public class SeqNode
{
    public string Name; public List<SeqNode> Children = new List<SeqNode>();
    public SeqNode(string name, params SeqNode[] children) { Name = name; Children.AddRange(children); }
    public IEnumerable<SeqNode> All() { yield return this; foreach (SeqNode child in Children) foreach (SeqNode found in child.All()) yield return found; }
}

public class SeqRecursive : BetterUdonBehaviour
{
    private IEnumerable<int> Walk(int depth) { yield return depth; if (depth > 0) foreach (int x in Walk(depth - 1)) yield return x; }
    public void TestWalk() { foreach (int x in Walk(3)) Debug.Log(x); }
    private IEnumerable<string> Permute(string done, string left) { if (left.Length == 0) { yield return done; yield break; } for (int i = 0; i < left.Length; i++) foreach (string p in Permute(done + left[i], left.Remove(i, 1))) yield return p; }
    public void TestPermutations() { Debug.Log(string.Join(",", Permute("", "abc").ToList())); Debug.Log(Permute("", "abcd").Where(p => p[0] == 'c').Skip(1).First()); }
    private SeqNode Tree() => new SeqNode("a", new SeqNode("b", new SeqNode("c"), new SeqNode("d")), new SeqNode("e"));
    public void TestTree() { foreach (SeqNode n in Tree().All()) Debug.Log(n.Name); Debug.Log(Tree().All().Count(n => n.Children.Count > 0)); foreach (SeqNode n in Tree().All()) foreach (SeqNode m in n.All()) Debug.Log(n.Name + m.Name); }
    private IEnumerable<Transform> Below(Transform parent) { for (int i = 0; i < parent.childCount; i++) { yield return parent.GetChild(i); foreach (Transform t in Below(parent.GetChild(i))) yield return t; } }
    public void TestTransforms() { foreach (Transform t in Below(transform)) Debug.Log(t.name); }
    private IEnumerable<int> Even(int n) { yield return n; if (n > 0) foreach (int x in Odd(n - 1)) yield return x; }
    private IEnumerable<int> Odd(int n) { yield return -n; if (n > 0) foreach (int x in Even(n - 1)) yield return x; }
    public void TestMutual() { var q = Even(4); Debug.Log(q.Sum()); foreach (int x in q) Debug.Log(x); }
}

public class SeqCleanup : BetterUdonBehaviour
{
    private class Lock : IDisposable { public string Name; public void Dispose() { Debug.Log("dispose " + Name); } }
    private IEnumerable<int> Guarded(int n) { try { for (int i = 0; i < n; i++) yield return i; Debug.Log("all"); } finally { Debug.Log("finally"); } }
    private IEnumerable<int> Used() { using (Lock l = new Lock { Name = "u" }) { yield return 1; yield return 2; } yield return 3; }
    private int Find(int wanted) { foreach (int x in Guarded(5)) if (x == wanted) return x * 10; return -1; }
    public void TestFinally() { foreach (int x in Guarded(3)) Debug.Log(x); foreach (int x in Guarded(3)) { if (x == 1) break; Debug.Log(x); } Debug.Log(Find(2)); Debug.Log(Find(9)); }
    public void TestUsing() { foreach (int x in Used()) { if (x == 2) continue; Debug.Log(x); } foreach (int x in Used()) { Debug.Log(x); break; } for (int i = 0; i < 2; i++) foreach (int x in Used()) { if (x == 3) goto done; } done: Debug.Log("done"); }
}

[ExpectCompileError("its values can only be used by a 'foreach'")]
public class SeqCleanupLinq : BetterUdonBehaviour
{
    private IEnumerable<int> Guarded() { try { yield return 1; } finally { Debug.Log("finally"); } }
    public void TestFirst() { Debug.Log(Guarded().First()); }
}

[ExpectCompileError("The method cannot be virtual or part of an interface")]
public class SeqVirtual : BetterUdonBehaviour
{
    protected virtual IEnumerable<int> Values() { yield return 1; }
    public void TestVirtual() { foreach (int x in Values()) Debug.Log(x); }
}

[ExpectCompileError("cannot be stored as")]
public class SeqStack : BetterUdonBehaviour
{
    public void TestStack() { IEnumerable<int> values = new Stack<int>(); Debug.Log(values.Count()); }
}
