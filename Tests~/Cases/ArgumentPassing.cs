using BetterUdon;
using BetterUdon.Testing;
using UnityEngine;

/// <summary><c>out</c> arguments that are own structs, and <c>params</c> in every form.</summary>
public class ArgumentPassing : BetterUdonBehaviour
{
    private struct Item
    {
        public int Count;
        public int Price;
    }

    private delegate int Sum(params int[] values);
    private delegate string Describe(int number, string text = "none", float factor = 2);
    private delegate void Collect(ref int count, params string[] names);
    private delegate void Make(out Item item, int count);

    private Item stored;
    private Item[] items = new Item[2];
    private int calls;

    private int Next() => ++calls;

    private void CopyTo(Item source, out Item target) => target = source;

    private void Fill(out Item item)
    {
        item.Count = 1;
        item.Price = 2;
    }

    private bool Build(int depth, out Item item)
    {
        if (depth == 0)
        {
            item = default;
            item.Price = 5;
            return true;
        }

        bool built = Build(depth - 1, out Item inner);
        inner.Count += depth;
        item = inner;
        return built;
    }

    public void TestOutStruct()
    {
        CopyTo(stored, out var copy);
        Debug.Log(copy.Count);
        Fill(out var filled);
        Debug.Log(filled.Count + filled.Price);
        Fill(out items[1]);
        Debug.Log(items[1].Price);
        Fill(out _);
        Build(3, out var built);
        Debug.Log(built.Count + " " + built.Price);
    }

    public void TestOutStructOfDelegate()
    {
        Make make = (out Item item, int count) => { item = new Item { Count = count }; };
        make(out var made, 3);
        Debug.Log(made.Count);
    }

    private int Add(params int[] values)
    {
        int sum = 0;

        foreach (int value in values)
            sum += value;

        return sum * 10 + values.Length;
    }

    private string Tell(int number, string text, float factor) => number + text + factor;

    public void TestDelegateWithParams()
    {
        Sum sum = Add;
        Debug.Log(sum(1, 2, 3) + " " + sum() + " " + sum(5) + " " + sum(new[] { 1, 2 }));
        Collect collect = (ref int count, string[] names) => count += names.Length;
        int total = 1;
        collect(ref total, "a", "b");
        collect(ref total);
        collect(names: "c", count: ref total);
        Debug.Log(total);
    }

    public void TestDelegateWithNamesAndDefaults()
    {
        Describe describe = Tell;
        Debug.Log(describe(1));
        Debug.Log(describe(1, "x"));
        Debug.Log(describe(factor: Next(), number: Next()));
        Debug.Log(describe.Invoke(text: "q", number: 3));
        Debug.Log(describe?.Invoke(4, factor: 1));
    }

    private string List(params object[] values) => values == null ? "null" : values.Length + ":" + string.Join(",", values);

    private string Named(string prefix = "p", params string[] names) => prefix + names.Length;

    public void TestParams()
    {
        string[] names = { "a", "b" };
        Debug.Log(List(names));
        Debug.Log(List(null));
        Debug.Log(List((object)"q"));
        Debug.Log(List(1, "x"));
        Debug.Log(string.Format("{1}{0}", names));
        Debug.Log(Named(names: "k", prefix: "m"));
    }
}
