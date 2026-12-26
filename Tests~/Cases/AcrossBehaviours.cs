// Behaviours that inherit their events, and delegates that travel between programs. Found by the Crystal Siege sample.
using System;
using System.Collections.Generic;
using BetterUdon;
using BetterUdon.Testing;
using UnityEngine;

public class Walker : BetterUdonBehaviour
{
    public int steps;
    public int started;
    protected virtual int Stride() => 1;
    private void Start() => started++;
    public void Step() => steps += Stride();
    public virtual void Shout() => Debug.Log("walker " + steps);
}

public class Sprinter : Walker
{
    protected override int Stride() => base.Stride() + 2;
    public void TestInheritedStart() => Debug.Log(started);

    public void TestInheritedMethodIsAnEvent()
    {
        SendCustomEvent(nameof(Step));
        SendCustomEvent(nameof(Step));
        Debug.Log(steps);
    }

    public override void Shout() => Debug.Log("sprinter " + steps);
    public void TestOverrideReplacesTheEvent() => SendCustomEvent(nameof(Shout));
}

public class Bell : BetterUdonBehaviour
{
    public event Action Rang;
    public event Action<int, string> Tolled;
    public Func<int, int> scale;
    public int rings;
    public string heard = "";

    private Dictionary<string, Func<int, int>> _prices;

    private void Start()
    {
        int bonus = 7;
        _prices = new Dictionary<string, Func<int, int>>();
        _prices["linear"] = level => level * 10;
        _prices["bonus"] = level => level + bonus;
        _prices["method"] = Square;
        Rang += OwnHandler;
    }

    private int Square(int value) => value * value;
    private void OwnHandler() => rings++;

    public void Prepare() { if (_prices == null) Start(); }
    public int Price(string kind, int level) => _prices[kind](level);
    public void Ring() => Rang?.Invoke();
    public void Toll(int times, string note) => Tolled?.Invoke(times, note);
    public void AddLambda() => Rang += () => rings += 100;
    public int Scaled(int value) => scale == null ? -1 : scale(value);
    public int Apply(Func<int, int> change, int value) => change(value);
}

public class BellUser : BetterUdonBehaviour
{
    [SerializeField] private Bell bell;
    public int heard;
    private int _depth;

    private void Hear() => heard++;
    private void HearToll(int times, string note) => Debug.Log(note + " x" + times);
    private void Prepare() => bell.Prepare();

    public void TestDelegatesStoredInTheOther()
    {
        Prepare();
        Debug.Log(bell.Price("linear", 3) + " " + bell.Price("bonus", 3) + " " + bell.Price("method", 3));
    }

    public void TestEventOfTheOther()
    {
        Prepare();
        bell.Ring();
        Debug.Log(bell.rings);
    }

    public void TestSubscribeFromOutside()
    {
        Prepare();
        bell.Rang += Hear;
        bell.Rang += Hear;
        bell.Ring();
        bell.Rang -= Hear;
        bell.Ring();
        Debug.Log(heard + " " + bell.rings);
    }

    public void TestTheOtherRaisesItself()
    {
        Prepare();
        bell.Rang += Hear;
        bell.Rang += () => heard += 10;
        bell.SendCustomEvent(nameof(Bell.Ring));
        Debug.Log(heard + " " + bell.rings);
    }

    public void TestArguments()
    {
        bell.Tolled += HearToll;
        bell.Tolled += (times, note) => heard = times * note.Length;
        bell.Toll(4, "dong");
        Debug.Log(heard);
    }

    public void TestLambdaInTheOthersMethod()
    {
        Prepare();
        bell.AddLambda();
        bell.Ring();
        bell.SendCustomEvent(nameof(Bell.Ring));
        Debug.Log(bell.rings);
    }

    public void TestPublicDelegateField()
    {
        Debug.Log(bell.Scaled(5));
        int factor = 3;
        bell.scale = value => value * factor;
        factor = 4;
        Debug.Log(bell.Scaled(5) + " " + bell.scale(2));
    }

    public void TestDelegateAsArgument()
    {
        int offset = 2;
        Debug.Log(bell.Apply(value => value + offset, 5));
    }

    public void TestLocalsSurviveTheRoundTrip()
    {
        Prepare();
        int total = 0;
        for (int i = 0; i < 3; i++)
        {
            int before = i * 100;
            bell.Rang += Hear;
            bell.SendCustomEvent(nameof(Bell.Ring));
            total += before + heard;
        }
        Debug.Log(total + " " + heard);
    }

    /// <summary>The bell calls back into this behaviour while it is still running.</summary>
    public void TestHandlerCallsBack()
    {
        Prepare();
        bell.Rang += CallBack;
        bell.SendCustomEvent(nameof(Bell.Ring));
        Debug.Log(_depth + " " + heard + " " + bell.rings);
    }

    private void CallBack()
    {
        int level = _depth++;
        if (level < 3)
            bell.SendCustomEvent(nameof(Bell.Ring));
        heard = heard * 10 + level;
    }
}

public class DelayedEvents : BetterUdonBehaviour
{
    [SerializeField] private Bell bell;
    public void Later() { }

    public void TestDelayedEvents()
    {
        SendCustomEventDelayedSeconds(nameof(Later), 2);
        SendCustomEventDelayedFrames(nameof(Later), 3);
        bell.SendCustomEventDelayedSeconds(nameof(Bell.Ring), 0.5f);
    }
}

public struct Crate
{
    public int weight;
    public Vector3 at;
}

/// <summary>Struct locals of a callable block, after another event has used the same slots for something else.</summary>
public class FrameLeftovers : BetterUdonBehaviour
{
    public int total;
    public string log = "";
    private Dictionary<int, Crate> _crates;

    public void Fill()
    {
        object first = gameObject;
        object second = "text";
        object third = transform;
        object fourth = 3;
        log += (first != null) + " " + second + " " + (third != null) + " " + fourth;
        object fifth = gameObject;
        object sixth = transform;
        log += (fifth == first) + " " + (sixth == third);
    }

    public void Walk()
    {
        _crates = new Dictionary<int, Crate>();
        _crates[2] = new Crate { weight = 5 };
        total = Sum(3);
    }

    private (int index, float distance) Find(int n) => n == 1 ? (-1, 0f) : (n, n * 0.5f);

    [RecursiveMethod]
    private int Sum(int n)
    {
        if (n <= 0)
            return 0;

        Crate mine;
        mine.weight = n;
        mine.at = Vector3.one * n;
        int below = Sum(n - 1);

        (int index, float distance) = Find(n);
        _crates.TryGetValue(n, out Crate found);
        found.weight += index;
        int again = Sum(n - 2);
        Crate late = found;
        late.weight += again;
        return mine.weight * 100 + (int)mine.at.x + below + late.weight + found.weight;
    }

    public void TestLeftoversOfAnotherEvent()
    {
        SendCustomEvent(nameof(Fill));
        SendCustomEvent(nameof(Walk));
        SendCustomEvent(nameof(Fill));
        SendCustomEvent(nameof(Walk));
        Debug.Log(total + " " + log);
    }
}

public class Alarm
{
    public event Action<int> Fired;
    public Func<int, int> change;
    public void Fire(int level) => Fired?.Invoke(level);
}

public class AlarmOwner : BetterUdonBehaviour
{
    public Alarm alarm;
    public int seen;

    public void Prepare()
    {
        alarm = new Alarm();
        alarm.Fired += level => seen += level;
        alarm.change = value => value + seen;
    }

    public void FireOwn() => alarm.Fire(100);
}

/// <summary>Events of an object that two behaviours share.</summary>
public class AlarmUser : BetterUdonBehaviour
{
    [SerializeField] private AlarmOwner owner;
    public int heard;

    public void TestObjectEventsAcrossBehaviours()
    {
        owner.SendCustomEvent(nameof(AlarmOwner.Prepare));
        Alarm alarm = owner.alarm;
        alarm.Fired += level => heard += level * 2;
        alarm.Fire(3);
        Debug.Log(owner.seen + " " + heard + " " + alarm.change(1));
        owner.SendCustomEvent(nameof(AlarmOwner.FireOwn));
        Debug.Log(owner.seen + " " + heard + " " + alarm.change(1));
    }
}
