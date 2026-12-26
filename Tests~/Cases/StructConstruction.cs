using BetterUdon;
using UnityEngine;

public struct Tile
{
    public int x, y;
    public int Tag { get; set; }

    public Tile(int x, int y) { this.x = x; this.y = y; Tag = 0; }
    public Tile(int both) : this(both, both + 1) { Tag = x; }

    public static Tile operator +(Tile a, Tile b) => new Tile(a.x + b.x, a.y + b.y);
    public static Tile operator -(Tile a, Tile b) => new Tile(a.x - b.x, a.y - b.y);
    public static Tile operator *(int k, Tile a) => new Tile(a.x * k, a.y * k);
    public static Tile operator -(Tile a) => new Tile(-a.x, -a.y);
    public static Tile operator ++(Tile a) => new Tile(a.x + 1, a.y + 1);
    public static bool operator ==(Tile a, Tile b) => a.x == b.x;
    public static bool operator !=(Tile a, Tile b) => a.x != b.x;
    public static implicit operator Tile(int value) => new Tile(value, value);
    public static explicit operator int(Tile a) => a.x * 100 + a.y;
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
        Tile ordered = new Tile(i, Next()); Debug.Log(ordered.x + " " + ordered.y);
        Tile named = new Tile(y: 1, x: 2); Debug.Log(named.x + " " + named.y);
        Options defaults = new Options(1); Debug.Log(defaults.a + " " + defaults.b + " " + defaults.s);
        Options mixed = new Options(s: "q", a: 3); Debug.Log(mixed.a + " " + mixed.b + " " + mixed.s);
        Total three = new Total(1, 4, 5, 6); Debug.Log(three.count + " " + three.sum);
        Total none = new Total(2); Debug.Log(none.count + " " + none.sum);
    }

    public void TestChainedConstructor()
    {
        Tile cell = new Tile(5);
        Debug.Log(cell.x + " " + cell.y + " " + cell.Tag);
    }

    public void TestInitializers()
    {
        Tile cell = new Tile(8) { y = 2, Tag = 4 };
        Debug.Log(cell.x + " " + cell.y + " " + cell.Tag);
        Vector3 vector = new Vector3 { x = 1, z = 3 };
        Debug.Log(vector);
    }
}

public class StructOperatorForms : BetterUdonBehaviour
{
    private void Show(Tile cell) => Debug.Log(cell.x + " " + cell.y);

    public void TestOperators()
    {
        Tile a = new Tile(5, 7), b = new Tile(1, 2);
        Show(a + b); Show(a - b); Show(3 * b); Show(-a);
        a += b; Show(a);
        a -= b; Show(a);
        Tile old = a++; Show(old); Show(a);
        Show(++a);
        Debug.Log(a == new Tile(7, 0)); Debug.Log(a != b);
    }

    public void TestConversions()
    {
        int three = 3;
        Tile cell = three; Show(cell);
        Show(4);
        Show(cell + three);
        Debug.Log((int)cell);
    }
}

public class StructFieldValues : BetterUdonBehaviour
{
    public Options defaults = new Options(1);
    public Swapped swapped = new Swapped(1, 2);
    public Tile chained = new Tile(4, 5) { y = 6 };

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
