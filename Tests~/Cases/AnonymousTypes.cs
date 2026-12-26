using System;
using System.Collections.Generic;
using System.Linq;
using BetterUdon;
using BetterUdon.Testing;
using UnityEngine;

public class AnonymousTypes : BetterUdonBehaviour
{
    private string[] _names = { "Bob", "Ann", "Bo", "Al", "Cat" };

    public void TestValues()
    {
        int count = 3;
        var item = new { Name = "axe", count, Position = new Vector3(1, 2, 3), Maybe = (int?)null };
        Debug.Log(item.Name + item.count + item.Position.y + (item.Maybe == null));
        count = 4;
        Debug.Log(item.count);
        Debug.Log(new { A = 1, B = "x", C = 1.5f });
        Debug.Log($"{new { Only = true }}" + new { Only = true }.ToString());
        var other = new { Name = "a", Inner = new { X = 1, Y = 2 } };
        Debug.Log(other.Inner.X + other.Inner.Y + " " + other);
        Debug.Log(new { A = 1, B = 2 }.Equals(new { A = 1, B = 2 }) + " " + new { A = 1, B = 2 }.Equals(new { A = 1, B = 3 }));
        var array = new[] { new { Id = 1 }, new { Id = 2 } };
        Debug.Log(array.Length + array[1].Id);
        array[0] = null;
        Debug.Log((array[0] == null) + " " + (array[1] != null) + array[0]?.Id);
        Debug.Log(item is { Name: "axe", count: > 2 });
        Action later = () => Debug.Log(item.Name);
        later();
    }

    public void TestWithLinq()
    {
        var infos = _names.Select((name, i) => new { name, name.Length, Index = i }).Where(info => info.Length > 2).OrderBy(info => info.name).ToList();
        foreach (var info in infos) Debug.Log(info.name + info.Length + info.Index);
        Debug.Log(infos.Count + infos[0].name + infos.First());
        Debug.Log(infos.FirstOrDefault(info => info.Index > 100) == null);
        foreach (var group in _names.GroupBy(name => new { First = name[0], name.Length }))
            Debug.Log(group.Key.First + " " + group.Key.Length + " " + group.Count());
        Debug.Log(_names.Select(name => new { L = name.Length }).Distinct().Count());
        foreach (var x in from name in _names let size = name.Length where size < 3 select new { name, size }) Debug.Log(x.name + x.size);
        Dictionary<string, int> map = infos.ToDictionary(info => info.name, info => info.Index);
        Debug.Log(map["Cat"]);
    }

    public void TestNullables()
    {
        int?[] values = { 1, null, 1, null, 3 };
        Debug.Log(values.Distinct().Count() + " " + values.Contains(null) + values.Contains(3) + new List<int?>(values).IndexOf(null));
        TextOwn2?[] structs = { new TextOwn2 { A = 1 }, null, new TextOwn2 { A = 1 } };
        Debug.Log(structs.Distinct().Count());
    }
}

public struct TextOwn2 { public int A; }

[ExpectCompileError("with '==' is not supported")]
public class AnonymousCompared : BetterUdonBehaviour
{
    public void TestCompare() { var a = new { X = 1 }; var b = a; Debug.Log(a == b); }
}
