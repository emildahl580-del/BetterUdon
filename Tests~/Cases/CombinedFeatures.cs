// Bugs that only showed when features were combined, found by comparing generated programs with C#.
using System;
using System.Collections.Generic;
using System.Linq;
using BetterUdon;
using UnityEngine;

public class CombinedAccount
{
    public int total = 5;
    public string name = "savings";
}

public class CombinedBox<TValue>
{
    private readonly TValue _value;
    public CombinedBox(TValue value) { _value = value; }
    public TResult Map<TResult>(Func<TValue, TResult> map) => map(_value);
    public TOther[] Repeat<TOther>(TOther item, int count)
    {
        TOther[] items = new TOther[count];
        for (int i = 0; i < count; i++) items[i] = item;
        return items;
    }
}

public class GenericMethodOfGenericClass : BetterUdonBehaviour
{
    public void TestLambdaResult()
    {
        CombinedBox<CombinedAccount> box = new CombinedBox<CombinedAccount>(new CombinedAccount());
        Debug.Log(box.Map(account => account.total) + box.Map(account => account.name));
        Debug.Log(new CombinedBox<int>(4).Map(value => value + 0.5f));
    }

    public void TestArray() => Debug.Log(string.Join(",", new CombinedBox<string>("x").Repeat(3, 4)));
}

public struct CombinedLimits { public int low; }

public struct CombinedStats
{
    public int hp;
    public CombinedLimits limits;
    public int Armor { get; set; }
    public CombinedStats(int value) { hp = value; limits = new CombinedLimits { low = value }; Armor = value; }
    public override string ToString() => hp + "/" + limits.low + "/" + Armor;
}

public class CombinedUnit
{
    public CombinedStats stats = new CombinedStats(100);
    public CombinedStats[] history = new CombinedStats[2];

    /// <summary>Replaces the structs that the caller is about to change.</summary>
    public int Reset(int value)
    {
        stats = new CombinedStats(value);
        history[1] = new CombinedStats(value + 1);
        return 3;
    }
}

public class StructReplacedDuringAssignment : BetterUdonBehaviour
{
    public void TestFieldOfObject()
    {
        CombinedUnit unit = new CombinedUnit();
        unit.stats.hp -= unit.Reset(50);
        Debug.Log(unit.stats);
        unit.stats.limits.low = unit.Reset(60);
        Debug.Log(unit.stats);
        unit.stats.Armor += unit.Reset(70);
        Debug.Log(unit.stats);
    }

    public void TestArrayElement()
    {
        CombinedUnit unit = new CombinedUnit();
        unit.history[1].hp = unit.Reset(50);
        unit.history[1].limits.low -= unit.Reset(60);
        Debug.Log(unit.history[1]);
    }

    public void TestCapturedVariable()
    {
        CombinedStats stats = new CombinedStats(1);
        Func<int> replace = () => { stats = new CombinedStats(50); return 7; };
        stats.hp = replace();
        Debug.Log(stats);
    }
}

public class ComplementOperator : BetterUdonBehaviour
{
    public int number = 5;
    public uint mask = 7;
    public long wide = 1L << 40;
    public ulong unsignedWide = 3;
    public byte small = 200;
    [Flags] public enum Layers { None, Floor, Wall }

    public void TestNumbers() => Debug.Log(~number + " " + ~mask + " " + ~wide + " " + ~unsignedWide + " " + ~small);

    public void TestClearFlag()
    {
        mask &= ~2u;
        Layers layers = Layers.Floor | Layers.Wall;
        layers &= ~Layers.Floor;
        Debug.Log(mask + " " + layers);
    }

    public void TestNullable()
    {
        int? some = number, none = null;
        Debug.Log(~some + " " + (~none).HasValue);
    }
}

public class CharacterOrder : BetterUdonBehaviour
{
    private readonly List<char> _letters = new List<char> { 'q', 'b', 'z', 'a' };

    public void TestSort()
    {
        Debug.Log(string.Join("", _letters.OrderByDescending(letter => letter)));
        _letters.Sort();
        Debug.Log(string.Join("", _letters) + _letters[0].CompareTo('b'));
    }
}

public class PatternsOnObject : BetterUdonBehaviour
{
    private readonly object[] _values = { 7, -4, 7L, 2L, 3.5f, "text", null };

    public void TestRelational()
    {
        foreach (object value in _values)
            Debug.Log(value switch { > 5 => "large int", long and > 5 => "large long", long => "long", < 0 => "negative", _ => "other" });
    }
}

public class NamedArgumentInLambda : BetterUdonBehaviour
{
    private static int Area(int width, int height = 2) => width * 10 + height;

    public void TestCapture()
    {
        int size = 3;
        Func<int, int> outer = x =>
        {
            Func<int, int> inner = y => Area(height: y, width: size);
            return inner(x) + Area(width: x);
        };
        Debug.Log(outer(4));
    }
}

public class NullStructConditional : BetterUdonBehaviour
{
    public void TestTypedNull()
    {
        CombinedStats? some = new CombinedStats(4);
        Debug.Log((some?.hp ?? -1) + " " + (default(CombinedStats?)?.hp ?? -1));
    }
}
