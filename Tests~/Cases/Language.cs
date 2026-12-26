// Expressions, statements and calls.
using BetterUdon;
using BetterUdon.Testing;
using UnityEngine;

public class FieldInitialisers : BetterUdonBehaviour
{
    public int counter = 5;
    [SerializeField] private float ratio = 0.5f;
    public string label = "start";
    public int[] numbers = new int[] { 3, 1, 2 };
    public Color tint = new Color(1f, 0.5f, 0f);
    private const int Limit = 9;

    public void TestValues()
    {
        Debug.Log(counter + " " + ratio + " " + label + " " + Limit);
        Debug.Log(numbers.Length + " " + numbers[0] + numbers[1] + numbers[2]);
        Debug.Log(tint);
    }
}

public class StartRuns : BetterUdonBehaviour
{
    private int value;
    private void Start() => value = 41;

    public void TestStartRunsBeforeOtherEvents()
    {
        value++;
        Debug.Log(value);
    }
}

public class Operators : BetterUdonBehaviour
{
    public int a = 17, b = 5;
    public float f = 2.5f;
    public bool yes = true, no;

    public void TestIntegerArithmetic()
    {
        Debug.Log(a + b);
        Debug.Log(a - b);
        Debug.Log(a * b);
        Debug.Log(a / b);
        Debug.Log(-a / b);
        Debug.Log(a % b);
        Debug.Log(-a % b);
        Debug.Log((a & b) + " " + (a | b) + " " + (a ^ b) + " " + (a << 3) + " " + (-a >> 1));
    }

    public void TestMixedArithmetic()
    {
        Debug.Log(a * f);
        Debug.Log(a / f);
        double d = f;
        Debug.Log(d + a);
        long l = a;
        Debug.Log(l * 1000000000L);
    }

    public void TestCompoundAssignment()
    {
        int x = a;
        x += 3; x *= 2; x -= 1; x /= 3; x %= 8; x <<= 2; x |= 1; x &= 13; x ^= 6;
        Debug.Log(x);
        float y = f;
        y += a;
        y /= 2;
        Debug.Log(y);
    }

    public void TestIncrement()
    {
        int x = 1;
        Debug.Log(x++);
        Debug.Log(++x);
        Debug.Log(x--);
        Debug.Log(--x);
        long l = 3;
        l++;
        Debug.Log(l);
    }

    public void TestComparisons()
    {
        Debug.Log((a > b) + " " + (a < b) + " " + (a >= 17) + " " + (a <= 16) + " " + (a == 17) + " " + (a != 17));
        Debug.Log((f > 2f) + " " + (f == 2.5f));
    }

    public void TestAndNot()
    {
        Debug.Log((yes && no) + " " + (yes && yes) + " " + (no && yes) + " " + !no);
    }

    public void TestAndSkipsRightSide()
    {
        bool result = no && Noisy();
        Debug.Log(result);
        result = yes && Noisy();
        Debug.Log(result);
    }

    private bool Noisy()
    {
        Debug.Log("evaluated");
        return true;
    }

    public void TestConditional()
    {
        Debug.Log(a > b ? "bigger" : "smaller");
        float mixed = yes ? a : f;
        Debug.Log(mixed);
    }
}

public class Strings : BetterUdonBehaviour
{
    public string text = "abc";
    public int number = 3;

    public void TestConcatenation()
    {
        string s = text + number + 2.5f + 'c' + true;
        s += "!";
        Debug.Log(s);
    }

    public void TestInterpolation() => Debug.Log($"{text}: {number} and {number * 2}");

    public void TestMembers()
    {
        Debug.Log(text.Length + " " + text.ToUpper() + " " + text.Substring(1) + " " + text.Contains("bc"));
        Debug.Log(text == "abc");
        Debug.Log(number.ToString());
        Debug.Log(nameof(number));
    }

    public void TestNullHandling()
    {
        string missing = null;
        Debug.Log(missing ?? "fallback");
        Debug.Log(text ?? "fallback");
        missing ??= "assigned";
        Debug.Log(missing);
        string nothing = null;
        Debug.Log(nothing?.ToUpper() == null);
        Debug.Log(text?.ToUpper());
        Debug.Log(nothing is null);
        Debug.Log(text is not null);
    }
}

public class ControlFlow : BetterUdonBehaviour
{
    public int limit = 6;

    public void TestLoops()
    {
        int sum = 0;
        for (int i = 0; i < limit; i++)
        {
            if (i == 2) continue;
            if (i == 5) break;
            sum += i;
        }
        Debug.Log(sum);

        int n = 0;
        while (n < limit) n += 4;
        Debug.Log(n);

        do
        {
            n--;
            if (n == 6) continue;
            sum += n;
        } while (n > 5);
        Debug.Log(n + " " + sum);
    }

    public void TestNestedLoops()
    {
        string cells = "";
        for (int y = 0; y < 3; y++)
        {
            for (int x = 0; x < 3; x++)
            {
                if (x > y) break;
                cells += x + y * 3 + " ";
            }
        }
        Debug.Log(cells);
    }

    public void TestLocalIsResetEveryIteration()
    {
        for (int i = 0; i < 3; i++)
        {
            int local = 0;
            local += i;
            Debug.Log(local);
        }
    }

    public void TestSwitchStatement()
    {
        for (int i = 0; i < 5; i++)
            Debug.Log(Describe(i));
    }

    private string Describe(int value)
    {
        switch (value)
        {
            case 1:
            case 2: return "low";
            case 3: return "three";
            default: return "other";
        }
    }

    public void TestContinueInsideSwitch()
    {
        int sum = 0;
        for (int i = 0; i < 4; i++)
        {
            switch (i)
            {
                case 1: continue;
                case 2: sum += 10; break;
            }
            sum++;
        }
        Debug.Log(sum);
    }

    public void TestSwitchExpression()
    {
        for (int i = 0; i < 60; i += 15)
            Debug.Log(i switch { 0 => "none", > 40 => "rare", > 10 => "uncommon", _ => "common" });
    }

    public void TestForeachArray()
    {
        int sum = 0;
        foreach (int value in new int[] { 1, 2, 3 })
        {
            if (value == 2) continue;
            sum += value;
        }
        Debug.Log(sum);
    }
}

public class Arrays : BetterUdonBehaviour
{
    public void TestElements()
    {
        int[] values = new int[4];
        values[0] = 1;
        values[0] += 2;
        values[0]++;
        values[3] = values[0] * 2;
        Debug.Log(values[0] + " " + values[1] + " " + values[3] + " " + values.Length);
    }

    public void TestAliasing()
    {
        int[] first = new int[] { 1, 2 };
        int[] second = first;
        second[0] = 9;
        Debug.Log(first[0]);
    }

    public void TestJagged()
    {
        int[][] rows = new int[2][];
        rows[1] = new int[] { 4, 5 };
        rows[1][0]++;
        Debug.Log(rows[1][0] + " " + rows[1].Length + " " + (rows[0] == null));
    }

    // The shape of issue #3 without its || operators.
    public void TestOccupancyGridWithRefCount()
    {
        int[] occupied = new int[25];
        int count = 0;
        Place(occupied, ref count, 2, 2);
        Place(occupied, ref count, 2, 2);
        Place(occupied, ref count, 3, 2);
        Debug.Log(count + " " + occupied[12] + " " + occupied[17]);
    }

    private void Place(int[] occupied, ref int count, int x, int z)
    {
        int cell = x * 5 + z;
        if (occupied[cell] != 0) return;
        occupied[cell] = count + 1;
        count++;
    }
}

public class Calls : BetterUdonBehaviour
{
    private int field = 1;

    public void TestRefOutIn()
    {
        int value = 5;
        Double(ref value);
        Debug.Log(value);
        Split(17, out int tens, out int ones);
        Debug.Log(tens + " " + ones);
        Debug.Log(Peek(in value));
        Double(ref field);
        Debug.Log(field);
    }

    private void Double(ref int value) => value *= 2;
    private int Peek(in int value) => value + 1;

    private void Split(int value, out int tens, out int ones)
    {
        tens = value / 10;
        ones = value % 10;
    }

    public void TestNamedOptionalAndParams()
    {
        Debug.Log(Format(1));
        Debug.Log(Format(1, suffix: "?"));
        Debug.Log(Format(suffix: "#", value: 4));
        Debug.Log(Sum() + " " + Sum(1, 2, 3) + " " + Sum(new int[] { 4, 5 }));
    }

    private string Format(int value, string prefix = "<", string suffix = ">") => prefix + value + suffix;

    private int Sum(params int[] values)
    {
        int sum = 0;
        for (int i = 0; i < values.Length; i++)
            sum += values[i];
        return sum;
    }

    public void TestParametersAreCopies()
    {
        int value = 3;
        Debug.Log(Countdown(value) + " " + value);
    }

    private int Countdown(int value)
    {
        int steps = 0;
        while (value > 0)
        {
            value--;
            steps++;
        }
        return steps;
    }

    public void TestEarlyReturn()
    {
        Debug.Log(Sign(-3) + " " + Sign(0) + " " + Sign(8));
    }

    private int Sign(int value)
    {
        if (value < 0) return -1;
        if (value == 0) return 0;
        return 1;
    }

    public void TestLocalFunctionWithCapture()
    {
        int total = 0;
        void Add(int amount) => total += amount;
        Add(3);
        Add(4);
        Debug.Log(total);
    }

    public void TestStaticMethod() => Debug.Log(Triple(4));
    private static int Triple(int value) => value * 3;
}

public class Properties : BetterUdonBehaviour
{
    private int stored = 2;
    public int Auto { get; private set; }

    public int WithBody
    {
        get { return stored * 10; }
        set { stored = value + 1; }
    }

    public void TestAutoProperty()
    {
        Auto = 5;
        Auto += 2;
        Debug.Log(Auto);
    }

    public void TestAccessorBodies()
    {
        Debug.Log(WithBody);
        WithBody = 4;
        Debug.Log(WithBody);
    }
}

public enum Direction { North, East, South = 10, West }

public class Enums : BetterUdonBehaviour
{
    public Direction facing = Direction.South;

    public void TestUserEnum()
    {
        Debug.Log((int)facing);
        facing = Direction.West;
        Debug.Log(facing == Direction.West);
        Debug.Log((int)(Direction)1);
        switch (facing)
        {
            case Direction.North: Debug.Log("up"); break;
            case Direction.West: Debug.Log("left"); break;
        }
    }
}

public class UnityTypes : BetterUdonBehaviour
{
    [SerializeField] private Transform root;
    [SerializeField] private GameObject target;

    public void TestVectorMembers()
    {
        Vector3 v = new Vector3(1, 2.5f, 3);
        Vector3 copy = v;
        copy.x = 9;
        Debug.Log(v + " " + copy + " " + v.magnitude);
        Debug.Log(v + copy);
        Debug.Log(Vector3.Dot(v, Vector3.one));
    }

    public void TestTransformAndGameObject()
    {
        root.localPosition = new Vector3(4, 5, 6);
        Debug.Log(root.localPosition.y);
        Debug.Log(root.childCount + " " + root.GetChild(1).name);
        target.SetActive(false);
        Debug.Log(target.activeSelf + " " + target.name + " " + gameObject.name + " " + transform.childCount);
        Debug.Log(target == null);
    }

    public void TestDestroyOwnChildren()
    {
        for (int i = transform.childCount - 1; i >= 0; i--)
            Destroy(transform.GetChild(i).gameObject);
    }

    public void TestMathf() => Debug.Log(Mathf.Max(3, 7) + " " + Mathf.Abs(-2.5f) + " " + Mathf.FloorToInt(-1.5f));
}

[ExpectCompileError("throw is not supported")]
public class ThrowIsRejected : BetterUdonBehaviour
{
    public void Run() => Fail(1);
    private void Fail(int code)
    {
        if (code > 0) throw new System.Exception("no");
    }
}
