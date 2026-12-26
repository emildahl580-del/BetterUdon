using System;
using System.Collections.Generic;
using System.Linq;
using BetterUdon;
using BetterUdon.Testing;
using UnityEngine;

/// <summary>Methods with <c>yield</c> that loop over themselves and use their own variables in that loop.</summary>
public class IteratorRecursion : BetterUdonBehaviour
{
    private class Node
    {
        public int Value;
        public List<Node> Children = new List<Node>();

        public Node(int value, params Node[] children)
        {
            Value = value;
            Children.AddRange(children);
        }

        public IEnumerable<int> All(int depth)
        {
            yield return Value * 10 + depth;

            foreach (Node child in Children)
            {
                foreach (int value in child.All(depth + 1))
                {
                    yield return value;

                    if (depth == 0)
                        yield return -Value;
                }
            }
        }
    }

    private IEnumerable<int> Expand(int i)
    {
        if (i == 3)
        {
            yield return 0;
            yield break;
        }

        foreach (int value in Expand(i + 1))
        {
            yield return value;
            yield return value * 10 + i;
        }
    }

    public void TestParameterInLoopOverItself() => Debug.Log(string.Join(" ", Expand(0)));

    public void TestObjectInLoopOverItself()
    {
        Node tree = new Node(1, new Node(2, new Node(4)), new Node(3, new Node(5), new Node(6)));
        Debug.Log(string.Join(" ", tree.All(0)));
    }

    private IEnumerable<string> Open(int i)
    {
        if (i > 4)
            yield break;

        yield return "a" + i;

        foreach (string text in Close(i + 1))
            yield return text + i;
    }

    private IEnumerable<string> Close(int i)
    {
        yield return "b" + i;

        foreach (string text in Open(i + 1))
            yield return text + "." + i;
    }

    public void TestTwoMethodsThatLoopOverEachOther() => Debug.Log(string.Join(" ", Open(0)));

    private IEnumerable<int> Apply(int i, Func<int, int> change)
    {
        if (i == 0)
        {
            yield return change(i);
            yield break;
        }

        foreach (int value in Apply(i - 1, x => change(x) + i))
        {
            yield return value;
            yield return change(i) * 100;
        }
    }

    public void TestLambdaParameter() => Debug.Log(string.Join(" ", Apply(3, x => x + 1)));

    public void TestLocalFunctionThatLoopsOverItself()
    {
        int calls = 0;

        IEnumerable<int> Count(int depth)
        {
            calls++;

            if (depth < 3)
            {
                foreach (int value in Count(depth + 1))
                    yield return value * depth + calls;
            }

            yield return depth;
        }

        Debug.Log(string.Join(" ", Count(1)));
        Debug.Log(calls);
    }

    public void TestLocalFunctionWithFinally()
    {
        int count = 0;

        IEnumerable<int> Two(int start)
        {
            try
            {
                yield return start + count;
                count++;
                yield return start + count;
            }
            finally
            {
                count += 10;
            }
        }

        foreach (int value in Two(5))
            Debug.Log(value + " " + count);

        foreach (int value in Two(5))
            break;

        Debug.Log(count);
    }
}
