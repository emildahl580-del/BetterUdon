using BetterUdon;
using UnityEngine;

/// <summary>Assigning a field of a Unity struct changes the variable, never the value it was copied from.</summary>
public class StructSetters : BetterUdonBehaviour
{
    private Vector3 _start = new Vector3(1f, 2f, 3f);

    public void TestDefaultStaysZero()
    {
        for (int i = 1; i < 3; i++)
        {
            Vector3 point;
            point.x = i;
            point.y = 0f;
            point.z = 0f;
            Debug.Log(point.ToString() + default(Vector3).ToString());
        }
    }

    public void TestParameterIsACopy()
    {
        Debug.Log(Raise(default).ToString() + Raise(default).ToString() + default(Vector3).ToString());
        Debug.Log(Raise(_start).ToString() + _start.ToString());
    }

    private static Vector3 Raise(Vector3 point)
    {
        point.y += 5f;
        return point;
    }

    public void TestIndexer()
    {
        for (int i = 0; i < 2; i++)
            Debug.Log(Shift(default, i).ToString() + default(Vector3).ToString());
    }

    private static Vector3 Shift(Vector3 point, int axis)
    {
        point[axis] = 4f;
        return point;
    }

    public void TestCopyOfVariable()
    {
        Vector3 first = _start;
        Vector3 second = first;
        second.x = 9f;
        Vector3 third = second;
        third.z = 7f;
        Debug.Log(first.ToString() + second.ToString() + third.ToString() + _start.ToString());
    }

    public void TestTwoVariablesAtOnce()
    {
        Vector3 low = _start, high = low;
        low.x -= 1f;
        high.x += 1f;
        low.y = high.x;
        Debug.Log(low.ToString() + high.ToString());
    }
}
