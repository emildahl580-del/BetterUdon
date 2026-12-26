using BetterUdon;
using BetterUdon.Testing;
using UnityEngine;

public struct Span
{
    public int from, to;
    public Span(int from, int to) { this.from = from; this.to = to; }
}

public class Recursion : BetterUdonBehaviour
{
    [RecursiveMethod]
    private int Fibonacci(int n)
    {
        if (n < 2) return n;
        return Fibonacci(n - 1) + Fibonacci(n - 2);
    }

    [RecursiveMethod]
    private bool IsEven(int n)
    {
        if (n == 0) return true;
        return IsOdd(n - 1);
    }

    [RecursiveMethod]
    private bool IsOdd(int n)
    {
        if (n == 0) return false;
        return IsEven(n - 1);
    }

    [RecursiveMethod]
    private int Depth(int n)
    {
        if (n == 0) return 0;
        int local = n;
        int below = Depth(n - 1);
        return local == n ? below + 1 : -1000;
    }

    [RecursiveMethod]
    private int Sum(Span span)
    {
        if (span.from == span.to) return span.from;
        int middle = (span.from + span.to) / 2;
        Span left = new Span(span.from, middle);
        int total = Sum(left);
        span.from = middle + 1;
        return total + Sum(span);
    }

    [RecursiveMethod]
    private void Quicksort(int[] values, int low, int high)
    {
        if (low >= high) return;
        int pivot = values[high], split = low;
        for (int i = low; i < high; i++)
        {
            if (values[i] >= pivot) continue;
            int swap = values[i];
            values[i] = values[split];
            values[split] = swap;
            split++;
        }
        values[high] = values[split];
        values[split] = pivot;
        Quicksort(values, low, split - 1);
        Quicksort(values, split + 1, high);
    }

    public void TestFibonacci() => Debug.Log(Fibonacci(10));
    public void TestMutual() => Debug.Log(IsEven(7) + " " + IsOdd(7));

    // Deep enough that the compiler's frame stack has to grow.
    public void TestDeep() => Debug.Log(Depth(200));
    public void TestStructParameter() => Debug.Log(Sum(new Span(1, 10)));

    public void TestQuicksort()
    {
        int[] values = new int[] { 5, 3, 8, 1, 9, 2, 7 };
        Quicksort(values, 0, values.Length - 1);
        string text = "";
        foreach (int value in values)
            text += value;
        Debug.Log(text);
    }
}

[ExpectCompileError("Mark it with [RecursiveMethod]")]
public class UnmarkedRecursion : BetterUdonBehaviour
{
    private int Factorial(int n) => n < 2 ? 1 : n * Factorial(n - 1);
    public void Run() => Debug.Log(Factorial(5));
}
