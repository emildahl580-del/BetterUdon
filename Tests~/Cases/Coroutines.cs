using System;
using System.Collections;
using System.Collections.Generic;
using BetterUdon;
using BetterUdon.Testing;
using UnityEngine;

public class Coroutines : BetterUdonBehaviour
{
    private int _start;
    private bool _open;
    private int _value;
    private Coroutine _running;

    private void Begin() { _start = Time.frameCount; }
    private void Say(string text) { Debug.Log((Time.frameCount - _start) + " " + text); }

    private IEnumerator Frames(string name, int count) { for (int i = 0; i < count; i++) { Say(name + i); yield return null; } Say(name + " end"); }
    private IEnumerator Empty() { yield break; }

    public void TestFrames() { Begin(); StartCoroutine(Frames("a", 3)); Say("after"); }

    public void TestSeveral() { Begin(); StartCoroutine(Frames("a", 3)); StartCoroutine(Frames("b", 1)); StartCoroutine(Frames("c", 4)); }

    private IEnumerator Seconds()
    {
        yield return new WaitForSeconds(0.25f); Say("quarter");
        yield return new WaitForSeconds(0f); Say("zero");
        yield return new WaitForSeconds(-1f); Say("negative");
        WaitForSeconds wait = new WaitForSeconds(0.125f);
        for (int i = 0; i < 3; i++) { yield return wait; Say("again " + i); }
        yield return new WaitForSecondsRealtime(0.0625f); Say("real");
        WaitForSecondsRealtime real = new WaitForSecondsRealtime(0.03125f);
        yield return real; Say("real 1"); yield return real; Say("real 2");
    }
    public void TestSeconds() { Begin(); StartCoroutine(Seconds()); }

    private IEnumerator After(float seconds, string name) { yield return new WaitForSeconds(seconds); Say(name); }
    public void TestTimesOutOfOrder()
    {
        Begin();
        StartCoroutine(After(0.5f, "half")); StartCoroutine(After(0.125f, "eighth")); StartCoroutine(After(0.25f, "quarter"));
        StartCoroutine(After(0.125f, "eighth again")); StartCoroutine(After(0f, "zero")); StartCoroutine(After(0.3f, "0.3"));
    }

    private IEnumerator Odd() { yield return 5; Say("number"); yield return "text"; Say("text"); yield return false; Say("bool"); yield return new int[2]; Say("array"); }
    public void TestOtherValues() { Begin(); StartCoroutine(Odd()); }

    private IEnumerator Opens() { yield return new WaitForSeconds(0.05f); _open = true; Say("opened"); yield return null; yield return null; _open = false; Say("closed"); }
    private IEnumerator Watches()
    {
        int limit = 1;
        yield return new WaitUntil(() => _open); Say("open");
        yield return new WaitWhile(() => _open); Say("shut");
        yield return new WaitUntil(() => limit == 1); Say("at once");
        yield return new WaitUntil(() => ++limit > 4); Say("limit " + limit);
    }
    public void TestConditions() { Begin(); StartCoroutine(Watches()); StartCoroutine(Opens()); }

    private IEnumerator Outer()
    {
        yield return StartCoroutine(Frames("x", 2)); Say("x done");
        yield return Frames("y", 2); Say("y done");
        yield return StartCoroutine(Empty()); Say("empty 1");
        yield return Empty(); Say("empty 2");
        Coroutine early = StartCoroutine(Frames("z", 1));
        yield return new WaitForSeconds(0.1f); yield return early; Say("finished before");
        Coroutine both = StartCoroutine(Frames("w", 3)); Say("between"); yield return both; Say("done");
    }
    public void TestNested() { Begin(); StartCoroutine(Outer()); }

    private IEnumerator Down(int n) { if (n > 0) { yield return Down(n - 1); yield return StartCoroutine(Down(n - 2)); } Say("n" + n); yield return null; }
    public void TestDeep() { Begin(); StartCoroutine(Down(4)); }

    private IEnumerator Stopper(Action stop, int frames) { for (int i = 0; i < frames; i++) yield return null; stop(); Say("stopped"); }
    public void TestStopHandle() { Begin(); _running = StartCoroutine(Frames("a", 9)); StartCoroutine(Frames("b", 4)); StartCoroutine(Stopper(() => StopCoroutine(_running), 2)); }
    public void TestStopEnumerator() { Begin(); IEnumerator code = Frames("a", 9); StartCoroutine(code); StartCoroutine(Stopper(() => StopCoroutine(code), 2)); }
    public void TestStopName() { Begin(); StartCoroutine(nameof(Forever)); StartCoroutine("Forever"); StartCoroutine(Frames("b", 4)); StartCoroutine(Stopper(() => StopCoroutine("Forever"), 2)); }
    private IEnumerator Forever() { while (true) { Say("forever"); yield return null; } }
    public void TestStopAll() { Begin(); StartCoroutine(Frames("a", 9)); StartCoroutine(After(0.5f, "never")); StartCoroutine(Stopper(() => StopAllCoroutines(), 2)); }
    public void TestStopAndStartAgain()
    {
        Begin();
        Coroutine first = StartCoroutine(Frames("a", 3)); StopCoroutine(first); StopCoroutine(first); StartCoroutine(Frames("b", 2));
        Coroutine timed = StartCoroutine(After(0.25f, "never")); StopCoroutine(timed); StartCoroutine(After(0.25f, "timed"));
        StopAllCoroutines(); StartCoroutine(Frames("c", 2)); StartCoroutine(After(0.125f, "d"));
    }

    private IEnumerator Holds(bool starts) { if (starts) yield return StartCoroutine(Frames("started", 4)); else yield return Frames("inner", 4); Say("never"); }
    public void TestStopOuter() { Begin(); _running = StartCoroutine(Holds(false)); StartCoroutine(Holds(true)); StartCoroutine(Stopper(() => StopCoroutine(_running), 2)); }
    public void TestStopOuterOfStarted() { Begin(); _running = StartCoroutine(Holds(true)); StartCoroutine(Stopper(() => StopCoroutine(_running), 2)); }

    private IEnumerator Every(string name, float seconds) { for (int i = 0; i < 6; i++) { yield return seconds < 0f ? null : new WaitForSeconds(seconds); Say(name + i); } }
    public void TestOrderInOneFrame() { Begin(); StartCoroutine(Every("a", -1f)); StartCoroutine(Every("b", 0f)); StartCoroutine(Every("c", 0.03125f)); StartCoroutine(Every("d", -1f)); StartCoroutine(Every("e", 0.015625f)); StartCoroutine(Every("f", 0.02f)); }

    private IEnumerator StopsItself() { Say("one"); yield return null; StopCoroutine(_running); Say("still in this part"); yield return null; Say("never"); }
    public void TestStopsItself() { Begin(); _running = StartCoroutine(StopsItself()); }

    private IEnumerator Named(int n) { Say("n" + n); yield return null; Say("n" + n * 2); }
    public void TestNamedWithValue() { Begin(); StartCoroutine("Named", 4); StartCoroutine(nameof(Named), _value); }

    private struct Point { public int X, Y; }
    private IEnumerator Keeps(int[] items, Point p, string name)
    {
        List<int> seen = new List<int>();
        foreach (int item in items) { p.X += item; seen.Add(p.X); yield return null; _value += item; }
        for (int i = 0; i < 2; i++) { int kept = i * 10; yield return new WaitForSeconds(0.02f); Say(name + kept + " " + p.X + " " + p.Y + " " + _value); }
        Say(string.Join(",", seen));
    }
    public void TestKeepsVariables() { Begin(); StartCoroutine(Keeps(new[] { 1, 2, 3 }, new Point { X = 1, Y = 2 }, "a")); StartCoroutine(Keeps(new[] { 40, 50 }, new Point { X = 5 }, "b")); }

    private int Work(int n) { StartCoroutine(Frames("w" + n, 1)); return n < 1 ? 0 : n + Work(n - 1); }
    public void TestInsideRecursion() { Begin(); int before = 7; int sum = Work(3); Say(before + " " + sum); }

    private IEnumerator Lambda(Action<int> done) { yield return null; done(5); yield return null; done(6); }
    public void TestCallback() { Begin(); int total = 1; StartCoroutine(Lambda(x => { total += x; Say("total " + total); })); total = 100; }

    private IEnumerator Fails() { yield return null; Say("before"); int[] none = null; if (_value == 0) throw new InvalidOperationException("on purpose"); Say("never " + none.Length); }

    private class Timer
    {
        public int Ticks;
        public IEnumerator Run(int n) { while (Ticks < n) { Ticks++; yield return null; } }
    }
    private IEnumerator UsesTimer() { Timer t = new Timer(); yield return t.Run(3); Say("ticks " + t.Ticks); }
    public void TestPlainClass() { Begin(); StartCoroutine(UsesTimer()); }

    private Action _kept;
    private IEnumerator Local() { int n = 0; IEnumerator Inner() { n++; yield return null; n += 10; } yield return Inner(); Say("n " + n); yield return StartCoroutine(Inner()); Say("n " + n); }
    public void TestLocalFunction() { Begin(); StartCoroutine(Local()); }

    public void TestNullArguments()
    {
        Begin();
        Coroutine nothing = null;
        Say("handle " + (nothing == null));
        StartCoroutine(Frames("a", 1));
        StopCoroutine(nothing);
        Say("never");
    }

    private IEnumerator Waits(Coroutine other, string name) { yield return other; Say(name); }
    public void TestTwoWaiters() { Begin(); Coroutine shared = StartCoroutine(Frames("s", 2)); StartCoroutine(Waits(shared, "first")); StartCoroutine(Waits(shared, "second")); }

    private IEnumerator WithUsing() { try { Say("in"); yield return null; Say("on"); yield return new WaitForSeconds(0.05f); } finally { Say("finally"); } Say("out"); }
    public void TestFinally() { Begin(); StartCoroutine(WithUsing()); }
}

public class CoroutineStart : BetterUdonBehaviour
{
    private int _n;
    private IEnumerator Start() { _n = 1; Debug.Log("start"); yield return null; Debug.Log("second " + _n); yield return new WaitForSeconds(0.1f); Debug.Log("last " + _n); }
    public void TestStart() { _n = 5; Debug.Log("test"); }
}

public class CoroutineHost : BetterUdonBehaviour
{
    public int Count;
    public IEnumerator Ticks(string name) { for (int i = 0; i < 4; i++) { Count++; Debug.Log(Time.frameCount + name + Count + gameObject.name); yield return null; } }
    public Coroutine Begin(string name) => StartCoroutine(Ticks(name));
}

public class CoroutinesAcross : BetterUdonBehaviour
{
    public CoroutineHost Other;
    public GameObject Target;

    private IEnumerator Mine(string name, int n) { for (int i = 0; i < n; i++) { Debug.Log(Time.frameCount + name + i); yield return null; } }
    public void TestTheirMethod() { Other.StartCoroutine(Other.Ticks("a")); StartCoroutine(Other.Ticks("b")); Debug.Log(Other.Count); }
    public void TestMyMethodThere() { Other.StartCoroutine(Mine("m", 3)); }
    private IEnumerator WaitsThere() { yield return Other.Begin("c"); Debug.Log("theirs done " + Other.Count); yield return Other.StartCoroutine(Mine("d", 2)); Debug.Log(Time.frameCount + "mine there done"); }
    public void TestWaitThere() { StartCoroutine(WaitsThere()); }
    private IEnumerator StopsThere(Coroutine c) { yield return null; StopCoroutine(c); Debug.Log("stopped " + Other.Count); }
    public void TestStopThere() { StartCoroutine(StopsThere(Other.Begin("e"))); }
    private IEnumerator StopsAll() { yield return null; Other.StopAllCoroutines(); Debug.Log("stopped " + Other.Count); }
    public void TestStopAllThere() { Other.Begin("f"); Other.Begin("g"); StartCoroutine(Mine("m", 3)); StartCoroutine(StopsAll()); }
    private IEnumerator Deactivates() { yield return null; Other.gameObject.SetActive(false); Debug.Log("inactive"); yield return null; Other.gameObject.SetActive(true); Debug.Log("active"); }
    public void TestInactive() { Other.Begin("h"); StartCoroutine(Deactivates()); }
    public void TestStartInactive() { Other.gameObject.SetActive(false); Coroutine c = Other.Begin("i"); Debug.Log(c == null); }
    private IEnumerator Disables() { yield return null; Other.enabled = false; Debug.Log("disabled"); }
    public void TestDisabled() { Other.Begin("j"); StartCoroutine(Disables()); }
    public void TestNamedThere() { Other.StartCoroutine("Ticks", "k"); }
}

public class CoroutineBase : BetterUdonBehaviour
{
    protected virtual IEnumerator Go() { Debug.Log("base"); yield return null; Debug.Log("base end"); }
    public void Run() { StartCoroutine(Go()); }
}

public class CoroutineDerived : CoroutineBase
{
    protected override IEnumerator Go() { Debug.Log("derived"); yield return base.Go(); Debug.Log("derived end"); }
    public void TestVirtual() { Run(); }
}

public class CountsDown : IEnumerator
{
    public int N;
    public object Current => N % 2 == 0 ? null : new WaitForSeconds(0.05f);
    public bool MoveNext() { Debug.Log(Time.frameCount + " down " + N); return N-- > 0; }
    public void Reset() { N = 3; }
}

public class CountsUp : IEnumerator<int>
{
    private int _n;
    private readonly string _name;
    public CountsUp(string name) { _name = name; }
    public int Current => _n * 10;
    object IEnumerator.Current => null;
    public bool MoveNext() => ++_n < 4;
    public void Reset() { _n = 0; }
    public void Dispose() { Debug.Log(_name + " disposed"); }
}

public class WaitForCount : CustomYieldInstruction
{
    public static int Asked;
    private int _left;
    public WaitForCount(int count) { _left = count; }
    public override bool keepWaiting { get { Asked++; return _left-- > 0; } }
}

public class CoroutineObjects : BetterUdonBehaviour
{
    private IEnumerator Custom() { yield return new WaitForCount(3); Debug.Log(Time.frameCount + " " + WaitForCount.Asked); yield return new WaitForCount(0); Debug.Log(Time.frameCount + " " + WaitForCount.Asked); }
    public void TestCustomYieldInstruction() { WaitForCount.Asked = 0; StartCoroutine(Custom()); }
    private IEnumerator Go() { yield return new CountsDown { N = 3 }; Debug.Log(Time.frameCount + " done"); yield return new CountsUp("u"); Debug.Log(Time.frameCount + " done"); }
    public void TestOwnEnumerator() { StartCoroutine(Go()); }
    public void TestStartOwnEnumerator() { StartCoroutine(new CountsDown { N = 2 }); }
    private IEnumerator Stops(IEnumerator code) { yield return null; StopCoroutine(code); Debug.Log("stopped"); }
    public void TestStopOwnEnumerator() { CountsDown d = new CountsDown { N = 9 }; StartCoroutine(d); StartCoroutine(Stops(d)); }

    private IEnumerator<int> Made() { yield return 7; yield return 8; }
    public void TestBothKinds()
    {
        IEnumerator<int>[] all = { new CountsUp("a"), Made(), new CountsUp("b") };
        foreach (IEnumerator<int> e in all) { while (e.MoveNext()) Debug.Log(e.Current); e.Dispose(); }
        object o = new CountsDown(), m = Made(), n = "x";
        Debug.Log((o is IEnumerator) + " " + (m is IEnumerator) + " " + (n is IEnumerator) + " " + (o is CountsDown) + " " + (m is CountsDown));
    }

    private IEnumerator General() { YieldInstruction a = new WaitForSeconds(0.1f); CustomYieldInstruction b = new WaitUntil(() => true); object c = new WaitForSeconds(0.1f); yield return a; Debug.Log(Time.frameCount); yield return b; Debug.Log(Time.frameCount); yield return c; Debug.Log(Time.frameCount); }
    public void TestGeneralTypes() { StartCoroutine(General()); }

    private IEnumerator Counted(int n) { Debug.Log(n); yield return null; Debug.Log(Time.frameCount + " " + n); }
    public void TestTypeOfHandle()
    {
        object handle = StartCoroutine(Counted(1)), wait = new WaitForSeconds(1), text = "a", code = Counted(2);
        Debug.Log((handle is Coroutine) + " " + (wait is Coroutine) + " " + (text is Coroutine) + " " + (code is Coroutine) + " " + (wait is WaitForSeconds) + " " + (handle is WaitForSeconds));
        StopCoroutine((Coroutine)handle);
        StopCoroutine(handle as Coroutine);
    }

    private readonly Dictionary<string, Coroutine> _byName = new Dictionary<string, Coroutine>();
    private WaitForSeconds[] _waits = { new WaitForSeconds(0.05f), new WaitForSeconds(0.1f) };
    private IEnumerator Waits() { foreach (WaitForSeconds w in _waits) { yield return w; Debug.Log(Time.frameCount + " waited"); } }
    public void TestCollections()
    {
        Coroutine[] all = new Coroutine[3];
        List<Coroutine> list = new List<Coroutine>();
        for (int i = 0; i < 3; i++) { all[i] = StartCoroutine(Counted(i)); list.Add(all[i]); }
        StopCoroutine(list[1]);
        _byName["a"] = StartCoroutine(Counted(5)); StopCoroutine(_byName["a"]);
        Dictionary<string, IEnumerator> codes = new Dictionary<string, IEnumerator> { { "a", Counted(7) } };
        StartCoroutine(codes["a"]);
        Queue<IEnumerator> queue = new Queue<IEnumerator>(); queue.Enqueue(Counted(8)); queue.Enqueue(Counted(9));
        while (queue.Count > 0) StartCoroutine(queue.Dequeue());
        StartCoroutine(Waits());
        all[2] = null; Debug.Log(all[2] == null); Debug.Log(all[0] != null);
    }
}

// The same steps as the script that was measured in Unity 2022.3.22f1. HostTests/CoroutineTiming.cs has its log.
public class CoroutineReference : BetterUdonBehaviour
{
    private int _start;
    private void Write(string text) { Debug.Log((Time.frameCount - _start) + " " + text); }

    private IEnumerator Steps()
    {
        _start = Time.frameCount;
        Write("1 before"); yield return StartCoroutine(Empty()); Write("1 empty coroutine");
        yield return Empty(); Write("2 empty enumerator");
        yield return new WaitUntil(() => true); Write("3 WaitUntil true");
        yield return new WaitWhile(() => false); Write("4 WaitWhile false");
        yield return new WaitForSeconds(0); Write("5 WaitForSeconds 0");
        yield return new WaitForSecondsRealtime(0); Write("6 Realtime 0");
        yield return 5; Write("7 number");
        yield return "text"; Write("8 text");
        Coroutine done = StartCoroutine(Empty());
        yield return done; Write("9 finished coroutine");
        yield return StartCoroutine(TwoFrames("10a")); Write("10 nested coroutine");
        yield return TwoFrames("11a"); Write("11 nested enumerator");
        Coroutine outer = StartCoroutine(Outer(true));
        yield return null; StopCoroutine(outer); Write("12 stopped outer of StartCoroutine");
        yield return null; yield return null; yield return null;
        outer = StartCoroutine(Outer(false));
        yield return null; StopCoroutine(outer); Write("13 stopped outer of enumerator");
        yield return null; yield return null; yield return null;
        Coroutine cleaned = StartCoroutine(WithFinally("14"));
        yield return null; StopCoroutine(cleaned); Write("14 stopped"); yield return null;
        Coroutine shared = StartCoroutine(TwoFrames("15s"));
        StartCoroutine(WaitFor(shared, "15a")); StartCoroutine(WaitFor(shared, "15b"));
        for (int i = 0; i < 5; i++) yield return null;
        StartCoroutine(Order("A", 0)); StartCoroutine(Order("B", 1)); StartCoroutine(Order("C", 0));
    }

    private IEnumerator Empty() { yield break; }
    private IEnumerator TwoFrames(string name) { Write(name + " start"); yield return null; Write(name + " middle"); yield return null; Write(name + " end"); }
    private IEnumerator Outer(bool started) { if (started) yield return StartCoroutine(TwoFrames("12i")); else yield return TwoFrames("13i"); Write("outer went on"); }
    private IEnumerator WithFinally(string name) { try { yield return null; yield return null; yield return null; } finally { Write(name + " finally"); } }
    private IEnumerator WaitFor(Coroutine other, string name) { yield return other; Write(name + " went on"); }
    private IEnumerator Order(string name, int kind) { for (int i = 0; i < 3; i++) { if (kind == 0) yield return null; else yield return new WaitForSeconds(0); Write("20 " + name + i); } }
    public void TestReference() { StartCoroutine(Steps()); }
}
