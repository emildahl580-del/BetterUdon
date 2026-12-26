using System;
using System.Collections.Generic;
using BetterUdon;
using BetterUdon.Testing;
using UnityEngine;

public struct GridCell
{
    public int Kind;
    public Vector3 At;
    public void Grow() { Kind++; }
}

public class GridUnit { public string Name = "unit"; }

public class GridMap<T>
{
    private T[,] _cells;
    public GridMap(int width, int height) { _cells = new T[width, height]; }
    public T this[int x, int y] { get => _cells[x, y]; set => _cells[x, y] = value; }
    public int Width => _cells.GetLength(0);
    public int Height => _cells.GetLength(1);
}

public class GridOther : BetterUdonBehaviour
{
    public List<int> Items = new List<int> { 1 };
    public (int Count, string Text) Pair;
    public int? Maybe;
    internal Dictionary<string, int> Ages = new Dictionary<string, int>();
    public int[,] Shared = { { 1, 2 }, { 3, 4 } };
    public void Print() => Debug.Log(Shared[1, 1]);
}

public class Grids : BetterUdonBehaviour
{
    public GridOther Other;
    private int[,] _field = new int[2, 3];
    private static readonly string[,] Names = { { "a", "b" }, { "c", "d" }, { "e", "f" } };
    private bool[,] _none;

    public void TestCreate()
    {
        int[,] a = { { 1, 2 }, { 3, 4 } };
        int[,] b = new int[2, 3];
        b[1, 2] = 5;
        b[0, 1] += 7;
        b[1, 2]++;
        Debug.Log(a[1, 0] + " " + b[1, 2] + b[0, 1] + b[0, 0]);
        Debug.Log(b.Length + " " + b.Rank + b.GetLength(0) + b.GetLength(1) + b.GetUpperBound(1) + b.GetLowerBound(0));
        var c = new[,] { { 1.5f }, { 2.5f } };
        Debug.Log(c[1, 0] + " " + c.GetLength(0) + c.GetLength(1));
        int[,,] cube = new int[2, 3, 4];
        for (int x = 0; x < 2; x++)
            for (int y = 0; y < 3; y++)
                for (int z = 0; z < 4; z++)
                    cube[x, y, z] = x * 100 + y * 10 + z;
        Debug.Log(cube[1, 2, 3] + " " + cube[0, 2, 1] + " " + cube[1, 0, 0]);
    }

    public void TestFields()
    {
        _field[1, 1] = 4;
        Debug.Log(_field[1, 1] + Names[2, 1] + (_none == null) + _none?.Length);
        int sum = 0;
        foreach (int value in _field) sum += value;
        foreach (string name in Names) Debug.Log(name);
        Debug.Log(sum);
    }

    public void TestStructs()
    {
        GridCell[,] cells = new GridCell[2, 2];
        cells[0, 1].Kind = 3;
        cells[0, 1].Grow();
        cells[1, 1].At.y = 2;
        GridCell copy = cells[0, 1];
        copy.Kind = 9;
        ref GridCell cell = ref cells[1, 0];
        cell.Kind = 6;
        Debug.Log(cells[0, 1].Kind + " " + cells[1, 1].At.y + cells[1, 0].Kind + cells[0, 0].Kind);
        GridCell[,] clone = (GridCell[,])cells.Clone();
        clone[0, 1].Kind = 50;
        Debug.Log(cells[0, 1].Kind + " " + clone[1, 0].Kind + clone.GetLength(1));
        Array.Clear(cells, 0, cells.Length);
        Debug.Log(cells[0, 1].Kind);
    }

    public void TestObjects()
    {
        GridUnit[,] units = new GridUnit[2, 2];
        units[1, 0] = new GridUnit();
        units[1, 0].Name += "!";
        Debug.Log(units[1, 0]?.Name + (units[0, 0] == null));
        List<int>[,] lists = new List<int>[1, 2];
        lists[0, 1] = new List<int> { 1, 2 };
        lists[0, 1].Add(3);
        Debug.Log(lists[0, 1].Count);
        int[,][] jagged = new int[1, 2][];
        jagged[0, 1] = new int[] { 4, 5 };
        Debug.Log(jagged[0, 1][1]);
        GridMap<string> map = new GridMap<string>(2, 3);
        map[1, 2] = "x";
        Debug.Log(map[1, 2] + map.Width + map.Height + (map[0, 0] == null));
        Func<int, int, string> read = (x, y) => map[x, y];
        Debug.Log(read(1, 2));
    }

    public void TestArrayMethods()
    {
        int[,] a = { { 1, 2 }, { 3, 4 } };
        int[,] b = new int[2, 2];
        Array.Copy(a, b, a.Length);
        a[0, 0] = 9;
        int[,] same = a;
        same[1, 1] = 8;
        int[,] clone = (int[,])a.Clone();
        clone[1, 0] = 0;
        Debug.Log(b[0, 0] + " " + b[1, 1] + a[1, 1] + a[1, 0]);
        Array.Clear(a, 1, 2);
        Debug.Log(a[0, 0] + " " + a[0, 1] + a[1, 0] + a[1, 1]);
        Fill(b, 5);
        Debug.Log(b[1, 0]);
    }

    private static void Fill(int[,] grid, int value)
    {
        for (int x = 0; x < grid.GetLength(0); x++)
            for (int y = 0; y < grid.GetLength(1); y++)
                grid[x, y] = value;
    }

    public void TestStructArrays()
    {
        GridCell[] cells = { new GridCell { Kind = 1 }, new GridCell { Kind = 2 }, new GridCell { Kind = 3 } };
        GridCell[] clone = (GridCell[])cells.Clone();
        clone[0].Kind = 10;
        GridCell[] target = new GridCell[4];
        cells.CopyTo(target, 1);
        target[1].Kind = 20;
        Array.Copy(cells, 1, target, 0, 1);
        target[0].Kind++;
        Debug.Log(cells[0].Kind + " " + cells[1].Kind + " " + target[0].Kind + target[1].Kind + target[3].Kind);
        Array.Copy(cells, 0, cells, 1, 2);
        cells[1].Kind = 7;
        Debug.Log(cells[0].Kind + " " + cells[1].Kind + cells[2].Kind);
        Array.Clear(cells, 0, 2);
        Debug.Log(cells[0].Kind + " " + cells[2].Kind);
    }

    public void TestOtherBehaviour()
    {
        Other.Shared[1, 1] = 40;
        Other.Print();
        Other.Shared = new int[2, 2];
        Other.Print();
        Other.Items.Add(5);
        Other.Pair = (3, "p");
        Other.Pair.Count++;
        Other.Maybe = 4;
        Other.Ages["a"] = 6;
        Debug.Log(Other.Items.Count + " " + Other.Items[1] + Other.Pair + Other.Maybe + Other.Ages["a"] + Private(Other2()));
        Other.Items = new List<int>();
        Debug.Log(Other.Items.Count);
    }

    private Grids Other2() => this;
    private static int Private(Grids grids) => grids._field.Length;
}

[ExpectCompileError("cannot be passed to")]
public class GridPassed : BetterUdonBehaviour { public void TestPassed() { int[,] a = new int[1, 1]; Debug.Log(a); } }

[ExpectCompileError("has several dimensions")]
public class GridSynced : BetterUdonBehaviour { [BetterUdonSynced] public int[,] values; public void TestSynced() { Debug.Log(1); } }
