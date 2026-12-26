using System;
using BetterUdon;
using UnityEngine;

public struct NestedPoint
{
    public int x;
}

public class NestedEvents : BetterUdonBehaviour
{
    public int seed = 5;
    private Func<int, int> _handler;
    private int _seen;

    public void Other()
    {
        int a = seed * 100;
        int b = a + 1;
        string text = "other" + a + b;
        for (int i = 0; i < 3; i++)
            a += i * b;
        Debug.Log(text + a);
    }

    public void TestLocalsSurviveNestedEvent()
    {
        int a = seed + 1;
        int b = a * 2;
        string text = "outer" + a;
        SendCustomEvent("Other");
        Debug.Log(text + a + b);
    }

    public void CountDown()
    {
        int mine = seed--;
        if (mine > 0)
            SendCustomEvent("CountDown");
        Debug.Log("count " + mine);
    }

    public void TestEventStartsItself()
    {
        CountDown();
        Debug.Log(seed);
    }

    public void TestStructSurvivesNestedEvent()
    {
        NestedPoint point = new NestedPoint { x = seed };
        NestedPoint other = point;
        other.x++;
        SendCustomEvent("Points");
        other.x++;
        Debug.Log(point.x + "," + other.x);
    }

    public void Points()
    {
        NestedPoint a = new NestedPoint { x = 70 };
        NestedPoint b = a;
        b.x++;
        Debug.Log(a.x + "," + b.x);
    }

    public void Inner()
    {
        if (_seen++ < 2)
            Debug.Log("inner " + _handler(3));
    }

    public void TestDelegateInsideNestedEvent()
    {
        _handler = v =>
        {
            int mine = v * 10;
            SendCustomEvent("Inner");
            return mine + v;
        };
        int before = seed;
        Debug.Log(_handler(1) + "," + before);
        Debug.Log(_handler(2) + "," + before);
    }
}
