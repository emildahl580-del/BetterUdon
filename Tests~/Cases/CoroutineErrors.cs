// What coroutines cannot do has to be an error while compiling, and never a coroutine that quietly waits too short.
using System.Collections;
using System.Collections.Generic;
using BetterUdon;
using BetterUdon.Testing;
using UnityEngine;

[ExpectCompileError("WaitForFixedUpdate is not supported")]
public class CoroutineFixedUpdate : BetterUdonBehaviour { private IEnumerator Go() { yield return new WaitForFixedUpdate(); Debug.Log("x"); } public void TestIt() { StartCoroutine(Go()); } }

[ExpectCompileError("WaitForEndOfFrame is not supported")]
public class CoroutineEndOfFrame : BetterUdonBehaviour { private IEnumerator Go() { yield return new WaitForEndOfFrame(); Debug.Log("x"); } public void TestIt() { StartCoroutine(Go()); } }

public class ErrorOwnWait : CustomYieldInstruction { public int N; public override bool keepWaiting => N++ < 3; }
[ExpectCompileError("derives from CustomYieldInstruction, which Udon does not have")]
public class CoroutineOwnWait : BetterUdonBehaviour { private IEnumerator Go() { yield return new ErrorOwnWait(); Debug.Log("x"); } public void TestIt() { StartCoroutine(Go()); } }

[ExpectCompileError("'Update' cannot be a coroutine")]
public class CoroutineUpdate : BetterUdonBehaviour { private IEnumerator Update() { yield return null; } public void TestIt() { Debug.Log(1); } }
[ExpectCompileError("needs a name that is known while compiling")]
public class CoroutineUnknownName : BetterUdonBehaviour { public string Name; private IEnumerator Go() { yield return null; } public void TestIt() { StartCoroutine(Name); } }
[ExpectCompileError("has no method 'Nothing' with 'yield'")]
public class CoroutineMissingName : BetterUdonBehaviour { public void TestIt() { StartCoroutine("Nothing"); } }
[ExpectCompileError("'Start' has to be void, or a method with 'yield'")]
public class CoroutineNoYield : BetterUdonBehaviour { private IEnumerator Go() { return null; } private IEnumerator Start() { return Go(); } public void TestIt() { Debug.Log(1); } }
[ExpectCompileError("Collections have no enumerator object")]
public class CoroutineOverList : BetterUdonBehaviour { private IEnumerator Go() { yield return ((IEnumerable)new List<int>()).GetEnumerator(); } public void TestIt() { StartCoroutine(Go()); } }
