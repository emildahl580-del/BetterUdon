using System.Collections.Generic;
using BetterUdon;
using UnityEngine;

public struct TuplePoint
{
    public int x;
    public int y;

    public void Deconstruct(out int x, out int y)
    {
        x = this.x;
        y = this.y;
    }
}

public class Tuples : BetterUdonBehaviour
{
    private (int health, string name) player = (3, "z");

    private (int, int) Divide(int a, int b)
    {
        return (a / b, a % b);
    }

    private (int low, int high) Sort(int a, int b) => a < b ? (a, b) : (b, a);

    public void TestReturn()
    {
        var division = Divide(17, 5);
        Debug.Log(division.Item1 + "," + division.Item2);
        Debug.Log(Sort(8, 2).low + "," + Sort(8, 2).high);
    }

    public void TestDeconstruct()
    {
        (int quotient, int remainder) = Divide(9, 4);
        var (low, high) = Sort(8, 2);
        var (_, rest) = Divide(8, 3);
        (_, quotient) = Divide(7, 4);
        Debug.Log(quotient + "," + remainder + "," + low + "," + high + "," + rest);

        ((int a, int b) pair, int c) = ((1, 2), 3);
        var ((d, e), f) = (pair, 9);
        Debug.Log(pair.a + pair.b + c + "," + d + e + f);
    }

    public void TestTargetsAreEvaluatedFirst()
    {
        int[] values = { 0, 0, 0 };
        int index = 0;
        (index, values[index]) = (2, 7);
        Debug.Log(index + ":" + values[0] + values[2]);
        (index, index) = (index++, index);
        Debug.Log(index);
    }

    public void TestSwap()
    {
        int a = 1;
        int b = 2;
        int[] values = { 1, 2, 3 };
        (a, b) = (b, a);
        (values[0], values[2]) = (values[2], values[0]);
        Debug.Log(a + "," + b + "," + values[0] + "," + values[2]);
    }

    public void TestCopies()
    {
        var first = (x: 1, y: "s");
        var second = first;
        second.x = 5;
        player.health += 4;
        Debug.Log(first.x + "," + second.x + second.y + "," + player.health + player.name);
    }

    public void TestConversionAndEquality()
    {
        (long, float) wide = (1, 2);
        wide.Item2 += 0.5f;
        var pair = (x: 1, y: "s");
        Debug.Log(wide.Item1 + "," + wide.Item2);
        Debug.Log(pair == (1, "s"));
        Debug.Log(pair != (1, "s"));
        Debug.Log(Sort(3, 1) == (1, 4));
    }

    public void TestCollections()
    {
        List<(string name, int count)> list = new List<(string name, int count)>();
        list.Add(("a", 1));
        list.Add(("b", 2));

        var first = list[0];
        first.count = 50;
        Debug.Log(list[0].count);
        list[0] = first;

        foreach (var entry in list)
            Debug.Log(entry.name + entry.count);

        Dictionary<(int, int), string> cells = new Dictionary<(int, int), string>();
        cells[(1, 2)] = "k";
        Debug.Log(cells.ContainsKey((1, 2)) + "," + cells.ContainsKey((2, 1)) + "," + cells[(1, 2)]);

        (int, int)[] array = { (1, 2), (3, 4) };
        array[1].Item2 = 8;
        Debug.Log(array[1].Item1 + "," + array[1].Item2);
    }

    public void TestDeconstructMethod()
    {
        TuplePoint point = new TuplePoint();
        point.x = 6;
        point.y = 7;
        var (x, y) = point;
        Debug.Log(x + "," + y);
    }

    private string Classify(int a, int b) => (a, b) switch
    {
        (0, 0) => "zero",
        (0, _) => "left",
        (var first, 1) when first > 5 => "big" + first,
        (1 or 2, > 3) => "mix",
        _ => "none",
    };

    public void TestPatterns()
    {
        Debug.Log(Classify(0, 0) + Classify(0, 3) + Classify(9, 1) + Classify(2, 1) + Classify(2, 4) + Classify(3, 4));

        var nested = (1, (2, 3));

        if (nested is (1, (var inner, 3)))
            Debug.Log(inner);
    }

    private (T, T) Flip<T>(T a, T b) => (b, a);

    public void TestGeneric()
    {
        Debug.Log(Flip(1, 2).Item1 + Flip("a", "b").Item1);
    }
}
