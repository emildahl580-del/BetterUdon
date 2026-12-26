// The examples of README.md and Documentation~/index.md. Change them together.
using BetterUdon;
using System;
using System.Collections.Generic;
using System.Linq;
using BetterUdon.Testing;
using UnityEngine;
using VRC.SDK3.UdonNetworkCalling;
using VRC.Udon.Common.Interfaces;

public struct Item
{
    public string name;
    public int value;

    public Item(string name, int value)
    {
        this.name = name;
        this.value = value;
    }

    public void Upgrade(int amount)
    {
        value += amount;
    }
}

public class Backpack : BetterUdonBehaviour
{
    [BetterUdonSynced] public int coins;

    public List<Item> items;
    public Dictionary<string, int> counts;

    public event Action<Item> ItemAdded;

    private void Start()
    {
        items = new List<Item>();
        counts = new Dictionary<string, int>();

        Add(new Item("Sword", 10));
        Add(new Item("Potion", 3));
    }

    public void Add(Item item)
    {
        items.Add(item);
        counts[item.name] = counts.ContainsKey(item.name) ? counts[item.name] + 1 : 1;
        ItemAdded?.Invoke(item);
    }

    public Item Best()
    {
        Item best = items[0];

        foreach (Item item in items)
        {
            if (item.value > best.value)
                best = item;
        }

        return best;
    }

    public void SellBest()
    {
        Item item = Best();
        coins += item.value;
        items.Remove(item);
        RequestSerialization();
    }

    public string Rarity(Item item) => item.value switch
    {
        > 50 => "rare",
        > 10 => "uncommon",
        _ => "common",
    };

    public void TestBackpack()
    {
        ItemAdded += added => Debug.Log("added " + added.name);
        Item shield = new Item("Shield", 8);
        shield.Upgrade(50);
        Add(shield);
        Add(new Item("Potion", 12));
        Debug.Log(counts["Potion"] + " " + Best().name + " " + Rarity(Best()) + " " + Rarity(items[0]) + " " + Rarity(items[3]));
        SellBest();
        Debug.Log(coins + " " + items.Count + " " + Best().name);
    }
}

public class DocDelegates : BetterUdonBehaviour
{
    private int count;
    private void OnOpen() => Debug.Log("open");
    private void OnClose() => Debug.Log("close");

    public void TestCollections()
    {
        List<Action> callbacks = new List<Action>();
        callbacks.Add(OnOpen);
        callbacks.Add(() => count++);
        callbacks[0]();
        callbacks[1]();

        Dictionary<string, Action> map = new Dictionary<string, Action>();
        map["open"] = OnOpen;
        map["open"] += OnClose;
        map["open"]();

        Action[] array = callbacks.ToArray();
        array[1]();
        Debug.Log(count + " " + array.Length);
    }

    private class CallbackBox
    {
        private readonly Action<Transform> _action;
        public CallbackBox(Action<Transform> action) { _action = action; }
        public void Run(Transform thing) => _action(thing);
    }

    private Action onReady;
    private new Func<int, int> transform;

    private void Ready() { Debug.Log("Ready"); }

    public void TestConfigure()
    {
        onReady = Ready;
        onReady += () => Debug.Log("ready");

        transform = value => value * 2;

        var item = new CallbackBox((Transform thing) => thing.localPosition = Vector3.one);
        onReady();
        item.Run(base.transform);
        Debug.Log(transform(4) + " " + base.transform.localPosition);
    }

    private T Same<T>(T value) => value;

    public void TestGenericDelegate()
    {
        Func<int, int> f = Same;
        Debug.Log(f(3));
    }
}

public class DocCollections : BetterUdonBehaviour
{
    public void TestKeys()
    {
        int sum = 0;
        Dictionary<int, string> map = new Dictionary<int, string>();
        map[1] = "one";
        map[2] = "two";

        Dictionary<int, string>.KeyCollection keys = map.Keys;
        int count = keys.Count;
        if (keys.Contains(2)) { Debug.Log("has 2"); }
        int[] copy = keys.ToArray();

        foreach (int key in keys)
            sum += key;
        Debug.Log(count + " " + copy.Length + " " + sum);
    }

    private T Identity<T>(T value) => value;

    public void TestGenerics()
    {
        int a = Identity(7);
        string b = Identity("hello");
        Debug.Log(a + b);
    }

    private int Factorial(int n) => n <= 1 ? 1 : n * Factorial(n - 1);
    private bool IsEven(int n) => n == 0 || IsOdd(n - 1);
    private bool IsOdd(int n) => n != 0 && IsEven(n - 1);

    public void TestRecursion() => Debug.Log(Factorial(6) + " " + IsEven(7) + " " + IsEven(8));

    private IEnumerable<int> Numbers(int count)
    {
        for (int i = 0; i < count; i++)
            yield return i;
    }

    public void TestIterators()
    {
        int total = 0;
        foreach (int number in Numbers(4))
            total += number;
        Debug.Log(total + " " + Numbers(9).Where(i => i > 2).Sum());
    }
}

public class DocEnemy : BetterUdonBehaviour
{
    public int Health { get; set; } = 25;
    public void Damage(int amount) => Health -= amount;
}

public class DocPatterns : BetterUdonBehaviour
{
    [Use(typeof(DocEnemy))] public BetterUdonBehaviour target;

    public void TestPatterns()
    {
        if (target is DocEnemy enemy)
            enemy.Damage(10);

        if (target is DocEnemy { Health: > 0 })
            Debug.Log("alive");

        int health = ((DocEnemy)target).Health;
        string label = health switch
        {
            > 75 => "healthy",
            > 25 => "hurt",
            _ => "critical",
        };
        Debug.Log(label);
    }
}

public interface IDocDamageable
{
    void Damage(int amount);
    int Health { get; }
}

public class DocTarget : BetterUdonBehaviour, IDocDamageable
{
    public int health;
    public virtual void Damage(int amount) => health -= amount;
    public virtual int Health => health;
}

public class DocArmoredTarget : DocTarget
{
    public override void Damage(int amount) => health -= amount / 2;
    public override int Health => health;
}

public class DocShooter : BetterUdonBehaviour
{
    [Use(typeof(DocTarget), typeof(DocArmoredTarget))] public DocTarget[] targets;

    public void TestDispatch()
    {
        foreach (IDocDamageable target in targets)
        {
            target.Damage(10);
            Debug.Log(target.Health);
        }
    }
}

public class DocLever : BetterUdonBehaviour
{
    public bool pulled = true;
    public int uses;
    public int Total { get; set; }
    public int Play(int times) => times * 2;
    public int this[int index] => uses + index;
}

public class DocLeverDoor : BetterUdonBehaviour
{
    public DocLever lever;

    public void Open()
    {
        if (!lever.pulled)
            return;

        lever.uses = lever.uses + 1;
        lever.Total = 5;
        int marks = lever.Play(3);
        marks += lever[0];
        Debug.Log(marks + " " + lever.Total);
    }

    public void TestOpen() => Open();
}

public struct DocSample
{
    public int hits;
    public float seconds;
}

public class DocSyncDoor : BetterUdonBehaviour
{
    [BetterUdonSynced] public bool open;
    [BetterUdonSynced] public DocSample state;
    [BetterUdonSynced(OnChange = nameof(OnHealthChanged))] public int health;

    private void OnHealthChanged() => Debug.Log("health " + health);

    [NetworkCallable(30)]
    public void Apply(int amount, string label) => Debug.Log(amount + label);
    public void Open() => Debug.Log("opened");

    public void TestToggle()
    {
        TakeOwnership();
        open = !open;
        RequestSerialization();
        SendCustomNetworkEvent(NetworkEventTarget.All, nameof(Apply), 9, "net");
        SendCustomNetworkEvent(NetworkEventTarget.All, "Open");
        Debug.Log(open);
    }
}
