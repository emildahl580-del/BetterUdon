using BetterUdon;
using BetterUdon.Testing;
using UnityEngine;

public struct Weapon
{
    public int id;
    public float damage;

    public Weapon(int id, float damage)
    {
        this.id = id;
        this.damage = damage;
    }

    public void Upgrade(float amount) => damage += amount;
    public float Total(int hits) { return damage * hits; }
}

public struct Loadout
{
    public string owner;
    public Weapon main;
    public int[] ammo;
    public int Slot { get; set; }
}

public class Structs : BetterUdonBehaviour
{
    public Weapon held;
    private Loadout loadout;

    private static string Show(Weapon w) => w.id + ":" + w.damage;

    public void TestDefaults()
    {
        Debug.Log(Show(held));
        Weapon fresh = new Weapon();
        Debug.Log(Show(fresh));
        Debug.Log(loadout.owner == null);
        Debug.Log(Show(loadout.main));
        Debug.Log(Show(default(Weapon)));
    }

    public void TestAssignmentCopies()
    {
        Weapon a = new Weapon(1, 2f);
        Weapon b = a;
        b.Upgrade(3f);
        b.id = 7;
        Debug.Log(Show(a) + " " + Show(b));
        held = a;
        a.id = 50;
        Debug.Log(Show(held));
    }

    public void TestArgumentsAndReturnValuesCopy()
    {
        Weapon a = new Weapon(1, 2f);
        Weapon changed = Changed(a);
        Debug.Log(Show(a) + " " + Show(changed));
        Change(ref a);
        Debug.Log(Show(a));
    }

    private Weapon Changed(Weapon w) { w.id = 99; return w; }
    private void Change(ref Weapon w) => w.id = 42;

    public void TestNested()
    {
        loadout.owner = "Ann";
        loadout.main = new Weapon(3, 1.5f);
        loadout.main.damage *= 2;
        loadout.main.Upgrade(1f);
        loadout.Slot = 4;
        Loadout copy = loadout;
        copy.main.id = 8;
        copy.Slot++;
        Debug.Log(loadout.owner + " " + Show(loadout.main) + " " + loadout.Slot);
        Debug.Log(copy.owner + " " + Show(copy.main) + " " + copy.Slot);
    }

    public void TestReferenceFieldsAreShared()
    {
        loadout.ammo = new int[] { 1, 2 };
        Loadout copy = loadout;
        copy.ammo[0] = 10;
        Debug.Log(loadout.ammo[0]);
    }

    public void TestArrays()
    {
        Weapon[] rack = new Weapon[3];
        rack[1] = new Weapon(5, 1f);
        rack[1].damage = 4f;
        rack[2] = rack[1];
        rack[2].id++;
        Weapon taken = rack[1];
        taken.id = 0;
        Debug.Log(Show(rack[0]) + " " + Show(rack[1]) + " " + Show(rack[2]) + " " + rack[2].Total(3));
    }

    public void TestForeachCopies()
    {
        Weapon[] rack = new Weapon[] { new Weapon(1, 1f), new Weapon(2, 2f) };
        foreach (Weapon w in rack)
        {
            Weapon local = w;
            local.Upgrade(10f);
            Debug.Log(Show(local));
        }
        Debug.Log(Show(rack[0]) + " " + Show(rack[1]));
    }

    public void TestObjectInitialiser()
    {
        Weapon w = new Weapon { id = 6, damage = 0.5f };
        Debug.Log(Show(w));
    }

    public void TestEquals()
    {
        Weapon a = new Weapon(1, 2f), b = new Weapon(1, 2f), c = new Weapon(2, 2f);
        Debug.Log(a.Equals(b) + " " + a.Equals(c));
    }
}
