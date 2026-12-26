using System.Collections.Generic;
using System.Linq;
using BetterUdon;
using BetterUdon.Testing;
using UnityEngine;

public class LinqNode
{
    public int Value;
    public List<LinqNode> Children = new List<LinqNode>();
    [RecursiveMethod] public int Total() => Value + Children.Where(child => child.Value > 0).Select(child => child.Total()).Sum();

    [RecursiveMethod]
    public int Twice()
    {
        int total = Value;
        foreach (LinqNode child in Children.Concat(Children).OrderBy(child => child.Value)) total += child.Twice();
        return total;
    }
}

public struct LinqScaled { public int[] Items; public int Factor; public int Total() { int factor = Factor; return Items.Select(x => x * factor).Sum(); } }

public class LinqPlaces : BetterUdonBehaviour
{
    private Dictionary<string, List<int>> _lists = new Dictionary<string, List<int>>();

    public void TestRecursion()
    {
        LinqNode root = new LinqNode { Value = 1 };
        root.Children.Add(new LinqNode { Value = 2 });
        root.Children.Add(new LinqNode { Value = 3 });
        root.Children[0].Children.Add(new LinqNode { Value = 4 });
        Debug.Log(root.Total() + " " + root.Twice());
        Debug.Log(new LinqScaled { Items = new[] { 1, 2 }, Factor = 3 }.Total());
    }

    public void TestNestedCollections()
    {
        _lists["a"] = Enumerable.Range(1, 3).ToList();
        foreach (var (key, values) in _lists) Debug.Log(key + values.Sum());
        foreach (var (key, count) in _lists.Select(pair => (pair.Key, pair.Value.Count))) Debug.Log(key + count);
        Debug.Log(_lists.Values.SelectMany(list => list).Max() + _lists.SelectMany(pair => pair.Value.Select(value => pair.Key + value)).Last());
    }

    public void TestReuse()
    {
        var sorted = new[] { 3, 1, 2 }.OrderBy(x => x % 2);
        foreach (int x in sorted.ThenBy(x => -x)) Debug.Log(x);
        Debug.Log(sorted.Average() + " " + sorted.Select((x, i) => x * i).Sum() + sorted.Reverse().ToArray()[0]);
    }

    public void TestCasts()
    {
        int[,] grid = { { 1, 2 }, { 3, 4 } };
        object[] mixed = { 1, "a", 2f, 3 };
        Debug.Log(grid.Cast<int>().Sum() + mixed.OfType<int>().Sum() + mixed.OfType<string>().First());
    }

    public void TestVectors()
    {
        List<Vector3> points = new List<Vector3> { new Vector3(1, 0, 0), new Vector3(3, 0, 0) };
        Debug.Log(points.OrderBy(point => -point.x).First().x + points.Aggregate(new Vector3(0, 0, 0), (a, b) => a + b).x + points.Min(point => point.x));
    }
}

[ExpectCompileError("The LINQ method 'ToLookup' is not supported")]
public class LinqUnsupported : BetterUdonBehaviour
{
    public void TestLookup() { Debug.Log(new[] { 1 }.ToLookup(x => x).Count); }
}

public class LinqMethodGroups : BetterUdonBehaviour
{
    private static string Name(int value) => "n" + value;

    public void TestStaticMethods()
    {
        Debug.Log(string.Join(",", new[] { -1f, 2f }.Select(Mathf.Abs)));
        Debug.Log("a b".Any(char.IsWhiteSpace) + " " + string.Join(",", new[] { 1, 2 }.Select(Name)));
        new List<string> { "x", "y" }.ForEach(Debug.Log);
        System.Action<object> log = Debug.Log;
        log(5);
    }
}
