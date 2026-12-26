// Behaviours for HostTests/NetworkEvents.cs, and network events that VRChat would refuse while the world runs.
using System.Collections.Generic;
using BetterUdon;
using BetterUdon.Testing;
using UnityEngine;
using VRC.SDK3.UdonNetworkCalling;
using VRC.SDKBase;
using VRC.Udon.Common.Interfaces;

public class EventTarget : BetterUdonBehaviour
{
    [NetworkCallable] public void Tell(int number, string text) => Debug.Log("told " + number + " " + text);
    [NetworkCallable] public void Take(float amount) => Debug.Log("take " + amount);
    public void Ping() => Debug.Log("ping");
    private void Hidden() => Debug.Log("hidden");
}

public class EventArguments : BetterUdonBehaviour
{
    public EventTarget other;
    private int _number;

    private int Next() { Debug.Log("next"); return ++_number; }
    private string Text() { Debug.Log("text"); return "a"; }

    [NetworkCallable] public void Tell(int number, string text) => Debug.Log("own " + number + " " + text);

    public void SendNamed() =>
        SendCustomNetworkEvent(eventName: nameof(Tell), target: NetworkEventTarget.All, parameter1: Text(), parameter0: Next());

    public void SendConditional()
    {
        other?.SendCustomNetworkEvent(NetworkEventTarget.All, nameof(EventTarget.Tell), 3, "b");
        EventTarget nobody = null;
        nobody?.SendCustomNetworkEvent(NetworkEventTarget.All, nameof(EventTarget.Tell), 4, "c");
    }

    public void SendUdonBehaviour()
    {
        NetworkCalling.SendCustomNetworkEvent(udonBehaviour, NetworkEventTarget.All, nameof(Tell), 5, "d");
        NetworkCalling.SendCustomNetworkEvent(other.udonBehaviour, NetworkEventTarget.All, nameof(Tell), 6, "e");
        other.udonBehaviour.SendCustomNetworkEvent(NetworkEventTarget.All, nameof(Tell), 7, "f");
        other?.udonBehaviour.SendCustomNetworkEvent(NetworkEventTarget.All, nameof(Tell), 8, "g");
    }
}

public class EventSender : BetterUdonBehaviour
{
    [NetworkCallable]
    public void Who(int id)
    {
        VRCPlayerApi player = NetworkCalling.CallingPlayer;
        Debug.Log(player.displayName + " " + (player.playerId == id) + " " + NetworkCalling.InNetworkCall);
    }

    public void Send()
    {
        SendCustomNetworkEvent(NetworkEventTarget.All, nameof(Who), Networking.LocalPlayer.playerId);
        Debug.Log(NetworkCalling.InNetworkCall + " " + (NetworkCalling.CallingPlayer == null));
    }
}

/// <summary>Both have a parameter that would be called Add_x_y__param, and there is a variable with that kind of name.</summary>
public class EventNames : BetterUdonBehaviour
{
    public int Hit_amount__param = 3;
    [NetworkCallable] public void Add_x(int y) => Debug.Log("number " + (y + 1));
    [NetworkCallable] public void Add(string x_y) => Debug.Log("text " + x_y);
    [NetworkCallable] public void Hit(int amount) => Debug.Log(amount + " " + Hit_amount__param);

    public void Send()
    {
        SendCustomNetworkEvent(NetworkEventTarget.Self, nameof(Add_x), 4);
        SendCustomNetworkEvent(NetworkEventTarget.Self, nameof(Add), "t");
        SendCustomNetworkEvent(NetworkEventTarget.Self, nameof(Hit), 1);
    }
}

public abstract class EventGenericBase<T> : BetterUdonBehaviour
{
    protected T last;
    [NetworkCallable] public void Got(T value) { last = value; System.Action print = () => Debug.Log("got " + value + " " + last); print(); }
    protected void Send(T value) => SendCustomNetworkEvent(NetworkEventTarget.All, nameof(Got), value);
    public void OnOwnershipTransferred(VRCPlayerApi player) => Debug.Log("owner " + player.displayName);
}

public class EventGeneric : EventGenericBase<int>
{
    public void SendFour() => Send(4);
    public void Take() => TakeOwnership();
}

/// <summary>The base class sends an event that only one of the derived classes has.</summary>
public class EventOnlyInDerivedBase : BetterUdonBehaviour
{
    public void Send() => SendCustomNetworkEvent(NetworkEventTarget.All, "Special");
}

public class EventInDerived : EventOnlyInDerivedBase { public void Special() => Debug.Log("special"); }
public class EventNotInDerived : EventOnlyInDerivedBase { public void TestIt() => Debug.Log("fine"); }

/// <summary>SetOwner runs OnOwnershipTransferred again before the first one ends.</summary>
public class EventInItself : BetterUdonBehaviour
{
    public void Take() => TakeOwnership();

    public void OnOwnershipTransferred(VRCPlayerApi player)
    {
        if (!player.isLocal && !Networking.IsOwner(gameObject) && Networking.LocalPlayer.displayName == "Ann")
            Networking.SetOwner(Networking.LocalPlayer, gameObject);

        Debug.Log("owner " + player.displayName);
    }
}

public class EventStore : BetterUdonBehaviour
{
    private readonly List<string> _items = new List<string>();
    [System.NonSerialized] public List<int> numbers = new List<int> { 1 };
    [System.NonSerialized] public int[,] grid = new int[2, 3];
    public Dictionary<string, int> Prices { get; set; } = new Dictionary<string, int> { { "a", 5 } };

    public int Add(string item)
    {
        _items.Add(item);
        return _items.Count;
    }

    public void Print() => Debug.Log(_items.Count + " " + numbers.Count + " " + grid.Length + " " + Prices["a"]);
}

/// <summary>VRChat runs network events for a player who is still loading, before OnEnable and Start.</summary>
public class EventWhileLoading : BetterUdonBehaviour
{
    public EventStore store;
    private readonly List<int> _own = new List<int>();

    private void Start() => Debug.Log("start " + _own.Count);

    [NetworkCallable]
    public void Add(string item)
    {
        _own.Add(1);
        Debug.Log(store.Add(item) + " " + store.numbers.Count + " " + store.grid.Length + " " + store.Prices["a"]);
    }

    [NetworkCallable] public void Replace(int count) => store.numbers = new List<int>(new int[count]);
    public void SendAdd() => SendCustomNetworkEvent(NetworkEventTarget.All, nameof(Add), "x");
    public void SendReplace() => SendCustomNetworkEvent(NetworkEventTarget.All, nameof(Replace), 4);
    public void PrintStore() => store.Print();
}

/// <summary>Nothing is synced, but events have to arrive also when the object is set to None.</summary>
public class EventNeedsSync : BetterUdonBehaviour { [NetworkCallable] public void Hit() => Debug.Log("hit"); }
public class EventNeedsSyncToSend : BetterUdonBehaviour { public void Hit() { } public void Send() => SendCustomNetworkEvent(NetworkEventTarget.All, nameof(Hit)); }
public class EventNeedsNothing : BetterUdonBehaviour { public void Hit() => Debug.Log("hit"); }

[ExpectCompileError("takes a float")]
public class EventWrongAfterConditional : BetterUdonBehaviour { public EventTarget other; public void Send() => other?.SendCustomNetworkEvent(NetworkEventTarget.All, nameof(EventTarget.Take), 3); }

[ExpectCompileError("takes a float")]
public class EventWrongNamed : BetterUdonBehaviour { public EventTarget other; public void Send() => other.SendCustomNetworkEvent(parameter0: 3, eventName: nameof(EventTarget.Take), target: NetworkEventTarget.All); }

[ExpectCompileError("takes a float")]
public class EventWrongStatic : BetterUdonBehaviour
{
    [NetworkCallable] public void Take(float amount) => Debug.Log(amount);
    public void Send() => NetworkCalling.SendCustomNetworkEvent((IUdonEventReceiver)udonBehaviour, NetworkEventTarget.All, nameof(Take), 3);
}

[ExpectCompileError("cannot be null. Send default(int)")]
public class EventNullNumber : BetterUdonBehaviour { public EventTarget other; public void Send() => other.SendCustomNetworkEvent(NetworkEventTarget.All, nameof(EventTarget.Tell), default, "a"); }

[ExpectCompileError("'Hidden' has to be a public void method")]
public class EventToPrivate : BetterUdonBehaviour { public EventTarget other; public void Send() => other.SendCustomNetworkEvent(NetworkEventTarget.All, "Hidden"); }

[ExpectCompileError("'Count' has to be a public void method")]
public class EventWithResult : BetterUdonBehaviour { public int Count() => 1; public void Send() => SendCustomNetworkEvent(NetworkEventTarget.All, nameof(Count)); }

[ExpectCompileError("has no method 'Pong'")]
public class EventMissing : BetterUdonBehaviour { public EventTarget other; public void Send() => other.SendCustomNetworkEvent(NetworkEventTarget.All, "Pong"); }

[ExpectCompileError("'Close' has to be a public void method")]
public class EventEitherName : BetterUdonBehaviour
{
    public bool open;
    public void Open() => open = true;
    private void Close() => open = false;
    public void Send() => SendCustomNetworkEvent(NetworkEventTarget.All, open ? nameof(Close) : nameof(Open));
}

[ExpectCompileError("'Interact' is a built-in event")]
public class EventBuiltIn : BetterUdonBehaviour { public void Interact() { } public void Send() => SendCustomNetworkEvent(NetworkEventTarget.All, nameof(Interact)); }

[ExpectCompileError("VRCPlayerApi cannot be sent over the network")]
public class EventWithPlayer : BetterUdonBehaviour { public string to; public void Send() => SendCustomNetworkEvent(NetworkEventTarget.All, to, Networking.LocalPlayer); }

[ExpectCompileError("must be a non-static")]
public class EventStatic : BetterUdonBehaviour { [NetworkCallable] public static void Hit(int amount) => Debug.Log(amount); }

[ExpectCompileError("so 'Hit' cannot be called over the network")]
[BetterUdonBehaviourSyncMode(BetterUdonBehaviourSyncMode.None)]
public class EventCallableWithoutSync : BetterUdonBehaviour { [NetworkCallable] public void Hit(int amount) => Debug.Log(amount); }

[BetterUdonBehaviourSyncMode(BetterUdonBehaviourSyncMode.None)]
public class EventNoSync : BetterUdonBehaviour { public void Hit() => Debug.Log("hit"); }

[ExpectCompileError("'EventNoSync' is [BetterUdonBehaviourSyncMode(None)]")]
public class EventToNoSync : BetterUdonBehaviour { public EventNoSync other; public void Send() => other.SendCustomNetworkEvent(NetworkEventTarget.All, nameof(EventNoSync.Hit)); }

public class EventHiddenBase : BetterUdonBehaviour { [NetworkCallable] public void Hit(int amount) => Debug.Log("base"); }

[ExpectCompileError("'Hit' needs [NetworkCallable]")]
public class EventHidden : EventHiddenBase { public new void Hit(int amount) => Debug.Log("new"); public void Send() => SendCustomNetworkEvent(NetworkEventTarget.All, nameof(Hit), 1); }

[ExpectCompileError("cannot be stored in a delegate")]
public class EventApiInDelegate : BetterUdonBehaviour { public void TestIt() { System.Action<string> send = SendCustomEvent; send("Ping"); } }
