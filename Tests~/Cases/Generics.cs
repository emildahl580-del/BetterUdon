using System;
using System.Collections.Generic;
using BetterUdon;
using BetterUdon.Testing;
using UnityEngine;

public struct Pair<TFirst, TSecond>
{
    public TFirst first;
    public TSecond second;

    public Pair(TFirst first, TSecond second)
    {
        this.first = first;
        this.second = second;
    }

    public TFirst GetFirst() { return first; }
}

public class Generics : BetterUdonBehaviour
{
    private T Pick<T>(bool condition, T a, T b) => condition ? a : b;

    private void Swap<T>(ref T a, ref T b)
    {
        T temporary = a;
        a = b;
        b = temporary;
    }

    private T[] Repeat<T>(T value, int count)
    {
        T[] result = new T[count];
        for (int i = 0; i < count; i++)
            result[i] = value;
        return result;
    }

    private int CountOf<T>(List<T> list) => list.Count;
    private T Default<T>() => default(T);

    public void TestMethodPerType()
    {
        Debug.Log(Pick(true, 1, 2));
        Debug.Log(Pick(false, "a", "b"));
        Debug.Log(Pick(true, 1.5f, 2f));
        Debug.Log(Pick(false, new Pair<int, int>(1, 2), new Pair<int, int>(3, 4)).second);
    }

    public void TestRefParameters()
    {
        int a = 1, b = 2;
        Swap(ref a, ref b);
        string s = "x", t = "y";
        Swap(ref s, ref t);
        Debug.Log(a + " " + b + " " + s + t);
    }

    public void TestArraysAndDefaults()
    {
        Debug.Log(Repeat("z", 3)[2] + Repeat(7, 2).Length);
        Debug.Log(Default<int>() + " " + (Default<string>() == null) + " " + Default<bool>());
    }

    public void TestListOfT()
    {
        List<string> names = new List<string>();
        names.Add("a");
        names.Add("b");
        Debug.Log(CountOf(names));
    }

    public void TestGenericStruct()
    {
        Pair<string, int> pair = new Pair<string, int>("k", 1);
        Pair<string, int> copy = pair;
        copy.second = 5;
        Pair<float, bool> other = new Pair<float, bool>(0.5f, true);
        Debug.Log(pair.GetFirst() + pair.second + copy.second + other.first + other.second);
    }

    public void TestTypeOf()
    {
        Debug.Log(typeof(int) == typeof(int));
        Debug.Log(typeof(int) == typeof(string));
    }
}
