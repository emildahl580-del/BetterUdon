using System;
using System.Collections.Generic;
using BetterUdon;
using UnityEngine;
using static HelperPlain;

public static class HelperMath
{
    public const int Limit = 10;
    public static readonly int[] Primes = { 2, 3, 5 };
    public static readonly string Label = "math";

    public static int Double(int value) => value * 2;
    public static int Clamped(int value) => value > Limit ? Limit : value;
    public static int Combined(int value) => Clamped(Double(value)) + Primes[1];
    public static T Pick<T>(bool first, T a, T b) => first ? a : b;

    public static bool TrySplit(int value, out int half, ref int calls)
    {
        calls++;
        half = value / 2;
        return value % 2 == 0;
    }

    public static int Sum(params int[] values)
    {
        int total = 0;
        foreach (int value in values)
            total += value;
        return total;
    }
}

public static class HelperExtensions
{
    public static int Squared(this int value) => value * value;
    public static string Wrap(this string text, string with = "*") => with + text + with;
    public static void Grow(this ref HelperCell cell, int by) { cell.x += by; }
    public static T Second<T>(this T[] items) => items[1];
    public static float Flat(this Vector3 v) => v.x + v.z;
}

public static class HelperScore
{
    public static int Total;
    public static int Best { get; private set; } = 3;
    public static string Summary => Total + "/" + Best;
    public static int Doubled { get { return Total * 2; } set { Total = value / 2; } }

    public static void Add(int amount)
    {
        Total += amount;
        if (Total > Best)
            Best = Total;
    }
}

public struct HelperCell
{
    public static int Created;
    public static HelperCell Origin = new HelperCell { x = 4 };
    public int x;

    public static HelperCell Make(int x)
    {
        Created++;
        return new HelperCell { x = x };
    }
}

public static class HelperRegistry
{
    public static List<int> Items = new List<int> { 7 };
    public static Dictionary<string, int> Ages = new Dictionary<string, int>();
    public static int FromOther = HelperLate.Value + 1;
    public static int Early = Late + 1;
    public static int Late = 5;
    public static Vector3 Offset = HelperMath.Pick(true, new Vector3(0, 2, 0), new Vector3(1, 1, 1));
}

public class HelperPlain
{
    public static int Uses = 1;
    public static int Use() => ++Uses;
}

public static class HelperTable
{
    public static readonly Func<int, int> Triple = x => x * 3;
    public static readonly List<string> Names = new List<string>();
    public static int Depth;

    public static Action Counter(int step) => () => Depth += step;

    [RecursiveMethod]
    public static void Visit(int depth)
    {
        Depth++;
        Names.Add("d" + depth);
        if (depth > 0)
        {
            Visit(depth - 1);
            Visit(depth - 1);
        }
        Names.Add("u" + depth);
    }
}

public static class HelperLate
{
    public static int Value = HelperMath.Double(20);
}

public static class HelperEvents
{
    public static event Action<int> Changed;

    public static void Raise(int value)
    {
        if (Changed != null)
            Changed(value);
    }
}

public static class HelperRecursion
{
    [RecursiveMethod]
    public static int Factorial(int n) => n <= 1 ? 1 : n * Factorial(n - 1);

    [RecursiveMethod]
    public static bool IsEven(int n) => n == 0 || IsOdd(n - 1);

    [RecursiveMethod]
    public static bool IsOdd(int n) => n != 0 && IsEven(n - 1);

    [RecursiveMethod]
    public static int Fib(int n)
    {
        if (n < 2)
            return n;
        int left = Fib(n - 1);
        return left + Fib(n - 2);
    }
}

public class StaticMethods : BetterUdonBehaviour
{
    public void TestCalls()
    {
        int four = 4;
        Debug.Log(HelperMath.Double(four) + "," + HelperMath.Combined(four) + "," + HelperMath.Combined(3 * four));
        Debug.Log(HelperMath.Limit + HelperMath.Label + HelperMath.Primes.Length + HelperMath.Primes[2]);
        Debug.Log(HelperMath.Pick(four > 3, "yes", "no") + HelperMath.Pick(four > 5, 1, 2));
        Debug.Log(HelperMath.Sum() + HelperMath.Sum(1, four, 6));
    }

    public void TestOutAndRef()
    {
        int calls = 0;
        Debug.Log(HelperMath.TrySplit(8, out int half, ref calls) + "," + half + "," + calls);
        Debug.Log(HelperMath.TrySplit(9, out half, ref calls) + "," + half + "," + calls);
    }

    public void TestExtensions()
    {
        int three = 3;
        string name = "ab";
        Debug.Log(three.Squared().Squared());
        Debug.Log(name.Wrap() + name.Wrap("-") + name.Wrap(with: "+") + HelperExtensions.Wrap(name));
        Debug.Log(new Vector3(1, 2, 3).Flat());
        Debug.Log((three++).Squared() + "," + three);
    }

    public void TestGenericAndRefExtensions()
    {
        HelperCell cell = new HelperCell { x = 1 };
        cell.Grow(5);
        string[] names = { "a", "b" };
        string missing = null;
        Debug.Log(cell.x + names.Second() + (missing?.Wrap() ?? "none") + names[0]?.Wrap());
    }

    public void TestUsingStatic()
    {
        int two = 2;
        Uses = 5 * two;
        Debug.Log(Use() + "," + Uses);
    }

    public void TestMethodGroup()
    {
        Func<int, int> f = HelperMath.Double;
        Debug.Log(f(21));
    }
}

public class StaticFields : BetterUdonBehaviour
{
    public static int Own = 2;
    private static int _hidden;

    public void TestState()
    {
        HelperScore.Total = 0;
        HelperScore.Add(2);
        HelperScore.Add(5);
        HelperScore.Total++;
        Debug.Log(HelperScore.Summary);
        HelperScore.Doubled = 40;
        HelperScore.Doubled += 2;
        Debug.Log(HelperScore.Total);
    }

    public void TestOwnStatics()
    {
        Own = 2;
        Own += 3;
        _hidden = Own++;
        StaticFields.Own *= 2;
        Debug.Log(Own + "," + _hidden);
    }

    public void TestStructStatics()
    {
        HelperCell cell = HelperCell.Origin;
        cell.x = 100;
        HelperCell.Origin.x++;
        Debug.Log(HelperCell.Origin.x + "," + cell.x);
        HelperCell.Make(1);
        Debug.Log(HelperCell.Make(9).x + "," + HelperCell.Created);
    }

    public void TestPlainClassStatics()
    {
        HelperPlain.Uses = 1;
        HelperPlain.Uses += 2;
        Debug.Log(HelperPlain.Use() + "," + HelperPlain.Uses);
    }

    public void TestEvent()
    {
        int seen = 0;
        HelperEvents.Raise(1);
        HelperEvents.Changed += value => seen += value;
        HelperEvents.Raise(5);
        Debug.Log(seen);
    }
}

public class StaticInitializers : BetterUdonBehaviour
{
    private int _started;
    public int Lives { get; set; } = 3;

    // Ordinary C# keeps static variables between tests, so tests start by resetting what they compare.
    public void Start()
    {
        while (HelperRegistry.Items.Count > 1)
            HelperRegistry.Items.RemoveAt(1);

        _started = HelperRegistry.Items.Count;
        HelperRegistry.Items.Add(8);
    }

    public void TestAutoPropertyInitializer()
    {
        Lives--;
        Debug.Log(Lives);
    }

    public void TestDelegateInitializer()
    {
        Debug.Log(HelperTable.Triple(4));
        HelperTable.Depth = 0;
        Action counter = HelperTable.Counter(3);
        counter();
        counter();
        Debug.Log(HelperTable.Depth);
    }

    public void TestInitializers()
    {
        Debug.Log(_started + "," + HelperRegistry.Items.Count + "," + HelperRegistry.Items[0]);
        HelperRegistry.Ages["a"] = 3;
        Debug.Log(HelperRegistry.Ages.Count + "," + HelperRegistry.FromOther);
        Debug.Log(HelperRegistry.Early + "," + HelperRegistry.Late + "," + HelperRegistry.Offset.y);
    }
}

public class StaticRecursion : BetterUdonBehaviour
{
    public void TestStaticsChangedByRecursion()
    {
        HelperTable.Depth = 0;
        HelperTable.Names.Clear();
        HelperTable.Visit(2);
        Debug.Log(HelperTable.Depth + ":" + HelperTable.Names.Count + HelperTable.Names[4]);
    }

    public void TestRecursion()
    {
        Debug.Log(HelperRecursion.Factorial(6) + "," + HelperRecursion.Fib(10));
        Debug.Log(HelperRecursion.IsEven(7) + "," + HelperRecursion.IsOdd(7));
    }
}

public static class HelperWithConstructor
{
    public static int Value;
    static HelperWithConstructor() { Value = 4; }
}

[BetterUdon.Testing.ExpectCompileError("static constructor")]
public class StaticConstructorUse : BetterUdonBehaviour
{
    public void TestValue() { Debug.Log(HelperWithConstructor.Value); }
}

public static class HelperGeneric<T>
{
    public static int Count;
}

[BetterUdon.Testing.ExpectCompileError("static variable of a generic type")]
public class StaticGenericUse : BetterUdonBehaviour
{
    public void TestValue() { Debug.Log(HelperGeneric<int>.Count++); }
}
