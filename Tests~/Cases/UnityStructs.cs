using BetterUdon;
using BetterUdon.Testing;
using UnityEngine;

public struct Mover
{
    public Vector3 direction;
    public void Turn() => direction.Normalize();
}

/// <summary>The real VM drops what a method changes in its receiver, so the compiler assigns the new value.</summary>
public class UnityStructs : BetterUdonBehaviour
{
    private Vector3 _field = new Vector3(0, 4, 0);
    private readonly Vector3 _fixed = new Vector3(0, 4, 0);
    private Vector3[] _array = { new Vector3(3, 0, 0), new Vector3(0, 5, 0) };
    private int _calls;

    public void TestVectors()
    {
        Vector3 v = new Vector3(0, 0, 5);
        v.Normalize(); Debug.Log(v);
        v.Set(1, 2, 3); Debug.Log(v);
        v.Scale(new Vector3(2, 3, 4)); Debug.Log(v);
        Vector2 flat = new Vector2(0, 9);
        flat.Normalize(); Debug.Log(flat);
        flat.Set(3, 4); flat.Scale(flat); Debug.Log(flat);
        Quaternion q = new Quaternion(0, 0, 3, 4);
        q.Normalize(); Debug.Log(q.z > 0.59f && q.z < 0.61f);
        q.Set(1, 2, 3, 4); Debug.Log(q.w);
    }

    public void TestPlaces()
    {
        _field.Normalize(); Debug.Log(_field);
        this._field.Set(1, 1, 1); Debug.Log(_field);
        _fixed.Normalize(); Debug.Log(_fixed);
        _array[Next()].Normalize(); Debug.Log(_array[0].x + " " + _array[1].y + " " + _calls);
        Mover mover = new Mover { direction = new Vector3(7, 0, 0) };
        mover.Turn(); Debug.Log(mover.direction);
        mover.direction.Set(1, 2, 3); Debug.Log(mover.direction);
        Move(ref _field); Debug.Log(_field);
    }

    public void TestOrder()
    {
        Vector3 v = new Vector3(1, 1, 1);
        v.Scale(Change(ref v)); Debug.Log(v);
        v.Set(v.y, v.z, v.x + Next()); Debug.Log(v);
        _field.Scale(ChangeField()); Debug.Log(_field);
        for (int i = 0; i < 3; i++) v.Set(v.x + i, v.y, i);
        Debug.Log(v);
    }

    public void TestBounds()
    {
        Bounds b = new Bounds(new Vector3(0, 0, 0), new Vector3(2, 2, 2));
        b.Encapsulate(new Vector3(5, 0, 0)); Print(b);
        b.Encapsulate(new Bounds(new Vector3(0, 9, 0), new Vector3(2, 2, 2))); Print(b);
        b.Expand(2); Print(b);
        b.Expand(new Vector3(0, 0, 4)); Print(b);
        b.SetMinMax(new Vector3(1, 1, 1), new Vector3(3, 5, 7)); Print(b);
    }

    public void TestPlane()
    {
        Plane p = new Plane(new Vector3(0, 1, 0), 2);
        p.Flip(); Debug.Log(p.normal.y + " " + p.distance);
        p.Translate(new Vector3(0, 3, 0)); Debug.Log(p.distance);
    }

    private void Print(Bounds b) => Debug.Log(b.center + " " + b.size);
    private int Next() => ++_calls;
    private void Move(ref Vector3 v) => v.Set(8, 8, 8);
    private Vector3 Change(ref Vector3 v) { v = new Vector3(5, 6, 7); return new Vector3(2, 2, 2); }
    private Vector3 ChangeField() { _field = new Vector3(3, 3, 3); return new Vector3(2, 2, 2); }
}
