using System;
using System.Collections.Generic;
using BetterUdon;
using UnityEngine;

public class SquadRegistry
{
    public static readonly SquadRegistry Instance = new SquadRegistry();
    public static int Joined;
    private readonly List<SquadMember> _members = new List<SquadMember>();
    public int Count => _members.Count;
    public SquadMember Last { get; private set; }

    public SquadMember Add(SquadMember member)
    {
        _members.Add(member);
        Last = member;
        Joined++;
        return member;
    }

    public bool TryFind(string name, out SquadMember found, ref int looked)
    {
        foreach (SquadMember member in _members)
        {
            looked++;
            if (member.Name != name) continue;
            found = member;
            return true;
        }
        found = null;
        return false;
    }

    public void Clear() { _members.Clear(); Last = null; Joined = 0; }
}

public class SquadMember
{
    public const int Start = 6;
    public string Name { get; }
    public int hp = Start;
    public SquadMember partner;
    public event Action<SquadMember, int> Hurt;
    public Action done;
    private Func<int, int> _scale = x => x * 2;

    public SquadMember(string name, params int[] bonus)
    {
        Name = name;
        foreach (int b in bonus) hp += b;
        SquadRegistry.Instance.Add(this);
        done = () => { hp = -1; Finish(); };
    }

    private void Finish() { Name.ToString(); hp--; }

    public void Hit(int amount)
    {
        hp -= _scale(amount);
        Hurt?.Invoke(this, amount);
    }

    public Action Counter()
    {
        int calls = 0;
        return () => { calls++; hp += calls; };
    }
}

public struct SquadSpot { public Vector3 at; public void Lift() { at.y += 2; } }

public class SquadNoOverride { public int a; }

public class PlainClassesMore : BetterUdonBehaviour
{
    private class Timer
    {
        private readonly PlainClassesMore _owner;
        private float _left;
        public Timer(PlainClassesMore owner, float left) { _owner = owner; _left = left; }
        public void Tick(float by)
        {
            _left -= by;
            if (_left <= 0) _owner.OnTimer(this);
        }
        public void Restart(float left) => _left = left;
        public bool Running { get => _left > 0; }
    }

    private Timer _timer;
    private int _fired;

    private void OnTimer(Timer timer) { _fired++; timer.Restart(2); }

    public void Start() { SquadRegistry.Instance.Clear(); }

    public void TestOwner()
    {
        _timer = new Timer(this, 1);
        for (int i = 0; i < 6; i++) _timer.Tick(0.5f);
        Debug.Log(_fired + " " + _timer.Running);
    }

    public void TestRegistry()
    {
        SquadMember a = new SquadMember("a"), b = new SquadMember("b", 1, 2);
        int looked = 0;
        Debug.Log(SquadRegistry.Instance.TryFind("b", out SquadMember found, ref looked) + " " + (found == b) + looked);
        Debug.Log(SquadRegistry.Instance.TryFind("c", out found, ref looked) + " " + (found == null) + looked);
        Debug.Log(SquadRegistry.Instance.Count + " " + SquadRegistry.Joined + SquadRegistry.Instance.Last.hp + a.hp);
    }

    public void TestEventsThatHitOthers()
    {
        SquadMember a = new SquadMember("a", 100), b = new SquadMember("b", 50), c = new SquadMember("c");
        a.partner = b;
        b.partner = c;
        Action<SquadMember, int> spread = (who, amount) => { if (who.partner != null) who.partner.Hit(amount - 1); Debug.Log(who.Name + who.hp); };
        a.Hurt += (who, amount) => { if (who.partner != null) who.partner.Hit(amount - 1); Debug.Log(who.Name + who.hp); };
        b.Hurt += (who, amount) => { who.partner.Hit(amount - 1); Debug.Log(who.Name + who.hp + amount); };
        c.Hurt += (who, amount) => Debug.Log("last " + who.Name + who.hp + amount);
        a.Hit(5);
        spread(c, 1);
        a.done();
        Debug.Log(a.hp + " " + b.hp);
    }

    public void TestClosures()
    {
        SquadMember a = new SquadMember("a"), b = new SquadMember("b");
        Action one = a.Counter(), two = b.Counter();
        one(); one(); two();
        Debug.Log(a.hp + " " + b.hp);
        List<Action> all = new List<Action> { one, two, a.done };
        foreach (Action action in all) action();
        Debug.Log(a.hp + " " + b.hp);
    }

    public void TestReplacedWhileUsed()
    {
        SquadMember a = new SquadMember("a");
        SquadMember old = a;
        a.Hurt += (who, amount) => { a = new SquadMember("new"); };
        a.Hit(1);
        Debug.Log(a.Name + old.Name + a.hp + old.hp);
        SquadMember[] array = { a, old };
        int i = 0;
        array[i++].hp = array[i].hp + 10;
        Debug.Log(array[0].hp + " " + i);
        array[0].hp = (array[0] = old).hp;
        Debug.Log(a.hp + " " + array[0].Name);
    }

    private SquadSpot[] _spots = new SquadSpot[2];

    public void TestVectorInStruct()
    {
        SquadSpot spot = new SquadSpot(), copy = spot;
        spot.at.x = 3;
        spot.Lift();
        _spots[1].at.z = 5;
        _spots[1].Lift();
        Debug.Log(spot.at.x + spot.at.y + " " + copy.at.x + copy.at.y + " " + _spots[1].at.z + _spots[1].at.y + _spots[0].at.z);
    }

    public void TestGetterObjects()
    {
        SquadMember a = new SquadMember("a");
        SquadRegistry.Instance.Last.hp += 3;
        SquadRegistry.Instance.Last.partner = a;
        Debug.Log(a.hp + a.partner.partner.Name);
        object boxed = a;
        Debug.Log(boxed == (object)a);
        Debug.Log(boxed is SquadNoOverride);
        Debug.Log(new SquadNoOverride().Equals(new SquadNoOverride()));
        Debug.Log(new SquadNoOverride { a = 4 }.a);
        SquadMember conditional = a.hp > 1000 ? null : a;
        Debug.Log(conditional.Name);
        Debug.Log((a.hp > 1000 ? a : null) == null);
    }
}
