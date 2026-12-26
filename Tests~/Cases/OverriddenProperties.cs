// Properties that a behaviour or class overrides, used by the code of the base type.
using BetterUdon;
using BetterUdon.Testing;
using UnityEngine;

public abstract class OverridableTool : BetterUdonBehaviour
{
    private int _charge = 1;
    private int hidden = 2;
    public abstract string Label { get; }
    public virtual int Power { get; set; } = 5;
    public virtual int Charge { get => _charge; set => _charge = value; }
    protected virtual int Level { get; set; } = 1;

    public string Use()
    {
        Power += 1;
        this.Power++;
        Charge *= 3;
        this.Charge--;
        Level++;
        hidden++;
        return Label + " " + this.Label + " " + Power + " " + this.Charge + " " + Level + " " + _charge + " " + hidden;
    }
}

public class OverridingDrill : OverridableTool
{
    public int written;
    private int hidden = 40;
    public override string Label => "drill" + hidden;
    public override int Power { get => base.Power * 10; set { written += value; base.Power = value; } }
    public override int Charge { get => base.Charge + 100; }
    protected override int Level { get; set; } = 70;
    public string Own()
    {
        hidden++;
        Charge = 7;
        return Power + " " + Charge + " " + base.Level + " " + Level + " " + written + " " + hidden;
    }

    public void TestOwnCode()
    {
        Debug.Log(Use());
        Debug.Log(Own());
    }
}

public class OverridingHammer : OverridingDrill
{
    public override string Label => "hammer, " + base.Label;
    public void TestOwnCode2() => Debug.Log(Use() + " " + Own());
}

public class OverriddenPropertiesOfBehaviours : BetterUdonBehaviour
{
    public OverridingDrill drill;
    [Use(typeof(OverridingHammer))] public OverridableTool hammer;

    public void TestThroughReference()
    {
        Debug.Log(drill.Use() + " " + drill.Own());
        hammer.Charge = 3;
        hammer.Power = 2;
        Debug.Log(hammer.Use() + " " + hammer.Charge + " " + hammer.Power + " " + ((OverridingDrill)hammer).Own());
    }
}

public class IndexedRow
{
    protected int shift = 1;
    public virtual int this[int i] { get => shift + i; set => shift = value * i; }
}

public class IndexedRowOverride : IndexedRow
{
    public override int this[int i] { get => base[i] * 2; set { base[i] = value + 1; } }
}

public class IndexedRowSetterOnly : IndexedRow
{
    public override int this[int i] { set { base[i] += value; } }
}

public class BaseIndexers : BetterUdonBehaviour
{
    public void TestBaseIndexer()
    {
        foreach (IndexedRow row in new[] { new IndexedRow(), new IndexedRowOverride(), new IndexedRowSetterOnly() })
        {
            row[2] = 5;
            row[1]++;
            Debug.Log(row[3]);
        }
    }
}

public struct TargetHit { public int damage; }

public class TargetWithHit : BetterUdonBehaviour
{
    private TargetHit _last = new TargetHit { damage = 4 };
    public TargetHit Last => _last;
}

public class MemberOfComputedStruct : BetterUdonBehaviour
{
    public TargetWithHit target;
    public void TestRead() => Debug.Log(target.Last.damage + 1);
}

public struct ScaledValue { public float half; public ScaledValue(int value) { half = value * 0.5f; } }

public class FieldsUnityDoesNotSave : BetterUdonBehaviour
{
    [System.NonSerialized] public ScaledValue cached = new ScaledValue(5);
    public readonly ScaledValue fixedValue = new ScaledValue(3);
    public void TestInitializers() => Debug.Log(cached.half + " " + fixedValue.half);
}
