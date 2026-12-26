using System;
using System.Collections.Generic;
using BetterUdon;
using BetterUdon.Testing;
using UnityEngine;

public class ForEachTargets : BetterUdonBehaviour
{
    private int _calls;
    private Action _later;

    public void TestDeconstruction()
    {
        List<(int, string)> pairs = new List<(int, string)> { (1, "a"), (2, "b") };
        foreach (var (number, text) in pairs) Debug.Log(number + text);
        foreach ((int number, string _) in pairs) Debug.Log(number);

        ((int, int), string)[] nested = { ((1, 2), "x"), ((3, 4), "y") };
        foreach (var ((a, b), c) in nested) Debug.Log(a + b + c);
    }

    public void TestDictionary()
    {
        Dictionary<string, int> ages = new Dictionary<string, int> { { "x", 1 }, { "y", 2 }, { "z", 3 } };
        foreach (var (name, age) in ages)
        {
            if (age == 2) continue;
            Debug.Log(name + age);
        }

        foreach (string key in ages.Keys) Debug.Log(key);
        var values = ages.Values;
        foreach (int value in values) Debug.Log(value);
    }

    public void TestCapturedVariables()
    {
        List<(int, string)> pairs = new List<(int, string)> { (1, "a"), (2, "b") };
        foreach (var (number, text) in pairs) _later += () => Debug.Log(number + text);
        _later();
    }

    public void TestConvertsElements()
    {
        foreach (float half in new[] { 1, 2 }) Debug.Log(half / 2);
        object[] boxed = { 1, 2 };
        foreach (int number in boxed) Debug.Log(number + 1);
    }

    public void TestString()
    {
        foreach (char letter in "ab" + _calls) Debug.Log(letter);
        string text = "hello";
        Debug.Log(text[1] + "" + text[text.Length - 1]);
        Debug.Log(text[0] == 'h');
    }

    private IEnumerable<(int, int)> Pairs()
    {
        yield return (1, 2);
        yield return (3, 4);
    }

    public void TestIterator()
    {
        foreach (var (a, b) in Pairs()) Debug.Log(a * b);
    }
}

public class Jumps : BetterUdonBehaviour
{
    private string Describe(long value)
    {
        string text = "";
        switch (value)
        {
            case 1: text += "one "; goto case 2;
            case 2: text += "two "; goto default;
            case 3: return "three";
            default: text += "end"; break;
        }

        return text;
    }

    public void TestGotoCase()
    {
        for (int i = 0; i < 4; i++) Debug.Log(Describe(i));
    }

    public void TestGotoCaseText()
    {
        string state = "start";
        switch (state)
        {
            case "start": Debug.Log("starting"); goto case "run";
            case "run": Debug.Log("running"); break;
        }
    }

    private int Find(int wanted)
    {
        for (int x = 0; x < 3; x++)
            for (int y = 0; y < 3; y++)
                if (x * y == wanted) goto found;

        return -1;
        found: return wanted;
    }

    public void TestGotoLabel()
    {
        Debug.Log(Find(4) + " " + Find(5));
        int i = 0;
        again:
        i++;
        if (i < 3) goto again;
        Debug.Log(i);
    }

    public void TestUnchecked()
    {
        int big = int.MaxValue;
        unchecked { big += 1; }
        Debug.Log(big + " " + unchecked(big - 1));
    }
}

[ExpectCompileError("'checked' is not supported")]
public class CheckedIsRejected : BetterUdonBehaviour
{
    public int value;
    public void Run() { checked { value += 1; } }
}

public class StatementResource : IDisposable
{
    private readonly string _name;
    public StatementResource(string name) { _name = name; Debug.Log("open " + name); }
    public virtual void Dispose() => Debug.Log("close " + _name);
}

public class LoudResource : StatementResource
{
    public LoudResource(string name) : base(name) { }
    public override void Dispose() { base.Dispose(); Debug.Log("loudly"); }
}

public class LeavingBlocks : BetterUdonBehaviour
{
    public void TestUsing()
    {
        using (StatementResource a = new StatementResource("a"), b = new LoudResource("b")) Debug.Log("body");
        using (new StatementResource("c")) { }
        using (StatementResource none = null) Debug.Log("null is fine");
        using var last = new StatementResource("d");
        Debug.Log("still open");
    }

    private int Early(int value)
    {
        using var resource = new StatementResource("r" + value);
        try
        {
            if (value == 1) return value * 10;
            Debug.Log("not early");
        }
        finally
        {
            Debug.Log("finally " + value);
        }

        return value;
    }

    public void TestReturn() { Debug.Log(Early(1)); Debug.Log(Early(2)); }

    public void TestBreakAndContinue()
    {
        for (int i = 0; i < 4; i++)
        {
            try
            {
                switch (i)
                {
                    case 1: continue;
                    case 2: Debug.Log("two"); break;
                }

                if (i == 3) break;
                Debug.Log("end " + i);
            }
            finally
            {
                foreach (int n in new[] { 1, 2 })
                {
                    if (n == 2) break;
                    Debug.Log("cleanup " + i);
                }
            }
        }
    }

    public void TestReturnValueIsReadFirst()
    {
        Debug.Log(ReadFirst());
        Debug.Log(_field);
    }

    private int _field;
    private int ReadFirst()
    {
        _field = 1;
        try { return _field; } finally { _field = 2; }
    }
}

[ExpectCompileError("'catch' is not supported")]
public class CatchIsRejected : BetterUdonBehaviour
{
    public void Run() { try { Debug.Log(1); } catch (Exception) { } }
}

public class Throwing : BetterUdonBehaviour
{
    private string _name;
    private int _depth;

    private int Checked(int value) => value > 0 ? value : throw new InvalidOperationException("bad " + value);
    private string Name() => _name ?? throw new Exception("no name");

    public void TestNotThrown()
    {
        _name = "n";
        Debug.Log(Checked(3) + Name());
    }

    public void TestThrow()
    {
        Debug.Log("before");
        Checked(-1);
        Debug.Log("never");
    }

    public void TestThrowInUsing()
    {
        using (new StatementResource("t")) Debug.Log(Name());
        Debug.Log("never");
    }

    [RecursiveMethod]
    private int Deep(int n)
    {
        int kept = n;
        if (n == 0) throw new Exception("deep");
        return kept + Deep(n - 1);
    }

    [RecursiveMethod]
    private int Sum(int n)
    {
        int kept = n;
        return n == 0 ? 0 : Sum(n - 1) + kept;
    }

    public void Fail() => Deep(5);

    public void TestThrowInRecursion()
    {
        Debug.Log(Sum(4));
        Deep(3);
    }
}

[ExpectCompileError("Only 'throw new ...' is supported")]
public class ThrowVariableIsRejected : BetterUdonBehaviour
{
    public Exception Make() => null;
    public void Run() { throw Make(); }
}
