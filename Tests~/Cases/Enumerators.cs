using System;
using System.Collections;
using System.Collections.Generic;
using BetterUdon;
using BetterUdon.Testing;
using UnityEngine;

// Methods with 'yield' that return an IEnumerator, used without a coroutine.

public class EnumeratorNode
{
    public string Name;
    public EnumeratorNode Left, Right;
    public EnumeratorNode(string name) { Name = name; }

    public IEnumerator<string> Walk()
    {
        if (Left != null)
        {
            IEnumerator<string> left = Left.Walk();
            while (left.MoveNext()) yield return left.Current;
        }

        yield return Name;

        if (Right != null)
        {
            IEnumerator<string> right = Right.Walk();
            while (right.MoveNext()) yield return right.Current;
        }
    }
}

public abstract class EnumeratorShape { public abstract IEnumerator<int> Sizes(); }
public class EnumeratorSquare : EnumeratorShape { public int Side = 3; public override IEnumerator<int> Sizes() { yield return Side; Side++; yield return Side; } }
public class EnumeratorCircle : EnumeratorShape { public override IEnumerator<int> Sizes() { yield return 7; } }

public struct EnumeratorPoint
{
    public int X, Y;
    public IEnumerator<int> Parts() { X += 100; yield return X; yield return Y; }
}

public class Enumerators : BetterUdonBehaviour
{
    private IEnumerator _stored;
    private int _total;

    private IEnumerator<int> Count(int from, int to)
    {
        for (int i = from; i < to; i++)
        {
            _total += i;
            yield return i;
        }
        Debug.Log("counted to " + to);
    }

    private IEnumerator Mixed(string name)
    {
        yield return 1;
        yield return name + "!";
        yield return null;
        yield return new Vector3(1, 2, 3);
    }

    private IEnumerator<T> Repeat<T>(T value, int times) { while (times-- > 0) yield return value; }

    private IEnumerator<int> Early(bool stop) { yield return 1; if (stop) yield break; yield return 2; }

    private IEnumerator<EnumeratorPoint> Points() { EnumeratorPoint p = new EnumeratorPoint(); for (int i = 0; i < 3; i++) { p.X += i; yield return p; } }

    private IEnumerator<int> Cleaned()
    {
        try { yield return 1; try { yield return 2; } finally { Debug.Log("inner"); } yield return 3; }
        finally { Debug.Log("outer " + _total); }
        yield return 4;
    }

    private int Slow(int value) { Debug.Log("slow " + value); return value; }

    public void TestTwoAtOnce()
    {
        IEnumerator<int> a = Count(0, 3), b = Count(10, 12);
        while (a.MoveNext()) { Debug.Log(a.Current); if (b.MoveNext()) Debug.Log(b.Current); }
        Debug.Log(b.MoveNext() + " " + b.MoveNext() + " " + a.MoveNext() + " " + _total);
    }

    public void TestStartsLater()
    {
        IEnumerator<int> e = Count(Slow(1), Slow(3));
        Debug.Log("created " + _total);
        Debug.Log(e.MoveNext() + " " + _total);
    }

    public void TestObjects()
    {
        _stored = Mixed("hey");
        while (_stored.MoveNext()) Debug.Log(_stored.Current ?? "nothing");
        _stored = null;
        Debug.Log(_stored == null);
    }

    public void TestGeneric()
    {
        IEnumerator<string> s = Repeat("x", 2); IEnumerator<float> f = Repeat(1.5f, 1);
        while (s.MoveNext()) Debug.Log(s.Current);
        while (f.MoveNext()) Debug.Log(f.Current * 2);
    }

    public void TestBreak()
    {
        for (int i = 0; i < 2; i++) { IEnumerator<int> e = Early(i == 0); int n = 0; while (e.MoveNext()) n += e.Current; Debug.Log(n); }
    }

    public void TestTree()
    {
        EnumeratorNode root = new EnumeratorNode("d") { Left = new EnumeratorNode("b") { Left = new EnumeratorNode("a"), Right = new EnumeratorNode("c") }, Right = new EnumeratorNode("e") };
        IEnumerator<string> walk = root.Walk();
        string all = "";
        while (walk.MoveNext()) all += walk.Current;
        Debug.Log(all);
    }

    public void TestVirtual()
    {
        EnumeratorShape[] shapes = { new EnumeratorSquare(), new EnumeratorCircle() };
        foreach (EnumeratorShape shape in shapes) { IEnumerator<int> sizes = shape.Sizes(); while (sizes.MoveNext()) Debug.Log(sizes.Current); }
    }

    public void TestStructs()
    {
        EnumeratorPoint point = new EnumeratorPoint { X = 1, Y = 2 };
        IEnumerator<int> parts = point.Parts();
        point.Y = 50;
        while (parts.MoveNext()) Debug.Log(parts.Current);
        Debug.Log(point.X);
        IEnumerator<EnumeratorPoint> points = Points();
        List<EnumeratorPoint> kept = new List<EnumeratorPoint>();
        while (points.MoveNext()) { EnumeratorPoint p = points.Current; p.X *= 10; kept.Add(points.Current); }
        foreach (EnumeratorPoint p in kept) Debug.Log(p.X);
    }

    public void TestDelegate()
    {
        Func<int, int, IEnumerator<int>> make = Count;
        IEnumerator<int> e = make(5, 7);
        while (e.MoveNext()) Debug.Log(e.Current);
    }

    public void TestLocalFunction()
    {
        int step = 2;
        List<Action> later = new List<Action>();
        IEnumerator<int> Steps(int n) { for (int i = 0; i < n; i++) { int mine = i * step; later.Add(() => Debug.Log("mine " + mine)); yield return mine; step++; } }
        IEnumerator<int> e = Steps(3);
        e.MoveNext(); Debug.Log(e.Current); step = 10; e.MoveNext(); Debug.Log(e.Current); e.MoveNext(); Debug.Log(e.Current); Debug.Log(e.MoveNext() + " " + step);
        foreach (Action action in later) action();
    }

    public void TestForeachInside()
    {
        IEnumerator<string> Pairs() { foreach (string a in new[] { "a", "b" }) foreach (int n in Inner(2)) yield return a + n; }
        IEnumerator<string> e = Pairs();
        while (e.MoveNext()) Debug.Log(e.Current);
    }

    private IEnumerable<int> Inner(int n) { for (int i = 0; i < n; i++) yield return i; }

    public void TestFinally()
    {
        IEnumerator<int> e = Cleaned();
        while (e.MoveNext()) Debug.Log(e.Current);
        e = Cleaned(); e.MoveNext(); e.MoveNext(); e.Dispose(); Debug.Log(e.MoveNext());
        // Not disposed before the first MoveNext: compilers disagree about what happens after that.
        e = Cleaned(); e.MoveNext(); e.Dispose(); e.Dispose(); Debug.Log(e.MoveNext());
    }

    public void TestExpressionAroundCall()
    {
        IEnumerator<int> e = Count(1, 9);
        int sum = 5 + (e.MoveNext() ? e.Current : 0) * (e.MoveNext() ? e.Current : 0) - (e.MoveNext() ? e.Current : 0);
        Debug.Log(sum);
    }

    public void TestTypes()
    {
        object o = Mixed("a"), n = 5, list = new List<string> { "class System.Collections.IEnumerator" };
        Debug.Log((o is IEnumerator) + " " + (n is IEnumerator));
        IEnumerator back = (IEnumerator)o;
        Debug.Log(back.MoveNext() + " " + back.Current + " " + (n is IEnumerator e ? "yes" : "no"));
    }
}

public class EnumeratorOwner : BetterUdonBehaviour
{
    public int Steps;
    public IEnumerator<int> Kept;
    public IEnumerator<int> Make(int n) { for (int i = 0; i < n; i++) { Steps++; yield return Steps * 10; } }
    public void Keep() { Kept = Make(3); }
}

public class EnumeratorsAcross : BetterUdonBehaviour
{
    public EnumeratorOwner owner;

    public void TestCreatedHere()
    {
        IEnumerator<int> e = owner.Make(2);
        while (e.MoveNext()) Debug.Log(e.Current + " " + owner.Steps);
    }

    public void TestCreatedThere()
    {
        owner.SendCustomEvent("Keep");
        IEnumerator<int> e = owner.Kept, mine = owner.Make(1);
        while (e.MoveNext()) { mine.MoveNext(); Debug.Log(e.Current + " " + mine.Current + " " + owner.Steps); }
    }
}

[ExpectCompileError("'Reset' does not work")]
public class EnumeratorReset : BetterUdonBehaviour { private IEnumerator Go() { yield return null; } public void TestIt() { Go().Reset(); } }

[ExpectCompileError("Whether a value is an 'IEnumerator<string>' is not known at runtime")]
public class EnumeratorItemType : BetterUdonBehaviour
{
    private IEnumerator<int> One() { yield return 1; }
    public void TestIt() { object o = One(); Debug.Log(o is IEnumerator<string>); }
}
