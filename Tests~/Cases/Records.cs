using System.Collections.Generic;
using BetterUdon;
using BetterUdon.Testing;
using UnityEngine;

public record RecPoint(int X, string Name)
{
    public float Scale { get; init; } = 1.5f;
    public int Double => X * 2;
    private int _hidden = X + 1;
    public int Hidden() => _hidden;
}

public record RecEmpty;
public record RecPlain { public int A = 1; public RecPoint Inner { get; set; } }
public abstract record RecShape(string Kind) { public abstract float Area(); }
public record RecCircle(float Radius) : RecShape("circle") { public override float Area() => Radius * Radius * 3; }
public sealed record RecRing(float Radius, float Hole) : RecCircle(Radius) { public override float Area() => base.Area() - Hole; }
public record RecPair<T>(T First, T Second) { public RecPair<T> Swap() => new RecPair<T>(Second, First); }
public record RecNamed(string Name) { public override string ToString() => "named " + Name; }
public record RecLoose(string Name, int Id) { public virtual bool Equals(RecLoose other) => other != null && Id == other.Id; public override int GetHashCode() => Id; }
public struct RecSize { public int Width; }
public record RecBox(RecSize Size, bool Open, Vector3 At, RecKind Kind, int? Maybe, object Any) { public RecSize Free; }
public enum RecKind { Small, Large }
public record RecShort(int X) { public RecShort() : this(7) { } }

public record RecNode(int Value, RecNode Next);
public sealed record RecTree(string Name) { public List<RecTree> Children = new List<RecTree>(); public RecTree Parent; }

public class Records : BetterUdonBehaviour
{
    public void TestCreate()
    {
        RecPoint point = new RecPoint(3, "a") { Scale = 2 };
        Debug.Log(point.X + point.Name + point.Scale + point.Double + point.Hidden());
        Debug.Log(new RecPoint(Name: "n", X: 1).Scale);
        Debug.Log(new RecShort().X + new RecShort(2).X);
        var (x, name) = point;
        Debug.Log(x + name);
        point.Deconstruct(out int again, out _);
        Debug.Log(again);
    }

    public void TestWith()
    {
        RecPoint point = new RecPoint(3, "a");
        RecPoint moved = point with { X = 5, Scale = 9 };
        Debug.Log(point.X + " " + moved.X + moved.Name + moved.Scale + moved.Hidden());
        RecShape shape = new RecRing(2, 1);
        RecShape other = shape with { Kind = "ring" };
        Debug.Log(other.Kind + other.Area() + shape.Kind + (other is RecRing));
        RecBox box = new RecBox(new RecSize { Width = 1 }, true, new Vector3(1, 2, 3), RecKind.Large, null, "any");
        RecBox copy = box with { };
        copy.Free.Width = 5;
        Debug.Log(box.Free.Width + " " + copy.Free.Width);
    }

    public void TestEquality()
    {
        RecPoint a = new RecPoint(1, "a"), b = new RecPoint(1, "a"), none = null;
        Debug.Log((a == b) + " " + (a != b) + " " + (a == none) + (none == null) + (none != a) + a.Equals(b));
        Debug.Log((a == (b with { Scale = 0 })) + " " + object.ReferenceEquals(a, b));
        RecShape circle = new RecCircle(2), ring = new RecRing(2, 1);
        Debug.Log((circle == ring) + " " + (ring == new RecRing(2, 1)) + circle.Equals((object)new RecCircle(2)) + circle.Equals("x"));
        Debug.Log(new RecLoose("a", 1) == new RecLoose("b", 1));
        Debug.Log(new RecPair<RecPoint>(a, b) == new RecPair<RecPoint>(b, a));
        List<RecPoint> list = new List<RecPoint> { a };
        Debug.Log(list.Contains(b) + " " + list.IndexOf(new RecPoint(2, "a")));
        Dictionary<RecPoint, int> map = new Dictionary<RecPoint, int> { [a] = 4 };
        Debug.Log(map[b]);
        Debug.Log(new RecBox(new RecSize { Width = 1 }, true, new Vector3(1, 2, 3), RecKind.Large, 3, 4) ==
                  new RecBox(new RecSize { Width = 1 }, true, new Vector3(1, 2, 3), RecKind.Large, 3, 4));
    }

    public void TestText()
    {
        Debug.Log(new RecPoint(1, null));
        Debug.Log("" + new RecEmpty() + new RecNamed("x") + new RecPair<int>(1, 2).Swap());
        Debug.Log(new RecPlain { Inner = new RecPoint(1, "i") }.ToString());
        object shape = new RecRing(2, 1);
        Debug.Log($"{shape}");
        Debug.Log(new RecPair<string>("a", null));
    }

    public void TestTextOfValues()
    {
        Debug.Log(new RecPair<RecKind>(RecKind.Small, RecKind.Large) + " " + new RecPair<bool>(true, false) + new RecPair<int?>(1, null));
    }

    public void TestNested()
    {
        RecNode a = new RecNode(1, new RecNode(2, new RecNode(3, null)));
        RecNode b = new RecNode(1, new RecNode(2, new RecNode(3, null)));
        Debug.Log(a);
        Debug.Log((a == b) + " " + (a == b with { Next = null }) + (a.Next.Equals(b.Next)));
        RecTree root = new RecTree("root");
        RecTree child = new RecTree("child") { Parent = root };
        Debug.Log(child == (child with { }));
        Debug.Log(child == (child with { Parent = new RecTree("root") }));
    }

    public void TestPatterns()
    {
        foreach (RecShape shape in new RecShape[] { new RecCircle(1), new RecRing(3, 2) })
            Debug.Log(shape switch { RecRing(var radius, 2) => "ring " + radius, RecCircle { Radius: 1 } => "one", _ => "other" });
    }
}

public record RecCopied(int X) { protected RecCopied(RecCopied other) { X = other.X + 1; } }

[ExpectCompileError("has its own copy constructor")]
public class RecordCopyUser : BetterUdonBehaviour { public void TestCopy() { Debug.Log((new RecCopied(1) with { }).X); } }

[ExpectCompileError("'GetHashCode' is not supported on records")]
public class RecordHashUser : BetterUdonBehaviour { public void TestHash() { Debug.Log(new RecEmpty().GetHashCode()); } }
