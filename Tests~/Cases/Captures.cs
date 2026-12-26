using System;
using System.Collections.Generic;
using BetterUdon;
using BetterUdon.Testing;
using UnityEngine;

public struct CapturePoint
{
    public int x;
}

public class Captures : BetterUdonBehaviour
{
    private int field = 1;

    public void TestSharedBothWays()
    {
        int count = 0;
        Action increment = () => count++;
        increment();
        increment();
        Debug.Log(count);

        count = 10;
        increment();
        Debug.Log(count);

        string text = "a";
        Action<string> append = part => text += part;
        append("b");
        append("c");
        Debug.Log(text);
    }

    public void TestTwoLambdasShareAVariable()
    {
        int value = 1;
        Action add = () => value += 2;
        Func<int> read = () => value;
        add();
        add();
        Debug.Log(read() + "," + value);
    }

    public void TestLoopVariables()
    {
        List<Func<int>> perIteration = new List<Func<int>>();

        for (int i = 0; i < 3; i++)
        {
            int copy = i * 10;
            perIteration.Add(() => copy++ + i);
        }

        Debug.Log(perIteration[0]() + "," + perIteration[0]() + "," + perIteration[2]());

        List<Func<int>> perElement = new List<Func<int>>();

        foreach (int element in new[] { 4, 5, 6 })
            perElement.Add(() => element);

        Debug.Log(perElement[0]() + "," + perElement[1]() + "," + perElement[2]());
    }

    private Func<int> Counter(int start)
    {
        return () => start++;
    }

    public void TestParameterOutlivesCall()
    {
        Func<int> first = Counter(5);
        Func<int> second = Counter(50);
        Debug.Log(first() + "," + first() + "," + second() + "," + first());
    }

    private void Each(int[] values, Action<int> action)
    {
        foreach (int value in values)
            action(value);
    }

    public void TestLambdaArgument()
    {
        int sum = 0;
        Each(new[] { 1, 2, 3 }, value => sum += value);
        Debug.Log(sum);
    }

    public void TestNestedLambda()
    {
        int outer = 1;

        Func<int> run = () =>
        {
            int inner = 2;
            Action change = () =>
            {
                outer++;
                inner *= 3;
            };
            change();
            change();
            return inner + outer;
        };

        Debug.Log(run() + "," + outer);
    }

    public void TestThroughLocalFunction()
    {
        int count = 0;

        void Add()
        {
            count += 4;
        }

        Action add = () => Add();
        add();
        Add();
        Debug.Log(count);
    }

    private void Give(out int value)
    {
        value = 6;
    }

    public void TestOtherDeclarations()
    {
        Give(out int given);
        Action twice = () => given *= 2;
        twice();

        (int a, int b) = (1, 2);
        Action swap = () => (a, b) = (b, a);
        swap();

        int? maybe = null;
        Action fill = () => maybe = 3;
        fill();

        Dictionary<string, int> map = new Dictionary<string, int>();
        map["k"] = 8;
        map.TryGetValue("k", out int found);
        Action bump = () => found++;
        bump();

        CapturePoint point = new CapturePoint();
        Action move = () => point.x = 8;
        move();

        Debug.Log(given + "," + a + "," + b + "," + maybe + "," + found + "," + point.x);
    }

    public void TestFieldAndLocal()
    {
        int local = 1;
        Action both = () =>
        {
            field += 2;
            local += field;
        };
        both();
        both();
        Debug.Log(field + "," + local);
    }

    public void TestAssignedAfterDeclaration()
    {
        int count = 0;
        Action later = null;
        later = () => count++;
        later();
        later();
        Debug.Log(count);
    }

    [RecursiveMethod]
    private int Recurse(int depth)
    {
        int local = depth;
        Action add = () => local += 100;

        if (depth > 0)
        {
            int inner = Recurse(depth - 1);
            add();
            return inner + local;
        }

        return local;
    }

    public void TestRecursion()
    {
        Debug.Log(Recurse(3));
    }

    private void AddFive(ref int value)
    {
        value += 5;
    }

    public void TestRefArgument()
    {
        int value = 1;
        Action increment = () => value++;
        AddFive(ref value);
        increment();
        AddFive(ref value);
        Debug.Log(value);
    }
}

public class DelegateOrder : BetterUdonBehaviour
{
    [KnownBug("delegate targets registered later are skipped", "")]
    public void TestCallAboveAssignment()
    {
        int count = 0;
        Action action = null;

        for (int i = 0; i < 3; i++)
        {
            if (action != null)
                action();

            action = () => count++;
        }

        Debug.Log(count);
    }
}

public class DelegateNesting : BetterUdonBehaviour
{
    [KnownBug("a delegate cannot call another one with the same signature", "is recursive")]
    public void TestCallsSameSignature()
    {
        int count = 0;
        Action inner = () => count++;
        Action outer = () =>
        {
            inner();
            count += 10;
        };

        outer();
        Debug.Log(count);
    }
}
