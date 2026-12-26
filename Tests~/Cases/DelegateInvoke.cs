using System;
using System.Collections.Generic;
using BetterUdon;
using BetterUdon.Testing;
using UnityEngine;
using VRC.Udon.Common.Interfaces;

/// <summary><c>handler.Invoke(1)</c> means the same as <c>handler(1)</c>.</summary>
public class InvokeByName : BetterUdonBehaviour
{
    private delegate void Change(ref int value);

    public event Action<int> Rang;
    public static event Action<int> Shared;
    public InvokeSource source;
    private Action<int> handler;
    private int count;

    private void Hear(int value) => Debug.Log("heard " + value);

    private int Next()
    {
        handler = null;
        return ++count;
    }

    public void TestEvents()
    {
        Rang += Hear;
        Rang += value => Debug.Log("and " + value);
        Rang.Invoke(1);
        Shared += Hear;
        Shared.Invoke(2);
        source.Rang += Hear;
        source.Fire();
    }

    public void TestDelegateIsReadBeforeTheArguments()
    {
        handler = Hear;
        handler.Invoke(Next());
        Debug.Log(handler == null);
    }

    public void TestResultsAndReferences()
    {
        Change twice = (ref int value) => value *= 2;
        int number = 4;
        twice.Invoke(ref number);
        Func<int, Func<int, int>> add = a => b => a + b;
        Debug.Log(number + " " + add.Invoke(2).Invoke(3) + " " + Run(() => "text" + number));
    }

    private T Run<T>(Func<T> function) => function.Invoke();

    public void TestInCollectionsAndObjects()
    {
        List<Action> actions = new List<Action> { () => count++, () => Debug.Log(count) };
        actions[0].Invoke();
        foreach (Action action in actions)
            action.Invoke();

        Dictionary<string, Action> named = new Dictionary<string, Action> { ["a"] = () => Debug.Log("a") };
        named["a"].Invoke();
        foreach (KeyValuePair<string, Action> pair in named)
            pair.Value.Invoke();

        InvokeButton button = new InvokeButton { Pressed = () => Debug.Log("pressed") };
        button.Pressed.Invoke();
        button.Press();
    }
}

public class InvokeSource : BetterUdonBehaviour
{
    public event Action<int> Rang;
    public void Fire() => Rang.Invoke(3);
}

public class InvokeButton
{
    public Action Pressed;
    public void Press() => Pressed.Invoke();
}

public class HiddenVariables : BetterUdonBehaviour
{
    [BetterUdonNoExport] public int hidden = 4;

    public void Raise() => hidden++;

    public void TestHiddenVariable()
    {
        Raise();
        Debug.Log(hidden);
    }

    public void TestEightParameters() =>
        SendCustomNetworkEvent(NetworkEventTarget.All, nameof(RaiseBy), 1, 2, 3, 4, 5, 6, 7, count + 1);

    [VRC.SDK3.UdonNetworkCalling.NetworkCallable]
    public void RaiseBy(int a, int b, int c, int d, int e, int f, int g, int h) => Debug.Log(a + b + c + d + e + f + g + h);

    private int count = 7;
}

public class HiddenVariableNeighbour : BetterUdonBehaviour
{
    public HiddenVariables other;

    public void TestMethodOfTheOther()
    {
        other.Raise();
        Debug.Log("raised");
    }
}

[ExpectCompileError("is marked [BetterUdonNoExport], so another behaviour")]
public class ReadsHiddenVariable : BetterUdonBehaviour
{
    public HiddenVariables other;
    private void Start() => Debug.Log(other.hidden);
}

/// <summary>Like a private variable: the inspector cannot show it, but the network can write it.</summary>
public class SyncsHiddenVariable : BetterUdonBehaviour
{
    [BetterUdonSynced, BetterUdonNoExport] public int hidden = 3;

    public void TestStillWorks()
    {
        hidden++;
        RequestSerialization();
        Debug.Log(hidden);
    }
}
