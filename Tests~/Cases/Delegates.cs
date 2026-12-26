using System;
using System.Collections.Generic;
using BetterUdon;
using BetterUdon.Testing;
using UnityEngine;

public class Delegates : BetterUdonBehaviour
{
    private int hits;
    private event Action<int> Scored;

    private void OnHit() => hits++;
    private void OnScored(int amount) => Debug.Log("scored " + amount);
    private int Twice(int value) => value * 2;

    public void TestMethodGroupAndLambda()
    {
        Action action = OnHit;
        action();
        action += () => hits += 10;
        action();
        Debug.Log(hits);
        Func<int, int> twice = Twice;
        Func<int, int> next = x => x + 1;
        Debug.Log(twice(4) + next(4));
    }

    public void TestEvent()
    {
        Scored += OnScored;
        Scored += OnScored;
        Scored(3);
        Scored -= OnScored;
        Scored(4);
    }

    public void TestCapturedValue()
    {
        int offset = 3;
        Func<int, int> add = x => x + offset;
        Debug.Log(add(4));
    }

    public void TestDelegatesInList()
    {
        List<Action> actions = new List<Action>();
        actions.Add(OnHit);
        actions.Add(OnHit);
        actions[0]();
        foreach (Action action in actions)
            action();
        Debug.Log(hits);
    }
}
