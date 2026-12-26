// Udon ignores an event or a variable that does not exist, without a message. A name that is known has to be an error.
using BetterUdon;
using BetterUdon.Testing;
using UnityEngine;

public class ByNameTarget : BetterUdonBehaviour
{
    public float speed = 1;
    public long big = 5;
    public int count = 2;
    private int _hidden = 3;
    public int Auto { get; set; } = 4;
    public int Computed => count * 2;

    public void Show() => Debug.Log(speed + " " + big + " " + count + " " + _hidden + " " + Auto);
    public void Interact() => Debug.Log("used");
    public int Returns() => 1;
    public void Takes(int value) => Debug.Log(value);
    protected virtual void Hidden() => Debug.Log("hidden");
    public void CallDerived() => SendCustomEvent("OnlyInDerived");
}

public class ByNameDerived : ByNameTarget { public void OnlyInDerived() => Debug.Log("derived"); }

public class ByNameWorks : BetterUdonBehaviour
{
    public ByNameTarget target;
    public ByNameDerived derived;

    public void TestEvents()
    {
        target.SendCustomEvent(nameof(ByNameTarget.Show));
        target.SendCustomEvent(nameof(ByNameTarget.Interact));
        target?.SendCustomEvent("Interact");
        derived.CallDerived();
        ByNameTarget known = derived;
        known.SendCustomEvent("OnlyInDerived");
    }

    public void TestVariables()
    {
        target.SetProgramVariable("speed", 5);
        target.SetProgramVariable("big", 6);
        target.SetProgramVariable("_hidden", 7);
        target.SetProgramVariable(nameof(ByNameTarget.Auto), 8);
        target.Show();
        Debug.Log(target.speed + 0.5f);
        Debug.Log(target.big + 1);
        Debug.Log(target.GetProgramVariable("count"));
    }
}

[ExpectCompileError("'ByNameTarget' has no method 'Shwo'")]
public class ByNameTypo : BetterUdonBehaviour { public ByNameTarget target; public void TestIt() { Debug.Log("x"); target.SendCustomEvent("Shwo"); } }

[ExpectCompileError("must be public to be called by an event")]
public class ByNamePrivate : BetterUdonBehaviour { public void TestIt() => SendCustomEventDelayedSeconds(nameof(Later), 1f); private void Later() => Debug.Log("x"); }

[ExpectCompileError("must be a void method")]
public class ByNameReturns : BetterUdonBehaviour { public ByNameTarget target; public void TestIt() { Debug.Log("x"); target.SendCustomEvent("Returns"); } }

[ExpectCompileError("'Takes' has parameters")]
public class ByNameParameters : BetterUdonBehaviour { public ByNameTarget target; public void TestIt() { Debug.Log("x"); target.SendCustomEvent("Takes"); } }

[ExpectCompileError("has no variable 'cuont'")]
public class ByNameVariableTypo : BetterUdonBehaviour { public ByNameTarget target; public void TestIt() => Debug.Log(target.GetProgramVariable("cuont")); }

[ExpectCompileError("has no variable 'Computed'")]
public class ByNameComputed : BetterUdonBehaviour { public ByNameTarget target; public void TestIt() => Debug.Log(target.GetProgramVariable("Computed")); }

[ExpectCompileError("'count' is a int and cannot hold a float")]
public class ByNameWrongType : BetterUdonBehaviour { public ByNameTarget target; public void TestIt() { Debug.Log("x"); target.SetProgramVariable("count", 1.5f); } }

[ExpectCompileError("'ByNameTarget' has no method 'Hide'")]
public class ByNameConditional : BetterUdonBehaviour { public ByNameTarget target; public void TestIt() { Debug.Log("x"); target?.SendCustomEvent("Hide"); } }
