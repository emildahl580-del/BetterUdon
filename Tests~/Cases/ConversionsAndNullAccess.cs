using System;
using BetterUdon;
using UnityEngine;

public class ExternConversions : BetterUdonBehaviour
{
    public GameObject present;
    private GameObject missing;

    public void TestVectors()
    {
        Vector3 v = new Vector3(1, 2, 3);
        Vector2 flat = v; Debug.Log(flat);
        Vector3 back = flat; Debug.Log(back);
        Debug.Log(v + (Vector3)flat);
        Debug.Log(flat + (Vector2)v);
    }

    public void TestObjectAsCondition()
    {
        if (present) Debug.Log("present");
        if (!missing) Debug.Log("missing");
        Debug.Log(present && !missing);
        bool there = missing; Debug.Log(there);
    }
}

public class NullAccessTarget : BetterUdonBehaviour
{
    public int number = 5;
    public NullAccessTarget other;
    public int Double() => Twice(number);
    private int Twice(int value) => value * 2;
    public void Ping() => Debug.Log("ping " + number);
    public string Describe(string text) => number + text;
}

public class NullAccess : BetterUdonBehaviour
{
    public NullAccessTarget target;
    public NullAccessTarget unset;
    private NullAccessTarget none;
    private string Suffix() => "!";

    public void TestResultIsResetEachTime()
    {
        string[] texts = new string[] { "a", null, "b" };
        for (int i = 0; i < texts.Length; i++)
        {
            string upper = texts[i]?.ToUpper();
            Debug.Log(upper == null ? "none" : upper);
        }
    }

    public void TestCallsOnAnotherBehaviour()
    {
        target?.Ping();
        none?.Ping();
        target?.SendCustomEvent("Ping");
        Debug.Log(target?.Describe(Suffix()));
    }
}

public class ExternOutArguments : BetterUdonBehaviour
{
    private int field;

    public void TestOutElementAndField()
    {
        int[] values = new int[2];
        Debug.Log(int.TryParse("12", out values[1])); Debug.Log(values[1]);
        int.TryParse("34", out field); Debug.Log(field);
        int.TryParse("56", out int local); Debug.Log(local);
    }
}
