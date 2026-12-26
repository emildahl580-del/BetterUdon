using System;
using System.Collections.Generic;
using System.Linq;
using BetterUdon;
using BetterUdon.Testing;
using UnityEngine;

public enum LinqKind { Sword, Bow, Potion }
public class LinqItem
{
    public string Name; public int Price; public LinqKind Kind; public bool Used; public int[] Sizes = new int[0]; public float? Weight;
    public LinqItem(string name, int price, LinqKind kind) { Name = name; Price = price; Kind = kind; }
    public override string ToString() => Name;
}
public struct LinqPoint { public int X, Y; public LinqPoint(int x, int y) { X = x; Y = y; } }

public class LinqFilters : BetterUdonBehaviour
{
    private int[] _numbers = { 5, 3, 8, 1, 9, 2, 3 };
    private int _limit = 3;

    private static void Print<T>(string name, List<T> items) => Debug.Log(name + ": " + string.Join(",", items));
    private bool IsBig(int value) => value > _limit;
    private int Log(int value) { Debug.Log("see " + value); return value; }

    public void TestWhereAndSelect()
    {
        Print("where", _numbers.Where(x => x > _limit).ToList());
        Print("index", _numbers.Where((x, i) => i % 2 == 0).Select((x, i) => x * 10 + i).ToList());
        Print("group", _numbers.Where(IsBig).ToList());
        Print("float", _numbers.Select(x => x / 2f).ToList());
        Print("block", _numbers.Select(x => { if (x > 4) return "big"; return "small" + x; }).ToList());
        Func<int, bool> isOdd = x => x % 2 == 1;
        Print("delegate", _numbers.Where(isOdd).ToList());
        Print("static", Enumerable.Where(_numbers, x => x < 3).ToList());
        Debug.Log(_numbers.Select(x => (x, x * x)).ToArray()[1].Item2);
    }

    public void TestOrderOfEvaluation()
    {
        foreach (int x in _numbers.Where(x => Log(x) > 3).Select(x => Log(x * 100)).Take(2))
            Debug.Log("body " + x);
        Debug.Log(_numbers.Any(x => Log(x) == 8));
        Debug.Log(_numbers.First(x => Log(x) < 4));
        Debug.Log(_numbers.All(x => Log(x) > 4));
    }

    public void TestTakeAndSkip()
    {
        Print("take", _numbers.Take(3).ToList());
        Print("none", _numbers.Take(0).ToList());
        Print("negative", _numbers.Take(-1).Concat(_numbers.Skip(-1)).ToList());
        Print("many", _numbers.Take(100).ToList());
        Print("skip", _numbers.Skip(4).ToList());
        Print("page", _numbers.Skip(2).Take(2).ToList());
        Print("while", _numbers.TakeWhile(x => x != 1).ToList());
        Print("skipwhile", _numbers.SkipWhile(x => x != 1).ToList());
        Print("last", _numbers.TakeLast(2).ToList());
        Print("skiplast", _numbers.SkipLast(5).ToList());
        Print("all", _numbers.TakeLast(100).ToList());
        Print("reverse", _numbers.Reverse().ToList());
    }

    public void TestSets()
    {
        int[] other = { 3, 9, 3, 7 };
        Print("distinct", _numbers.Distinct().ToList());
        Print("union", _numbers.Union(other).ToList());
        Print("intersect", _numbers.Intersect(other).ToList());
        Print("except", _numbers.Except(other).ToList());
        Print("concat", _numbers.Concat(other).Where(x => x > 5).ToList());
        Print("append", _numbers.Append(7).Prepend(0).ToList());
        Print("empty", _numbers.Where(x => x > 100).DefaultIfEmpty(-1).ToList());
        Print("full", _numbers.DefaultIfEmpty().ToList());
        Print("zip", _numbers.Zip(other, (a, b) => a * b).ToList());
        Debug.Log(new[] { "a", "b", "a" }.Distinct().Count());
    }

    public void TestLoopsInLoops()
    {
        foreach (int x in _numbers.Concat(new[] { 100, 200 }))
        {
            if (x == 3) continue;
            if (x == 200) break;
            foreach (int y in _numbers.Where(n => n == x - 1))
                Debug.Log(x + " after " + y);
        }

        foreach (int x in _numbers.Where(x => x > 3))
        {
            if (x == 8) return;
            Debug.Log(x);
        }
    }

    public void TestVariables()
    {
        List<int> list = new List<int> { 1, 2, 3 };
        int minimum = 1;
        var big = list.Where(x => x > minimum);
        Debug.Log(big.Count());
        list.Add(4);
        Debug.Log(big.Count());
        minimum = 3;
        Debug.Log(big.Sum());
        IEnumerable<int> twice = big.Select(x => x * 2);
        foreach (int x in twice) Debug.Log(x);
        list = new List<int>();
        Debug.Log(big.Count() + " " + list.Count);
    }

    public void TestCollections()
    {
        Dictionary<string, int> ages = new Dictionary<string, int> { ["Bob"] = 5, ["Ann"] = 7, ["Cat"] = 2 };
        Print("pairs", ages.OrderBy(pair => pair.Value).Select(pair => pair.Key + pair.Value).ToList());
        Print("keys", ages.Keys.Where(name => name != "Bob").ToList());
        Print("values", ages.Values.OrderByDescending(age => age).ToList());
        Debug.Log(ages.First(pair => pair.Value > 5).Key + ages.Max(pair => pair.Value) + ages.Any(pair => pair.Key == "Cat"));
        Stack<int> stack = new Stack<int>();
        stack.Push(1); stack.Push(2);
        Print("stack", stack.Select(x => x + 1).ToList());
        Print("queue", new Queue<int>(_numbers).Skip(5).ToList());
        Print("set", new HashSet<int>(_numbers).Select(x => x).ToList());
        Print("text", "hello".Where(c => c != 'l').ToList());
        Print("range", Enumerable.Range(3, 4).Concat(Enumerable.Repeat(1, 2)).Concat(Enumerable.Empty<int>()).ToList());
        Dictionary<string, int> doubled = ages.Where(pair => pair.Value > 2).ToDictionary(pair => pair.Key, pair => pair.Value * 2);
        Debug.Log(doubled.Count + " " + doubled["Ann"]);
        Dictionary<int, string> byLength = new[] { "a", "bb" }.ToDictionary(text => text.Length);
        Debug.Log(byLength[2]);
        Debug.Log(_numbers.ToHashSet().Count);
        List<int> added = new List<int>(_numbers.Where(x => x > 8));
        added.AddRange(_numbers.Where(x => x < 3));
        Debug.Log(string.Join("-", added) + string.Join("-", _numbers.Select(x => x + 1)));
        List<int> missing = null;
        Debug.Log((missing?.Where(x => x > 1).Count() == null) + " " + added?.Where(x => x > 1).Count());
    }
}

public class LinqObjects : BetterUdonBehaviour
{
    private List<LinqItem> _items = new List<LinqItem>
    {
        new LinqItem("axe", 30, LinqKind.Sword) { Sizes = new[] { 1, 2 }, Weight = 2.5f }, new LinqItem("longbow", 50, LinqKind.Bow) { Sizes = new[] { 3 } },
        new LinqItem("water", 5, LinqKind.Potion) { Used = true, Weight = 1 }, new LinqItem("blade", 50, LinqKind.Sword), new LinqItem("elixir", 5, LinqKind.Potion),
    };

    private IEnumerable<LinqItem> Unused => _items.Where(item => !item.Used);
    private IEnumerable<LinqItem> CheaperThan(int price) { return _items.Where(item => item.Price < price); }
    private static void Print<T>(string name, List<T> items) => Debug.Log(name + ": " + string.Join(",", items));

    public void TestOrder()
    {
        Print("price", _items.OrderBy(item => item.Price).ToList());
        Print("price down", _items.OrderByDescending(item => item.Price).ToList());
        Print("then", _items.OrderBy(item => item.Price).ThenByDescending(item => item.Name).ThenBy(item => item.Used).ToList());
        Print("enum", _items.OrderBy(item => item.Kind).ThenBy(item => item.Name.Length).ToList());
        Print("bool", _items.OrderBy(item => item.Used).ToList());
        Print("tuple", _items.OrderBy(item => (item.Price, item.Name)).ToList());
        Print("nullable", _items.OrderBy(item => item.Weight).ToList());
        Debug.Log(_items.OrderBy(item => item.Name).First() + " " + _items.OrderBy(item => item.Name).Last());
        Print("reused", _items.OrderBy(item => item.Name).Where(item => item.Price > 5).Select(item => item.Name.ToUpper()).ToList());
    }

    public void TestResults()
    {
        Debug.Log(_items.Sum(item => item.Price) + " " + _items.Average(item => item.Price) + " " + _items.Min(item => item.Price) + " " + _items.Max(item => item.Name));
        Debug.Log(_items.Sum(item => item.Weight) + " " + _items.Average(item => item.Weight) + " " + _items.Max(item => item.Weight) + _items.Min(item => item.Weight));
        Debug.Log(_items.Where(item => item.Price > 1000).Sum(item => item.Weight) + "" + (_items.Where(item => item.Price > 1000).Max(item => item.Weight) == null));
        Debug.Log(_items.FirstOrDefault(item => item.Price > 1000) == null);
        Debug.Log(_items.Single(item => item.Price == 30) + " " + _items.Last(item => item.Price == 5) + " " + _items.ElementAt(1) + _items.LastOrDefault());
        Debug.Log((_items.ElementAtOrDefault(9) == null) + " " + (_items.SingleOrDefault(item => item.Name == "") == null));
        Debug.Log(_items.Count(item => item.Used) + " " + _items.LongCount() + " " + _items.Contains(_items[2]) + _items.Select(item => item.Kind).Contains(LinqKind.Bow));
        Debug.Log(_items.Aggregate("", (text, item) => text + item.Name[0]) + new[] { 2, 3, 4 }.Aggregate((a, b) => a * b) + new[] { 1, 2 }.Aggregate(10, (a, b) => a - b, a => "=" + a));
        Debug.Log(new[] { 1.5f, 2.25f }.Sum() + " " + new[] { 1.5f, 2.5f }.Average() + " " + new[] { 3L, 4L }.Average() + " " + new[] { 1.5, 2 }.Max());
        Debug.Log(new[] { 1, 2 }.SequenceEqual(new List<int> { 1, 2 }) + " " + new[] { 1, 2 }.SequenceEqual(new[] { 1 }) + new[] { 1 }.SequenceEqual(new[] { 1, 2 }));
        Debug.Log(new LinqPoint[] { new LinqPoint(1, 2), new LinqPoint(3, 4) }.Select(p => p.X + p.Y).Sum());
        Debug.Log(new[] { new LinqPoint(1, 2), new LinqPoint(1, 2) }.Distinct().Count());
    }

    public void TestGroups()
    {
        foreach (var group in _items.GroupBy(item => item.Kind))
        {
            Debug.Log(group.Key + " " + group.Count() + " " + group.Sum(item => item.Price));
            foreach (LinqItem item in group) Debug.Log(" " + item);
        }

        foreach (IGrouping<int, string> group in _items.GroupBy(item => item.Price, item => item.Name).OrderBy(group => group.Key))
            Debug.Log(group.Key + ":" + string.Join("+", group));

        Print("results", _items.GroupBy(item => item.Used, (used, items) => used + "=" + items.Count()).ToList());
        Print("results 2", _items.GroupBy(item => item.Used, item => item.Name, (used, names) => used + "=" + names.First()).ToList());
        Dictionary<LinqKind, int> counts = _items.GroupBy(item => item.Kind).ToDictionary(group => group.Key, group => group.Count());
        Debug.Log(counts[LinqKind.Potion]);
        Debug.Log(_items.GroupBy(item => item.Kind).OrderByDescending(group => group.Sum(item => item.Price)).First().Key);
    }

    public void TestSeveral()
    {
        Print("many", _items.SelectMany(item => item.Sizes).ToList());
        Print("many query", _items.SelectMany(item => item.Sizes.Where(size => size != 2).Select(size => item.Name + size)).ToList());
        Print("many pairs", _items.SelectMany(item => item.Sizes, (item, size) => item.Name + size).ToList());
        Print("many index", _items.SelectMany((item, i) => new List<int> { i, i }).ToList());
        var prices = new[] { (kind: LinqKind.Bow, tax: 2), (kind: LinqKind.Sword, tax: 3), (kind: LinqKind.Bow, tax: 4) };
        Print("join", _items.Join(prices, item => item.Kind, price => price.kind, (item, price) => item.Name + price.tax).ToList());
        Print("group join", _items.GroupJoin(prices, item => item.Kind, price => price.kind, (item, found) => item.Name + found.Count()).ToList());
    }

    public void TestMethods()
    {
        foreach (LinqItem item in Unused) Debug.Log(item);
        foreach (LinqItem item in CheaperThan(40).Where(item => item.Kind != LinqKind.Potion)) Debug.Log("cheap " + item);
        Debug.Log(CheaperThan(6).Count() + this.Unused.Count());
        LinqItem first = _items[0];
        int total = 0;
        foreach (LinqItem a in CheaperThan(31))
            foreach (LinqItem b in CheaperThan(6))
                total += a.Price * b.Price;
        Debug.Log(total + first.Name);
    }

    public void TestSyntax()
    {
        var names = from item in _items where item.Price > 5 orderby item.Price descending, item.Name select item.Name + "!";
        foreach (string name in names) Debug.Log(name);
        Print("let", (from item in _items let size = item.Sizes.Length where size > 0 select (item.Name, size)).ToList());
        Print("from", (from item in _items from size in item.Sizes orderby size descending select item.Name + size).ToList());
        foreach (var g in from item in _items group item.Name by item.Kind) Debug.Log(g.Key + string.Join("/", g));
        Print("into", (from item in _items group item by item.Price into g where g.Count() > 1 orderby g.Key select g.Key + "x" + g.Count()).ToList());
        var kinds = new[] { (kind: LinqKind.Bow, text: "ranged"), (kind: LinqKind.Sword, text: "melee") };
        Print("join", (from item in _items join kind in kinds on item.Kind equals kind.kind select item.Name + kind.text).ToList());
        Print("join into", (from kind in kinds join item in _items on kind.kind equals item.Kind into found select kind.text + found.Count()).ToList());
        Debug.Log((from Transform child in transform select child.name).Count());
    }
}

public class LinqFailures : BetterUdonBehaviour
{
    private int[] _none = new int[0];
    private int[] _two = { 1, 1 };
    public void TestFirst() { Debug.Log("a"); Debug.Log(_none.First()); Debug.Log("b"); }
    public void TestFirstWhere() { Debug.Log(_two.First(x => x > 1)); }
    public void TestSingle() { Debug.Log(_two.Single()); }
    public void TestSingleWhere() { Debug.Log(_two.SingleOrDefault(x => x == 1)); }
    public void TestMax() { Debug.Log(_none.Max()); }
    public void TestAverage() { Debug.Log(_none.Average()); }
    public void TestDictionary() { Debug.Log(_two.ToDictionary(x => x).Count); }
}

public class LinqCaptures : BetterUdonBehaviour
{
    private List<Action> _actions = new List<Action>();

    public void TestLambdaInside()
    {
        foreach (int x in new[] { 1, 2, 3 }.Where(x => x != 2)) _actions.Add(() => Debug.Log(x));
        List<Func<int>> functions = new[] { 1, 2 }.Select(x => (Func<int>)(() => x * 10)).ToList();
        foreach (Action action in _actions) action();
        foreach (Func<int> function in functions) Debug.Log(function());
        int total = 0;
        foreach (int x in new[] { 1, 2 }.Select(x => total += x)) Debug.Log(total);
        Action later = () => Debug.Log(new[] { 4, 5, 6 }.Count(x => x > total));
        total = 4;
        later();
    }

    private T Largest<T>(List<T> items, Func<T, int> rank) => items.OrderByDescending(rank).First();
    private List<TResult> Map<T, TResult>(IEnumerable<T> items, Func<T, TResult> convert) => items.Select(convert).ToList();

    public void TestGenerics()
    {
        Debug.Log(Largest(new List<string> { "a", "ccc", "bb" }, text => text.Length));
        Debug.Log(string.Join(",", Map(new[] { 1, 2 }, x => x + 0.5f)));
    }
}

[ExpectCompileError("is a query, which can only be used by")]
public class LinqStored : BetterUdonBehaviour
{
    private IEnumerable<int> _query;
    public void TestField() { _query = new[] { 1 }.Where(x => x > 0); }
}

[ExpectCompileError("is a query that is replaced later")]
public class LinqReplaced : BetterUdonBehaviour
{
    public void TestReplaced() { var query = new[] { 1 }.Where(x => x > 0); query = query.Where(x => x > 1); Debug.Log(query.Count()); }
}

[ExpectCompileError("is a query that is used in a lambda")]
public class LinqCaptured : BetterUdonBehaviour
{
    public void TestCaptured() { var query = new[] { 1 }.Where(x => x > 0); Action action = () => Debug.Log(query.Count()); action(); }
}
