using BetterUdon;
using UnityEngine;

public struct PropertyPoint
{
    public int x;
    public int y;

    public PropertyPoint(int x, int y)
    {
        Tag = 1;
        this.x = x;
        this.y = y;
    }

    public int Tag { get; set; }
    public int Sum => x + y;
    public int Twice { get { return Sum * 2; } }
    public int Doubled { get => x * 2; set { x = value / 2; } }
    public static PropertyPoint Example => new PropertyPoint(7, 8);

    public int Total() => Sum + Twice + this.Sum;

    public void Retag()
    {
        Tag += 5;
        Tag++;
    }
}

public struct PropertyHolder
{
    public PropertyPoint point;

    public int Deep => point.Sum + 1;
    public PropertyPoint Copy => point;
}

public class StructProperties : BetterUdonBehaviour
{
    public void TestComputed()
    {
        PropertyPoint point = new PropertyPoint(3, 4);
        Debug.Log(point.Sum);
        Debug.Log(point.Twice);
        Debug.Log(point.Total());
        Debug.Log(PropertyPoint.Example.Sum);
    }

    public void TestSetter()
    {
        PropertyPoint point = new PropertyPoint(3, 4);
        point.Doubled = 20;
        Debug.Log(point.x);
        point.Doubled += 2;
        Debug.Log(point.x + "," + point.Doubled);

        PropertyPoint[] points = { point, point };
        points[1].Doubled = 2;
        Debug.Log(points[0].Sum + "," + points[1].Sum);
    }

    public void TestAutoPropertyInsideStruct()
    {
        PropertyPoint point = new PropertyPoint(3, 4);
        PropertyPoint copy = point;
        point.Retag();
        Debug.Log(point.Tag + "," + copy.Tag);
    }

    public void TestPropertyReturnsCopy()
    {
        PropertyHolder holder = new PropertyHolder();
        holder.point = new PropertyPoint(1, 2);
        PropertyPoint copy = holder.Copy;
        copy.x = 100;
        Debug.Log(holder.Deep + "," + holder.point.x + "," + copy.Sum);
    }
}
