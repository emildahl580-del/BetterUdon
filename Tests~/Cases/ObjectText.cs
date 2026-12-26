using System;
using System.Collections.Generic;
using BetterUdon;
using UnityEngine;

public class TxtBox<T> { public T v; public virtual string Show() => "box" + v; }
public class TxtMore<T> : TxtBox<T> { public override string Show() => "more" + v; public override string ToString() => "TxtMore " + v; }
public class TxtPair<T> : TxtBox<T> { public TxtBox<T[]> many = new TxtMore<T[]> { v = new T[2] }; public override string Show() => "pair" + many.Show().Length; }
public static class TxtFactory
{
    public static TxtBox<T> Make<T>(T value) => new TxtMore<T> { v = value };
    public static TxtBox<List<T>> Wrap<T>(T value) => MakeList(new List<T> { value });
    private static TxtBox<List<T>> MakeList<T>(List<T> values) => new TxtMore<List<T>>();
}
public class TxtHolder : BetterUdonBehaviour
{
    public TxtBox<int> box; public TxtBox<string> made; public TxtBox<float> pair; public object any;
    public void Fill() { box = new TxtMore<int> { v = 3 }; made = TxtFactory.Make("text"); pair = new TxtPair<float>(); any = made; }
}
public class TxtReader : BetterUdonBehaviour
{
    public TxtHolder other;
    public void TestGenericFromElsewhere()
    {
        other.SendCustomEvent("Fill");
        Debug.Log(other.box.Show() + other.made.Show() + other.pair.Show());
        Debug.Log((other.box is TxtMore<int>) + " " + other.made + " " + other.any);
        Debug.Log(other.any is TxtMore<string>);
    }
}

public class TxtPlain { public int x; }
public class TxtNamed : TxtPlain { public override string ToString() => "named" + x; }
public class TxtUser : BetterUdonBehaviour
{
    private object _field = 4;
    public void TestObject()
    {
        object[] values = { new TxtPlain(), new TxtNamed { x = 2 }, new TxtMore<int> { v = 1 }, 5, "text", null, true, 2.5f };
        foreach (object value in values)
        {
            Debug.Log(value ?? "none");
            Debug.Log("a" + value + "b");
            Debug.Log($"{value}");
            Debug.Log($"<{value}> {value,6}|");
            if (value != null) Debug.Log(value.ToString());
        }
        Debug.Log(_field + "!" + $"{_field:000}");
    }
    public void TestFormat()
    {
        TxtNamed named = new TxtNamed { x = 7 };
        object boxed = named;
        Debug.Log(string.Format("{0} {1}", named, boxed));
        Debug.Log(string.Format("{0}", boxed) + $"{named,9}|{boxed,9}");
        Debug.Log(string.Concat(boxed, named));
        string cast = (string)(object)"kept";
        Debug.Log(cast + (boxed as string == null));
    }
    public void TestText() { string text = ""; object o = new TxtNamed(); text += o; text += new TxtPlain(); Debug.Log(text); }
}
