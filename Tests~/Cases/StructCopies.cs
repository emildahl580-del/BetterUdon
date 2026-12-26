// C# calls a struct method on a copy when the struct is not a variable: a property, a readonly field or an 'in' parameter.
using System.Collections.Generic;
using BetterUdon;
using BetterUdon.Testing;
using UnityEngine;

public struct Changing
{
    public int x;
    public Changing(int value) { x = value; }
    public void Inc() => x++;
    public int Next() { x += 10; return x; }
    public int Twice() { Inc(); Inc(); return x; }
    public int Peek() => x;
    public int Counted { get { x++; return x; } }
    public int this[int i] { get { x += i; return x; } }
}

public struct ChangingParts
{
    public Changing part;
    public readonly Changing fixedPart;
    public Changing Auto { get; set; }

    public ChangingParts(int value)
    {
        part = new Changing(value);
        fixedPart = new Changing(value);
        Auto = new Changing(value);
        fixedPart.Inc();
    }

    public void ChangeAll() { part.Inc(); fixedPart.Inc(); Auto.Inc(); }
    public int All() => part.x * 100 + fixedPart.x * 10 + Auto.x;
}

public class ChangingHolder
{
    public readonly Changing fixedPart = new Changing(1);
    public Changing Auto { get; set; }
    public ChangingHolder() { fixedPart.Inc(); this.fixedPart.Inc(); Auto.Inc(); }
}

public class StructCopies : BetterUdonBehaviour
{
    private Changing Auto { get; set; }
    private Changing Computed => _field;
    private Changing _field;
    private readonly Changing _fixed = new Changing(3);
    private static readonly Changing _fixedStatic = new Changing(4);
    private readonly ChangingParts _fixedParts = new ChangingParts(1);
    private ChangingParts _parts = new ChangingParts(2);
    private readonly Changing[] _array = { new Changing(1), new Changing(2) };

    public void TestReadonlyFields()
    {
        _fixed.Inc();
        this._fixed.Inc();
        _fixedStatic.Inc();
        Debug.Log(_fixed.x + " " + _fixed.Next() + " " + _fixed.Twice() + " " + _fixed.x + " " + _fixedStatic.x);
    }

    public void TestProperties()
    {
        Auto.Inc();
        this.Auto.Inc();
        Computed.Inc();
        Debug.Log(Auto.x + " " + Auto.Next() + " " + Auto.Peek() + " " + _field.x);
    }

    public void TestParts()
    {
        _fixedParts.part.Inc();
        _fixedParts.Auto.Inc();
        _fixedParts.ChangeAll();
        _parts.part.Inc();
        _parts.fixedPart.Inc();
        _parts.ChangeAll();
        ChangingHolder holder = new ChangingHolder();
        holder.fixedPart.Inc();
        holder.Auto.Inc();
        Debug.Log(_fixedParts.All() + " " + _parts.All() + " " + holder.fixedPart.x + holder.Auto.x);
    }

    private static int Read(in Changing value)
    {
        value.Inc();
        return value.x + value.Next();
    }

    public void TestInParameters()
    {
        Changing value = new Changing(1);
        Debug.Log(Read(value) + Read(in value));
        Debug.Log(value.x);
    }

    public void TestVariablesChange()
    {
        _field.Inc();
        this._field.Inc();
        _array[0].Inc();
        List<Changing> list = new List<Changing>(_array);
        list[0].Inc();
        Debug.Log(_field.x + " " + _array[0].x + " " + list[0].x);

        foreach (Changing item in _array)
        {
            item.Inc();
            Debug.Log(item.x);
        }

        Debug.Log(_array[0].x);
    }

    public void TestAccessors()
    {
        Debug.Log(_field.Counted + " " + _field.x + " " + _field[3] + " " + _field.x);
        Debug.Log(_fixed.Counted + " " + _fixed.x + " " + _fixed[3] + " " + _fixed.x);
        Debug.Log(Auto.Counted + " " + Auto.x + " " + Auto[3] + " " + Auto.x);
    }

    private Vector3 AutoVector { get; set; } = new Vector3(3, 0, 0);
    private readonly Vector3 _fixedVector = new Vector3(5, 0, 0);
    private Vector3 _vector = new Vector3(7, 0, 0);

    public void TestUnityStructs()
    {
        AutoVector.Set(1, 1, 1);
        this.AutoVector.Set(1, 1, 1);
        _fixedVector.Set(1, 1, 1);
        this._fixedVector.Set(1, 1, 1);
        _vector.Set(9, 1, 1);
        Debug.Log(AutoVector.x + " " + _fixedVector.x + " " + _vector.x);
    }
}

public struct Replaced
{
    public int x;
    public void Reset() => this = default;
    public void To(int value) { this = new Replaced { x = value }; x++; }
}

public struct ReplacedInside { public Replaced part; }

public class ReplacedHolder
{
    public Replaced part;
    public Replaced[] array = new Replaced[1];
}

public class ReplacedTarget : BetterUdonBehaviour
{
    public Replaced part = new Replaced { x = 5 };
    public ReplacedInside outer;
    public Replaced[] array = new Replaced[2];
}

public class AssignThis : BetterUdonBehaviour
{
    public ReplacedTarget target;
    private readonly Replaced[] _array = new Replaced[2];
    private ReplacedInside _outer;
    private static Replaced _static;

    private static void Change(ref Replaced value) => value.To(10);

    public void TestStoredStructs()
    {
        _array[0].To(1);
        _outer.part.To(2);
        _static.To(3);
        ReplacedHolder holder = new ReplacedHolder();
        holder.part.To(4);
        holder.array[0].To(5);
        Debug.Log(_array[0].x + " " + _outer.part.x + " " + _static.x + " " + holder.part.x + " " + holder.array[0].x);
    }

    public void TestVariables()
    {
        Replaced local = new Replaced();
        local.To(6);
        System.Action change = () => local.To(8);
        change();
        Debug.Log(local.x);
        Change(ref local);
        Debug.Log(local.x);
        ref Replaced element = ref _array[1];
        element.To(11);
        Debug.Log(_array[1].x);
    }

    public void TestOtherBehaviour()
    {
        target.part.Reset();
        target.outer.part.To(4);
        target.array[0].To(5);
        Debug.Log(target.part.x + " " + target.outer.part.x + " " + target.array[0].x);
    }
}

public class UnboxedStructs : BetterUdonBehaviour
{
    public void TestCast()
    {
        object box = new Changing(1);
        Changing value = (Changing)box;
        value.Inc();
        ((Changing)box).Inc();
        object same = (Changing)box;
        Changing other = (Changing)same;
        other.Inc();
        Debug.Log(value.x + " " + ((Changing)box).x + " " + ((Changing)same).x + " " + other.x);
    }

    public void TestLoop()
    {
        object[] boxes = { new Changing(1), new Changing(2) };

        foreach (Changing item in boxes)
        {
            item.Inc();
            Debug.Log(item.x);
        }

        Debug.Log(((Changing)boxes[0]).x + " " + ((Changing)boxes[1]).x);
    }
}
