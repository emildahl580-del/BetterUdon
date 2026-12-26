using System;
using System.Collections.Generic;
using BetterUdon;
using UnityEngine;

public struct BlockPoint
{
    public int x;
    public int y;
}

public class DelegateReentry : BetterUdonBehaviour
{
    private Func<int, int> _factorial;
    private Action<string> _visit;
    private Func<int, BlockPoint, BlockPoint> _step;
    private event Action Fired;
    private int _total;
    private int _depth;

    public void TestRecursesThroughField()
    {
        _factorial = n => n <= 1 ? 1 : n * _factorial(n - 1);
        Debug.Log(_factorial(6));
    }

    public void TestRecursesThroughLocal()
    {
        Func<int, int> fib = null;
        fib = n =>
        {
            if (n < 2)
                return n;
            int left = fib(n - 1);
            int right = fib(n - 2);
            return left + right;
        };
        Debug.Log(fib(9));
    }

    public void TestMutualSignatures()
    {
        Func<int, bool> odd = null;
        Func<int, string, bool> even = (n, tag) => n == 0 || odd(n - 1);
        odd = n => n != 0 && even(n - 1, "x");
        Debug.Log(even(6, "") + "," + even(7, "") + "," + odd(3));
    }

    public void TestStructsSurviveReentry()
    {
        _step = (n, point) =>
        {
            BlockPoint mine = point;
            mine.x += n;
            if (n > 0)
            {
                BlockPoint inner = _step(n - 1, mine);
                mine.y = inner.x;
            }
            return mine;
        };

        BlockPoint result = _step(3, new BlockPoint { x = 1 });
        Debug.Log(result.x + "," + result.y);
    }

    public void TestVoidRecursionWithLoop()
    {
        List<string> seen = new List<string>();
        _visit = path =>
        {
            for (int i = 0; i < 2; i++)
            {
                string next = path + i;
                seen.Add(next);
                if (next.Length < 3)
                    _visit(next);
            }
        };
        _visit("");
        string all = "";
        foreach (string item in seen)
            all += item + " ";
        Debug.Log(all);
    }

    private void Nested()
    {
        _depth++;
        _total += _depth;
        if (_depth < 3 && Fired != null)
            Fired();
        _depth--;
    }

    private void Second() { _total += 100; }

    public void TestEventRaisedByHandler()
    {
        Fired += Nested;
        Fired += Second;
        Fired();
        Debug.Log(_total);
        Fired -= Second;
        Fired();
        Debug.Log(_total);
    }

    public void TestHandlerReturnsDelegate()
    {
        Func<int, Func<int, int>> adder = a => b => a + b;
        Func<int, int> five = adder(5);
        Func<int, int> seven = adder(7);
        Debug.Log(five(1) + "," + seven(1) + "," + adder(adder(1)(2))(3));
    }

    private int Twice(Func<int, int> f, int value) => f(f(value));

    public void TestDelegateArguments()
    {
        int calls = 0;
        Func<int, int> triple = v => { calls++; return v * 3; };
        Debug.Log(Twice(triple, 2) + "," + Twice(v => Twice(triple, v), 1) + "," + calls);
    }
}

public class DelegateGenerics : BetterUdonBehaviour
{
    private T Apply<T>(Func<T, T> f, T value) => f(value);

    private Func<T> Constant<T>(T value) => () => value;

    private int Count<T>(T[] items, Func<T, bool> test)
    {
        int count = 0;
        foreach (T item in items)
        {
            if (test(item))
                count++;
        }
        return count;
    }

    public void TestGenericCaller()
    {
        Debug.Log(Apply(x => x + 1, 4) + Apply(s => s + "!", "a"));
        int[] numbers = { 1, 5, 9 };
        string[] words = { "a", "bb" };
        int limit = 4;
        Debug.Log(Count(numbers, n => n > limit) + "," + Count(words, w => w.Length > 1));
    }

    public void TestLambdaInGenericMethod()
    {
        Func<int> seven = Constant(7);
        Func<string> text = Constant("t");
        Debug.Log(seven() + text());
    }
}

public class RecursiveFrames : BetterUdonBehaviour
{
    private Action<int> _report;
    private int _sum;

    [RecursiveMethod]
    private int Swap(int n, int a, int b) => n == 0 ? a * 10 + b : Swap(n - 1, b, a);

    [RecursiveMethod]
    private int Walk(int depth)
    {
        int here = depth * 2;
        if (depth > 0)
        {
            _report(depth);
            here += Walk(depth - 1);
            _report(here);
        }
        return here;
    }

    [RecursiveMethod]
    private int Bounce(int n)
    {
        int mine = n;
        Func<int, int> next = v => Bounce(v);
        int below = n > 0 ? next(n - 1) : 0;
        return mine + below;
    }

    public void TestSwappedArguments()
    {
        Debug.Log(Swap(1, 1, 2) + "," + Swap(2, 1, 2));
    }

    public void TestDelegateInRecursion()
    {
        _report = value => _sum += value;
        Debug.Log(Walk(4) + "," + _sum);
    }

    public void TestRecursionThroughDelegate()
    {
        Debug.Log(Bounce(5));
    }
}
