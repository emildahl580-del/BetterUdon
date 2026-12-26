using System;
using System.Collections.Generic;
using BetterUdon;
using BetterUdon.Testing;
using UnityEngine;

public struct ElementPoint { public int x; public ElementPoint(int x) { this.x = x; } }
public enum ElementState { Idle, Running = 5, Done }
[Flags] public enum ElementFlags : byte { None = 0, A = 1, B = 2, C = 4, AB = 3 }
[Flags] public enum ElementMask { X = 1, Y = 2, High = int.MinValue }

public class FromTheEnd : BetterUdonBehaviour
{
    public void TestIndex()
    {
        int[] a = { 1, 2, 3 };
        int n = 2;
        Debug.Log(a[^1] + " " + a[^n]);
        a[^1] += 6;
        a[^n]++;
        Debug.Log(a[1] + " " + a[2]);
        List<int> list = new List<int> { 4, 5 };
        list[^1] = 7;
        Debug.Log(list[^1] + list[^2]);
        Debug.Log("abc"[^1]);
    }

    public void TestRange()
    {
        int[] a = { 1, 2, 3, 4 };
        int[] middle = a[1..3];
        middle[0] = 9;
        Debug.Log(middle.Length + " " + middle[0] + middle[1] + " " + a[1]);
        Debug.Log(a[2..].Length + " " + a[..^3].Length + " " + a[..].Length);
        Debug.Log("hello"[1..^1] + "hello"[^2..]);
    }

    public void TestRangeOfStructsIsACopy()
    {
        ElementPoint[] points = { new ElementPoint(1), new ElementPoint(2), new ElementPoint(3) };
        ElementPoint[] last = points[1..];
        last[0].x = 50;
        Debug.Log(points[1].x + " " + last[0].x + " " + last[1].x);
    }

    public void TestConditional()
    {
        int[] a = null;
        Debug.Log(a?[0] == null);
        a = new[] { 3, 4 };
        Debug.Log(a?[0] + " " + a?[^1]);
        Dictionary<string, string> names = new Dictionary<string, string> { { "k", "value" } };
        Debug.Log(names?["k"].Length);
        names = null;
        Debug.Log(names?["k"].Length == null);
        string text = "xy";
        Debug.Log(text?[1]);
    }
}

[ExpectCompileError("are only supported directly inside")]
public class IndexVariableIsRejected : BetterUdonBehaviour
{
    public void Run() { Index last = ^1; Debug.Log(new[] { 1 }[last]); }
}

public class BoxedTypes : BetterUdonBehaviour
{
    private string Describe(object value)
    {
        switch (value)
        {
            case null: return "null";
            case int number when number > 5: return "big " + number;
            case int number: return "int " + number;
            case string text: return "text " + text.Length;
            case float _: return "float";
            case int[] numbers: return "ints " + numbers.Length;
            default: return "other";
        }
    }

    public void TestSwitch()
    {
        object[] values = { 1, 9, "abc", 2f, null, 3.0, new[] { 1, 2 }, true, 'c', new Vector3(1, 2, 3) };
        foreach (object value in values) Debug.Log(Describe(value));
    }

    public void TestIsAndAs()
    {
        object o = 5;
        Debug.Log((o is int) + " " + (o is string) + " " + (o is long) + " " + (o is int n ? n + 1 : 0));
        o = "s";
        Debug.Log((o as string) + (o is string) + (o is not null));
        o = 3;
        Debug.Log((o as string) == null);
        o = null;
        Debug.Log(o is int);
        o = new Vector3(1, 2, 3);
        Debug.Log(o is Vector3 v ? v.y : 0);
        Debug.Log(o switch { int _ => "i", Vector3 w => "v" + w.x, _ => "?" });
    }

    public void TestComponents()
    {
        Component component = transform;
        Debug.Log((component is Transform) + " " + ((component as Transform) != null));
    }
}

[ExpectCompileError("cannot be tested for the type 'ElementPoint'")]
public class StructInObjectIsRejected : BetterUdonBehaviour
{
    public void Run(object o) { Debug.Log(o is ElementPoint); }
    public void Go() => Run(1);
}

[ExpectCompileError("cannot be tested for the type 'System.Collections.Generic.List<int>'")]
public class ListInObjectIsRejected : BetterUdonBehaviour
{
    public void Go() { object o = 1; Debug.Log(o is List<int>); }
}

public class EnumNames : BetterUdonBehaviour
{
    public ElementState state = ElementState.Running;

    public void TestNames()
    {
        Debug.Log(state);
        Debug.Log(state.ToString() + $" {state} {state,8}|" + ElementState.Done);
        Debug.Log("s" + (ElementState)77);
        Debug.Log((int)state);
        ElementState? maybe = state;
        Debug.Log(maybe.ToString());
        maybe = null;
        Debug.Log(maybe.ToString() + "|" + maybe + "|");
        maybe = ElementState.Done;
        Debug.Log("n" + maybe + $"{maybe}");
        Debug.Log(maybe);
    }

    public void TestFlags()
    {
        for (int i = 0; i < 10; i++) Debug.Log((ElementFlags)i);
        Debug.Log(ElementMask.X | ElementMask.High);
        Debug.Log((ElementMask)0);
        Debug.Log((ElementMask)8);
    }
}

[ExpectCompileError("Formats for enum values")]
public class EnumFormatIsRejected : BetterUdonBehaviour
{
    public ElementState state;
    public void Run() => Debug.Log($"{state:D}");
}
