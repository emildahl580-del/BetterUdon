using System;
using BetterUdon;
using UnityEngine;

public delegate bool DsRead(string text, out int value);
public delegate void DsChange(ref int value, ref string log);

public class DsAnimal { public override string ToString() => "animal"; public virtual string Sound() => "-"; }
public class DsDog : DsAnimal { public override string ToString() => "dog"; public override string Sound() => "woof"; }

public struct DsSize
{
    public int Width, Height;
    public void Deconstruct(out int width, out int height) { width = Width; height = Height; }
}

public class DsPair
{
    public object First, Second;
    public virtual void Deconstruct(out object first, out object second) { first = First; second = Second; }
}

public class DsSwapped : DsPair
{
    public override void Deconstruct(out object first, out object second) => base.Deconstruct(out second, out first);
}

public static class DsExtensions
{
    public static void Deconstruct(this Vector3 v, out float x, out float y) { x = v.x; y = v.y; }
}

public class DsOther : BetterUdonBehaviour
{
    public DsRead Read;
    public DsChange Change;
    public Func<DsAnimal> Make;
    public Action<DsDog> Take;
    private int _calls;

    public void Fill()
    {
        Read = (string text, out int value) => { value = text.Length + _calls++; return value > 2; };
        Change = (ref int value, ref string log) => { value *= 2; log += "other"; };
        Make = () => new DsDog();
    }

    public void Use() => Take(new DsDog());
}

public class DelegateSignatures : BetterUdonBehaviour
{
    public DsOther Other;

    private static bool Length(string text, out int value)
    {
        value = text.Length;
        return value > 2;
    }

    private static T Same<T>(T value) => value;
    private static string Two<T, U>(T a, U b) => a + "/" + b;
    private static string Describe(DsAnimal animal) => animal + animal.Sound();
    private static DsDog NewDog() => new DsDog();
    private static void Print(object value) => Debug.Log("printed " + value);

    public void TestReferences()
    {
        DsRead read = Length;
        Debug.Log(read("abc", out int value) + " " + value);
        Debug.Log(read("a", out _));
        DsChange change = (ref int number, ref string log) => { number *= 2; log += "a"; };
        change += (ref int number, ref string log) => { number += 1; log += "b"; };
        int[] numbers = { 5 };
        string text = "";
        change(ref numbers[0], ref text);
        change?.Invoke(ref numbers[0], ref text);
        Debug.Log(numbers[0] + text);
    }

    public void TestGenericMethods()
    {
        Func<int, int> number = Same<int>;
        Func<string, string> text = Same;
        Func<int, string, string> two = Two;
        Debug.Log(number(3) + text("x") + two(1, "b"));
        number += Same<int>;
        number -= Same<int>;
        Debug.Log(number(4));
        number -= Same<int>;
        Debug.Log(number == null);
    }

    public void TestVariance()
    {
        Func<DsAnimal> make = NewDog;
        Debug.Log(make().Sound());
        Func<DsDog, string> describe = Describe;
        Debug.Log(describe(new DsDog()));
        Action<object> print = Print;
        Action<DsAnimal> printAnimal = print;
        Action<string> printText = print;
        printAnimal(new DsDog());
        printText("text");
        Func<DsDog> dog = NewDog;
        make = dog;
        Debug.Log(make());
    }

    public void TestOtherBehaviour()
    {
        Other.Fill();
        Debug.Log(Other.Read("ab", out int value) + " " + value);
        Debug.Log(Other.Read("ab", out value) + " " + value);
        string log = "";
        Other.Change(ref value, ref log);
        Debug.Log(value + log + Other.Make().Sound());
        Action<DsAnimal> take = animal => Debug.Log("took " + animal);
        Other.Take = take;
        Other.Use();
    }

    public void TestPositionalPatterns()
    {
        DsSize size = new DsSize { Width = 1, Height = 7 };
        if (size is (1, var height)) Debug.Log(height);
        Debug.Log(size is (2, _));
        foreach (DsPair pair in new DsPair[] { new DsPair { First = 1, Second = "s" }, new DsSwapped { First = 1, Second = "s" } })
        {
            var (first, second) = pair;
            Debug.Log(first + " " + second);
            Debug.Log(pair switch { (int n, string s) => "int " + n + s, (string s, int n) => "text " + s + n, _ => "other" });
        }

        var (x, y) = new Vector3(3, 4, 5);
        Debug.Log(x + y);
    }
}
