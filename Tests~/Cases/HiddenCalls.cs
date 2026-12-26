using System;
using System.Collections.Generic;
using System.Linq;
using BetterUdon;
using BetterUdon.Testing;
using UnityEngine;

public class HidBell
{
    private Action<int> _rung;
    public int listeners;
    public event Action<int> Rung { add { _rung += value; listeners++; } remove { _rung -= value; listeners--; } }
    public void Ring(int times) => _rung?.Invoke(times);
}

public class HidStation : BetterUdonBehaviour
{
    private Action _left;
    public int added;
    public event Action Left { add { _left += value; added++; } remove => _left -= value; }
    public void Go() => _left?.Invoke();
}

public class EventAccessors : BetterUdonBehaviour
{
    [Use(typeof(HidStation))] public HidStation station;
    private Action _own;
    private static Action s_all;
    private string _log = "";
    private event Action Own { add { _own += value; _log += "+"; } remove { _own -= value; _log += "-"; } }
    private static event Action All { add => s_all += value; remove => s_all -= value; }

    private void Hello() => _log += "h";
    private void Heard(int times) => _log += times;

    public void TestOwn() { Own += Hello; Own += () => _log += "l"; _own(); Own -= Hello; _own(); this.Own -= Hello; Debug.Log(_log); }
    public void TestStatic() { All += Hello; All += Hello; s_all(); All -= Hello; s_all(); Debug.Log(_log); }

    public void TestObject()
    {
        HidBell bell = new HidBell();
        bell.Rung += Heard;
        bell.Rung += n => _log += "x" + n;
        bell.Ring(3);
        bell.Rung -= Heard;
        bell.Ring(4);
        Debug.Log(_log + " " + bell.listeners);
    }

    public void TestOther() { station.Left += Hello; station.Go(); station.Left -= Hello; station.Go(); Debug.Log(_log + station.added); }
}

public class DelegateCalculations : BetterUdonBehaviour
{
    private string _log = "";
    private Action _done;
    private event Action Changed;

    private void A() => _log += "a";
    private void B() => _log += "b";
    private void When(Action callback) => _done += callback;
    private void Not(Action callback) => _done -= callback;

    public void TestVariables()
    {
        When(A); When(B); When(A); When(null);
        _done();
        Not(A);
        _done();
        Not(B); Not(A); Not(A);
        Debug.Log(_log + (_done == null));
    }

    public void TestOperators()
    {
        Action first = A, second = B;
        Action both = first + second + A;
        both();
        Action fewer = both - (second + first);
        fewer();
        (both - first)();
        Debug.Log(_log + " " + (first - A == null) + " " + (both - B == first + first) + " " + (both == first + second + first));
    }

    public void TestChosen()
    {
        bool yes = _log.Length == 0;
        Action chosen = yes ? A : (Action)B;
        chosen += (Action)B + (yes ? new Action(A) : null);
        Action other = null;
        other ??= B;
        (chosen + other)();
        ((Action)(() => _log += "l"))();
        Debug.Log(_log);
    }

    public void TestLastIsRemoved() { Changed += A; Changed += B; Changed += A; Changed -= A; Changed(); Debug.Log(_log); }

    public void TestLocalFunction()
    {
        int calls = 0;
        void Count() => calls++;
        Action all = null;
        all += Count;
        all += Count;
        all();
        all -= Count;
        all();
        Action same = Count;
        Debug.Log(calls + " " + (same == Count) + " " + (all == same));
    }
}

public class HidAnimal { public virtual string Sound => "..."; }
public class HidDog : HidAnimal { public override string Sound => "woof"; public int bones = 3; }
public class HidCat : HidAnimal { }

public class WrongCast : BetterUdonBehaviour
{
    public void TestWrongClass() { HidAnimal animal = new HidCat(); Debug.Log("before"); HidDog dog = (HidDog)animal; Debug.Log("after " + dog.bones); }
    public void TestFromObject() { object thing = new HidDog(); Debug.Log(((HidDog)thing).bones + " " + ((HidAnimal)thing).Sound); HidDog none = (HidDog)(object)null; Debug.Log(none == null); }
}

public struct HidCell : IEquatable<HidCell>
{
    public int x, y, visits;
    public HidCell(int x, int y) { this.x = x; this.y = y; visits = x * 7 + y; }
    public bool Equals(HidCell other) => x == other.x && y == other.y;
    public override bool Equals(object other) => other is HidCell cell && Equals(cell);
    public override int GetHashCode() => x * 31 + y;
}

public struct HidName
{
    public string text;
    public int id;
    public override bool Equals(object other) => other is HidName name && name.text == text;
    public override int GetHashCode() => text.Length;
}

public class HidPoint
{
    public int x;
    public HidPoint(int x) { this.x = x; }
    public override bool Equals(object other) => other != null && other.GetType() == GetType() && ((HidPoint)other).x == x;
    public override int GetHashCode() => x;
}
public class HidPoint3 : HidPoint { public HidPoint3(int x) : base(x) { } }

public class OwnEquals : BetterUdonBehaviour
{
    public void TestStructs()
    {
        HidCell a = new HidCell(1, 2), b = new HidCell(1, 2) { visits = 9 };
        Debug.Log(a.Equals(b) + " " + a.Equals((object)b) + " " + new List<HidCell> { a }.Contains(b) + " " + Array.IndexOf(new[] { a }, b));
        Dictionary<HidCell, string> cells = new Dictionary<HidCell, string> { [a] = "a" };
        cells[b] = "b";
        Debug.Log(cells.Count + cells[a] + new HashSet<HidCell> { a, b, new HidCell(2, 1) }.Count);
        HidName first = new HidName { text = "n", id = 1 }, second = new HidName { text = "n", id = 2 };
        Debug.Log(first.Equals(second) + " " + new[] { first }.Contains(second) + " " + first.Equals(new HidName { text = "m", id = 1 }));
    }

    public void TestObjects()
    {
        HidPoint a = new HidPoint(1), b = new HidPoint(1), c = new HidPoint3(1);
        object boxed = b;
        Debug.Log(Equals(a, b) + " " + object.Equals(a, c) + " " + Equals(a, null) + " " + object.Equals(null, null) + " " + ReferenceEquals(a, b));
        Debug.Log(boxed.Equals(a) + " " + a.Equals(boxed) + " " + Equals(boxed, (object)a) + " " + Equals(3, 3) + " " + Equals("a", (object)"b"));
        Debug.Log(new List<object> { a, "x", 4 }.Contains(b) + " " + new List<object> { a }.IndexOf(c));
    }
}

public class HidMaker<T> where T : new() { public T value = new T(); public T Make() => new T(); }
public class HidStarted { public int count = 3; public string name; public HidStarted() { name = "made"; } }

public class RunTimeTypes : BetterUdonBehaviour
{
    public void TestNames()
    {
        HidAnimal animal = new HidDog();
        object text = "t";
        Debug.Log(animal.GetType().Name + " " + typeof(HidCat).Name + " " + typeof(int).Name + " " + text.GetType().Name + " " + typeof(HidMaker<int>).Name);
        Debug.Log((animal.GetType() == typeof(HidDog)) + " " + (animal.GetType() == typeof(HidAnimal)) + " " + (new HidCat().GetType() != animal.GetType()));
        Debug.Log(new HidCell().GetType().Name + " " + new HidMaker<HidCat>().GetType().Name + " " + typeof(HidDog).FullName);
    }

    public void TestNewT()
    {
        HidMaker<HidStarted> maker = new HidMaker<HidStarted>();
        Debug.Log(maker.value.count + maker.Make().name + " " + new HidMaker<int>().Make() + " " + new HidMaker<Vector3>().value + " " + new HidMaker<List<int>>().Make().Count);
    }
}

public struct HidFuel
{
    public int left;
    public static bool operator true(HidFuel fuel) => fuel.left > 0;
    public static bool operator false(HidFuel fuel) => fuel.left <= 0;
}

public class HidGrid
{
    private readonly int[] _cells = new int[9];
    public int size;
    public int this[int x, int y] { get => _cells[y * 3 + x]; set => _cells[y * 3 + x] = value; }
}

public class SmallLanguageParts : BetterUdonBehaviour
{
    private readonly object _gate = new object();

    public void TestOperatorTrue()
    {
        HidFuel fuel = new HidFuel { left = 2 };
        string log = "";
        while (fuel) { log += fuel.left; fuel.left--; }
        Debug.Log(log + (fuel ? "full" : "empty"));
    }

    public void TestIndexInitializer()
    {
        HidGrid grid = new HidGrid { size = 3, [1, 2] = 5, [0, 0] = 4 };
        Debug.Log(grid[1, 2] + " " + grid[0, 0] + " " + grid[2, 2] + " " + grid.size);
    }

    public void TestLock() { lock (_gate) { Debug.Log("inside"); } }

    public void TestBinarySearch()
    {
        List<int> numbers = new List<int> { 1, 3, 5, 7 };
        string[] words = { "ant", "bee", "cat" };
        Debug.Log(numbers.BinarySearch(5) + " " + numbers.BinarySearch(4) + " " + numbers.BinarySearch(9) + " " + numbers.BinarySearch(0));
        Debug.Log(Array.BinarySearch(words, "bee") + " " + Array.BinarySearch(words, "bat") + " " + new List<float>().BinarySearch(1f));
    }
}
