using System.Collections.Generic;
using BetterUdon;
using BetterUdon.Testing;
using UnityEngine;

public abstract class VpReader
{
    public abstract bool TryRead(string text, out int value);
    public virtual void Change(ref int value, int by) { value += by; }
    public virtual string Describe<T>(T value) => "base " + value;
    public virtual List<T> Wrap<T>(T value) => new List<T> { value };
}

public class VpLength : VpReader
{
    public override bool TryRead(string text, out int value)
    {
        value = text.Length;
        return value > 2;
    }

    public override string Describe<T>(T value) => "length " + base.Describe(value);
}

public class VpFixed : VpReader
{
    public int Answer = 42;

    public override bool TryRead(string text, out int value)
    {
        value = Answer++;
        return true;
    }

    public override void Change(ref int value, int by)
    {
        base.Change(ref value, by);
        value *= 2;
    }

    public override List<T> Wrap<T>(T value) => new List<T> { value, value };
}

public interface IVpStore
{
    bool TryGet(string key, out Vector3 value);
    void Swap<T>(ref T a, ref T b);
    T Echo<T>(T value);
}

public class VpStore : IVpStore
{
    public bool TryGet(string key, out Vector3 value)
    {
        value = new Vector3(key.Length, 0, 0);
        return key != "";
    }

    public void Swap<T>(ref T a, ref T b)
    {
        T old = a;
        a = b;
        b = old;
    }

    public T Echo<T>(T value) => value;
}

public struct VpStructStore : IVpStore
{
    public int Calls;
    public bool TryGet(string key, out Vector3 value) { Calls++; value = new Vector3(Calls, 0, 0); return false; }
    public void Swap<T>(ref T a, ref T b) { Calls++; b = a; }
    public T Echo<T>(T value) { Calls++; return value; }
}

public class VpHolder<T>
{
    public T Item;
    public VpHolder(T item) { Item = item; }
    public virtual string With<U>(U other) => Item + "+" + other;
    public virtual bool Take(out T item) { item = Item; return true; }
}

public class VpLoud<T> : VpHolder<T>
{
    public VpLoud(T item) : base(item) { }
    public override string With<U>(U other) => base.With(other) + "!";
    public override bool Take(out T item) { base.Take(out item); return false; }
}

public class VpTree
{
    public VpTree Left, Right;
    public int Value;

    [RecursiveMethod]
    public virtual void Sum(ref int total, out int depth)
    {
        total += Value;
        int left = 0, right = 0;
        if (Left != null) Left.Sum(ref total, out left);
        if (Right != null) Right.Sum(ref total, out right);
        depth = 1 + (left > right ? left : right);
    }
}

public class VpDouble : VpTree
{
    [RecursiveMethod]
    public override void Sum(ref int total, out int depth)
    {
        base.Sum(ref total, out depth);
        total += Value;
    }
}

public interface IVpBoth
{
    bool Ask(ref int value, out string text);
    string Name<T>(T value);
}

public class VpBothObject : IVpBoth
{
    public bool Ask(ref int value, out string text) { value++; text = "object"; return true; }
    public string Name<T>(T value) => "object " + value;
}

public class VirtualParameters : BetterUdonBehaviour, IVpBoth
{
    private int _asked;
    private int[] _numbers = { 1, 2, 3 };

    public bool Ask(ref int value, out string text)
    {
        value += 10;
        text = "behaviour" + _asked++;
        return false;
    }

    public string Name<T>(T value) => "behaviour " + value;

    protected virtual string Own<T>(T value, ref int count) { count++; return "own " + value; }

    public void TestOut()
    {
        foreach (VpReader reader in new VpReader[] { new VpLength(), new VpFixed() })
        {
            Debug.Log(reader.TryRead("ab", out int value) + " " + value);
            int number = 3;
            reader.Change(ref number, 4);
            reader.Change(by: 1, value: ref number);
            Debug.Log(number);
            reader.Change(ref _numbers[1], 5);
            Debug.Log(_numbers[1]);
            reader.TryRead("abc", out _);
            reader.TryRead("abcd", out _numbers[0]);
            Debug.Log(_numbers[0]);
        }
    }

    public void TestGeneric()
    {
        foreach (VpReader reader in new VpReader[] { new VpLength(), new VpFixed() })
        {
            Debug.Log(reader.Describe(1) + reader.Describe("x") + reader.Describe(new Vector3(0, 1, 0)));
            Debug.Log(reader.Wrap("a").Count + " " + reader.Wrap(2.5f)[0]);
        }
    }

    public void TestInterface()
    {
        IVpStore store = new VpStore();
        Debug.Log(store.TryGet("key", out Vector3 found) + " " + found.x);
        int a = 1, b = 2;
        store.Swap(ref a, ref b);
        string c = "c", d = "d";
        store.Swap(ref c, ref d);
        Debug.Log(a + " " + b + c + d + store.Echo(5) + store.Echo("e"));
    }

    private string Use<TStore>(TStore store) where TStore : IVpStore
    {
        int a = 1, b = 2;
        store.Swap(ref a, ref b);
        store.TryGet("k", out Vector3 value);
        return a + " " + b + " " + value.x + store.Echo("e");
    }

    public void TestConstraint()
    {
        Debug.Log(Use(new VpStore()));
        Debug.Log(Use(new VpStructStore()));
    }

    public void TestGenericClass()
    {
        foreach (VpHolder<int> holder in new VpHolder<int>[] { new VpHolder<int>(1), new VpLoud<int>(2) })
            Debug.Log(holder.With("s") + holder.With(3) + holder.Take(out int item) + item);
    }

    public void TestRecursive()
    {
        VpTree tree = new VpTree { Value = 1, Left = new VpDouble { Value = 2, Right = new VpTree { Value = 3 } }, Right = new VpTree { Value = 4 } };
        int total = 100;
        tree.Sum(ref total, out int depth);
        Debug.Log(total + " " + depth);
        int result;
        Count(4, out result);
        Debug.Log(result);
    }

    [RecursiveMethod]
    private void Count(int n, out int sum)
    {
        sum = n;
        if (n == 0) return;
        Count(n - 1, out int rest);
        sum += rest;
    }

    public void TestObjectOrBehaviour()
    {
        foreach (IVpBoth both in new IVpBoth[] { new VpBothObject(), this })
        {
            int value = 1;
            Debug.Log(both.Ask(ref value, out string text) + text + value + both.Name(7) + both.Name("n"));
        }
    }

    public void TestOwn()
    {
        int count = 0;
        Debug.Log(Own(1, ref count) + Own("a", ref count) + count);
    }
}

public class VirtualParametersChild : VirtualParameters
{
    protected override string Own<T>(T value, ref int count) { count += 5; return "child " + base.Own(value, ref count); }

    public void TestChild()
    {
        int count = 0;
        Debug.Log(Own(1, ref count) + Own("a", ref count) + count);
        VirtualParameters other = this;
        int value = 0;
        Debug.Log(other.Ask(ref value, out string text) + text + value);
    }
}
