using System.Collections.Generic;
using BetterUdon;
using UnityEngine;

// Shortcuts of the compiler that must not be visible: structs that are moved instead of copied, .NET functions instead of
// loops, and recursive calls that save only some values.

public class MovedStructs : BetterUdonBehaviour
{
    private struct Point
    {
        public int X, Y;
        public Point(int x, int y) { X = x; Y = y; }
        public int Sum => X + Y;
        public int Next => ++X;
        public int NextTwice => Next + Next;
        public Point Self => this;
    }

    private struct Line
    {
        public Point From, To;
        public string Name;
        public Line(Point from, Point to) { From = from; To = to; Name = "line"; }
        public Line(int size) { From.X = size; From.Y = size; To = From; To.X++; Name = "size"; }
        public Line(string name) : this(new Point(1, 1), new Point(2, 2)) { if (Name == "line") Name = name; }
    }

    private Point _field = new Point(1, 2);
    private readonly Point _fixed = new Point(3, 4);
    private readonly Point[] _points = { new Point(1, 1), new Point(2, 2) };

    public void TestInitializers()
    {
        Point a = _field;
        a.X = 10;
        Point b = a, c = b;
        b.Y = 20;
        c.X = 30;
        Point d = _points[0];
        d.X = 40;
        Debug.Log(Text(a) + Text(b) + Text(c) + Text(d) + Text(_field) + Text(_points[0]));
    }

    public void TestInitializerThatUsesItsVariable()
    {
        Point a = Shift(a.X = 5);
        Debug.Log(Text(a));
    }

    private static Point Shift(int x) => new Point(x + 1, x);

    public void TestAssignments()
    {
        Point a = new Point(1, 1), b, c;
        c = b = a;
        b.X = 2;
        c.X = 3;
        _points[0] = a;
        a.X = 4;
        _points[1] = _points[0];
        _points[0].Y = 5;
        _field = _points[1];
        _points[1].Y = 6;
        Debug.Log(Text(a) + Text(b) + Text(c) + Text(_field) + Text(_points[0]) + Text(_points[1]));
    }

    public void TestReturns()
    {
        Point a = Get();
        a.X = 50;
        Point b = Same(a);
        b.X = 60;
        Point c = a.Self;
        c.X = 70;
        Debug.Log(Text(a) + Text(b) + Text(c) + Text(_field));

        for (int i = 0; i < 3; i++)
        {
            _points[i % 2] = Same(new Point(i, i));
            _points[i % 2].Y += 10;
        }

        Debug.Log(Text(_points[0]) + Text(_points[1]));
    }

    private Point Get() => _field;

    private Point Same(Point point)
    {
        if (point.X > 55)
            return point;

        Point result = point;
        point.X = 0;
        return result;
    }

    public void TestGetters()
    {
        Point a = new Point(1, 2);
        Debug.Log(a.Sum + " " + a.Sum + " " + _points[1].Sum + " " + _fixed.Sum + " " + Get().Sum);
        Debug.Log(_fixed.Next + " " + _fixed.Next + " " + _fixed.NextTwice + " " + _fixed.X);
    }

    public void TestConstructors()
    {
        Line a = new Line(new Point(1, 2), new Point(3, 4));
        Line b = a;
        b.From.X = 9;
        Line c = new Line(5);
        Line d = c;
        d.To.Y = 8;
        Line e = new Line("named");
        Line f = new Line { Name = "empty" };
        Debug.Log(Text(a) + Text(b) + Text(c) + Text(d) + Text(e) + Text(f));
    }

    public void TestLists()
    {
        List<Point> list = new List<Point>();
        Point a = new Point(1, 1);

        for (int i = 0; i < 6; i++)
        {
            list.Add(a);
            a.X++;
        }

        list.Insert(1, a);
        a.Y = 7;
        list.RemoveAt(0);
        list.Add(list[0]);
        Point[] array = list.ToArray();
        array[0].X = 99;
        List<Point> part = list.GetRange(0, 2);
        list[1] = new Point(-1, -1);
        list.AddRange(list);
        list.InsertRange(2, array);

        string text = "";
        foreach (Point point in list)
            text += Text(point);
        foreach (Point point in part)
            text += Text(point);
        Debug.Log(text + Text(array[0]) + Text(array[1]) + list.Count);
    }

    private static string Text(Point point) => "(" + point.X + "," + point.Y + ")";
    private static string Text(Line line) => line.Name + Text(line.From) + Text(line.To);
}

public class NativeSearches : BetterUdonBehaviour
{
    private enum Kind : byte { None, Sword, Shield }
    private enum Large { Zero, One, Two }

    public void TestLists()
    {
        List<int> numbers = new List<int> { 5, 6, 7, 6 };
        numbers.RemoveAt(2);
        Debug.Log(numbers.IndexOf(6) + " " + numbers.IndexOf(7) + " " + numbers.Contains(5) + " " + numbers.LastIndexOf(6));
        numbers.Clear();
        Debug.Log(numbers.IndexOf(5) + " " + numbers.Contains(6));

        int five = 5;
        List<long> longs = new List<long> { 4, 5 };
        List<float> floats = new List<float> { 1f, five, float.NaN };
        List<double> doubles = new List<double> { 1.5, 5 };
        List<char> letters = new List<char> { 'a', 'b' };
        List<bool> flags = new List<bool> { true };
        List<string> names = new List<string> { "a", null, "c" };
        Debug.Log(longs.IndexOf(five) + " " + floats.IndexOf(five) + " " + doubles.IndexOf(five) + " " + letters.IndexOf('b') + " " +
                  flags.Contains(false) + " " + names.IndexOf(null) + " " + names.IndexOf("c") + " " + names.IndexOf("d"));
    }

    public void TestEnums()
    {
        Dictionary<Kind, int> counts = new Dictionary<Kind, int>();
        counts[Kind.Shield] = 2;
        counts[Kind.Sword] = 1;
        counts[Kind.Shield] += 5;
        List<Large> list = new List<Large> { Large.Two, Large.One };
        Debug.Log(counts[Kind.Shield] + " " + counts.ContainsKey(Kind.None) + " " + counts.Count + " " + list.IndexOf(Large.One) + " " +
                  list.Contains(Large.Zero));
    }

    public void TestDictionaryWithOtherKeys()
    {
        byte small = 3;
        Dictionary<long, string> names = new Dictionary<long, string> { { 3, "three" }, { 4, "four" } };
        names.Remove(4);
        Debug.Log(names[small] + " " + names.ContainsKey(4) + " " + names.ContainsKey(small));
        names.Add(4, "again");

        for (int i = 10; i < 30; i++)
            names[i] = "n" + i;

        Debug.Log(names[4] + names[29] + names.Count);
    }

    public void TestArrays()
    {
        string[] words = { "x", "y", "x" };
        int[] none = new int[0];
        Debug.Log(System.Array.IndexOf(words, "x") + " " + System.Array.IndexOf(words, "z") + " " + System.Array.IndexOf(none, 0));
    }

    public void TestShifts()
    {
        List<string> list = new List<string>();

        for (int i = 0; i < 9; i++)
            list.Insert(i / 2, i.ToString());

        list.InsertRange(3, new[] { "a", "b", "c" });
        list.InsertRange(list.Count, new List<string>());
        list.AddRange(list);
        list.RemoveRange(1, 4);
        list.RemoveRange(list.Count, 0);
        list.RemoveAt(list.Count - 1);
        Debug.Log(string.Join(",", list.ToArray()));

        Queue<int> queue = new Queue<int>();
        int sum = 0;

        for (int i = 0; i < 20; i++)
        {
            queue.Enqueue(i);
            queue.Enqueue(-i);
            sum = sum * 3 % 1000 + queue.Dequeue();
        }

        Debug.Log(sum + " " + queue.Count + " " + queue.Peek() + " " + queue.ToArray().Length);
    }
}

public class SavedInRecursion : BetterUdonBehaviour
{
    private string _log = "";

    public void TestValuesUsedLater()
    {
        Debug.Log(Walk(3, "r", new[] { 1, 2 }) + _log);
    }

    private int Walk(int depth, string path, int[] steps)
    {
        if (depth == 0)
        {
            _log += path + ";";
            return path.Length;
        }

        int total = 0, unused = depth * 2;
        string before = path + depth;

        for (int i = 0; i < steps.Length; i++)
        {
            int factor = steps[i] + depth;
            total += factor * Walk(depth - 1, before + (char)('a' + i), steps);
            total -= Walk(depth - 1, path, steps) % factor;

            if (total > 100000)
                break;
        }

        unused = total;
        return unused + before.Length;
    }

    public void TestMutual() => Debug.Log(IsEven(7) + " " + IsEven(10) + " " + Ackermann(2, 3));

    private bool IsEven(int n) => n == 0 || IsOdd(n - 1);

    private bool IsOdd(int n)
    {
        if (n == 0)
            return false;

        bool even = IsEven(n - 1);
        return n > 0 && even;
    }

    private int Ackermann(int m, int n) => m == 0 ? n + 1 : n == 0 ? Ackermann(m - 1, 1) : Ackermann(m - 1, Ackermann(m, n - 1));

    public void TestReferences()
    {
        int count = 0;
        Count(4, ref count, out int last);
        Debug.Log(count + " " + last);
    }

    private void Count(int depth, ref int count, out int last)
    {
        last = depth;

        if (depth == 0)
            return;

        int before = count;
        Count(depth - 1, ref count, out int inner);
        count += before + inner + 1;
        Count(depth - 1, ref count, out last);
        last += depth;
    }
}

public class BranchesAndCopies : BetterUdonBehaviour
{
    public int shared = 1;

    public void TestFieldChangedByAnotherEvent()
    {
        int before = shared;
        SendCustomEvent("Change");
        int after = shared;
        shared = before + after * 10;
        Debug.Log(before + " " + after + " " + shared);
    }

    public void Change() => shared += 5;

    public void TestSwap()
    {
        int a = shared, b = a + 1;

        for (int i = 0; i < 3; i++)
        {
            int old = a;
            a = b;
            b = old + i;
        }

        Debug.Log(a + " " + b + " " + shared++ + " " + ++shared + " " + shared);
    }

    public void TestNanComparisons()
    {
        float nan = shared * float.NaN;
        int count = 0;

        for (int i = 0; i < 4; i++)
        {
            if (nan < i)
                continue;
            count++;
            if (nan >= i)
                continue;
            count += 10;
            if (i == 2 || i > 2 && nan != nan)
                break;
        }

        Debug.Log(count);
    }

    public void TestConditions()
    {
        string text = "";

        for (int i = -2; i < 6; i++)
        {
            bool inside = i > 0 && i < 4;
            bool other = inside && i != 2 || i == 5;
            switch (i)
            {
                case -1: text += "m"; break;
                case 0: continue;
                case 3: text += "t"; goto case -1;
                default: text += other ? "o" : inside ? "i" : "d"; break;
            }
            if (!inside && !other)
                text += "-";
        }

        Debug.Log(text);
    }
}
