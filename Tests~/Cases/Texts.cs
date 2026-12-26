using System;
using System.Collections.Generic;
using BetterUdon;
using UnityEngine;

public struct TextPlain { public int A; }
public struct TextOwn { public int A; public override string ToString() => "own" + A; }
public class TextOuter<T> { public class Inner { } }

public class Texts : BetterUdonBehaviour
{
    private KeyValuePair<string, int> _pair = new KeyValuePair<string, int>("field", 1);

    public void TestStructs()
    {
        Debug.Log(new TextPlain());
        Debug.Log(new TextOwn { A = 1 });
        Debug.Log("" + new TextOwn() + new TextPlain());
        Debug.Log($"{new TextOwn()} {new TextPlain()} {new TextOwn().ToString()}{new TextPlain().ToString()}");
        TextOwn? maybe = null;
        Debug.Log("[" + maybe + "]");
        maybe = new TextOwn { A = 2 };
        Debug.Log("[" + maybe + "]");
    }

    public void TestTuples()
    {
        var tuple = (1, "a", (2, true));
        Debug.Log(tuple);
        Debug.Log(tuple.ToString() + $"{tuple}");
        (int?, string) empty = (null, null);
        Debug.Log(empty);
        (TextOwn, List<int>) nested = (new TextOwn(), new List<int>());
        Debug.Log(nested);
    }

    public void TestCollections()
    {
        Debug.Log(new List<int>());
        Debug.Log("" + new Dictionary<string, TextOwn>() + new Queue<int>() + new HashSet<string>());
        Debug.Log(new int[2]);
        Debug.Log(new int[2][]);
        Debug.Log("" + new TextOwn[1] + new Texts[1] + new Transform[1]);
        List<int> none = null;
        Debug.Log("x" + none);
        Debug.Log(new TextOuter<int>.Inner());
        Action action = TestTuples;
        Debug.Log(action);
    }

    public void TestJoin()
    {
        List<int> numbers = new List<int> { 1, 2, 3 };
        Debug.Log(string.Join(", ", numbers));
        Debug.Log(string.Join("-", new[] { 1.5f, 2 }));
        Debug.Log(string.Join("", new[] { new TextOwn(), new TextOwn { A = 1 } }));
        Debug.Log(string.Join("/", new Dictionary<string, int> { ["a"] = 1, ["b"] = 2 }.Keys));
        Debug.Log(string.Join("/", new string[] { "a", null, "b" }) + string.Join(",", new List<string>()));
        Debug.Log(string.Join(",", 1, "a", new TextOwn()));
        Debug.Log(string.Format("{0} {1}", new TextOwn(), (1, 2)) + string.Concat(new TextOwn(), 1));
    }

    public void TestPairs()
    {
        Dictionary<string, int> ages = new Dictionary<string, int> { ["a"] = 1, ["b"] = 2 };
        List<KeyValuePair<string, int>> list = new List<KeyValuePair<string, int>>();
        Action print = null;

        foreach (KeyValuePair<string, int> pair in ages)
        {
            Debug.Log(pair);
            list.Add(pair);
            print += () => Debug.Log(pair.Key + pair.Value);
            Describe(pair);
        }

        print();
        list.Sort((x, y) => y.Value.CompareTo(x.Value));
        Debug.Log(list[0].Key + list[1].Value);
        var (key, value) = list[1];
        Debug.Log(key + value + _pair.Key + _pair);
        _pair = list[0];
        Debug.Log(_pair is { Key: "b", Value: > 1 });
        KeyValuePair<string, int> none = default;
        Debug.Log(none.Value + "" + (none.Key == null));
    }

    private void Describe(KeyValuePair<string, int> pair) => Debug.Log($"{pair.Key}={pair.Value}");
}
