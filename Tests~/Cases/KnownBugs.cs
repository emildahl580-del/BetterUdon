// Valid C# that compiles to a wrong program, or does not compile and should. Each class holds one bug.
// When a fix makes one of these pass, delete its [KnownBug] marker and leave the test in place.
using System.Collections.Generic;
using BetterUdon;
using BetterUdon.Testing;
using UnityEngine;

// #1
[KnownBug("#1", "does not expose the extern 'ArrowPropertyOnThis.__get_Doubled")]
public class ArrowPropertyOnThis : BetterUdonBehaviour
{
    private int value = 4;
    private int Doubled => value * 2;
    public void TestRead() => Debug.Log(Doubled);
}

public class ArrowPropertyOwner : BetterUdonBehaviour
{
    public int value = 4;
    public int Doubled => value * 2;
}

[KnownBug("#1", "has no body to inline")]
public class ArrowPropertyOnOther : BetterUdonBehaviour
{
    [SerializeField] private ArrowPropertyOwner owner;
    public void TestRead() => Debug.Log(owner.Doubled);
}

// #3
[KnownBug("#3", "value(s) on the stack")]
public class LogicalOr : BetterUdonBehaviour
{
    public bool no, yes = true;
    public int five = 5;

    public void TestRightSideRuns() => Debug.Log(no || yes);

    public void TestRightSideIsSkipped()
    {
        Debug.Log(yes || Noisy());
        Debug.Log(no || Noisy());
    }

    private bool Noisy()
    {
        Debug.Log("evaluated");
        return false;
    }

    public void TestInCondition()
    {
        int count = 0;
        for (int i = 0; i < 10; i++)
            if (i < 2 || i > 7) count++;
        Debug.Log(count);
    }

    public void TestMixedWithAnd() => Debug.Log((no || yes) && (five > 9 || five < 6));
}

[KnownBug("#3", "JUMP_INDIRECT")]
public class LogicalOrInRecursion : BetterUdonBehaviour
{
    [RecursiveMethod]
    private int Fibonacci(int n)
    {
        if (n == 0 || n == 1) return n;
        return Fibonacci(n - 1) + Fibonacci(n - 2);
    }

    public void TestFibonacci() => Debug.Log(Fibonacci(6));
}

public struct GridTile { public int x, z, id; }

[KnownBug("#3", "value(s) on the stack")]
public class OccupancyGrid : BetterUdonBehaviour
{
    public void TestTilesNeverShareACell()
    {
        GridTile[] placed = new GridTile[4];
        int[] occupancy = new int[25];
        int count = 0;
        for (int i = 0; i < 4; i++)
        {
            GridTile tile = new GridTile();
            tile.x = i / 2;
            tile.id = i;
            if (CanPlace(tile, occupancy)) Place(tile, placed, ref count, occupancy);
        }
        Debug.Log(count + " " + placed[0].id + " " + placed[1].id);
    }

    private bool CanPlace(GridTile tile, int[] occupancy)
    {
        int cell = tile.x * 5 + tile.z;
        if (cell < 0 || occupancy[cell] != 0) return false;
        return true;
    }

    private void Place(GridTile tile, GridTile[] placed, ref int count, int[] occupancy)
    {
        occupancy[tile.x * 5 + tile.z] = count + 1;
        placed[count] = tile;
        count++;
    }
}

// #4
public class ChildOwner : BetterUdonBehaviour
{
    public int value = 1;
    public ChildOwner next;

    public void ClearChildren()
    {
        for (int i = transform.childCount - 1; i >= 0; i--)
            Destroy(transform.GetChild(i).gameObject);
    }

    public int ValueOfNext() { return next.value; }
}

public class InlinedCallWithOtherReceiver : BetterUdonBehaviour
{
    [SerializeField] private ChildOwner target;
    [KnownBug("#4", "Udon: [Destroy] Host.target | [Destroy] Host.target | [Destroy] Host.target")]
    public void TestDestroyChildren() => target.ClearChildren();

    [KnownBug("#4", "Udon: 1")]
    public void TestFieldOfAnotherInstance()
    {
        target.next.value = 2;
        Debug.Log(target.ValueOfNext());
    }
}

// #6
[KnownBug("#6", "SystemCollectionsGenericList<T>")]
public class ListPassedToUnity : BetterUdonBehaviour
{
    public void TestSetVertices()
    {
        Mesh mesh = new Mesh();
        List<Vector3> vertices = new List<Vector3>();
        vertices.Add(Vector3.zero);
        mesh.SetVertices(vertices);
    }
}

// #7. Not marked: the example from the report compiles correctly here, so the cause is still unknown.
public class InlinedEntryPoint : BetterUdonBehaviour
{
    public int counter;

    public void Rebuild()
    {
        counter = 1;
        counter = 2;
        counter = 3;
    }

    private void Update()
    {
        if (counter >= 0) return;
        Rebuild();
    }

    public void TestWholeBodyRuns()
    {
        SendCustomEvent("Rebuild");
        Debug.Log(counter);
    }
}

// Not reported on GitHub
public class CastToInt : BetterUdonBehaviour
{
    public float positive = 2.7f, negative = -1.5f;
    public double half = 3.5;

    [KnownBug("casts from float to int round", "Udon: 3 -2")]
    public void TestFloat() => Debug.Log((int)positive + " " + (int)negative);
    [KnownBug("casts from float to int round", "Udon: 4 4")]
    public void TestDouble() => Debug.Log((int)half + " " + (long)half);
}

[KnownBug("integer casts throw instead of wrapping", "OverflowException")]
public class CastWraps : BetterUdonBehaviour
{
    public int big = 300;
    public void TestIntToByte() => Debug.Log((byte)big);
}

public class EvaluationOrder : BetterUdonBehaviour
{
    private int i;
    private int Next() { i++; return i; }
    private int Join(int a, int b) { return a * 100 + b; }

    [KnownBug("operands are read too late", "Udon: 12")]
    public void TestBinary()
    {
        i = 5;
        Debug.Log(i + Next());
    }

    [KnownBug("operands are read too late", "Udon: 202")]
    public void TestArguments()
    {
        int n = 1;
        Debug.Log(Join(n, ++n));
    }

    [KnownBug("operands are read too late", "Udon: 0 2")]
    public void TestIndex()
    {
        int[] values = new int[4];
        int n = 0;
        values[n] = n = 2;
        Debug.Log(values[0] + " " + values[2]);
    }

    [KnownBug("operands are read too late", "Udon: 12")]
    public void TestCompound()
    {
        i = 5;
        i += Next();
        Debug.Log(i);
    }
}

[KnownBug("collection initialisers are ignored", "Udon: 0")]
public class CollectionInitialisers : BetterUdonBehaviour
{
    public void TestList()
    {
        List<int> list = new List<int> { 1, 2, 3 };
        Debug.Log(list.Count);
    }

    public void TestDictionary()
    {
        Dictionary<string, int> map = new Dictionary<string, int> { { "a", 1 }, { "b", 2 } };
        Debug.Log(map.Count);
    }

    public void TestHashSet()
    {
        HashSet<int> set = new HashSet<int> { 1, 2, 2 };
        Debug.Log(set.Count);
    }
}

[KnownBug("++ and -- on other number types add an int", "is Int32 but the variable is")]
public class IncrementOtherTypes : BetterUdonBehaviour
{
    private uint unsigned;
    private byte small;
    private short signed;

    public void TestUInt() { unsigned++; Debug.Log(unsigned); }
    public void TestByte() { small++; Debug.Log(small); }
    public void TestShort() { signed--; Debug.Log(signed); }
}

[KnownBug("++ on a char uses an operator that Udon does not have", "SystemChar.__op_Addition")]
public class IncrementChar : BetterUdonBehaviour
{
    public char letter = 'a';
    public void TestIncrement() { letter++; Debug.Log(letter); }
}

// Unity logs a warning for this and the field keeps its default value.
[KnownBug("a field initialiser is not converted to the type of the field", "initial value of 'speed' is Int32")]
public class IntLiteralInFloatField : BetterUdonBehaviour
{
    public float speed = 3;
    public void TestValue() => Debug.Log(speed);
}

public struct Money
{
    public int amount;
    public Money(int amount) { this.amount = amount; }
    public static Money operator +(Money a, Money b) => new Money(a.amount + b.amount);
    public static Money operator -(Money a) => new Money(-a.amount);
}

[KnownBug("operators declared on a user struct get the wrong operands", "NullReferenceException")]
public class StructOperators : BetterUdonBehaviour
{
    public void TestBinary()
    {
        Money sum = new Money(1) + new Money(20);
        Debug.Log(sum.amount);
    }

    public void TestUnary()
    {
        Money negated = -new Money(3);
        Debug.Log(negated.amount);
    }
}

[KnownBug("operators with two different operand types get a wrong extern name", "__op_Multiplication__UnityEngineVector3_UnityEngineVector3")]
public class VectorScaling : BetterUdonBehaviour
{
    public Vector3 v = new Vector3(1, 2, 3);
    public float two = 2f;
    public void TestVectorTimesFloat() => Debug.Log(v * two);
}

[KnownBug("shifting anything but an int", "__op_LeftShift__SystemInt64_SystemInt64")]
public class ShiftLong : BetterUdonBehaviour
{
    public long one = 1;
    public void TestLeftShift() => Debug.Log(one << 40);
}

[KnownBug("arrays of behaviours are declared with a type that Udon does not have", "unknown Udon type 'ChildOwnerArray'")]
public class ArrayOfBehaviours : BetterUdonBehaviour
{
    [Use(typeof(ChildOwner), typeof(ChildOwner))] public ChildOwner[] owners;

    public void TestReadElements()
    {
        owners[1].value = 5;
        Debug.Log(owners.Length + " " + owners[0].value + " " + owners[1].value);
    }
}
