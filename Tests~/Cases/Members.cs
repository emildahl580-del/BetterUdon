using System;
using System.Collections.Generic;
using BetterUdon;
using UnityEngine;

public class LocalFunctionValues : BetterUdonBehaviour
{
    private int _factor = 3;

    public void TestDelegates()
    {
        int Times(int value) => value * _factor;
        Func<int, int> times = Times;
        Debug.Log(times(4) + Times(1));

        int count = 0;
        void Increase() { count++; }
        Action increase = Increase;
        increase();
        increase += Increase;
        increase();
        Increase();
        Debug.Log(count);

        List<Action> all = new List<Action>();
        for (int i = 0; i < 3; i++)
        {
            int copy = i;
            void Print() => Debug.Log(copy + count);
            all.Add(Print);
        }

        count = 10;
        foreach (Action action in all) action();
    }
}

public struct NullableAmount
{
    public int value;
    public NullableAmount(int value) { this.value = value; }
    public static NullableAmount operator +(NullableAmount a, NullableAmount b) => new NullableAmount(a.value + b.value);
    public static NullableAmount operator *(NullableAmount a, int b) => new NullableAmount(a.value * b);
    public static NullableAmount operator -(NullableAmount a) => new NullableAmount(-a.value);
    public static NullableAmount operator ++(NullableAmount a) => new NullableAmount(a.value + 1);
    public static bool operator <(NullableAmount a, NullableAmount b) => a.value < b.value;
    public static bool operator >(NullableAmount a, NullableAmount b) => a.value > b.value;
    public static bool operator ==(NullableAmount a, NullableAmount b) => a.value == b.value;
    public static bool operator !=(NullableAmount a, NullableAmount b) => a.value != b.value;
    public override bool Equals(object other) => false;
    public override int GetHashCode() => value;
}

public class MoreNullables : BetterUdonBehaviour
{
    public void TestThreeValuedLogic()
    {
        bool?[] values = { true, false, null };
        foreach (bool? a in values)
            foreach (bool? b in values)
                Debug.Log($"{a & b}|{a | b}|{a ^ b}|{!a}");

        bool? c = true;
        c &= null;
        Debug.Log(c == null);
        c |= true;
        Debug.Log(c);
    }

    public void TestStructOperators()
    {
        NullableAmount? a = new NullableAmount(2), b = new NullableAmount(5), none = null;
        Debug.Log((a + b).Value.value + " " + (a * 4).Value.value + " " + (-a).Value.value + " " + (a + none == null));
        Debug.Log((a < b) + " " + (a > b) + " " + (a < none) + " " + (a == none) + " " + (none == null) + " " + (a != b));
        a += b;
        a++;
        none++;
        Debug.Log(a.Value.value + " " + none.HasValue);
    }
}

public static class WithStaticConstructor
{
    public static readonly int[] squares;
    public static int size = 4;
    public static string log = "";

    static WithStaticConstructor()
    {
        squares = new int[size];
        for (int i = 0; i < size; i++) squares[i] = i * i;
        if (size > 3) return;
        size = 100;
    }

    public static int Sum() { int sum = 0; foreach (int n in squares) sum += n; return sum; }
}

public class CountedKind<T>
{
    public static int count;
    public static T last;
    public static readonly List<T> all = new List<T>();
    public CountedKind(T value) { count++; last = value; all.Add(value); }
    public static string Describe() => count + ":" + last + ":" + all.Count;
}

public class StaticMembers : BetterUdonBehaviour
{
    public void TestStaticConstructor() => Debug.Log(WithStaticConstructor.Sum() + " " + WithStaticConstructor.size);

    public void TestGenericStatics()
    {
        new CountedKind<int>(4);
        new CountedKind<int>(5);
        new CountedKind<string>("s");
        Debug.Log(CountedKind<int>.Describe() + " " + CountedKind<string>.Describe() + " " + CountedKind<bool>.count);
        CountedKind<int>.count = 0;
        CountedKind<int>.last = 0;
        CountedKind<int>.all.Clear();
        CountedKind<string>.count = 0;
        CountedKind<string>.all.Clear();
    }
}

public class InnerSettings
{
    public int[] sizes = new int[3];
    public List<int> list = new List<int> { 1 };
    public Dictionary<string, List<int>> map = new Dictionary<string, List<int>>();
    public Vector3 position;
    public NullableAmount amount;
    public string Name { get; set; }
}

public class OuterSettings { public InnerSettings inner = new InnerSettings(); }

public class NestedInitializers : BetterUdonBehaviour
{
    public void TestNested()
    {
        OuterSettings settings = new OuterSettings
        {
            inner =
            {
                sizes = { [1] = 4, [2] = 5 },
                list = { 2, 3 },
                map = { ["a"] = new List<int> { 7 }, ["b"] = new List<int>() },
                position = { x = 1, z = 3 },
                amount = { value = 9 },
                Name = "n",
            },
        };

        InnerSettings inner = settings.inner;
        Debug.Log(inner.sizes[1] + inner.sizes[2] + " " + inner.list.Count + " " + inner.map["a"][0] + inner.map.Count);
        Debug.Log(inner.position + " " + inner.amount.value + inner.Name);
    }
}
