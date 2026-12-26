using System;
using System.Collections;
using System.Collections.Generic;
using System.Threading.Tasks;
using BetterUdon;
using BetterUdon.Testing;
using UnityEngine;

// The errors for parts of C# that Udon cannot support say what to use instead.

[ExpectCompileError("LinkedList<T> is not supported")]
public class AdviceLinked : BetterUdonBehaviour { public void TestIt() { var list = new LinkedList<int>(); list.AddLast(1); } }

[ExpectCompileError("Sorted collections are not supported")]
public class AdviceSorted : BetterUdonBehaviour { public void TestIt() { var set = new SortedDictionary<int, string>(); set.Add(1, "a"); } }

[ExpectCompileError("Use Mathf")]
public class AdviceMath : BetterUdonBehaviour { public void TestIt() { Debug.Log(MathF.Sqrt(4f)); } }

[ExpectCompileError("Use Debug.Log")]
public class AdviceConsole : BetterUdonBehaviour { public void TestIt() { Console.WriteLine("a"); } }

[ExpectCompileError("Comparers are not supported, except your own")]
public class AdviceComparer : BetterUdonBehaviour { public void TestIt() { var d = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase); d["a"] = 1; } }

[ExpectCompileError("Udon has no threads, so 'Task.Run' is not supported")]
public class AdviceAsync : BetterUdonBehaviour { public void TestIt() { Task.Run(() => Debug.Log(1)); } }

[ExpectCompileError("Collections have no enumerator object. Use foreach")]
public class AdviceEnumerator : BetterUdonBehaviour { public void TestIt() { IEnumerator<int> e = ((IEnumerable<int>)new List<int> { 1 }).GetEnumerator(); while (e.MoveNext()) Debug.Log(e.Current); } }

[ExpectCompileError("'At' returns a reference")]
public class AdviceReference : BetterUdonBehaviour { private int[] _a = { 1, 2 }; private ref int At(int i) => ref _a[i]; public void TestIt() { At(1) = 5; } }

public interface IAdviceShape { int Size(); }
public struct AdviceSquare : IAdviceShape { public int Size() => 4; }
[ExpectCompileError("An interface can only hold classes and behaviours")]
public class AdviceStruct : BetterUdonBehaviour { public void TestIt() { IAdviceShape shape = new AdviceSquare(); Debug.Log(shape.Size()); } }

[ExpectCompileError("Tuple is not supported. Use (int, string)")]
public class AdviceTuple : BetterUdonBehaviour { public void TestIt() { var pair = Tuple.Create(1, "a"); Debug.Log(pair.Item1); } }
