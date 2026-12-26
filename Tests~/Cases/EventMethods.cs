using System;
using BetterUdon;
using BetterUdon.Testing;
using UnityEngine;
using VRC.SDKBase;

// Methods that Unity or VRChat calls. Udon says nothing about a name or an argument that it does not know.

public class EventMethodArguments : BetterUdonBehaviour
{
    private void OnJointBreak(float breakForce) => Debug.Log("broke at " + breakForce);
    private void OnJointBreak2D(Joint2D brokenJoint) => Debug.Log("broke " + (brokenJoint != null));
    private void OnTriggerEnter(Collider other) => Debug.Log("entered " + (other != null));

    // A base type and object can hold what the event passes.
    private void OnTriggerExit(Component other) => Debug.Log("left " + (other != null));
    private void OnAnimatorIK(object layer) => Debug.Log("layer " + (int)layer);
}

public class EventOverloads : BetterUdonBehaviour
{
    private int _steps;

    private void Update(int steps) => _steps += steps;
    private void Update() => Update(2);

    public void TestOverloadIsAnOrdinaryMethod()
    {
        Update(3);
        Update();
        Debug.Log(_steps);
    }
}

public abstract class EventOverloadBase : BetterUdonBehaviour
{
    protected int Started;
    protected void Start() { Started++; }
}

public class EventOverloadInDerived : EventOverloadBase
{
    protected void Start(int count) { Started += count; }
    public void TestEventOfTheBaseStillRuns() { Start(10); Debug.Log(Started); }
}

[ExpectCompileError("'other' of OnTriggerEnter has to be a Collider")]
public class EventWrongClass : BetterUdonBehaviour { private void OnTriggerEnter(Collision other) => Debug.Log("a"); }

[ExpectCompileError("'layer' of OnAnimatorIK has to be a Int32")]
public class EventWrongNumber : BetterUdonBehaviour { private void OnAnimatorIK(float layer) => Debug.Log(layer); }

[ExpectCompileError("OnPlayerJoined(VRCPlayerApi)")]
public class EventWithoutArgument : BetterUdonBehaviour { public void OnPlayerJoined() => Debug.Log("a"); }

[ExpectCompileError("OnOwnershipRequest has to return a bool")]
public class EventWithoutAnswer : BetterUdonBehaviour { public void OnOwnershipRequest(VRCPlayerApi requester, VRCPlayerApi newOwner) => Debug.Log("a"); }

[ExpectCompileError("'Awake' never runs in Udon. Use Start")]
public class EventAwake : BetterUdonBehaviour { private void Awake() => Debug.Log("a"); }

public abstract class EventAwakeBase : BetterUdonBehaviour { protected virtual void Awake() => Debug.Log("a"); }

[ExpectCompileError("'Awake' never runs in Udon. Use Start")]
public class EventAwakeOverride : EventAwakeBase { protected override void Awake() => base.Awake(); }

[ExpectCompileError("'OnVideoPlay' never runs in Udon. Use OnVideoStart")]
public class EventVideoPlay : BetterUdonBehaviour { public void OnVideoPlay() => Debug.Log("a"); }

[ExpectCompileError("'OnAudioFilterRead' never runs in Udon")]
public class EventAudio : BetterUdonBehaviour { private void OnAudioFilterRead(float[] data, int channels) => data[0] = channels; }

/// <summary>A method that the script calls itself can have any name.</summary>
public class EventNamesOfOwnMethods : BetterUdonBehaviour
{
    private void Awake() => Debug.Log("awake");
    public void OnVideoPause() => Debug.Log("pause");
    public void OnGUI() => Debug.Log("gui");

    public void TestOwnMethods()
    {
        Awake();
        SendCustomEvent(nameof(OnVideoPause));
        SendCustomEvent("OnGUI");
    }
}
