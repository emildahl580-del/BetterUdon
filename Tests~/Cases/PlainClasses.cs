using System;
using System.Collections.Generic;
using BetterUdon;
using BetterUdon.Testing;
using UnityEngine;

public struct PlainStats
{
    public int armor;
    public PlainEnemy owner;

    public void Raise() { armor++; }
    public void RaiseTwice() { Raise(); this.Raise(); }
}

public class PlainEnemy
{
    public static int Created;
    public string name = "enemy";
    public int health = 10;
    public PlainStats stats;
    public Vector3 position = new Vector3(1, 2, 3);
    public PlainEnemy target;
    public List<int> hits = new List<int>();
    private readonly int _id = Created++;

    public int Level { get; set; } = 1;
    public int Id => _id;
    public bool IsAlive => health > 0;
    public int Health { get { return health; } set { health = value < 0 ? 0 : value; } }

    public event Action<int> Damaged;

    public PlainEnemy() { }
    public PlainEnemy(string name) : this(name, 20) { hits.Add(-1); }
    public PlainEnemy(string name, int health) { this.name = name; this.health = health; }

    public bool Damage(int amount)
    {
        Health -= amount;
        hits.Add(amount);
        Damaged?.Invoke(amount);
        return !IsAlive;
    }

    public PlainEnemy Rename(string value) { name = value; return this; }
    public PlainEnemy Self() => this;
    public static PlainEnemy Make(int level) => new PlainEnemy("made", level) { Level = level, target = new PlainEnemy() };
    public Func<int> Reader() => () => health;
    public Func<int, bool> Hitter() => Damage;
    public override string ToString() => name + ":" + health;
}

public class PlainEmpty { }

public class PlainKey : IEquatable<PlainKey>, IComparable<PlainKey>
{
    public int value;
    public PlainKey(int value) { this.value = value; }
    public bool Equals(PlainKey other) => other != null && other.value == value;
    public override bool Equals(object other) => other is PlainKey key && Equals(key);
    public override int GetHashCode() => value;
    public int CompareTo(PlainKey other) => value - other.value;
    public static PlainKey operator +(PlainKey a, PlainKey b) => new PlainKey(a.value + b.value);
    public static implicit operator int(PlainKey key) => key.value;
}

public class PlainNode<T>
{
    public T value;
    public PlainNode<T> next;
    public PlainNode(T value, PlainNode<T> next = null) { this.value = value; this.next = next; }
    public Action<T> Setter() => Set;
    private void Set(T v) { value = v; }
    public override string ToString() => "<" + value + ">";
}

public class PlainStack<T>
{
    private PlainNode<T> _top;
    public int Count { get; private set; }
    public void Push(T value) { _top = new PlainNode<T>(value, _top); Count++; }
    public T Pop()
    {
        T value = _top.value;
        _top = _top.next;
        Count--;
        return value;
    }
}

public class PlainTree
{
    public int value;
    public PlainTree left, right;
    public PlainTree(int value) { this.value = value; }

    [RecursiveMethod]
    public void Insert(int v)
    {
        if (v < value)
        {
            if (left == null) left = new PlainTree(v);
            else left.Insert(v);
        }
        else if (right == null) right = new PlainTree(v);
        else right.Insert(v);
    }

    [RecursiveMethod]
    public int Sum()
    {
        int total = value;
        if (left != null) total += left.Sum();
        if (right != null) total += right.Sum();
        return total;
    }

    [RecursiveMethod]
    public string Walk() => (left == null ? "" : left.Walk() + ",") + value + (right == null ? "" : "," + right.Walk());
}

public class PlainClasses : BetterUdonBehaviour
{
    private PlainEnemy _boss = new PlainEnemy("boss");
    private List<PlainEnemy> _all = new List<PlainEnemy>();
    private readonly Dictionary<string, PlainEnemy> _byName = new Dictionary<string, PlainEnemy>();
    private PlainEnemy _none;
    private PlainEnemy[] _slots = new PlainEnemy[3];
    private int _seen;

    public void TestFields()
    {
        PlainEnemy a = new PlainEnemy();
        PlainEnemy b = a;
        b.health = 4;
        a.stats.armor += 3;
        a.position.y = 9;
        PlainStats copy = a.stats;
        copy.armor = 100;
        Debug.Log(a.name + a.health + a.Level + b.stats.armor + a.position.y + a.hits.Count);
        Debug.Log(a.target == null);
        Debug.Log(a == b);
        Debug.Log(a != new PlainEnemy());
        Debug.Log(a.Equals(b));
        Debug.Log(ReferenceEquals(a, b));
    }

    public void TestMethods()
    {
        PlainEnemy a = new PlainEnemy("a");
        Debug.Log(a.Damage(5));
        Debug.Log(a.Damage(50));
        Debug.Log(a.health + "/" + a.hits.Count + "/" + a.hits[0]);
        Debug.Log(a.Rename("x").Self().Rename("y").name);
        a.Health -= 5;
        a.Level++;
        Debug.Log(a.Health + a.Level);
        PlainEnemy made = PlainEnemy.Make(7);
        Debug.Log(made.Level + made.name + made.target.name + made.IsAlive);
    }

    public void TestInitializersRunOnce()
    {
        PlainEnemy.Created = 40;
        PlainEnemy a = new PlainEnemy(PlainEnemy.Created.ToString(), PlainEnemy.Created);
        PlainEnemy b = new PlainEnemy("b");
        Debug.Log(a.Id + " " + b.Id + " " + PlainEnemy.Created + " " + a.health + a.name + b.hits.Count);
    }

    public void TestLoopMakesNewObjects()
    {
        for (int i = 0; i < 4; i++)
            _all.Add(new PlainEnemy("e" + i, i));
        _all[1].health = 50;
        foreach (PlainEnemy enemy in _all)
        {
            enemy.health++;
            _byName[enemy.name] = enemy;
        }
        _byName["e2"].target = _all[0];
        _all[0].name = "first";
        Debug.Log(_all[1].health + _byName["e2"].target.name + _byName["e3"].health);
        Debug.Log(_all.IndexOf(_byName["e2"]));
        Debug.Log(_all.Contains(new PlainEnemy()));
        _all.Remove(_byName["e1"]);
        Debug.Log(_all.Count);
        _slots[2] = _all[0];
        Debug.Log((_slots[0] == null) + _slots[2].name + _slots.Length);
    }

    public void TestBehaviourFields()
    {
        Debug.Log(_boss.name + _boss.health + (_none == null) + _all.Count);
        _boss.Damage(1);
        _none = _boss;
        Debug.Log(_none.health);
    }

    public void TestText()
    {
        PlainEnemy a = new PlainEnemy("a", 3), none = null;
        Debug.Log(a);
        Debug.Log("[" + a + "]" + none);
        Debug.Log($"{a} {none} {new PlainEmpty()}");
        Debug.Log(a.ToString() + new PlainEmpty().ToString());
        Debug.Log(new PlainNode<int>(4) + "" + new PlainNode<PlainEnemy>(a));
        Debug.Log("" + new PlainStack<int>());
        string text = "x";
        text += a;
        Debug.Log(text);
    }

    public void TestNullChecks()
    {
        PlainEnemy a = new PlainEnemy("a"), none = null;
        a.target = new PlainEnemy("b");
        Debug.Log(none?.name ?? "nobody");
        Debug.Log((none?.health).HasValue);
        Debug.Log(a?.health);
        Debug.Log(a?.target?.name);
        Debug.Log(a.target?.target?.name == null);
        Debug.Log(a?.target.name);
        Debug.Log(a?.target.Self().name);
        Debug.Log(a?.Self().Rename("z").target?.Level);
        Debug.Log(a?.stats.armor);
        none?.Damage(1);
        a?.target?.Damage(3);
        a?.target.hits.Add(6);
        Debug.Log(a.target.health + a.target.hits.Count);
        Debug.Log((none ?? a).name);
        none ??= a;
        Debug.Log(none == a);
    }

    public void TestReceiverIsReassigned()
    {
        PlainEnemy a = new PlainEnemy("a"), b = new PlainEnemy("b"), first = a;
        a.health = (a = b).health + 1;
        Debug.Log(first.health + " " + b.health);
        a = first;
        a.target = a = b;
        Debug.Log(first.target.name + a.name);
        PlainNode<int> list = null;
        for (int i = 0; i < 3; i++)
            list = new PlainNode<int>(i, list);
        int sum = 0;
        for (PlainNode<int> node = list; node != null; node = node.next)
            sum = sum * 10 + node.value;
        Debug.Log(sum);
        PlainNode<int> tail = list;
        while (tail.next != null) tail = tail.next;
        tail.next = tail = new PlainNode<int>(9);
        Debug.Log(list.next.next.next.value + tail.value);
    }

    public void TestEventsAndDelegates()
    {
        PlainEnemy a = new PlainEnemy("a"), b = new PlainEnemy("b");
        a.Damaged += amount => _seen += amount;
        a.Damaged += Count;
        a.Damage(3);
        b.Damage(100);
        a.Damaged -= Count;
        a.Damage(4);
        Debug.Log(_seen);
        Func<int> read = a.Reader();
        Func<int, bool> hit = a.Hitter();
        Func<int, bool> hitB = b.Damage;
        a.health = 5;
        Debug.Log(read() + " " + hit(2) + read() + hitB(1) + b.hits.Count);
        PlainNode<int> number = new PlainNode<int>(1);
        PlainNode<string> word = new PlainNode<string>("w");
        number.Setter()(5);
        word.Setter()("changed");
        Debug.Log(number.value + word.value);
    }

    private void Count(int amount) { _seen += 100; }

    public void TestGenericAndNested()
    {
        PlainStack<string> words = new PlainStack<string>();
        words.Push("a");
        words.Push("b");
        Debug.Log(words.Pop() + words.Count + words.Pop() + words.Count);
        PlainStack<PlainEnemy> enemies = new PlainStack<PlainEnemy>();
        enemies.Push(_boss);
        enemies.Pop().health = 1;
        Debug.Log(_boss.health);
    }

    public void TestRecursion()
    {
        PlainTree tree = new PlainTree(5);
        foreach (int v in new[] { 3, 8, 1, 4, 9, 7 })
            tree.Insert(v);
        Debug.Log(tree.Sum());
        Debug.Log(tree.Walk());
        Debug.Log(tree.left.Walk() + tree.value);
        Func<int> sum = tree.right.Sum;
        Debug.Log(sum());
    }

    public void TestOwnEquality()
    {
        PlainKey a = new PlainKey(1), b = new PlainKey(1), none = null;
        Debug.Log(a == b);
        Debug.Log(a.Equals(b));
        Debug.Log(a.Equals((object)b));
        Debug.Log(a.Equals("1"));
        Debug.Log(a.Equals(none));
        List<PlainKey> keys = new List<PlainKey> { null, a };
        Debug.Log(keys.IndexOf(b));
        Debug.Log(keys.Contains(null));
        Dictionary<PlainKey, string> map = new Dictionary<PlainKey, string>();
        map[a] = "one";
        Debug.Log(map[b]);
        Debug.Log((a + b).value + new PlainKey(3).CompareTo(a));
        int number = a + b;
        Debug.Log(number);
    }

    public void TestStoredAsObject()
    {
        object[] things = { new PlainEnemy("a"), new PlainKey(2), "PlainKey", 5, null, new PlainEmpty(), new string[1], ("PlainKey", 1) };
        foreach (object thing in things)
        {
            string kind = thing is PlainEnemy enemy ? enemy.name : thing is PlainKey { value: 2 } ? "key" : "other";
            PlainKey key = thing as PlainKey;
            Debug.Log(kind + (key != null) + (thing is PlainEmpty));
        }
        PlainEnemy cast = (PlainEnemy)things[0];
        cast.health = 77;
        Debug.Log(((PlainEnemy)things[0]).health);
    }

    public void TestPatterns()
    {
        PlainEnemy a = new PlainEnemy("a") { Level = 3 }, none = null;
        Debug.Log(a is { Level: 3, name: "a", target: null });
        Debug.Log(a is { Level: 4 });
        Debug.Log(none is { });
        Debug.Log(none is PlainEnemy);
        Debug.Log(a is PlainEnemy same && same == a);
        string text = a switch { { IsAlive: false } => "dead", { Level: > 2 } => "strong", _ => "weak" };
        Debug.Log(text);
    }

    public void TestStructsAndObjects()
    {
        PlainStats stats = new PlainStats { armor = 1, owner = _boss };
        PlainStats copy = stats;
        copy.owner.health = 3;
        copy.RaiseTwice();
        Debug.Log(stats.owner.health + " " + stats.armor + copy.armor);
        _boss.stats.RaiseTwice();
        _boss.stats.owner = _boss;
        Debug.Log(_boss.stats.owner.stats.armor);
        PlainStats? maybe = copy;
        Debug.Log(maybe?.armor);
        (PlainEnemy enemy, int count) pair = (_boss, 2);
        pair.enemy.name = "tuple";
        Debug.Log(_boss.name);
    }

    public void TestPassing()
    {
        PlainEnemy a = new PlainEnemy("a");
        Change(a);
        Debug.Log(a.name);
        Replace(ref a);
        Debug.Log(a.name);
        Bump(ref a.health);
        Debug.Log(a.health);
    }

    private void Change(PlainEnemy enemy) { enemy.name = "changed"; enemy = new PlainEnemy("lost"); enemy.name = "gone"; }
    private void Replace(ref PlainEnemy enemy) { enemy = new PlainEnemy("new"); }
    private void Bump(ref int value) { value += 5; }

    private Vector3[] _points = { new Vector3(3, 0, 0), new Vector3(0, 5, 0) };
    private Vector3 _own = new Vector3(0, 4, 0);

    public void TestUnityStructInsideObject()
    {
        PlainEnemy a = new PlainEnemy(), b = a;
        a.position.x += 4;
        a.position.y++;
        a.position.z = (a = new PlainEnemy()).position.x + 6;
        Debug.Log(b.position.x + " " + b.position.y + " " + b.position.z + " " + a.position.z);
        b.position.x = Lift(b);
        Debug.Log(b.position.x + " " + b.position.y);
        b.position.Set(1, 1, 1);
        _points[0].y = 7;
        _points[1].Normalize();
        _own.Normalize();
        _own.x = 2;
        Vector3 captured = _own;
        Action change = () => captured.z = 8;
        change();
        captured.x++;
        Debug.Log(b.position.x + _points[0].x + _points[0].y + _points[1].y + " " + _own.x + _own.y + captured.x + captured.z);
    }

    private float Lift(PlainEnemy enemy) { enemy.position.y = 50; return 6; }

    public void TestTextKeys()
    {
        string made = "e" + _seen;
        _byName["e0"] = _boss;
        List<string> words = new List<string> { "e0" };
        List<object> boxed = new List<object> { 5, "e0" };
        Debug.Log(_byName.ContainsKey(made) + " " + words.IndexOf(made) + boxed.IndexOf(made) + boxed.IndexOf(5 + _seen));
    }

    public void TestLists()
    {
        List<PlainEnemy> none = null;
        Debug.Log(none?.Count);
        Debug.Log(_all?.Count);
        none?.Add(_boss);
        _all?.Add(_boss);
        PlainEnemy[] array = _all.ToArray();
        array[0].health = 2;
        Debug.Log(_boss.health + array.Length);
        Debug.Log(_boss?.hits?.Count);
    }
}

public class PlainOwner : BetterUdonBehaviour
{
    public PlainEnemy enemy;
    public List<PlainEnemy> list = new List<PlainEnemy>();
    public PlainEnemy Current { get; set; }
    public int damage = 2;
    public void Give(PlainEnemy given) { enemy = given; list.Add(given); given.health += damage; }
    public string Describe() => enemy + "/" + list.Count;
}

public class PlainReference
{
    public PlainOwner owner;
    public PlainReference(PlainOwner owner) { this.owner = owner; }
    public string Ask() => owner.Describe() + owner.damage;
}

public class PlainAcross : BetterUdonBehaviour
{
    public PlainOwner other;
    public int damage = 90;

    public void TestOtherBehaviour()
    {
        PlainEnemy mine = new PlainEnemy("mine", 5);
        other.Current = mine;
        other.enemy = mine;
        Debug.Log(other.enemy.name + (other.Current == mine));
        other.enemy.health = 30;
        Debug.Log(mine.health);
        Debug.Log(new PlainReference(other).Ask());
    }
}

public class PlainGiven : BetterUdonBehaviour
{
    public PlainOwner other;
    public void Start() { other.list = new List<PlainEnemy>(); }
    public void TestGive()
    {
        PlainEnemy mine = new PlainEnemy("mine", 5);
        other.Give(mine);
        Debug.Log(mine.health + other.Describe() + (other.list[0] == mine));
    }
}

public class PlainParent { public int value = 1; }
public class PlainChild : PlainParent { }

[ExpectCompileError("Inheritance between your own classes is not supported yet")]
public class PlainInheritance : BetterUdonBehaviour
{
    public void TestValue() { Debug.Log(new PlainChild().value); }
}

public interface IPlainNamed { string Name { get; } int Size(int by); }
public class PlainNamed : IPlainNamed
{
    public string Name => "named";
    public int Size(int by) => by * 2;
}

[ExpectCompileError("Interfaces of your own classes are not supported yet")]
public class PlainInterface : BetterUdonBehaviour
{
    public void TestValue() { IPlainNamed named = new PlainNamed(); Debug.Log(named.Name); }
}

public class PlainConstraint : BetterUdonBehaviour
{
    private string Describe<T>(T thing) where T : IPlainNamed => thing.Name + thing.Size(3);
    public void TestConstraint() { Debug.Log(Describe(new PlainNamed())); }
}

public class PlainEndless { public PlainEndless next = new PlainEndless(); }

[ExpectCompileError("which would never end")]
public class PlainEndlessUser : BetterUdonBehaviour
{
    public void TestValue() { Debug.Log(new PlainEndless().next == null); }
}

public class PlainChain
{
    public PlainChain next;
    public PlainChain(int count) { if (count > 0) next = new PlainChain(count - 1); }
}

[ExpectCompileError("Create it outside the constructor")]
public class PlainChainUser : BetterUdonBehaviour
{
    public void TestValue() { Debug.Log(new PlainChain(2).next == null); }
}
