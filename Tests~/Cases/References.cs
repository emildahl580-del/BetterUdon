using System.Collections.Generic;
using BetterUdon;
using BetterUdon.Testing;
using UnityEngine;

public struct RefPoint
{
    public int X, Y;
    public void Move(int by) { X += by; }
}

public class RefHolder
{
    public int Count;
    public RefPoint Point;
    public int[] Numbers = { 5, 6 };
}

public class ReferenceVariables : BetterUdonBehaviour
{
    private int _field = 3;
    private RefPoint[] _points = new RefPoint[2];

    public void TestVariables()
    {
        int a = 1;
        ref int r = ref a;
        r++;
        a *= 5;
        Debug.Log(a + " " + r);
        ref int f = ref _field;
        f = 8;
        Debug.Log(_field);
    }

    public void TestElements()
    {
        int[] numbers = { 1, 2, 3 };
        int i = 1;
        ref int second = ref numbers[i];
        i = 2;
        second += 10;
        numbers = new int[] { 0, 0, 0 };
        second++;
        Debug.Log(second + " " + numbers[1]);

        for (int j = 0; j < 3; j++)
        {
            ref int item = ref numbers[j];
            if (j == 1) continue;
            item = j * 2 + 1;
        }

        Debug.Log(numbers[0] + " " + numbers[1] + " " + numbers[2]);
    }

    public void TestStructs()
    {
        ref RefPoint point = ref _points[1];
        point.X = 4;
        point.Move(3);
        RefPoint copy = point;
        copy.X = 100;
        Debug.Log(_points[1].X + " " + point.X);
        Vector3[] vectors = new Vector3[1];
        ref Vector3 v = ref vectors[0];
        v.y = 2;
        v += new Vector3(1, 1, 1);
        Debug.Log(vectors[0].y);
    }

    public void TestObjects()
    {
        RefHolder holder = new RefHolder();
        ref int count = ref holder.Count;
        ref RefPoint point = ref holder.Point;
        ref int number = ref holder.Numbers[1];
        holder.Numbers = null;
        count = 3;
        point.Y = 9;
        Bump(ref number);
        Bump(ref count);
        Debug.Log(holder.Count + " " + holder.Point.Y + " " + number);
    }

    private void Bump(ref int value)
    {
        ref int same = ref value;
        same += 1;
    }
}

[ExpectCompileError("'ref' is only supported for arguments")]
public class ReferenceMoved : BetterUdonBehaviour
{
    public void TestMoved()
    {
        int a = 1, b = 2;
        ref int r = ref a;
        r = ref b;
        r = 5;
        Debug.Log(a + b);
    }
}

public class RefBuilt
{
    public int Total;

    public RefBuilt(ref int next, out string name)
    {
        Total = next++;
        name = "n" + next;
    }

    public RefBuilt(ref int next) : this(ref next, out string name) { Total += name.Length; }
}

public class ReferenceConstructors : BetterUdonBehaviour
{
    public void TestConstructors()
    {
        int next = 4;
        RefBuilt first = new RefBuilt(ref next, out string name);
        RefBuilt second = new RefBuilt(ref next);
        new RefBuilt(ref next, out _);
        Debug.Log(first.Total + " " + second.Total + " " + next + name);
    }
}

public interface IRefGreeter
{
    string Name { get; }
    string Greet() => "hello " + Name;
    string GreetTwice() => Greet() + this.Greet();
    int Count { get; set; }
    int Double => Count * 2;
    void Add(int by) { Count += by; this.Count++; }
}

public class RefQuiet : IRefGreeter { public int Count { get; set; } public string Name => "quiet"; }

public class RefPolite : IRefGreeter
{
    public string Name => "polite";
    public int Double => -1;
    private int _count = 10;
    public int Count { get => _count; set => _count = value * 2; }
    public string Greet() => "good day " + Name;
}

public class ReferenceDefaults : BetterUdonBehaviour, IRefGreeter
{
    public string Name => "behaviour";
    public int Count { get; set; }

    public void TestDefaults()
    {
        foreach (IRefGreeter greeter in new IRefGreeter[] { new RefQuiet(), new RefPolite(), this })
        {
            Debug.Log(greeter.Greet() + greeter.GreetTwice());
            greeter.Add(3);
            Debug.Log(greeter.Count + " " + greeter.Double);
        }
    }
}
