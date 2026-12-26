using BetterUdon;
using UnityEngine;

public struct ArrayInitPoint
{
    public int x;
    public int y;

    public ArrayInitPoint(int x, int y)
    {
        this.x = x;
        this.y = y;
    }
}

public class ArrayInitializers : BetterUdonBehaviour
{
    private int[] numbers = { 4, 5, 6 };
    private string[] names = { "a", "b" };
    private ArrayInitPoint[] points = { new ArrayInitPoint(1, 2), new ArrayInitPoint(3, 4) };

    public void TestLocals()
    {
        int[] ints = { 1, 2, 3 };
        float[] floats = { 1, 2.5f };
        string[] strings = { "x", null, "z" };
        int[] empty = { };
        int[][] jagged = { new[] { 1, 2 }, new int[] { 3 } };
        ArrayInitPoint[] structs = { new ArrayInitPoint(1, 2) };
        structs[0].x = 9;

        Debug.Log(ints[0] + ints[1] + ints[2]);
        Debug.Log(floats[0] + floats[1]);
        Debug.Log(strings[0] + strings[2] + (strings[1] == null));
        Debug.Log(empty.Length);
        Debug.Log(jagged[1][0] + jagged[0].Length);
        Debug.Log(structs[0].x);
    }

    public void TestFields()
    {
        numbers[0] = 40;
        Debug.Log(numbers[0] + numbers[2] + numbers.Length);
        Debug.Log(names[1]);
        Debug.Log(points[0].x + points[1].y);
    }

    public void TestNewArrayPerIteration()
    {
        int[] previous = null;

        for (int i = 0; i < 3; i++)
        {
            int[] current = { i, i * 2 };
            current[0] += 10;
            Debug.Log(current[0] + ":" + current[1] + ":" + (previous != null ? previous[0] : -1));
            previous = current;
        }
    }
}
