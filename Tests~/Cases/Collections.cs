using System.Collections.Generic;
using BetterUdon;
using BetterUdon.Testing;
using UnityEngine;

public struct Cell
{
    public int x, y;
    public Cell(int x, int y) { this.x = x; this.y = y; }
}

public class Lists : BetterUdonBehaviour
{
    private static string Show(List<int> list)
    {
        string text = list.Count + ":";
        foreach (int value in list)
            text += " " + value;
        return text;
    }

    private List<int> Squares(int count)
    {
        List<int> result = new List<int>();
        for (int i = 0; i < count; i++)
            result.Add(i * i);
        return result;
    }

    public void TestAddInsertRemove()
    {
        List<int> list = Squares(9);
        list.RemoveAt(2);
        list.Insert(0, 5);
        list.Insert(list.Count, 6);
        Debug.Log(list.Remove(25) + " " + list.Remove(1000));
        Debug.Log(Show(list));
    }

    public void TestSearch()
    {
        List<int> list = Squares(5);
        Debug.Log(list.Contains(9) + " " + list.Contains(8) + " " + list.IndexOf(16) + " " + list.IndexOf(7));
    }

    public void TestIndexer()
    {
        List<int> list = Squares(4);
        list[1] = 7;
        list[1] += 3;
        list[2]++;
        Debug.Log(Show(list));
    }

    public void TestReferenceSemantics()
    {
        List<int> list = Squares(2), same = list;
        same.Add(8);
        Debug.Log(Show(list));
        list.Clear();
        Debug.Log(same.Count);
    }

    public void TestToArrayAndAddRange()
    {
        List<int> list = Squares(3);
        int[] copy = list.ToArray();
        copy[0] = 100;
        list.AddRange(copy);
        list.TrimExcess();
        Debug.Log(Show(list) + " / " + copy.Length);
    }

    public void TestStructElementsAreCopies()
    {
        List<Cell> cells = new List<Cell>();
        Cell cell = new Cell(1, 2);
        cells.Add(cell);
        cell.x = 9;
        cells.Add(cell);
        Cell taken = cells[0];
        taken.y = 50;
        Debug.Log(cells[0].x + "," + cells[0].y + " " + cells[1].x + "," + cells[1].y);
        Debug.Log(cells.Contains(new Cell(9, 2)) + " " + cells.IndexOf(new Cell(0, 0)));
    }
}

public class Dictionaries : BetterUdonBehaviour
{
    public void TestBasics()
    {
        Dictionary<string, int> map = new Dictionary<string, int>();
        map["a"] = 1;
        map.Add("b", 2);
        map["a"] += 5;
        Debug.Log(map.Count + " " + map["a"] + " " + map["b"]);
        Debug.Log(map.ContainsKey("b") + " " + map.ContainsKey("c"));
        Debug.Log(map.Remove("b") + " " + map.Remove("b") + " " + map.Count);
        map.Clear();
        Debug.Log(map.Count);
    }

    public void TestTryGetValue()
    {
        Dictionary<int, string> map = new Dictionary<int, string>();
        map[3] = "three";
        Debug.Log(map.TryGetValue(3, out string found) + " " + found);
        Debug.Log(map.TryGetValue(4, out string missing) + " " + (missing == null));
    }

    public void TestForeach()
    {
        Dictionary<string, int> map = new Dictionary<string, int>();
        for (int i = 0; i < 6; i++)
            map["k" + i] = i * 10;

        foreach (KeyValuePair<string, int> pair in map)
            Debug.Log(pair.Key + "=" + pair.Value);

        int sum = 0;
        foreach (int value in map.Values)
            sum += value;
        foreach (string key in map.Keys)
            sum += key.Length;
        Debug.Log(sum);
    }

    public void TestStructKeys()
    {
        Dictionary<Cell, string> map = new Dictionary<Cell, string>();
        map[new Cell(1, 2)] = "first";
        map[new Cell(1, 2)] = "second";
        map[new Cell(2, 1)] = "other";
        Debug.Log(map.Count + " " + map[new Cell(1, 2)]);
    }
}

public class OtherCollections : BetterUdonBehaviour
{
    public void TestHashSet()
    {
        HashSet<int> set = new HashSet<int>();
        Debug.Log(set.Add(1) + " " + set.Add(2) + " " + set.Add(1));
        Debug.Log(set.Count + " " + set.Contains(2) + " " + set.Remove(2) + " " + set.Contains(2));
    }

    public void TestQueue()
    {
        Queue<int> queue = new Queue<int>();
        for (int i = 0; i < 6; i++)
            queue.Enqueue(i);
        Debug.Log(queue.Dequeue() + " " + queue.Dequeue() + " " + queue.Peek() + " " + queue.Count);
        queue.Enqueue(9);
        string rest = "";
        while (queue.Count > 0)
            rest += queue.Dequeue();
        Debug.Log(rest);
    }

    public void TestStack()
    {
        Stack<string> stack = new Stack<string>();
        stack.Push("a");
        stack.Push("b");
        stack.Push("c");
        Debug.Log(stack.Pop() + stack.Peek() + stack.Count + stack.Contains("c"));
    }
}
