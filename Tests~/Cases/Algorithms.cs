using System;
using System.Collections.Generic;
using BetterUdon;
using BetterUdon.Testing;
using UnityEngine;

public class SortedItem : IComparable<SortedItem>
{
    public string name;
    public int rank;
    public SortedItem(string name, int rank) { this.name = name; this.rank = rank; }
    public int CompareTo(SortedItem other) => rank - other.rank;
    public override string ToString() => name + rank;
}

public struct SortedPoint : IComparable<SortedPoint>
{
    public float x;
    public SortedPoint(float x) { this.x = x; }
    public int CompareTo(SortedPoint other) => x.CompareTo(other.x);
}

public class SortingLists : BetterUdonBehaviour
{
    private static string Text(List<int> list) { string text = ""; foreach (int n in list) text += n + " "; return text; }
    private static string Text(int[] list) { string text = ""; foreach (int n in list) text += n + " "; return text; }

    public void TestNumbers()
    {
        for (int size = 0; size < 12; size++)
        {
            List<int> list = new List<int>();
            for (int i = 0; i < size; i++) list.Add(i * 7 % 11 - 3);
            list.Sort();
            Debug.Log(Text(list));
            list.Sort((a, b) => b - a);
            Debug.Log(Text(list));
            list.Reverse();
            Debug.Log(Text(list));
        }
    }

    public void TestCapacityIsNotSorted()
    {
        List<int> list = new List<int>(16) { 5, 2, 9 };
        list.Sort();
        Debug.Log(Text(list) + list.Count);
    }

    public void TestObjectsAndText()
    {
        List<SortedItem> items = new List<SortedItem> { new SortedItem("a", 3), new SortedItem("c", 1), new SortedItem("b", 2) };
        items.Sort();
        foreach (SortedItem item in items) Debug.Log(item);
        items.Sort((x, y) => string.Compare(x.name, y.name));
        foreach (SortedItem item in items) Debug.Log(item);

        List<string> words = new List<string> { "pear", "apple", "fig" };
        words.Sort();
        foreach (string word in words) Debug.Log(word);

        SortedPoint[] points = { new SortedPoint(3), new SortedPoint(1), new SortedPoint(2) };
        Array.Sort(points);
        foreach (SortedPoint point in points) Debug.Log(point.x);
    }

    private int ByLastDigit(int a, int b) => a % 10 - b % 10;

    public void TestArrays()
    {
        int[] a = { 31, 12, 23, 4 };
        Array.Sort(a, ByLastDigit);
        Debug.Log(Text(a));
        Array.Sort(a);
        Debug.Log(Text(a));
        Array.Reverse(a);
        Debug.Log(Text(a));
        Array.Resize(ref a, 6);
        Debug.Log(Text(a));
        Array.Resize(ref a, 2);
        Debug.Log(Text(a) + a.Length);
        Array.Fill(a, 8);
        Debug.Log(Text(a) + Array.IndexOf(a, 8) + Array.LastIndexOf(a, 8) + Array.IndexOf(a, 1));
        Debug.Log(Array.Empty<string>().Length);
        SortedPoint[] none = null;
        Array.Resize(ref none, 2);
        Debug.Log(none[1].x);
    }
}

public class SearchingLists : BetterUdonBehaviour
{
    private int _limit = 2;

    public void TestFind()
    {
        List<int> list = new List<int> { 1, 2, 3, 4, 3 };
        Debug.Log(list.Find(n => n > _limit) + " " + list.FindLast(n => n > _limit) + " " + list.Find(n => n > 9));
        Debug.Log(list.FindIndex(n => n == 3) + " " + list.FindLastIndex(n => n == 3) + " " + list.LastIndexOf(3));
        Debug.Log(list.Exists(n => n == 4) + " " + list.TrueForAll(n => n > 0) + " " + list.TrueForAll(n => n > 1));
        Debug.Log(list.FindAll(n => n > 2).Count);
        int sum = 0;
        list.ForEach(n => sum += n);
        Debug.Log(sum);
        foreach (string text in list.ConvertAll(n => "#" + n)) Debug.Log(text);
        Debug.Log(list.RemoveAll(n => n == 3) + " " + list.Count + " " + list[2]);
        List<SortedItem> items = new List<SortedItem>();
        Debug.Log(items.Find(item => item.rank == 1) == null);
    }

    public void TestArrays()
    {
        string[] words = { "a", "bb", "cc" };
        Debug.Log(Array.Find(words, w => w.Length == 2) + Array.FindIndex(words, w => w == "cc") + Array.Exists(words, w => w == "z"));
        Debug.Log(Array.FindAll(words, w => w.Length == 2).Length);
        Debug.Log(Array.ConvertAll(words, w => w.Length)[1]);
    }

    public void TestRanges()
    {
        List<int> list = new List<int> { 1, 2, 3, 4 };
        list.AddRange(new List<int> { 5, 6 });
        list.AddRange(list);
        list.InsertRange(1, new[] { 8, 9 });
        foreach (int n in list) Debug.Log(n);
        list.RemoveRange(2, 9);
        foreach (int n in list) Debug.Log(n);
        List<int> part = list.GetRange(1, 2);
        part[0] = 100;
        Debug.Log(part.Count + " " + part[1] + " " + list[1]);
    }

    public void TestCopies()
    {
        List<int> list = new List<int> { 1, 2, 2 };
        List<int> copy = new List<int>(list);
        copy[0] = 7;
        Debug.Log(list[0] + " " + copy.Count + " " + new HashSet<int>(list).Count + " " + new Stack<int>(list).Pop());
        Dictionary<string, int> ages = new Dictionary<string, int> { { "x", 4 } };
        Debug.Log(new List<string>(ages.Keys)[0] + new Queue<int>(ages.Values).Dequeue());
    }

    public void TestNestedCollections()
    {
        Dictionary<string, List<int>> groups = new Dictionary<string, List<int>>();
        for (int i = 0; i < 5; i++)
        {
            string key = i % 2 == 0 ? "even" : "odd";
            if (!groups.TryGetValue(key, out List<int> group)) groups[key] = group = new List<int>();
            group.Add(i);
        }

        foreach (var (key, group) in groups) Debug.Log(key + group.Count + group[group.Count - 1]);
        List<List<int>> table = new List<List<int>> { new List<int> { 1 }, new List<int> { 2, 3 } };
        table[1].Add(4);
        Debug.Log(table[1].Count + table[0][0]);
        List<int>[] array = { new List<int> { 6 } };
        Debug.Log(array[0][0]);
    }
}

[ExpectCompileError("has no order for Sort()")]
public class SortWithoutOrderIsRejected : BetterUdonBehaviour
{
    public void Run() { new List<Vector3>().Sort(); }
}
