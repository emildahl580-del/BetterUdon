// Virtual and interface calls, and calls between behaviours.
using BetterUdon;
using BetterUdon.Testing;
using UnityEngine;

public interface INamed { string GetName(); }

public abstract class Shape : BetterUdonBehaviour, INamed
{
    public float size = 2f;
    public abstract float Area();
    public virtual string Describe() => "shape " + Area();
    public virtual int Corners { get { return 0; } }
    public string GetName() { return "shape"; }
}

public class Square : Shape
{
    public override float Area() => size * size;
    public override int Corners { get { return 4; } }
}

public class Circle : Shape
{
    public override float Area() => size * 3f;
    public override string Describe() => "circle, " + base.Describe();
}

public class ShapeUser : BetterUdonBehaviour
{
    [Use(typeof(Square))] public Shape first;
    [Use(typeof(Circle))] public Shape second;

    public void TestAbstractAndVirtualMethods()
    {
        Debug.Log(first.Area() + " " + second.Area());
        Debug.Log(first.Describe());
        Debug.Log(second.Describe());
    }

    public void TestVirtualProperty()
    {
        Debug.Log(first.Corners + " " + second.Corners);
    }

    public void TestDispatchReadsReceiverState()
    {
        second.size = 5f;
        Debug.Log(first.Area() + " " + second.Area());
    }

    public void TestInterfaceCall()
    {
        INamed named = first;
        Debug.Log(named.GetName());
    }

    public void TestTypeTest()
    {
        Debug.Log((first is Circle) + " " + (second is Circle));
    }
}

public class SquareAlone : Shape
{
    public override float Area() => size;
    public void TestOwnVirtualCall() => Debug.Log(Describe());
}

public class Counter : BetterUdonBehaviour
{
    public int count = 10;
    private int secret = 5;
    public Weight weight;
    public int Auto { get; set; }

    public int Doubled { get { return count * 2; } }
    public int Add(int amount) { count += amount; secret++; return count + secret; }
    public void Bump() => count++;
}

public struct Weight { public float kilos; }

public class CounterUser : BetterUdonBehaviour
{
    [SerializeField] private Counter first;
    [SerializeField] private Counter second;
    public int count = 1000;

    public void TestFieldsBelongToTheirInstance()
    {
        first.count = 3;
        first.count += 4;
        Debug.Log(first.count + " " + second.count + " " + count);
    }

    public void TestMethodWithArgumentsAndResult()
    {
        Debug.Log(first.Add(5));
        Debug.Log(first.Add(5));
        Debug.Log(second.Add(1));
        Debug.Log(count);
    }

    public void TestProperties()
    {
        first.Auto = 7;
        Debug.Log(first.Auto + " " + second.Auto + " " + first.Doubled);
    }

    public void TestStructField()
    {
        Weight weight = first.weight;
        weight.kilos = 3f;
        Debug.Log(first.weight.kilos);
        first.weight = weight;
        weight.kilos = 4f;
        Debug.Log(first.weight.kilos + " " + second.weight.kilos);
    }

    public void TestCustomEvent()
    {
        first.SendCustomEvent("Bump");
        first.SendCustomEvent(nameof(Counter.Bump));
        Debug.Log(first.count);
    }

    public void TestProgramVariables()
    {
        first.SetProgramVariable("count", 77);
        Debug.Log(first.GetProgramVariable("count"));
        Debug.Log(first.count);
    }

    public void TestGetComponent()
    {
        Counter found = first.gameObject.GetComponent<Counter>();
        found.count = 12;
        Debug.Log(first.count);
        Debug.Log(gameObject.GetComponent<Counter>() == null);
    }
}
