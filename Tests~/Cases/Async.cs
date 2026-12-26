using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using BetterUdon;
using BetterUdon.Testing;
using UnityEngine;

public class Asyncs : BetterUdonBehaviour
{
    private int _start;
    private int _value;
    private void Begin() { _start = Time.frameCount; }
    private void Say(string text) { Debug.Log((Time.frameCount - _start) + " " + text); }

    private async Task Wait(string name, int ms) { Say(name + " in"); await Task.Delay(ms); Say(name + " out"); }
    private async Task<int> Add(int a, int b) { await Task.Delay(20); return a + b; }
    private async Task<int> Direct(int a) => a * 2;
    private async Task Nothing() { }

    private async void Simple() { Say("a"); await Task.Delay(100); Say("b"); await Task.Yield(); Say("c"); await Task.Delay(0); Say("d"); await Task.CompletedTask; Say("e"); }
    public void TestSimple() { Begin(); Simple(); Say("after"); }

    private async void Values() { int x = 5; int y = x + await Add(x, 1) * await Add(x++, x) - x; Say("y " + y + " x " + x); Say("" + await Direct(await Add(3, 4))); Say(await Task.FromResult("text")); await Nothing(); Say("end"); }
    public void TestValues() { Begin(); Values(); }

    private async void Both() { Task a = Wait("a", 60), b = Wait("b", 30); Say(a.IsCompleted + " " + b.IsCompleted); await b; Say(a.IsCompleted + " " + b.IsCompleted); await a; Say("both"); await a; Say("again"); }
    public void TestTogether() { Begin(); Both(); }

    private async void All()
    {
        await Task.WhenAll(Wait("a", 60), Wait("b", 30)); Say("all");
        int[] sums = await Task.WhenAll(Add(1, 2), Add(3, 4), Task.FromResult(9)); Say(string.Join(",", sums));
        List<Task<int>> list = new List<Task<int>>(); for (int i = 0; i < 3; i++) list.Add(Add(i, i));
        Say(string.Join(",", await Task.WhenAll(list)));
        Task first = Wait("slow", 90), second = Wait("fast", 30);
        Task winner = await Task.WhenAny(first, second); Say((winner == second) + " " + first.IsCompleted);
        await Task.WhenAll(new Task[0]); Say("none");
        await Task.WhenAll(new[] { 1, 2, 3 }.Select(async n => { await Task.Delay(n * 20); Say("n" + n); })); Say("query");
    }
    public void TestAll() { Begin(); All(); }

    private struct Pair { public int A; public string B; }
    private async Task<Pair> Struct(int n) { Pair p = new Pair { A = n, B = "x" }; await Task.Delay(20); p.A++; return p; }
    private async Task<(int, string)> Tuple() { await Task.Yield(); return (4, "t"); }
    private async Task<List<string>> Names() { List<string> names = new List<string>(); for (int i = 0; i < 3; i++) { await Task.Yield(); names.Add("n" + i); } return names; }
    private async void Kinds() { Task<Pair> task = Struct(3); Pair p = await task; p.A = 50; Pair q = await task; Say(p.A + " " + q.A + q.B + " " + task.Result.A); (int a, string b) = await Tuple(); Say(a + b); foreach (string n in await Names()) Say(n); }
    public void TestKinds() { Begin(); Kinds(); }

    private async Task<int> Fib(int n) { if (n < 2) return n; if (n % 2 == 0) await Task.Yield(); return await Fib(n - 1) + await Fib(n - 2); }
    private async void Deep() { Say("" + await Fib(7)); }
    public void TestRecursive() { Begin(); Deep(); }

    private async Task Cleans(int n) { try { Say("try"); await Task.Delay(20); if (n == 1) return; Say("on"); } finally { Say("finally " + n); } Say("end"); }
    private async void Finally() { await Cleans(0); await Cleans(1); }
    public void TestFinally() { Begin(); Finally(); }

    private async void Loops()
    {
        int total = 0;
        for (int i = 0; i < 4; i++) { if (i == 1) continue; int kept = i * 10; await Task.Yield(); total += kept + i; if (i == 3) break; }
        while (await Add(total, 1) < 60) { total += 10; }
        foreach (int item in new[] { 1, 2 }) { await Task.Yield(); total += item; }
        do { total++; } while (await Direct(total) < 130);
        Say("total " + total);
        string text = total > 3 && await Direct(1) == 2 ? "yes" : await Task.FromResult("no");
        switch (await Direct(2)) { case 4: Say("four " + text); break; default: Say("other"); break; }
        int[] items = { 1, 2, 3 }; items[await Direct(1)] += await Direct(5); Say(string.Join(",", items)); _value += await Direct(7); Say("" + _value);
        object none = null; Say((none ?? await Task.FromResult<object>("fallback")).ToString());
    }
    public void TestLoops() { Begin(); Loops(); }

    private Func<int, Task<int>> _later;
    private event Action Clicked;
    private async void Lambdas()
    {
        int seen = 1;
        _later = async n => { await Task.Delay(20); seen += n; return seen; };
        Say("" + await _later(4)); Say("" + await _later(5)); Say("seen " + seen);
        Func<Task> plain = async () => { await Task.Yield(); seen = 100; }; await plain(); Say("seen " + seen);
        Clicked += async () => { Say("clicked"); await Task.Yield(); Say("done " + seen); };
        Clicked += () => Say("second"); Clicked();
        async Task Local(int k) { await Task.Yield(); seen += k; }
        await Local(3); Say("seen " + seen); Task one = Local(1), two = Local(2); await two; await one; Say("seen " + seen);
    }
    public void TestLambdas() { Begin(); Lambdas(); }

    private TaskCompletionSource<string> _answer;
    private async void Asks() { _answer = new TaskCompletionSource<string>(); Say("ask"); string text = await _answer.Task; Say("got " + text); }
    private async void Answers() { await Task.Delay(40); Say("set"); _answer.SetResult("yes"); Say("was set " + _answer.TrySetResult("no")); }
    public void TestCompletionSource() { Begin(); Asks(); Answers(); }

    private async Task<T> Later<T>(T value) { await Task.Yield(); return value; }
    private async void Generic() { Say(await Later("s") + await Later(3) + await Later(2.5f) + (await Later(new Pair { A = 8 })).A); Task<int> t = Later(6); await t.ConfigureAwait(true); Say("" + t.Result + t.IsCompleted); }
    public void TestGeneric() { Begin(); Generic(); }

    public async void TestAsyncEvent() { Begin(); Say("one"); await Task.Yield(); Say("two"); }
}

public class AsyncTimer
{
    public int Ticks;
    public async Task Run(int n) { while (Ticks < n) { Ticks++; await Task.Yield(); } }
}

public class AsyncOther : BetterUdonBehaviour
{
    public int Count;
    public TaskCompletionSource<int> Source;
    public async Task<int> Load(string name) { Debug.Log(Time.frameCount + name + gameObject.name); await Task.Delay(30); Count++; return Count; }
    public Task<int> Ask() { Source = new TaskCompletionSource<int>(); return Source.Task; }
    public void Answer() { Debug.Log("answer"); Source.SetResult(12); Debug.Log("answered"); }
}

public class AsyncAcross : BetterUdonBehaviour
{
    public AsyncOther Other;
    protected virtual async Task<string> Name() { await Task.Yield(); return "base"; }
    private async void Start() { Debug.Log("start"); await Task.Yield(); Debug.Log("started"); }
    private async void Go()
    {
        Debug.Log(await Other.Load("a") + await Other.Load("b")); Debug.Log(Other.Count);
        AsyncTimer timer = new AsyncTimer(); await timer.Run(3); Debug.Log(timer.Ticks);
        Debug.Log(await Name());
    }
    public void TestAcross() { Go(); }
    private async void Asks() { Debug.Log(await Other.Ask()); Debug.Log(Time.frameCount); }
    public void TestAnsweredThere() { Asks(); Debug.Log("asked"); Other.SendCustomEvent("Answer"); Debug.Log("end"); }
}

public class AsyncDerived : AsyncAcross
{
    protected override async Task<string> Name() { return "derived " + await base.Name(); }
    public void TestVirtual() { TestAcross(); }
}

[ExpectCompileError("would wait for ever, because Udon has one thread")]
public class AsyncWait : BetterUdonBehaviour { public void TestIt() { Task.Delay(1).Wait(); } }
[ExpectCompileError("'Task.ContinueWith' is not supported. Use await")]
public class AsyncContinueWith : BetterUdonBehaviour { public void TestIt() { Task.Delay(1).ContinueWith(t => Debug.Log(1)); } }
[ExpectCompileError("only works with a number of milliseconds")]
public class AsyncTimeSpan : BetterUdonBehaviour { public void TestIt() { Task.Delay(TimeSpan.FromSeconds(1)); } }
[ExpectCompileError("'await foreach' and 'await using' are not supported")]
public class AsyncStream : BetterUdonBehaviour { private async IAsyncEnumerable<int> Numbers() { yield return 1; await Task.Yield(); } private async void Go() { await foreach (int n in Numbers()) Debug.Log(n); } public void TestIt() { Go(); } }
[ExpectCompileError("has to return void, Task or Task<T> to be async")]
public class AsyncValueTask : BetterUdonBehaviour { private async ValueTask<int> One() { await Task.Yield(); return 1; } public void TestIt() { One(); } }
[ExpectCompileError("Udon has no threads, so a Task cannot be created")]
public class AsyncNewTask : BetterUdonBehaviour { public void TestIt() { Task t = new Task(() => Debug.Log(1)); t.Start(); } }

public class AsyncMixed : BetterUdonBehaviour
{
    private System.Collections.IEnumerator Polls(Task task) { while (!task.IsCompleted) yield return null; Debug.Log("polled"); }
    private async Task Work(int depth, int kept) { int mine = depth * 10; if (depth > 0) await Work(depth - 1, kept + 1); await Task.Delay(20); Debug.Log(Time.frameCount + " " + depth + " " + mine + " " + kept); }
    public void TestCoroutineWaitsForTask() { StartCoroutine(Polls(Work(3, 5))); }
    private async Task Ends(System.Collections.IEnumerator code, TaskCompletionSource<bool> done) { while (code.MoveNext()) await Task.Yield(); done.SetResult(true); }
    private System.Collections.IEnumerator Steps() { for (int i = 0; i < 3; i++) { Debug.Log("step " + i); yield return null; } }
    private async void Drives() { TaskCompletionSource<bool> done = new TaskCompletionSource<bool>(); Ends(Steps(), done); Debug.Log(await done.Task); }
    public void TestDrivesEnumerator() { Drives(); }
    private readonly Dictionary<string, Task<int>> _cache = new Dictionary<string, Task<int>>();
    private async Task<int> Load(string key) { Debug.Log("load " + key); await Task.Delay(30); return key.Length; }
    private Task<int> Get(string key) { if (!_cache.TryGetValue(key, out Task<int> task)) _cache[key] = task = Load(key); return task; }
    private async void Cached() { Debug.Log(await Get("abc") + await Get("abc") + await Get("de")); Task none = null; Debug.Log(none == null); }
    public void TestCache() { Cached(); }
    private async Task<int> Early(int n) { switch (n) { case 0: return 1; case 1: await Task.Yield(); return 2; default: for (int i = 0; ; i++) { await Task.Yield(); if (i == n) return i * 2; } } }
    private async void Returns() { for (int i = 0; i < 4; i++) Debug.Log(await Early(i)); }
    public void TestReturns() { Returns(); }
    private void OnEnable() { Later(); }
    private async void Later() { await Task.Delay(900); Debug.Log("later " + _cache.Count); }
}

// The steps that were measured in Unity 2022.3.22f1. HostTests/AsyncOrder.cs has the log and runs 'Reference'. The .NET
// of these tests goes on later with all but the first method that waits for one task, and Unity does not.
public class AsyncReference : BetterUdonBehaviour
{
    private TaskCompletionSource<int> _source;
    private void Write(string text) { Debug.Log(text); }
    public async void Reference()
    {
        Write("1 begin"); Task t = Wait("1t"); Task a = Shared(t, "1a"), b = Shared(t, "1b"), all = Task.WhenAll(t, a), c = Shared(all, "1c"), d = Shared(t, "1d");
        await Task.WhenAll(a, b, c, d); Write("1 end");
        await Task.Yield(); Write("2 yield"); await Task.Yield(); Write("2 yield again");
        await Task.Delay(0); Write("3 delay 0"); await Task.CompletedTask; Write("3 completed"); await Empty(); Write("3 empty");
        await Task.Yield(); Write("4 yield"); await Task.Yield(); Write("4 yield again");
        _source = new TaskCompletionSource<int>(); Task x = Asks("5a"), y = Asks("5b");
        Write("5 before"); _source.SetResult(1); Write("5 after"); await Task.WhenAll(x, y); Write("5 end");
        await Outer(); Write("6 end");
        Task slow = Task.Delay(100), fast = Task.Delay(20); Task first = await Task.WhenAny(slow, fast); Write("7 " + (first == fast)); await slow;
        for (int i = 0; i < 2; i++) { Yields("8" + i); } await Task.Yield(); Write("8 main"); await Task.Yield(); Write("8 end");
    }
    private async Task Wait(string name) { Write(name + " in"); await Task.Delay(50); Write(name + " out"); }
    private async Task Shared(Task other, string name) { await other; Write(name); }
    private async Task Empty() { }
    private async Task Asks(string name) { int value = await _source.Task; Write(name + " got " + value); }
    private async Task Inner() { Write("6 inner"); await Task.Yield(); Write("6 inner end"); }
    private async Task Outer() { await Inner(); Write("6 outer"); }
    private async void Yields(string name) { await Task.Yield(); Write(name); await Task.Yield(); Write(name + " again"); }
}
