using BetterUdon;
using BetterUdon.Testing;
using UnityEngine;

public class VectorOperators : BetterUdonBehaviour
{
    public Vector3 v = new Vector3(1, 2, 3);
    public float two = 2f;

    public void TestCompoundScale()
    {
        v *= two;
        Debug.Log(v.x + " " + v.y + " " + v.z);
    }

    public void TestScaleByInt()
    {
        int three = 3;
        Vector3 scaled = v * three;
        Debug.Log(scaled.z);
    }

    public void TestAddAndCompare() => Debug.Log((v + v == v * two) + " " + (v != v));
}

public class Lamp : BetterUdonBehaviour
{
    public int value = 1;
}

public class ArraysOfBehaviours : BetterUdonBehaviour
{
    [Use(typeof(Lamp), typeof(Lamp))] public Lamp[] owners;
    private Lamp[] fromField = new Lamp[2];

    public void TestCreate()
    {
        Lamp[] copy = new Lamp[3];
        copy[2] = owners[1];
        copy[2].value = 9;
        Debug.Log(copy.Length + " " + (copy[0] == null) + " " + owners[1].value);
    }

    public void TestFieldInitialiser()
    {
        fromField[1] = owners[0];
        Debug.Log(fromField.Length + " " + (fromField[0] == null) + " " + fromField[1].value);
    }

    public void TestLoop()
    {
        int sum = 0;
        foreach (Lamp owner in owners) sum += owner.value;
        Debug.Log(sum);
    }
}
