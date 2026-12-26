// Regression checks for reported issues.
using System.Collections.Generic;
using BetterUdon;
using BetterUdon.Testing;
using UnityEngine;

// #3
public class ShortCircuitOr : BetterUdonBehaviour
{
    private int calls;

    private bool True() { calls += 1; return true; }
    private bool False() { calls += 10; return false; }

    public void TestEachSideRunsOnlyWhenNeeded()
    {
        calls = 0;
        Debug.Log(True() || False());
        Debug.Log(calls);

        calls = 0;
        Debug.Log(False() || True());
        Debug.Log(calls);

        calls = 0;
        Debug.Log(False() && True() || True() && False() || False());
        Debug.Log(calls);
    }

    public void TestGuardWithArrayElement()
    {
        int[] occupancy = new int[25];
        int count = 0;

        PlaceAt(occupancy, ref count, 2, 2);
        PlaceAt(occupancy, ref count, 2, 2);
        PlaceAt(occupancy, ref count, 3, 2);

        Debug.Log(occupancy[12]);
        Debug.Log(occupancy[17]);
        Debug.Log(count);
    }

    private void PlaceAt(int[] occupancy, ref int count, int x, int z)
    {
        int cell = x * 5 + z;
        if (cell < 0 || occupancy[cell] != 0) return;

        occupancy[cell] = count + 1;
        count++;
    }
}

// #1 and #4
public class RemoteOwner : BetterUdonBehaviour
{
    public int value = 7;
    public RemoteOwner next;

    public int Auto { get; set; }
    public int Arrow => value;
    public int ArrowTwice => Arrow * 2;

    public void SetUp(int newValue)
    {
        value = newValue;
        Auto = newValue + 1;
    }

    public void ClearChildren()
    {
        int count = transform.childCount;

        for (int i = count - 1; i >= 0; i--)
            Destroy(transform.GetChild(i).gameObject);
    }

    public void SetNext()
    {
        next.value = 30;
        next.Auto = 40;
        this.value = 50;
    }

    public int SumWithNext()
    {
        return value * 1000 + next.value * 100 + next.Auto * 10 + Auto;
    }
}

public class RemoteCaller : BetterUdonBehaviour
{
    [SerializeField] private RemoteOwner target;

    public void TestInlinedCallDestroysChildren()
    {
        target.ClearChildren();
    }

    public void TestInlinedCallReachesThirdInstance()
    {
        target.SetNext();
        Debug.Log(target.SumWithNext());
    }
}

public class RemotePropertyReader : BetterUdonBehaviour
{
    [SerializeField] private RemoteOwner target;

    public void TestExpressionBodiedPropertyOfAnotherBehaviour()
    {
        target.SetUp(4);
        Debug.Log(target.Arrow);
        Debug.Log(target.ArrowTwice);
    }
}

public class OtherInstance : BetterUdonBehaviour
{
    public OtherInstance other;

    public int Auto { get; set; }

    public void TestAutoPropertyOfAnotherInstance()
    {
        Auto = 1;
        other.Auto = 2;
        Debug.Log(Auto);
        Debug.Log(other.Auto);
    }
}

// #1
public class ExpressionBodiedProperties : BetterUdonBehaviour
{
    private int health = 7;

    public int Health => health;
    public bool IsHurt => Health < 5 || health > 100;

    public void TestOwnProperties()
    {
        Debug.Log(Health);
        Debug.Log(this.Health);
        Debug.Log(IsHurt);
        health = 3;
        Debug.Log(IsHurt);
    }
}

// #6
public class ListArguments : BetterUdonBehaviour
{
    public void TestListsReachMesh()
    {
        Mesh mesh = new Mesh();
        List<Vector3> vertices = new List<Vector3>();
        List<int> triangles = new List<int>();
        List<Vector2> uvs = new List<Vector2>();

        for (int i = 0; i < 5; i++)
        {
            vertices.Add(new Vector3(i, 0, 0));
            triangles.Add(i);
        }

        mesh.SetVertices(vertices);
        mesh.SetTriangles(triangles, 0);
        mesh.SetUVs(0, uvs);
        Debug.Log(vertices.Count);
    }
}

[ExpectCompileError("'Mesh.GetVertices' uses a List<T>")]
public class ListResult : BetterUdonBehaviour
{
    public void TestGetVertices()
    {
        List<Vector3> vertices = new List<Vector3>();
        new Mesh().GetVertices(vertices);
    }
}

// #7
public class EntryPointAlsoInlined : BetterUdonBehaviour
{
    private int counter;

    public void TestRebuild()
    {
        counter = 1;
        Debug.Log(counter);
        counter = 2;
        counter = 3;
        Debug.Log(counter);
    }

    private void Update()
    {
        if (counter >= 0) return;
        TestRebuild();
    }
}
