using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using BetterUdon;
using BetterUdon.Testing;

public class ComparedItem
{
    public string Name; public int Level;
    public ComparedItem(string name, int level) { Name = name; Level = level; }
    public override string ToString() => Name + Level;
}

public class ByLevel : IComparer<ComparedItem>
{
    protected int _calls;
    public int Calls => _calls;
    public virtual int Compare(ComparedItem a, ComparedItem b) { _calls++; return a.Level.CompareTo(b.Level); }
}

public class ByLevelDown : ByLevel { public override int Compare(ComparedItem a, ComparedItem b) => -base.Compare(a, b); }
public class ByLength : IComparer<string> { int IComparer<string>.Compare(string a, string b) => a.Length - b.Length; }
public class ByDigit : IComparer<int> { private readonly int _base; public ByDigit(int b) { _base = b; } public int Compare(int a, int b) => (a % _base).CompareTo(b % _base); }
public class ByMagnitude : IComparer<Vector3> { public int Compare(Vector3 a, Vector3 b) => a.magnitude.CompareTo(b.magnitude); }

public class Comparers : BetterUdonBehaviour
{
    private IComparer<ComparedItem> _order = new ByLevel();
    private readonly IComparer<int>[] _digits = { new ByDigit(10), new ByDigit(7) };

    private List<ComparedItem> Items() => new List<ComparedItem> { new ComparedItem("a", 3), new ComparedItem("b", 1), new ComparedItem("c", 9), new ComparedItem("d", 4) };

    public void TestListSort()
    {
        var items = Items();
        items.Sort(_order); Debug.Log(string.Join(",", items));
        _order = new ByLevelDown(); items.Sort(_order); Debug.Log(string.Join(",", items));
        items.Sort(new ByLevel()); Debug.Log(string.Join(",", items));
        Debug.Log(((ByLevel)_order).Calls > 0);
    }

    public void TestArraySort()
    {
        int[] numbers = { 21, 13, 45, 30, 7 };
        Array.Sort(numbers, _digits[0]); Debug.Log(string.Join(",", numbers));
        Array.Sort(numbers, new ByDigit(100)); Debug.Log(string.Join(",", numbers));
        Vector3[] points = { Vector3.one * 3, Vector3.zero, Vector3.one };
        Array.Sort(points, new ByMagnitude()); Debug.Log(points[0].x + " " + points[1].x + " " + points[2].x);
        IComparer<int> none = null; Array.Sort(numbers, none); Debug.Log(string.Join(",", numbers));
    }

    public void TestNullComparer()
    {
        List<ComparedItem> items = Items();
        _order = null;
        Debug.Log("before");
        items.Sort(_order);
        Debug.Log("never");
    }

    public void TestOrderBy()
    {
        string[] names = { "ccc", "a", "bb", "aa", "b", "abc" };
        IComparer<string> length = new ByLength();
        Debug.Log(string.Join(",", names.OrderBy(n => n, length)));
        Debug.Log(string.Join(",", names.OrderByDescending(n => n, length).ThenBy(n => n[0])));
        Debug.Log(string.Join(",", names.OrderBy(n => n.Length).ThenByDescending(n => (int)n[0], _digits[0])));
        Debug.Log(string.Join(",", Items().OrderBy(i => i, new ByLevelDown()).Select(i => i.Name)));
    }

    public void TestCall()
    {
        Debug.Log(_order.Compare(new ComparedItem("a", 1), new ComparedItem("b", 2)) + " " + _digits[1].Compare(8, 14) + " " + Largest(Items(), _order));
        object boxed = _order; Debug.Log((boxed is IComparer<ComparedItem>) + " " + (boxed is ByLevel) + " " + (boxed is ByLevelDown));
    }

    private T Largest<T>(List<T> items, IComparer<T> order)
    {
        T best = items[0];
        foreach (T item in items) if (order.Compare(item, best) > 0) best = item;
        return best;
    }
}

public class Lookups : BetterUdonBehaviour
{
    private ILookup<int, string> _byLength;
    private struct Key { public int A; public Key(int a) { A = a; } }

    public void TestLookup()
    {
        List<string> names = new List<string> { "bob", "al", "eve", "jo", "anna", null };
        _byLength = names.ToLookup(n => n == null ? 0 : n.Length);
        names.Add("max");
        Debug.Log(_byLength.Count + " " + _byLength.Contains(3) + " " + _byLength.Contains(7));
        Debug.Log(string.Join(",", _byLength[3]) + " " + _byLength[2].Count() + " " + _byLength[9].Count() + " " + _byLength[4].First() + " " + (_byLength[0].First() == null));
        foreach (IGrouping<int, string> group in _byLength) Debug.Log(group.Key + ": " + string.Join(",", group));
        foreach (string name in _byLength[2]) Debug.Log(name);
        Debug.Log(string.Join(",", _byLength.Where(g => g.Count() > 1).OrderByDescending(g => g.Key).SelectMany(g => g)));
    }

    public void TestLookupKeys()
    {
        var byLetter = new[] { "apple", "bean", "avocado" }.ToLookup(n => n[0], n => n.ToUpper());
        Debug.Log(string.Join(",", byLetter['a']) + " " + byLetter['b'].Single() + " " + byLetter['c'].Any());
        var byText = new[] { 1, 2, 3 }.ToLookup(i => i == 2 ? null : "odd");
        Debug.Log(byText[null].Sum() + " " + byText["odd"].Sum() + " " + byText.Contains(null));
        var byKey = Enumerable.Range(0, 5).ToLookup(i => new Key(i % 2), i => i * 10);
        Debug.Log(byKey[new Key(1)].Sum() + " " + byKey.Count + " " + byKey.Contains(new Key(2)));
        var byPair = new[] { 1, 2, 3, 4 }.ToLookup(i => (i > 2, "x")); Debug.Log(byPair[(true, "x")].Sum() + " " + byPair.Sum(g => g.Key.Item1 ? 1 : 10));
    }
}

[ExpectCompileError("Comparers are not supported")]
public class SystemComparer : BetterUdonBehaviour { public void Run() { var all = new List<string>(); all.Sort(StringComparer.Ordinal); } }

[ExpectCompileError("'ToLookup' with a comparer is not supported")]
public class LookupComparer : BetterUdonBehaviour { public void Run() { Debug.Log(new[] { "a" }.ToLookup(x => x, StringComparer.Ordinal).Count); } }

[ExpectCompileError("'GroupBy' with a comparer is not supported")]
public class GroupByComparer : BetterUdonBehaviour { public void Run() { Debug.Log(new[] { "a" }.GroupBy(x => x, StringComparer.Ordinal).Count()); } }
