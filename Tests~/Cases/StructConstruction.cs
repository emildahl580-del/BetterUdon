using BetterUdon;
using UnityEngine;

public struct Cell
{
    public int x, y;
    public int Tag { get; set; }

    public Cell(int x, int y) { this.x = x; this.y = y; Tag = 0; }
    public Cell(int both) : this(both, both + 1) { Tag = x; }

    public static Cell operator +(Cell a, Cell b) => new Cell(a.x + b.x, a.y + b.y);
    public static Cell operator -(Cell a, Cell b) => new Cell(a.x - b.x, a.y - b.y);
    public static Cell operator *(int k, Cell a) => new Cell(a.x * k, a.y * k);
    public static Cell operator -(Cell a) => new Cell(-a.x, -a.y);
    public static Cell operator ++(Cell a) => new Cell(a.x + 1, a.y + 1);
    public static bool operator ==(Cell a, Cell b) => a.x == b.x;
    public static bool operator !=(Cell a, Cell b) => a.x != b.x;
    public static implicit operator Cell(int value) => new Cell(value, value);
    public static explicit operator int(Cell a) => a.x * 100 + a.y;
    public override bool Equals(object other) => false;
    public override int GetHashCode() => x;
}

public struct Options
{
    public int a, b;
    public string s;
    public Options(int a, int b = 7, string s = "d") { this.a = a; this.b = b; this.s = s; }
}

public struct Total
{
    public int count, sum;
    public Total(int extra, params int[] values)
    {
        count = values.Length; sum = extra;
        foreach (int value in values) sum += value;
    }
}

public struct Swapped
{
    public float first, second;
    public int fixedValue;
    public Swapped(float a, float b) { second = a; first = b; fixedValue = 9; }
}

public class StructConstructors : BetterUdonBehaviour
{
    private int i;
    private int Next() { i++; return i; }

    public void TestArguments()
    {
        i = 1;
        Cell ordered = new Cell(i, Next()); Debug.Log(ordered.x + " " + ordered.y);
        Cell named = new Cell(y: 1, x: 2); Debug.Log(named.x + " " + named.y);
        Options defaults = new Options(1); Debug.Log(defaults.a + " " + defaults.b + " " + defaults.s);
        Options mixed = new Options(s: "q", a: 3); Debug.Log(mixed.a + " " + mixed.b + " " + mixed.s);
        Total three = new Total(1, 4, 5, 6); Debug.Log(three.count + " " + three.sum);
        Total none = new Total(2); Debug.Log(none.count + " " + none.sum);
    }

    public void TestChainedConstructor()
    {
        Cell cell = new Cell(5);
        Debug.Log(cell.x + " " + cell.y + " " + cell.Tag);
    }

    public void TestInitializers()
    {
        Cell cell = new Cell(8) { y = 2, Tag = 4 };
        Debug.Log(cell.x + " " + cell.y + " " + cell.Tag);
        Vector3 vector = new Vector3 { x = 1, z = 3 };
        Debug.Log(vector);
    }
}

public class StructOperators : BetterUdonBehaviour
{
    private void Show(Cell cell) => Debug.Log(cell.x + " " + cell.y);

    public void TestOperators()
    {
        Cell a = new Cell(5, 7), b = new Cell(1, 2);
        Show(a + b); Show(a - b); Show(3 * b); Show(-a);
        a += b; Show(a);
        a -= b; Show(a);
        Cell old = a++; Show(old); Show(a);
        Show(++a);
        Debug.Log(a == new Cell(7, 0)); Debug.Log(a != b);
    }

    public void TestConversions()
    {
        int three = 3;
        Cell cell = three; Show(cell);
        Show(4);
        Show(cell + three);
        Debug.Log((int)cell);
    }
}

public class StructFieldValues : BetterUdonBehaviour
{
    public Options defaults = new Options(1);
    public Swapped swapped = new Swapped(1, 2);
    public Cell chained = new Cell(4, 5) { y = 6 };

    public void TestInitialValues()
    {
        Debug.Log(defaults.a + " " + defaults.b + " " + defaults.s);
        swapped.first += 0.5f;
        Debug.Log(swapped.first + " " + swapped.second + " " + swapped.fixedValue);
        Debug.Log(chained.x + " " + chained.y);
    }
}

[BetterUdon.Testing.ExpectCompileError("cannot be evaluated at compile time")]
public class StructFieldTooComplex : BetterUdonBehaviour
{
    public Total total = new Total(1, 2);
    public void TestRejected() => Debug.Log(total.sum);
}
