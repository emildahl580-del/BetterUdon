using System;
using System.Collections.Generic;
using BetterUdon;
using BetterUdon.Testing;
using UnityEngine;

public abstract class InhAnimal
{
    public string name = "animal";
    protected int legs = 4;
    private int secret = 1;
    public event Action<string> heard;

    protected InhAnimal(string name) { this.name = name; Debug.Log("base " + legs + Describe()); }
    protected InhAnimal() : this("nameless") { }

    public abstract string Speak();
    public virtual string Describe() => name + " has " + legs + " legs, " + Speak();
    public virtual int Speed { get; set; } = 3;
    public int Secret() => secret++;
    public void Tell() { heard?.Invoke(Speak()); }
    public string Twice() => Speak() + Speak();
}

public class InhDog : InhAnimal
{
    public string toy = "ball";
    private int secret = 100;
    public InhDog(string name) : base(name + "!") { legs++; Debug.Log("dog " + toy); }
    public InhDog() { toy = "none"; }
    public override string Speak() => "woof " + toy;
    public int DogSecret() => secret++;
}

public class InhPuppy : InhDog
{
    public InhPuppy(string name) : base(name) { }
    public override string Speak() => "small " + base.Speak();
    public override string Describe() => "puppy: " + base.Describe();
    public override int Speed { get => base.Speed * 2; set => base.Speed = value + 1; }
}

public class InhBird : InhAnimal
{
    public InhBird() : base("bird") { legs = 2; }
    public override string Speak() => "tweet";
    public override string ToString() => "Bird(" + name + ")";
}

public class InhCalls : BetterUdonBehaviour
{
    private InhAnimal[] Zoo() => new InhAnimal[] { new InhDog("rex"), new InhPuppy("bit"), new InhBird(), new InhDog() };

    public void TestVirtual()
    {
        foreach (InhAnimal animal in Zoo())
        {
            Debug.Log(animal.Describe());
            Debug.Log(animal.Twice());
            animal.Speed = 10;
            animal.Speed += 5;
            Debug.Log(animal.Speed);
        }
    }

    public void TestFieldsWithSameName()
    {
        InhDog dog = new InhDog("rex");
        InhAnimal animal = dog;
        dog.DogSecret();
        Debug.Log(dog.DogSecret() + " " + animal.Secret() + " " + dog.Secret());
        animal.name = "changed";
        Debug.Log(dog.name);
    }

    public void TestTypeTests()
    {
        foreach (InhAnimal animal in Zoo())
        {
            Debug.Log((animal is InhDog) + " " + (animal is InhPuppy) + " " + (animal as InhBird != null));
            object boxed = animal;
            Debug.Log((boxed is InhAnimal) + " " + (boxed is InhDog));
            string kind = animal switch { InhPuppy p => "p" + p.toy, InhDog { toy: "none" } => "no toy", InhDog d => "d" + d.toy, _ => "other" };
            Debug.Log(kind);
            if (animal is InhDog) Debug.Log(((InhDog)animal).toy);
        }
        object text = "text";
        object number = 3;
        object list = new List<int> { 1 };
        object nothing = null;
        Debug.Log((text is InhAnimal) + " " + (number is InhAnimal) + " " + (list is InhAnimal) + " " + (nothing is InhAnimal));
    }

    public void TestText()
    {
        foreach (InhAnimal animal in Zoo())
        {
            Debug.Log(animal);
            Debug.Log("a " + animal + $" {animal}" + animal.ToString());
        }
        InhAnimal none = null;
        Debug.Log("none " + none + ".");
    }

    public void TestEvent()
    {
        InhPuppy puppy = new InhPuppy("a");
        puppy.heard += text => Debug.Log("heard " + text);
        puppy.toy = "stick";
        puppy.Tell();
    }

    public void TestDelegate()
    {
        InhAnimal animal = new InhPuppy("a");
        Func<string> speak = animal.Speak;
        Debug.Log(speak());
    }

    public void TestNullCoalescing()
    {
        InhAnimal animal = new InhBird();
        Debug.Log(animal?.Speak() + animal?.Speed + animal?.name);
        animal = null;
        Debug.Log(animal?.Speak() == null);
    }
}

public abstract class InhExpression
{
    public abstract int Evaluate();
    public virtual int Depth => 1;
}
public class InhNumber : InhExpression
{
    private readonly int _value;
    public InhNumber(int value) { _value = value; }
    public override int Evaluate() => _value;
}
public class InhSum : InhExpression
{
    private readonly InhExpression _left, _right;
    public InhSum(InhExpression left, InhExpression right) { _left = left; _right = right; }
    public override int Evaluate() { int left = _left.Evaluate(); int right = _right.Evaluate(); return left * 10 + right; }
    public override int Depth => 1 + Mathf.Max(_left.Depth, _right.Depth);
}

public class InhTree : BetterUdonBehaviour
{
    public void TestTree()
    {
        InhExpression tree = new InhSum(new InhSum(new InhNumber(1), new InhNumber(2)), new InhSum(new InhNumber(3), new InhSum(new InhNumber(4), new InhNumber(5))));
        Debug.Log(tree.Evaluate() + " " + tree.Depth);
    }
}

public interface IInhShape { float Area { get; } string Name { get; set; } int this[int i] { get; set; } }
public interface IInhScalable : IInhShape { void Scale(float by); }
public interface IInhDefault { int Other(); }

public class InhSquare : IInhScalable, IComparable<InhSquare>
{
    private float _side;
    private int[] _data = { 1, 2, 3 };
    public InhSquare(float side) { _side = side; Name = "square"; }
    public virtual float Area => _side * _side;
    public string Name { get; set; }
    public int this[int i] { get => _data[i]; set => _data[i] = value * 2; }
    public void Scale(float by) { _side *= by; }
    public int CompareTo(InhSquare other) => Area.CompareTo(other.Area);
}
public class InhHalf : InhSquare
{
    public InhHalf(float side) : base(side) { }
    public override float Area => base.Area / 2;
}
public class InhPoint : IInhShape
{
    float IInhShape.Area => 0;
    string IInhShape.Name { get => "point"; set => Debug.Log("ignored " + value); }
    int IInhShape.this[int i] { get => i; set { } }
    public override string ToString() => "a point";
}

public class InhShapes : BetterUdonBehaviour
{
    private IInhShape _field;
    public void TestInterface()
    {
        List<IInhShape> shapes = new List<IInhShape> { new InhSquare(2), new InhHalf(2), new InhPoint() };
        foreach (IInhShape shape in shapes)
        {
            Debug.Log(shape.Name + " " + shape.Area);
            shape.Name = "new";
            shape.Name += "er";
            shape[1] = 7;
            shape[1] += 1;
            Debug.Log(shape.Name + shape[1]);
            if (shape is IInhScalable scalable) { scalable.Scale(3); Debug.Log(scalable.Area); }
            Debug.Log(shape is InhSquare square ? square.Name : "no square");
            Debug.Log((shape as IInhScalable) == null);
            Debug.Log(shape);
            Debug.Log(shape.ToString() + shape);
        }
        _field = shapes[1];
        Debug.Log(_field.Area + " " + shapes.IndexOf(_field) + shapes.Contains(null));
        IInhShape[] array = { _field, null };
        Debug.Log(array[0].Area + " " + (array[1] == null) + array.Length);
    }
    public void TestCompare() { Debug.Log(new InhSquare(1).CompareTo(new InhSquare(2)) + " " + new InhSquare(1)[2]); }
}

public class InhBox<T>
{
    protected T value;
    public InhBox(T value) { this.value = value; }
    public virtual string Show() => "box " + value;
    public T Value => value;
}
public class InhNamedBox<T> : InhBox<T>
{
    private string _name;
    public InhNamedBox(string name, T value) : base(value) { _name = name; }
    public override string Show() => _name + " " + base.Show();
}
public class InhIntBox : InhBox<int>
{
    public InhIntBox() : base(5) { value++; }
    public override string Show() => "int " + (value + 1);
}
public interface IInhSource<T> { T Next(); }
public class InhCounter : IInhSource<int> { private int _n; public int Next() => ++_n; }
public class InhWords : IInhSource<string> { public string Next() => "word"; }

public class InhGenerics : BetterUdonBehaviour
{
    private T Pull<T>(IInhSource<T> source) { source.Next(); return source.Next(); }
    public void TestGenerics()
    {
        InhBox<int>[] boxes = { new InhBox<int>(1), new InhNamedBox<int>("n", 2), new InhIntBox() };
        foreach (InhBox<int> box in boxes) Debug.Log(box.Show() + " " + box.Value + (box is InhNamedBox<int>));
        InhBox<string> text = new InhNamedBox<string>("s", "t");
        Debug.Log(text.Show() + text.Value.Length + text);
        Debug.Log(Pull(new InhCounter()) + Pull(new InhWords()));
    }
}

public interface IInhBoth { string Who(int n); int Count { get; set; } }
public class InhBothClass : IInhBoth { public string Who(int n) => "class" + n; public int Count { get; set; } public override string ToString() => "both"; }
public class InhBothBehaviour : BetterUdonBehaviour, IInhBoth { public string Who(int n) => "behaviour" + n; public int Count { get; set; } }
public class InhMixed : BetterUdonBehaviour
{
    public InhBothBehaviour other;
    public void TestMixed()
    {
        IInhBoth[] all = { new InhBothClass(), other };
        foreach (IInhBoth one in all)
        {
            Debug.Log(one.Who(2));
            one.Count = 4;
            one.Count++;
            Debug.Log(one.Count + " " + (one is InhBothClass) + (one is InhBothBehaviour) + (one is IInhBoth));
        }
        Debug.Log(all[0] + "." + all[0].ToString());
        object boxed = all[0];
        Debug.Log((boxed is IInhBoth) + " " + (boxed is InhBothBehaviour) + (boxed as IInhBoth).Who(1));
    }
}

public class InhKey
{
    public int id;
    public override bool Equals(object other) => other is InhKey key && key.id == id;
    public override int GetHashCode() => id;
}
public class InhKeyChild : InhKey { }
public class InhKeyOdd : InhKey { public override bool Equals(object other) => false; }
public class InhEquality : BetterUdonBehaviour
{
    public void TestEquals()
    {
        InhKey a = new InhKeyChild { id = 2 }, b = new InhKey { id = 2 }, c = new InhKeyOdd { id = 2 };
        Debug.Log(a.Equals(b) + " " + b.Equals(a) + " " + c.Equals(a) + " " + a.Equals(null) + (a == b) + a.GetHashCode());
        List<InhKey> keys = new List<InhKey> { a };
        Debug.Log(keys.Contains(b) + " " + keys.IndexOf(c));
        Dictionary<InhKey, string> map = new Dictionary<InhKey, string> { { a, "x" } };
        Debug.Log(map.ContainsKey(b));
        InhDog dog = new InhDog();
        Debug.Log(dog.Equals(dog) + " " + dog.Equals(new InhDog()));
    }
}

public class InhHidden { public string Name() => "base"; public virtual string V() => "v1"; public sealed override string ToString() => V(); }
public class InhHiding : InhHidden { public new string Name() => "derived"; public new virtual string V() => "v2"; }
public class InhHidingMore : InhHiding { public override string V() => "v3"; public static int made; public InhHidingMore(params int[] values) { made += values.Length; } }
public class InhLast : InhHidingMore { public int x = made; }
public class InhHide : BetterUdonBehaviour
{
    public void TestHiding()
    {
        InhHidingMore more = new InhHidingMore(1, 2);
        InhHiding hiding = more; InhHidden hidden = more;
        Debug.Log(more.Name() + hiding.Name() + hidden.Name() + more.V() + hiding.V() + hidden.V() + hidden);
        Debug.Log(new InhLast().V());
    }
}

public interface IInhVisitor { void Visit(InhNode node); }
public class InhNode
{
    public int id; public List<InhNode> children = new List<InhNode>();
    public void Accept(IInhVisitor visitor) { visitor.Visit(this); }
}
public class InhSumVisitor : IInhVisitor
{
    public int sum; private int _depth;
    public void Visit(InhNode node) { _depth++; int mine = _depth; foreach (InhNode child in node.children) child.Accept(this); sum += node.id * mine; _depth--; }
}
public class InhVisit : BetterUdonBehaviour
{
    public void TestVisitor()
    {
        InhNode root = new InhNode { id = 1 };
        for (int i = 0; i < 3; i++) { InhNode child = new InhNode { id = i + 2 }; child.children.Add(new InhNode { id = 10 * i }); root.children.Add(child); }
        InhSumVisitor visitor = new InhSumVisitor();
        root.Accept(visitor);
        Debug.Log(visitor.sum);
    }
}

public class InhDisposable : IDisposable { public void Dispose() { Debug.Log("disposed"); } }
public class InhNet : BetterUdonBehaviour { public void TestNet() { IDisposable d = new InhDisposable(); d.Dispose(); } }

public class InhRef { public virtual void Fill(ref int x) { x++; } }
public class InhRefMore : InhRef { public override void Fill(ref int x) { x += 2; } }
[ExpectCompileError("has ref, out or in parameters")]
public class InhRefUser : BetterUdonBehaviour { public void TestRef() { int x = 0; InhRef r = new InhRefMore(); r.Fill(ref x); Debug.Log(x); } }
public class InhRefKnown : BetterUdonBehaviour { public void TestRef() { int x = 0; InhRefMore r = new InhRefMore(); r.Fill(ref x); Debug.Log(x); } }

public class InhGenericCall { public virtual string Get<T>(T t) => "a" + t; }
public class InhGenericCallMore : InhGenericCall { public override string Get<T>(T t) => "b" + t; }
[ExpectCompileError("is generic")]
public class InhGenericUser : BetterUdonBehaviour { public void TestGeneric() { InhGenericCall r = new InhGenericCallMore(); Debug.Log(r.Get(1)); } }

public interface IInhStruct { int Get(); }
public struct InhStruct : IInhStruct { public int Get() => 1; }
public class InhStructClass : IInhStruct { public int Get() => 2; }
[ExpectCompileError("The struct 'InhStruct' is used as")]
public class InhStructUser : BetterUdonBehaviour { public void TestStruct() { IInhStruct s = new InhStruct(); Debug.Log(s.Get()); } }

public class InhLoopA { public InhLoopA() { new InhLoopB(); } }
public class InhLoopB : InhLoopA { }
[ExpectCompileError("Create it outside the constructor")]
public class InhLoop : BetterUdonBehaviour { public void TestLoop() { new InhLoopA(); } }

public class InhStore
{
    private readonly Dictionary<string, int> _values = new Dictionary<string, int>();
    private readonly int[] _cells = new int[6];
    public int this[string key] { get => _values.ContainsKey(key) ? _values[key] : -1; set => _values[key] = value; }
    public int this[int x, int y] { get => _cells[y * 3 + x]; set => _cells[y * 3 + x] = value; }
}
public struct InhGrid { private int _a, _b; public int this[int i] { get => i == 0 ? _a : _b; set { if (i == 0) _a = value; else _b = value; } } }
public class InhIndexers : BetterUdonBehaviour
{
    public void TestIndexers()
    {
        InhStore store = new InhStore();
        store["a"] = 2; store["a"] += 3; store["b"]++;
        store[2, 1] = 9; int i = 0; store[i++, 0] += 4;
        Debug.Log(store["a"] + " " + store["b"] + " " + store["c"] + " " + store[2, 1] + store[0, 0] + i);
        InhGrid grid = new InhGrid(); InhGrid copy = grid; grid[1] = 5; grid[1] *= 2; grid[0]--;
        Debug.Log(grid[0] + " " + grid[1] + " " + copy[1]);
    }
}

public abstract class InhState
{
    protected InhMachine machine;
    protected InhState(InhMachine machine) { this.machine = machine; }
    public virtual void Enter() { Debug.Log("enter " + GetHashName()); }
    public abstract InhState Next();
    protected abstract string GetHashName();
}
public class InhIdle : InhState
{
    public InhIdle(InhMachine m) : base(m) { }
    public override InhState Next() => new InhRun(machine, 2);
    protected override string GetHashName() => "idle";
}
public class InhRun : InhState
{
    private int _left;
    public InhRun(InhMachine m, int left) : base(m) { _left = left; }
    public override void Enter() { base.Enter(); machine.log += "r" + _left; }
    public override InhState Next() => _left-- > 0 ? (InhState)this : new InhIdle(machine);
    protected override string GetHashName() => "run" + _left;
}
public class InhMachine
{
    public string log = ""; private InhState _state;
    public InhMachine() { _state = new InhIdle(this); }
    public void Step() { _state = _state.Next(); _state.Enter(); }
}

public class InhReceiver : BetterUdonBehaviour
{
    public InhExpression expression; public IInhShape shape = new InhSquare(3); public IInhShape[] shapes = new IInhShape[2];
    public string Use(InhExpression other) { expression = other; return other.Evaluate() + "." + expression.Depth + shape.Area; }
}
public class InhMachineUser : BetterUdonBehaviour
{
    public InhReceiver receiver;
    private InhState[] _states = new InhState[2];
    public void TestMachine()
    {
        InhMachine machine = new InhMachine();
        for (int i = 0; i < 6; i++) machine.Step();
        Debug.Log(machine.log);
        _states[1] = new InhIdle(machine);
        Debug.Log((_states[0] == null) + " " + (_states[1].Next() is InhRun));
    }
    public void TestOtherBehaviour()
    {
        Debug.Log(receiver.Use(new InhSum(new InhNumber(4), new InhNumber(2))));
        Debug.Log(receiver.expression.Evaluate() + " " + receiver.shape.Name + receiver.shapes.Length);
        receiver.shapes[1] = new InhHalf(4);
        Debug.Log(receiver.shapes[1].Area + " " + (receiver.shapes[0] == null));
    }
}

public abstract class InhWorker
{
    protected int total;
    public Func<int, int> Make() { int calls = 0; return x => { calls++; total += Work(x); return total + calls; }; }
    protected abstract int Work(int x);
    public static InhWorker operator +(InhWorker a, int b) { a.total += b; return a; }
}
public class InhDouble : InhWorker { protected override int Work(int x) => x * 2; }
public class InhFactorial : InhWorker { [RecursiveMethod] protected override int Work(int x) => x <= 1 ? 1 : x * Work(x - 1); }
public class InhLambdas : BetterUdonBehaviour
{
    public void TestLambdas()
    {
        InhWorker[] workers = { new InhDouble(), new InhFactorial() };
        foreach (InhWorker worker in workers)
        {
            Func<int, int> work = worker.Make();
            work(3);
            Debug.Log(work(5));
            Debug.Log((worker + 1).Make()(4));
        }
        IInhSource<int> source = new InhCounter();
        Func<int> next = source.Next;
        next();
        Debug.Log(next() + source.Next());
    }
    public void TestArguments()
    {
        InhExpression one = new InhNumber(1);
        int i = 0;
        InhExpression[] list = { one, new InhNumber(2), new InhNumber(3) };
        Debug.Log(list[i++].Evaluate() + list[i++].Evaluate() * 10 + list[i].Evaluate() * 100);
        InhExpression e = i > 5 ? one : new InhSum(one, list[1]);
        InhExpression n = null;
        Debug.Log((n ?? e).Evaluate());
    }
}

public class InhBaseDelegate : InhNumber { public InhBaseDelegate() : base(1) { } public override int Evaluate() => 2; public Func<int> Get() => base.Evaluate; }
[ExpectCompileError("Use a lambda")]
public class InhBaseDelegateUser : BetterUdonBehaviour { public void TestDelegate() { Debug.Log(new InhBaseDelegate().Get()()); } }
