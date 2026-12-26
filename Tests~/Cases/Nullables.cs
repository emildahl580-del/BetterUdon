using System.Collections.Generic;
using BetterUdon;
using UnityEngine;

public enum NullableMood
{
    Calm,
    Happy,
    Angry,
}

public struct NullablePoint
{
    public int x;
    public int y;

    public int Sum => x + y;
}

public class Nullables : BetterUdonBehaviour
{
    private int? empty;
    private int? seven = 7;
    private float? three = 3;

    private int? Find(int value)
    {
        if (value > 3)
            return value;

        return null;
    }

    public void TestMembers()
    {
        int? value = null;
        Debug.Log(value.HasValue);
        Debug.Log(value.GetValueOrDefault() + "," + value.GetValueOrDefault(3));
        value = 5;
        Debug.Log(value.HasValue + "," + value.Value + "," + value.GetValueOrDefault(3));
        Debug.Log((int)value + 1);
        Debug.Log(Find(2).HasValue + "," + Find(4).Value);
        Debug.Log(empty.HasValue + "," + seven + "," + three);
        Debug.Log("[" + empty + "]");
    }

    public void TestComparisons()
    {
        int? five = 5;
        int? none = null;
        Debug.Log((five == 5) + "," + (five == null) + "," + (five != null) + "," + (five > 3) + "," + (five < 3));
        Debug.Log((none == 5) + "," + (none == null) + "," + (null != none) + "," + (none > 3) + "," + (none <= none));
        Debug.Log((none == empty) + "," + (none == five) + "," + (none != five));

        bool? flag = null;
        Debug.Log((flag == true) + "," + (flag ?? true));
        flag = false;
        Debug.Log((flag == false) + "," + !flag);
    }

    public void TestArithmetic()
    {
        int? five = 5;
        int? none = null;
        Debug.Log(five + 1);
        Debug.Log((five + none).HasValue);
        Debug.Log((none ?? 9) + (five ?? 9));

        five++;
        none++;
        five += 10;
        none += 10;
        Debug.Log(five + "," + none.HasValue + "," + -five);

        none ??= 4;
        five ??= 4;
        Debug.Log(none + "," + five);

        float? wide = five;
        wide *= 0.5f;
        Debug.Log(wide);

        byte? small = 3;
        small++;
        small += 255;
        Debug.Log(small);

        wide++;
        Debug.Log(wide);
    }

    public void TestStructs()
    {
        NullablePoint source = new NullablePoint();
        source.x = 1;
        source.y = 2;

        NullablePoint? point = null;
        Debug.Log(point == null);

        point = source;
        source.x = 50;
        NullablePoint copy = point.Value;
        copy.x = 9;
        Debug.Log(point.Value.x + "," + point.Value.Sum);

        NullablePoint? second = point;
        point = null;
        Debug.Log(second.HasValue + "," + point.HasValue);

        NullableMood? mood = NullableMood.Angry;
        Debug.Log((mood == NullableMood.Angry) + "," + (int)mood.Value);
    }

    public void TestCollections()
    {
        int?[] array = new int?[3];
        array[1] = 4;
        Debug.Log(array[0].HasValue + "," + array[1]);

        List<int?> list = new List<int?>();
        list.Add(null);
        list.Add(3);
        Debug.Log(list.Contains(3) + "," + list.Contains(null) + "," + list.Contains(8) + "," + list[1]);

        (int?, int) pair = (null, 1);
        Debug.Log(pair.Item1.HasValue);
        pair.Item1 = 2;
        Debug.Log(pair.Item1);
    }

    public void TestSources()
    {
        int? conditional = seven > 1 ? 5 : (int?)null;
        int? defaulted = default;
        int? created = new int?(6);
        string text = "abc";
        int? length = text?.Length;
        object boxed = conditional;
        Debug.Log(conditional + "," + defaulted.HasValue + "," + created + "," + length + "," + (boxed != null));
    }

    private string Describe(int? value) => value switch
    {
        null => "null",
        0 => "zero",
        > 10 => "big",
        int number => "n" + number,
    };

    public void TestPatterns()
    {
        Debug.Log(Describe(null) + Describe(0) + Describe(50) + Describe(7));

        int? four = 4;
        int? none = null;

        if (four is int number)
            Debug.Log(number);

        if (none is int missing)
            Debug.Log("wrong " + missing);

        Debug.Log((four is null) + "," + (four is not null) + "," + (four is > 3 and < 5) + "," + (four is { }));
        Debug.Log((none is int) + "," + (four is int) + "," + (none is 4) + "," + (none is > 3));

        switch (four)
        {
            case null:
                Debug.Log("null");
                break;
            case 4:
                Debug.Log("four");
                break;
        }
    }

    private T? OnlyIf<T>(bool condition, T value) where T : struct
    {
        if (condition)
            return value;

        return null;
    }

    public void TestGeneric()
    {
        Debug.Log(OnlyIf(true, 4) + "," + OnlyIf(false, 4).HasValue + "," + OnlyIf(true, 2.5f));
    }

    public void TestResetEachIteration()
    {
        for (int i = 0; i < 4; i++)
        {
            int? even = i % 2 == 0 ? i : (int?)null;
            float? wide = even;
            (int, int?) pair = (i, even);
            Debug.Log(even.HasValue + "," + wide + "," + (even + 1) + "," + (even ?? -1) + "," + pair.Item2.HasValue);
        }
    }
}
