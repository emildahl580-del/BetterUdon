using System;
using System.Collections.Generic;
using System.Linq;
using BetterUdon;
using BetterUdon.Testing;
using UnityEngine;

public class RcNode
{
    public int value;
    public RcNode left, right;
    public List<RcNode> children = new List<RcNode>();

    public RcNode(int value) { this.value = value; }

    public RcNode(int depth, int value)
    {
        this.value = value;
        if (depth > 0) left = new RcNode(depth - 1, value * 2);
        if (depth > 1) right = new RcNode(depth - 2, value * 2 + 1);
    }

    public int Sum() => value + (left?.Sum() ?? 0) + (right?.Sum() ?? 0);
    public int Depth => 1 + Math.Max(left == null ? 0 : left.Depth, right == null ? 0 : right.Depth);

    public void Visit(Action<int> action)
    {
        left?.Visit(action);
        action(value);
        right?.Visit(action);
    }

    public int CountAll() => 1 + children.Sum(child => child.CountAll());
}

public class RcTree<T> where T : IComparable<T>
{
    private T _value;
    private bool _used;
    private RcTree<T> _less, _more;

    public void Add(T value)
    {
        if (!_used) { _value = value; _used = true; return; }
        if (value.CompareTo(_value) < 0) { if (_less == null) _less = new RcTree<T>(); _less.Add(value); }
        else { if (_more == null) _more = new RcTree<T>(); _more.Add(value); }
    }

    public void Fill(List<T> list)
    {
        if (!_used) return;
        _less?.Fill(list);
        list.Add(_value);
        _more?.Fill(list);
    }
}

public struct RcPoint
{
    public int x, y;
    public int Steps(int left) { if (left == 0) return x + y; x++; int rest = Steps(left - 1); return rest * 2 + x; }
    public static RcPoint operator *(RcPoint p, int n) => n == 0 ? new RcPoint() : new RcPoint { x = p.x, y = p.y } + p * (n - 1);
    public static RcPoint operator +(RcPoint a, RcPoint b) => new RcPoint { x = a.x + b.x, y = a.y + b.y };
}

public static class RcMath
{
    public static int Gcd(int a, int b) => b == 0 ? a : Gcd(b, a % b);
    public static bool IsEven(int n) => n == 0 || IsOdd(n - 1);
    public static bool IsOdd(int n) => n != 0 && IsEven(n - 1);

    public static int Ackermann(int m, int n) =>
        m == 0 ? n + 1 : n == 0 ? Ackermann(m - 1, 1) : Ackermann(m - 1, Ackermann(m, n - 1));

    public static int CountDown<T>(T value, int n, List<T> found)
    {
        found.Add(value);
        return n == 0 ? 0 : 1 + CountDown(value, n - 1, found);
    }

    public static int Digits(this int n) => n < 10 ? 1 : 1 + (n / 10).Digits();
}

public class RecursionPlain : BetterUdonBehaviour
{
    private string _text;
    public int entered;

    private int Fibonacci(int n) => n < 2 ? n : Fibonacci(n - 1) + Fibonacci(n - 2);

    public void TestSelf() => Debug.Log(Fibonacci(12) + " " + Fibonacci(5));
    public void TestMutual() => Debug.Log(RcMath.IsEven(9) + " " + RcMath.IsOdd(7) + " " + RcMath.IsEven(4));
    public void TestStatic() => Debug.Log(RcMath.Gcd(84, 36) + " " + RcMath.Ackermann(2, 3) + " " + 12345.Digits());

    public void TestGeneric()
    {
        List<string> words = new List<string>();
        List<float> numbers = new List<float>();
        Debug.Log(RcMath.CountDown("a", 3, words) + RcMath.CountDown(1.5f, 2, numbers));
        Debug.Log(string.Join(",", words) + " " + string.Join(",", numbers));
    }

    public void TestEntryPoint()
    {
        entered++;
        if (entered < 4) TestEntryPoint();
        Debug.Log(entered + " " + _text);
        _text += "x";
    }

    private void Hanoi(int n, string from, string to, string over)
    {
        if (n == 0) return;
        Hanoi(n - 1, from, over, to);
        _text += from + to + " ";
        Hanoi(n - 1, over, to, from);
    }

    public void TestHanoi() { _text = ""; Hanoi(3, "A", "C", "B"); Debug.Log(_text); }

    private bool Split(int value, out int half, ref int calls)
    {
        calls++;
        if (value < 2) { half = value; return true; }
        bool done = Split(value / 2, out int inner, ref calls);
        half = inner + value;
        return done && value % 2 == 0;
    }

    public void TestReferences()
    {
        int calls = 0;
        bool done = Split(20, out int half, ref calls);
        Debug.Log(done + " " + half + " " + calls);
    }

    private int this[int n] => n == 0 ? 1 : n * this[n - 1];
    private int Halving { get => entered == 0 ? 0 : 1 + Next(); }
    private int Next() { entered /= 2; return Halving; }

    public void TestProperties() { entered = 40; Debug.Log(this[5] + " " + Halving); }

    private void Permute(int[] items, int k, List<string> found)
    {
        if (k == items.Length) { found.Add(string.Join("", items)); return; }
        for (int i = k; i < items.Length; i++)
        {
            (items[k], items[i]) = (items[i], items[k]);
            Permute(items, k + 1, found);
            (items[k], items[i]) = (items[i], items[k]);
        }
    }

    public void TestInLoop()
    {
        List<string> found = new List<string>();
        Permute(new[] { 1, 2, 3 }, 0, found);
        Debug.Log(string.Join(" ", found));
    }

    private void QuickSort(int[] a, int low, int high)
    {
        if (low >= high) return;
        int pivot = a[(low + high) / 2], i = low, j = high;
        while (i <= j)
        {
            while (a[i] < pivot) i++;
            while (a[j] > pivot) j--;
            if (i <= j) { int t = a[i]; a[i++] = a[j]; a[j--] = t; }
        }
        QuickSort(a, low, j);
        QuickSort(a, i, high);
    }

    public void TestQuickSort()
    {
        int[] a = { 5, 2, 9, 1, 5, 6, -3, 8 };
        QuickSort(a, 0, a.Length - 1);
        Debug.Log(string.Join(",", a));
    }
}

public class RecursionOnObjects : BetterUdonBehaviour
{
    public void TestTree()
    {
        RcNode root = new RcNode(4, 1);
        string text = "";
        root.Visit(value => text += value + ",");
        Debug.Log(root.Sum() + " " + root.Depth + " " + text);
    }

    public void TestLinq()
    {
        RcNode root = new RcNode(1);
        root.children.Add(new RcNode(2));
        root.children.Add(new RcNode(3));
        root.children[1].children.Add(new RcNode(4));
        Debug.Log(root.CountAll());
    }

    public void TestGenericTree()
    {
        RcTree<int> numbers = new RcTree<int>();
        foreach (int n in new[] { 5, 1, 8, 3, 9 }) numbers.Add(n);
        RcTree<string> words = new RcTree<string>();
        foreach (string word in new[] { "pear", "apple", "fig" }) words.Add(word);
        List<int> sorted = new List<int>();
        List<string> sortedWords = new List<string>();
        numbers.Fill(sorted);
        words.Fill(sortedWords);
        Debug.Log(string.Join(",", sorted) + " " + string.Join(",", sortedWords));
    }

    public void TestStruct()
    {
        RcPoint point = new RcPoint { x = 1, y = 2 };
        int steps = point.Steps(3);
        RcPoint times = point * 3;
        Debug.Log(steps + " " + point.x + " " + times.x + " " + times.y);
    }
}

public class RecursionLocal : BetterUdonBehaviour
{
    public int offset = 10;

    public void TestLocalFunction()
    {
        int Factorial(int n) => n < 2 ? 1 : n * Factorial(n - 1);
        Debug.Log(Factorial(6));
    }

    public void TestCaptured()
    {
        int calls = 0;
        string path = "";
        int limit = 3;

        void Walk(int depth, string name)
        {
            calls++;
            path += name + (depth + offset) + " ";
            if (depth == limit) return;
            Walk(depth + 1, "l");
            limit--;
            if (depth < limit) Walk(depth + 1, "r");
        }

        Walk(0, "root");
        Debug.Log(calls + " " + limit + " " + path);
    }

    public void TestCapturedByLambdaToo()
    {
        int total = 0;
        Action<int> add = n => total += n;

        void Down(int n)
        {
            if (n == 0) return;
            add(n);
            total *= 2;
            Down(n - 1);
        }

        Down(4);
        Debug.Log(total);
    }

    public void TestMutualLocal()
    {
        string text = "";
        void Ping(int n) { text += "i" + n; if (n > 0) Pong(n - 1); }
        void Pong(int n) { text += "o" + n; if (n > 0) Ping(n - 1); }
        Ping(4);
        Pong(1);
        Debug.Log(text);
    }

    public void TestFloodFill()
    {
        bool[,] wall = new bool[4, 4];
        wall[1, 0] = wall[1, 1] = wall[1, 2] = true;
        bool[,] seen = new bool[4, 4];

        int Fill(int x, int y)
        {
            if (x < 0 || y < 0 || x > 3 || y > 3 || wall[x, y] || seen[x, y]) return 0;
            seen[x, y] = true;
            return 1 + Fill(x + 1, y) + Fill(x - 1, y) + Fill(x, y + 1) + Fill(x, y - 1);
        }

        Debug.Log(Fill(0, 0) + " " + Fill(3, 3));
    }

    private string Describe<T>(T value, int times)
    {
        string Repeat(int n) => n == 0 ? "" : value + "-" + Repeat(n - 1);
        return Repeat(times);
    }

    public void TestLocalInGeneric() => Debug.Log(Describe(7, 2) + Describe("s", 3));
}

public class RecursionFar : BetterUdonBehaviour
{
    public RecursionFar next;
    public int weight;

    public int Total() => weight + (next == null ? 0 : next.Total());
    public int CountTo(int n) => n <= 0 ? weight : 1 + CountTo(n - 2);
    public int Longest { get { return next == null ? weight : Math.Max(weight, next.Longest); } }
}

public class RecursionAcross : BetterUdonBehaviour
{
    [Use(typeof(RecursionFar))] public RecursionFar first;
    [Use(typeof(RecursionFar))] public RecursionFar second;

    public void TestOther()
    {
        first.weight = 3;
        second.weight = 8;
        first.next = second;
        Debug.Log(first.Total() + " " + second.Total() + " " + first.CountTo(5) + " " + first.Longest);
    }
}

public class RecursionInEvents : BetterUdonBehaviour
{
    private string _log = "";

    public void OnPlayerRespawn(VRC.SDKBase.VRCPlayerApi player)
    {
        _log += "r";
        if (_log.Length < 4) OnPlayerRespawn(player);
    }

    public void TestEventWithArgument() { OnPlayerRespawn(null); Debug.Log(_log); }
}

public abstract class RcShape
{
    public virtual int Cost(int depth) => depth <= 0 ? 1 : 2 + Cost(depth - 1);
    public int Twice(int depth) => depth <= 0 ? 0 : Cost(depth) + Twice(depth - 1);
}
public class RcBox : RcShape { public override int Cost(int depth) => depth > 2 ? base.Cost(depth) : 10; }
public class RcDot : RcShape { }

public class RecursionVirtual : BetterUdonBehaviour
{
    public void TestVirtual()
    {
        RcShape[] shapes = { new RcBox(), new RcDot() };
        foreach (RcShape shape in shapes)
            Debug.Log(shape.Cost(5) + " " + shape.Twice(4));
    }
}

public class ElementsOfTypeParameters : BetterUdonBehaviour
{
    private static T Mix<T>(Queue<T> queue, T value, Dictionary<T, List<T>> lists, HashSet<T> set)
    {
        queue.Enqueue(value);
        lists[value] = new List<T>();
        lists[value].Add(value);
        set.Add(value);
        lists.TryGetValue(value, out List<T> list);
        list.Insert(0, value);
        list.Capacity = 9;
        foreach (T key in lists.Keys) queue.Enqueue(key);
        return queue.Dequeue();
    }

    private static bool Less<T>(T a, T b) where T : IComparable<T> => a.CompareTo(b) < 0;
    private static bool Same<T>(T a, T b) where T : IEquatable<T> => a.Equals(b);

    public void TestCollections()
    {
        Queue<float> queue = new Queue<float>();
        Dictionary<float, List<float>> lists = new Dictionary<float, List<float>>();
        HashSet<float> set = new HashSet<float>();
        Debug.Log(Mix(queue, 2.5f, lists, set) + " " + queue.Peek() + " " + lists[2.5f][1] + " " + set.Contains(2.5f) + " " + lists[2.5f].Count);
    }

    public void TestConstraints() =>
        Debug.Log(Less("a", "b") + " " + Less(3, 2) + " " + Less(1.5, 2.5) + " " + Same("a", "a") + " " + Same(1, 2) + " " + Less(new DateTime(1), new DateTime(2)));
}

public class BehaviourIndexer : BetterUdonBehaviour
{
    public int[] cells = new int[4];
    [Use(typeof(BehaviourIndexer))] public BehaviourIndexer other;

    public int this[int i] { get => cells[i]; set => cells[i] = value * 2; }
    public string this[string name, int n] => name + n + cells[0];

    public void TestOwn() { this[1] = 4; this[1] += 1; this[2]++; Debug.Log(this[1] + " " + this[2] + " " + this["a", 3]); }
    public void TestOther() { other[1] = 4; other[1] += 1; Debug.Log(other[1] + " " + this[1] + " " + other["b", 1]); }
}
