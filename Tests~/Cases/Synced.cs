// Sender and receiver for HostTests/Sync.cs, plus what can be checked with a single player.
using BetterUdon;
using BetterUdon.Testing;
using UnityEngine;
using VRC.SDK3.UdonNetworkCalling;
using VRC.Udon.Common.Interfaces;

public struct SyncedPerson
{
    public string name;
    public int age;
    public SyncedPlace place;
}

public struct SyncedPlace
{
    public Vector3 position;
}

public class SyncedValues : BetterUdonBehaviour
{
    [BetterUdonSynced] public int score;
    [BetterUdonSynced] public string message;
    [BetterUdonSynced] public int[] cards;

    public void Change()
    {
        score = 7;
        message = "hello";
        cards = new int[] { 1, 2, 3 };
    }

    public void Print()
    {
        Debug.Log(score);
        Debug.Log(message);
        Debug.Log(cards[0] + "," + cards[1] + "," + cards[2]);
    }
}

public class SyncedStruct : BetterUdonBehaviour
{
    [BetterUdonSynced] public SyncedPerson person;

    public void Change()
    {
        person.name = "Ann";
        person.age = 30;
        person.place.position = new Vector3(1f, 2f, 3f);
    }

    public void Print() => Debug.Log(person.name + " " + person.age + " " + person.place.position);
}

public class SyncedStructArray : BetterUdonBehaviour
{
    [BetterUdonSynced] public SyncedPerson[] people;

    public void Change()
    {
        people = new SyncedPerson[2];
        people[0].name = "Ann";
        people[0].age = 1;
        people[1].name = "Bob";
        people[1].age = 2;
    }

    public void Shrink()
    {
        people = new SyncedPerson[1];
        people[0].name = "Cid";
        people[0].age = 3;
    }

    public void Print()
    {
        string text = people.Length + ":";
        for (int i = 0; i < people.Length; i++)
            text += (i == 0 ? " " : ", ") + people[i].name + " " + people[i].age;
        Debug.Log(text);
    }
}

public class SyncedCallbackMethod : BetterUdonBehaviour
{
    [BetterUdonSynced(OnChange = nameof(Changed))] public int value;

    private void Changed() => Debug.Log("changed to " + value);
    public void Change() => value = 4;
    public void Print() => Debug.Log(value);
}

public class SyncedCallbackProperty : BetterUdonBehaviour
{
    [BetterUdonSynced(OnChange = nameof(Value))] public int value;

    public int Value
    {
        get { return value; }
        set { Debug.Log("set " + value); }
    }

    public void Change() => value = 4;
    public void Print() => Debug.Log(value);
}

public class SyncedHandler : BetterUdonBehaviour
{
    [BetterUdonSynced] public SyncedPerson person;

    public override void OnDeserialization(VRC.Udon.Common.DeserializationResult result) => Debug.Log("got " + person.name);
    public void Change() => person.name = "Ann";
    public void Print() => Debug.Log(person.name);
}

public class NetworkCalls : BetterUdonBehaviour
{
    public void TestRequestSerialization() => RequestSerialization();
    public void TestNetworkEvent() => SendCustomNetworkEvent(NetworkEventTarget.Owner, "Ping");
    public void TestNetworkEventWithArguments() => SendCustomNetworkEvent(NetworkEventTarget.All, "Damage", 12, "fire");
    public void TestTakeOwnership() => TakeOwnership();
    public void Ping() => Debug.Log("ping");
    [NetworkCallable] public void Damage(int amount, string kind) => Debug.Log(amount + kind);
}

public class NetworkCallableDamage : BetterUdonBehaviour
{
    [NetworkCallable(5)]
    public void Hit(int amount, string source) => Debug.Log(source + " hits for " + amount);
}

[ExpectCompileError("Use manual sync for arrays")]
public class SyncedArrayWithInterpolation : BetterUdonBehaviour
{
    [BetterUdonSynced] public int[] values;
    [BetterUdonSynced(BetterUdonSyncMode.Linear)] public float position;
}

[ExpectCompileError("Udon cannot synchronise")]
public class SyncedUnsupportedType : BetterUdonBehaviour
{
    [BetterUdonSynced] public GameObject target;
}

[ExpectCompileError("cannot have synced variables")]
[BetterUdonBehaviourSyncMode(BetterUdonBehaviourSyncMode.None)]
public class SyncedButModeNone : BetterUdonBehaviour
{
    [BetterUdonSynced] public int value;
}

[ExpectCompileError("cannot be sent over the network")]
public class NetworkCallableBadParameter : BetterUdonBehaviour
{
    [NetworkCallable] public void Hit(GameObject target) => Debug.Log("hit");
}
