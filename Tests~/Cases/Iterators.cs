using System.Collections.Generic;
using BetterUdon;
using BetterUdon.Testing;
using UnityEngine;

public class Iterators : BetterUdonBehaviour
{
    private IEnumerable<int> Count(int limit)
    {
        for (int i = 0; i < limit; i++)
        {
            if (i == 4) yield break;
            yield return i * 10;
        }
    }

    private IEnumerable<string> Names()
    {
        yield return "a";
        yield return "b";
    }

    public void TestYieldReturn()
    {
        foreach (int value in Count(3))
            Debug.Log(value);
    }

    public void TestYieldBreak()
    {
        int sum = 0;
        foreach (int value in Count(100))
            sum += value;
        Debug.Log(sum);
    }

    public void TestStraightLine()
    {
        foreach (string name in Names())
            Debug.Log(name);
    }

    public void TestBreakAndContinueInConsumer()
    {
        foreach (int value in Count(4))
        {
            if (value == 10) continue;
            if (value == 30) break;
            Debug.Log(value);
        }
    }
}
