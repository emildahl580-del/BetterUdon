using BetterUdon;
using BetterUdon.Testing;
using UnityEngine;

public enum PatternMood
{
    Calm,
    Happy,
    Angry,
}

public struct PatternPoint
{
    public int x;
    public int y;

    public PatternPoint(int x, int y)
    {
        this.x = x;
        this.y = y;
    }

    public int Sum => x + y;
}

public class Patterns : BetterUdonBehaviour
{
    private int calls;

    private int Next()
    {
        calls++;
        return calls;
    }

    private string Size(int value)
    {
        switch (value)
        {
            case 0:
                return "zero";
            case > 100:
                return "huge";
            case > 3 and < 10:
                return "mid";
            case 1 or 2:
                return "low";
            case int number when number % 2 == 0:
                return "even" + number;
            case not 11:
                return "odd";
            default:
                return "eleven";
        }
    }

    public void TestSwitchStatement()
    {
        Debug.Log(Size(0) + Size(200) + Size(5) + Size(2) + Size(12) + Size(13) + Size(11));
    }

    public void TestSubjectIsEvaluatedOnce()
    {
        if (Next() is int first)
            Debug.Log(first + "," + calls);

        if (Next() is > 1 and var second)
            Debug.Log(second + "," + calls);

        switch (Next())
        {
            case 1:
            case 2:
                Debug.Log("wrong");
                break;
            case 3:
                Debug.Log("three");
                break;
        }

        Debug.Log(calls);
    }

    public void TestComparesInSubjectType()
    {
        float half = 1.5f;

        switch (half)
        {
            case 1:
                Debug.Log("one");
                break;
            case 1.5f:
                Debug.Log("one and a half");
                break;
        }

        long big = 4294967297L;

        switch (big)
        {
            case 1:
                Debug.Log("one");
                break;
            default:
                Debug.Log("big");
                break;
        }

        byte small = 200;
        Debug.Log(small switch { < 100 => "small", >= 200 => "large", _ => "medium" });
    }

    public void TestCharStringEnum()
    {
        char letter = 'x';
        Debug.Log(letter is >= 'a' and <= 'z');

        string text = "hi";

        for (int i = 0; i < 2; i++)
        {
            switch (text)
            {
                case null:
                    Debug.Log("null");
                    break;
                case "hi":
                case "yo":
                    Debug.Log("greeting");
                    break;
            }

            Debug.Log(text is string);
            text = null;
        }

        PatternMood mood = PatternMood.Happy;

        switch (mood)
        {
            case PatternMood.Calm:
                Debug.Log("calm");
                break;
            case PatternMood.Happy or PatternMood.Angry:
                Debug.Log("not calm");
                break;
        }
    }

    private string Place(PatternPoint point) => point switch
    {
        { x: 0, y: 0 } => "origin",
        { x: > 5 } => "far",
        { Sum: 3 } three => "three" + three.y,
        { x: var x } when x < 0 => "negative" + x,
        _ => "other",
    };

    public void TestPropertyPatterns()
    {
        Debug.Log(Place(new PatternPoint(0, 0)) + Place(new PatternPoint(9, 1)) + Place(new PatternPoint(1, 2)));
        Debug.Log(Place(new PatternPoint(-4, 1)) + Place(new PatternPoint(2, 2)));
    }

    public void TestContinueInsideSwitch()
    {
        for (int i = 0; i < 4; i++)
        {
            switch (i)
            {
                case >= 2:
                    continue;
                case 0:
                    Debug.Log("zero");
                    break;
                default:
                    Debug.Log("one");
                    break;
            }

            Debug.Log("after " + i);
        }
    }

    private bool Bump(ref int value)
    {
        value++;
        return false;
    }

    public void TestGuardChangesSubject()
    {
        int value = 5;

        switch (value)
        {
            case 5 when Bump(ref value):
                Debug.Log("guard");
                break;
            case 5:
                Debug.Log("five " + value);
                break;
        }

        if (!(value is int copy))
            return;

        Debug.Log(copy);
    }
}

public abstract class PatternShape : BetterUdonBehaviour
{
    public int size = 2;
    public abstract int Area();
}

public class PatternSquare : PatternShape
{
    public override int Area() => size * size;
}

public class PatternTriangle : PatternShape
{
    public override int Area() => size * 3;
}

public class BehaviourPatterns : BetterUdonBehaviour
{
    [Use(typeof(PatternSquare))] public PatternShape shape;

    public void TestIs()
    {
        PatternShape none = null;
        Debug.Log((none is PatternSquare) + "," + (shape is PatternTriangle) + "," + (shape is PatternSquare));

        shape.size = 5;

        if (shape is PatternSquare { size: 5 } square)
            Debug.Log(square.Area());

        Debug.Log(shape is { size: > 9 });
    }

    public void TestSwitch()
    {
        shape.size = 5;

        switch (shape)
        {
            case PatternTriangle triangle:
                Debug.Log("triangle " + triangle.size);
                break;
            case PatternSquare square when square.size > 4:
                Debug.Log("big square " + square.size);
                break;
            default:
                Debug.Log("other");
                break;
        }

        Debug.Log(shape switch { null => "null", PatternTriangle => "triangle", PatternSquare square => "square" + square.Area(), _ => "other" });
    }
}
