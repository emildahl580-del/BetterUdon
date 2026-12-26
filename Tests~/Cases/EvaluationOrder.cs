using System;
using System.Collections.Generic;
using BetterUdon;
using UnityEngine;

// C# evaluates operands from left to right and keeps each value, even when a later operand changes the variable.

public class OperandOrder : BetterUdonBehaviour
{
    private int i;
    private string text;
    private int Auto { get; set; }
    private int Counting { get { i++; return i; } }

    private int Next() { i += 10; return i; }
    private int NextAuto() { Auto++; return Auto; }
    private bool SetSeven() { i = 7; return true; }
    private string Append() { text += "x"; return text; }

    public void TestCallChangesField()
    {
        i = 1; Debug.Log(i + Next());
        i = 1; Debug.Log(i * 2 + Next());
        i = 1; Debug.Log(i < Next());
        i = 1; Debug.Log(this.i + Next());
        i = 1; Debug.Log(i + (SetSeven() ? 1 : 0));
    }

    public void TestAssignmentInOperand()
    {
        int x = 1;
        Debug.Log((x) + (x = 5) + x);
        x = 1; Debug.Log(x + x++ + x);
        x = 1; Debug.Log(x - ++x);
        x = 1; Debug.Log(x + (x += 4) * x);
    }

    public void TestPropertyChangesField()
    {
        i = 1; Debug.Log(i + Counting);
        Auto = 1; Debug.Log(Auto + NextAuto());
        Debug.Log(this.Auto + NextAuto());
    }

    public void TestStrings()
    {
        text = "a";
        Debug.Log(text + Append() + text);
        Debug.Log($"{text}{Append()}{text}");
    }

    public void TestLocalFunction()
    {
        int x = 3;
        int Bump() { x += 5; return x; }
        Debug.Log(x + Bump());
        Debug.Log(Bump() + x);
    }

    public void TestRefArgument()
    {
        int y = 1;
        Debug.Log(y + Add(ref y));
    }

    private int Add(ref int value) { value += 2; return value; }
}

public class CompoundOrder : BetterUdonBehaviour
{
    private int i;
    private int[] values;

    private int Next() { i += 10; return i; }
    private int Overwrite() { values[0] = 50; return 1; }

    public void TestTargetIsReadFirst()
    {
        i = 1; i += Next(); Debug.Log(i);
        i = 1; i -= i++; Debug.Log(i);
        values = new int[] { 3 };
        values[0] += Overwrite();
        Debug.Log(values[0]);
        string s = "a"; s += (s = "b") + s; Debug.Log(s);
    }
}

public class ArgumentOrder : BetterUdonBehaviour
{
    private int i;

    private int Next() { i += 10; return i; }
    private int Join(int a, int b, int c) => a * 10000 + b * 100 + c;

    public void TestArguments()
    {
        i = 1; Debug.Log(Join(i, Next(), i));
        i = 1; Debug.Log(Join(c: i, a: Next(), b: i));
    }

    public void TestDelegateArguments()
    {
        Func<int, int, int> join = (a, b) => a * 100 + b;
        int x = 2;
        Debug.Log(join(x, ++x));
    }

    public void TestExternArguments()
    {
        int x = 5;
        Debug.Log(Mathf.Max(x, x = 2));
    }
}

public class IndexOrder : BetterUdonBehaviour
{
    private int i;
    private int[] values, other;

    private int Next() { i++; return i; }
    private int Swap() { values = other; return 1; }
    private void Move(ref int slot) { i = 3; slot = 8; }

    private void Show(int[] array) => Debug.Log(array[0] + " " + array[1] + " " + array[2] + " " + array[3]);

    public void TestIndexIsKept()
    {
        values = new int[4];
        i = 0;
        values[i] = Next(); Show(values);
        values[i] += Next(); Show(values);
        int k = 0;
        values[k] = k = 2; Show(values);
    }

    public void TestArrayIsKept()
    {
        int[] first = new int[4];
        other = new int[4];
        first[1] = 77; other[1] = 99;
        values = first; Debug.Log(values[Swap()]);
        values = first; values[Swap()] = 5;
        Show(first); Show(other);
    }

    public void TestRefElementIsKept()
    {
        values = new int[4];
        i = 1;
        Move(ref values[i]);
        Show(values);
    }
}

public class CollectionOrder : BetterUdonBehaviour
{
    private int i;
    private List<int> list, other;

    private int Next() { i++; return i; }
    private int Swap() { list = other; return 7; }

    public void TestLists()
    {
        list = new List<int> { 0, 0 };
        other = new List<int>();
        List<int> first = list;
        i = 0;
        list[i] = Next();
        list.Add(Swap());
        Debug.Log(first[0] + " " + first.Count + " " + other.Count);
        first.Insert(i, Next());
        Debug.Log(first[1] + " " + first[2]);
    }

    public void TestDictionaries()
    {
        Dictionary<int, int> map = new Dictionary<int, int>();
        i = 0;
        map[i] = Next();
        map.Add(i, Next());
        Debug.Log(map.ContainsKey(0) + " " + map.ContainsKey(1) + " " + map.ContainsKey(2));
    }

    public void TestForEachKeepsItsCollection()
    {
        int[] numbers = new int[] { 1, 2, 3 };
        int sum = 0;
        foreach (int number in numbers) { numbers = new int[] { 50, 50, 50 }; sum += number; }
        list = new List<int> { 1, 2, 3 };
        foreach (int number in list) { list = new List<int> { 50, 50, 50 }; sum += number; }
        Debug.Log(sum);
    }
}

public class RecursionOrder : BetterUdonBehaviour
{
    private int current;

    [RecursiveMethod]
    private int Sum(int n)
    {
        if (n == 0) return 0;
        current = n;
        return current + Sum(n - 1);
    }

    public void TestOperandSurvivesRecursion() => Debug.Log(Sum(4));
}

public class AssignmentValue : BetterUdonBehaviour
{
    private int stored, reads;

    private int Clamped
    {
        get { reads++; return stored; }
        set { stored = value > 10 ? 10 : value; }
    }

    public void TestValueIsTheAssignedOne()
    {
        Debug.Log(Clamped = 50);
        Debug.Log(reads);
        Clamped = 3;
        Clamped += 1;
        Debug.Log(Clamped += 100);
        Debug.Log(reads);
        int a, b;
        a = b = 4;
        Debug.Log(a + b + (a = 1) + (a = 2));
    }
}
