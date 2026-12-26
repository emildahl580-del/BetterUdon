// Behaviours for HostTests/Multiplayer.cs, which runs them for several players at once.
using BetterUdon;
using BetterUdon.Testing;
using UnityEngine;
using VRC.SDK3.UdonNetworkCalling;
using VRC.SDKBase;
using VRC.Udon.Common.Interfaces;

public class MultiCounter : BetterUdonBehaviour
{
    [BetterUdonSynced(OnChange = nameof(Counted))] public int count;
    [BetterUdonSynced(OnChange = nameof(Named))] public string title = "none";

    private void Counted() => Debug.Log("count " + count);
    private void Named() => Debug.Log("title " + title);

    public void Click()
    {
        TakeOwnership();
        count++;
        RequestSerialization();
    }

    public void Rename()
    {
        TakeOwnership();
        title = "round " + count;
        RequestSerialization();
    }

    public void Resend() => RequestSerialization();
    public void ChangeAlone() => count = 50;
    public void Print() => Debug.Log(count + " " + title);
}

public class MultiEmpty : BetterUdonBehaviour
{
    [BetterUdonSynced] public string text;
    [BetterUdonSynced] public int[] numbers;
    [BetterUdonSynced] public string[] names;
    [BetterUdonSynced] public VRCUrl link;
    [BetterUdonSynced] public MultiCard card;
    [BetterUdonSynced] public MultiCard[] hand;
    [BetterUdonSynced] public MultiSuit suit;
    [BetterUdonSynced] public MultiSuit[] suits;

    public void Send() => RequestSerialization();

    public void Deal()
    {
        hand = new MultiCard[2];
        hand[1].label = "ace";
        hand[1].suit = MultiSuit.Spades;
        suit = MultiSuit.Hearts;
        suits = new MultiSuit[] { MultiSuit.Spades, MultiSuit.Hearts };
        RequestSerialization();
    }

    public void Print()
    {
        Debug.Log(hand.Length + " [" + hand[0].label + "] " + hand[1].label + " " + (hand[1].suit == MultiSuit.Spades) + " " +
                  (suit == MultiSuit.Hearts) + " " + suits.Length + " " + (suits[0] == MultiSuit.Spades));
    }
}

public enum MultiSuit : byte { None, Hearts, Spades }

public struct MultiCard
{
    public string label;
    public MultiSuit suit;
    public VRCUrl picture;
}

public class MultiSetter : BetterUdonBehaviour
{
    [BetterUdonSynced(OnChange = nameof(Health))] public int health = 100;
    [BetterUdonSynced] public int round;

    public int Health
    {
        get { return health; }
        set
        {
            Debug.Log(health + " -> " + value + " in round " + round);
            health = value;
        }
    }

    public void Hit()
    {
        Health -= 30;
        round++;
        RequestSerialization();
    }
}

public abstract class MultiBase : BetterUdonBehaviour
{
    [BetterUdonSynced(OnChange = nameof(Changed))] public int value;
    [BetterUdonSynced(OnChange = nameof(Speed))] public float speed;

    public float Speed
    {
        get { return speed; }
        set { speed = value; Debug.Log("speed " + value); }
    }

    protected virtual void Changed() => Debug.Log("base " + value);
}

public class MultiDerived : MultiBase
{
    protected override void Changed() => Debug.Log("derived " + value);

    public void Change()
    {
        value = 3;
        speed = 1.5f;
        RequestSerialization();
    }
}

public class MultiStructChange : BetterUdonBehaviour
{
    [BetterUdonSynced(OnChange = nameof(CardChanged))] public MultiCard card;
    [BetterUdonSynced(OnChange = nameof(HandChanged))] public MultiCard[] hand;
    [BetterUdonSynced] public int other;

    private void CardChanged() => Debug.Log("card " + card.label);
    private void HandChanged() => Debug.Log("hand " + hand.Length);

    public void ChangeOther() { other++; RequestSerialization(); }
    public void ChangeCard() { card.label = "king"; RequestSerialization(); }
    public void ChangeHand() { hand = new MultiCard[] { new MultiCard { label = "a" } }; RequestSerialization(); }
    public void ChangeInHand() { hand[0].suit = MultiSuit.Hearts; RequestSerialization(); }
}

public class MultiPrivate : BetterUdonBehaviour
{
    [BetterUdonSynced] private int _score = 2;
    [BetterUdonSynced, HideInInspector] public string hidden = "h";
    [BetterUdonSynced] private MultiCard _card;

    public void Change()
    {
        _score *= 5;
        hidden += "i";
        _card.label = "queen";
        RequestSerialization();
    }

    public void Print() => Debug.Log(_score + " " + hidden + " " + _card.label);
}

public class MultiOwner : BetterUdonBehaviour
{
    [BetterUdonSynced] public bool locked;
    public MultiChild child;

    public bool OnOwnershipRequest(VRCPlayerApi requester, VRCPlayerApi newOwner)
    {
        Debug.Log(requester.displayName + " asks for " + newOwner.displayName);
        if (locked)
            return false;
        return true;
    }

    public void OnOwnershipTransferred(VRCPlayerApi player) => Debug.Log("owner is " + player.displayName + (player.isLocal ? " (me)" : ""));

    public void Take()
    {
        TakeOwnership();
        Debug.Log("mine: " + Networking.IsOwner(gameObject));
    }

    public void Lock() { locked = true; RequestSerialization(); }

    /// <summary>Only the owner knows about this one.</summary>
    public void LockSecretly() => locked = true;

    public void TakeChild()
    {
        child.TakeOwnership();
        Debug.Log(Networking.IsOwner(gameObject) + " " + Networking.IsOwner(child.gameObject));
        child.number = 8;
        child.RequestSerialization();
    }

    public void PrintChild() => Debug.Log(child.number + " " + child.Owner());
}

public class MultiChild : BetterUdonBehaviour
{
    [BetterUdonSynced(OnChange = nameof(Changed))] public int number;
    private void Changed() => Debug.Log("child " + number);
    public string Owner() => Networking.GetOwner(gameObject).displayName;
}

public class MultiEvents : BetterUdonBehaviour
{
    private int _total;

    public void Ping() => Debug.Log("ping");
    public void PingAll() => SendCustomNetworkEvent(NetworkEventTarget.All, nameof(Ping));
    public void PingOwner() => SendCustomNetworkEvent(NetworkEventTarget.Owner, nameof(Ping));
    public void PingOthers() => SendCustomNetworkEvent(NetworkEventTarget.Others, nameof(Ping));
    public void PingSelf() => SendCustomNetworkEvent(NetworkEventTarget.Self, nameof(Ping));

    [NetworkCallable]
    public void _Add(int amount, string by)
    {
        _total += amount;
        Debug.Log(by + " " + _total);
    }

    public void AddAll()
    {
        int before = _total;
        SendCustomNetworkEvent(NetworkEventTarget.All, nameof(_Add), 5, Networking.LocalPlayer.displayName);
        Debug.Log("was " + before);
    }

    [NetworkCallable(100)]
    public void Eight(bool a, byte b, long c, float d, Vector3 e, Color32 f, int[] g, MultiSuit h) =>
        Debug.Log(a + " " + b + " " + c + " " + d + " " + e.y + " " + f.g + " " + g[1] + " " + (h == MultiSuit.Spades));

    public void SendEight()
    {
        byte small = 2;
        SendCustomNetworkEvent(NetworkEventTarget.Others, nameof(Eight), true, small, 3L, 4.5f, new Vector3(1f, 5f, 2f),
            new Color32(1, 6, 1, 1), new int[] { 1, 7 }, MultiSuit.Spades);
    }

    [NetworkCallable]
    public void Countdown(int left)
    {
        int mine = left * 10;
        if (left > 0)
            SendCustomNetworkEvent(NetworkEventTarget.Self, nameof(Countdown), left - 1);
        Debug.Log(left + " " + mine);
    }

    /// <summary>The lambda captures a parameter.</summary>
    [NetworkCallable]
    public void Shout(string word)
    {
        System.Func<string, string> twice = end => word + word + end;
        word = "ho";
        Debug.Log(twice("!"));
    }

    public void ShoutToOthers() => SendCustomNetworkEvent(NetworkEventTarget.Others, nameof(Shout), "hey");

    public void Count() => SendCustomNetworkEvent(NetworkEventTarget.Self, nameof(Countdown), 2);
}

public class MultiPlayers : BetterUdonBehaviour
{
    [BetterUdonSynced] public int round = 1;
    private readonly System.Collections.Generic.List<string> _names = new System.Collections.Generic.List<string>();

    public void OnPlayerJoined(VRCPlayerApi player)
    {
        _names.Add(player.displayName);
        Debug.Log("joined " + string.Join(",", _names.ToArray()));
    }

    public void OnPlayerLeft(VRCPlayerApi player)
    {
        _names.Remove(player.displayName);
        Debug.Log("left " + string.Join(",", _names.ToArray()));
    }

    public void OnMasterTransferred(VRCPlayerApi newMaster) => Debug.Log("master " + newMaster.displayName + " " + Networking.IsMaster);

    public override void OnPreSerialization() => Debug.Log("sending");
    public override void OnPostSerialization(VRC.Udon.Common.SerializationResult result) => Debug.Log("sent " + result.success);
    public override void OnDeserialization(VRC.Udon.Common.DeserializationResult result) => Debug.Log("round " + round + " " + result.isFromStorage);
    public void Next() { round++; RequestSerialization(); }
}

public class MultiSmooth : BetterUdonBehaviour
{
    [BetterUdonSynced(BetterUdonSyncMode.Smooth, OnChange = nameof(Moved))] public Vector3 position;
    private void Moved() => Debug.Log("at " + position.x);
    public void Move() => position = new Vector3(position.x + 1f, 0f, 0f);
}

[ExpectCompileError("smooth interpolation")]
public class MultiSmoothColor : BetterUdonBehaviour
{
    [BetterUdonSynced(BetterUdonSyncMode.Smooth)] public Color color;
}

[ExpectCompileError("Overloading is not supported")]
public class MultiOverloadedCallable : BetterUdonBehaviour
{
    [NetworkCallable] public void Hit(int amount) => Debug.Log(amount);
    public void Hit() => Debug.Log("hit");
}

[ExpectCompileError("built-in event")]
public class MultiCallableEvent : BetterUdonBehaviour
{
    [NetworkCallable] public void OnPlayerJoined(VRCPlayerApi player) => Debug.Log("joined");
}

[ExpectCompileError("between 1 and 100")]
public class MultiCallableRate : BetterUdonBehaviour
{
    [NetworkCallable(500)] public void Hit() => Debug.Log("hit");
}

[ExpectCompileError("takes a float")]
public class MultiWrongArgument : BetterUdonBehaviour
{
    [NetworkCallable] public void Heal(float amount) => Debug.Log(amount);
    public void Send() => SendCustomNetworkEvent(NetworkEventTarget.All, nameof(Heal), 5);
}

[ExpectCompileError("takes 2 argument(s)")]
public class MultiMissingArgument : BetterUdonBehaviour
{
    [NetworkCallable] public void Heal(int amount, int by) => Debug.Log(amount + by);
    public void Send() => SendCustomNetworkEvent(NetworkEventTarget.All, nameof(Heal), 5);
}

[ExpectCompileError("needs [NetworkCallable]")]
public class MultiNotCallable : BetterUdonBehaviour
{
    public void Heal(int amount) => Debug.Log(amount);
    public void Send() => SendCustomNetworkEvent(NetworkEventTarget.All, nameof(Heal), 5);
}

[ExpectCompileError("needs [NetworkCallable]")]
public class MultiLocalOnly : BetterUdonBehaviour
{
    public void _Reset() => Debug.Log("reset");
    public void Send() => SendCustomNetworkEvent(NetworkEventTarget.All, nameof(_Reset));
}

public class MultiArrayChange : BetterUdonBehaviour
{
    [BetterUdonSynced(OnChange = nameof(Board))] public int[] board = { 1, 2 };
    [BetterUdonSynced(OnChange = nameof(Card))] public MultiCard card;
    [BetterUdonSynced] public int turn;

    public int[] Board
    {
        get { return board; }
        set
        {
            Debug.Log(board.Length + "," + board[0] + " -> " + value.Length + "," + value[0]);
            board = value;
        }
    }

    public MultiCard Card
    {
        get { return card; }
        set
        {
            Debug.Log("[" + card.label + "] -> [" + value.label + "] turn " + turn);
            card = value;
        }
    }

    public void Next() { turn++; RequestSerialization(); }
    public void Place() { board[0] = 9; RequestSerialization(); }
    public void Grow() { board = new int[] { 9, 2, 3 }; RequestSerialization(); }
    public void Draw() { turn++; card = new MultiCard { label = "ten" }; RequestSerialization(); }
    public void Print() => Debug.Log(board.Length + " " + card.label);
}

public class MultiAllTypes : BetterUdonBehaviour
{
    [BetterUdonSynced] public bool a;
    [BetterUdonSynced] public char b;
    [BetterUdonSynced] public byte c;
    [BetterUdonSynced] public sbyte d;
    [BetterUdonSynced] public short e;
    [BetterUdonSynced] public ushort f;
    [BetterUdonSynced] public uint g;
    [BetterUdonSynced] public long h;
    [BetterUdonSynced] public ulong i;
    [BetterUdonSynced] public double j;
    [BetterUdonSynced] public Vector2 k;
    [BetterUdonSynced] public Vector4 l;
    [BetterUdonSynced] public Quaternion m;
    [BetterUdonSynced] public Color n;
    [BetterUdonSynced] public Color32 o;
    [BetterUdonSynced] public bool[] p;
    [BetterUdonSynced] public Vector3[] q;
    [BetterUdonSynced] public char[] r;

    public void Change()
    {
        a = true; b = 'x'; c = 200; d = -5; e = -300; f = 60000; g = 4000000000; h = -5000000000; i = 18000000000000000000; j = 0.1;
        k = new Vector2(1f, 2f); l = new Vector4(1f, 2f, 3f, 4f); m = new Quaternion(0f, 1f, 0f, 0f);
        n = new Color(0.5f, 0f, 0f, 1f); o = new Color32(7, 8, 9, 10);
        p = new[] { true, false, true }; q = new[] { new Vector3(1f, 2f, 3f) }; r = "abc".ToCharArray();
        RequestSerialization();
    }

    public void Print() => Debug.Log(a + " " + b + " " + c + " " + d + " " + e + " " + f + " " + g + " " + h + " " + i + " " + j + " " +
                                     k.y + " " + l.w + " " + m.y + " " + n.r + " " + o.b + " " + p.Length + " " + q[0].z + " " + new string(r));
}

public abstract class MultiCallBase : BetterUdonBehaviour
{
    public int total;

    [NetworkCallable]
    public void Give(int amount)
    {
        total += amount;
        Report();
    }

    protected virtual void Report() => Debug.Log("base");
}

public class MultiCallDerived : MultiCallBase
{
    public MultiCallTarget other;

    protected override void Report() => Debug.Log("total " + total);
    public void GiveAll() => SendCustomNetworkEvent(NetworkEventTarget.All, nameof(Give), 4);
    public void TellOther() => other.SendCustomNetworkEvent(NetworkEventTarget.All, nameof(MultiCallTarget.Tell), "hi", MultiSuit.Hearts);
    public void OtherTells() => other.TellAll("yo");
    public void DirectCall() => Give(1);

    [NetworkCallable]
    public void Factorial(int n, int result)
    {
        if (n > 1)
            Factorial(n - 1, result * n);
        else
            Debug.Log(result);
        total++;
    }

    public void SendFactorial() => SendCustomNetworkEvent(NetworkEventTarget.Others, nameof(Factorial), 5, 1);
}

public class MultiCallTarget : BetterUdonBehaviour
{
    [NetworkCallable]
    public void Tell(string text, MultiSuit suit)
    {
        switch (suit)
        {
            case MultiSuit.Hearts: Debug.Log(gameObject.name + " " + text + " hearts"); break;
            default: Debug.Log(gameObject.name + " " + text + " none"); break;
        }
    }

    public void TellAll(string text) => SendCustomNetworkEvent(NetworkEventTarget.All, nameof(Tell), text, MultiSuit.None);
}

public class MultiScoreBase : BetterUdonBehaviour
{
    [BetterUdonSynced(OnChange = nameof(BaseChanged))] private int _value;
    private void BaseChanged() => Debug.Log("base " + _value);
    protected void AddToBase() => _value++;
}

public class MultiScoreWithSameName : MultiScoreBase
{
    [BetterUdonSynced(OnChange = nameof(OwnChanged))] private int _value;
    private void OwnChanged() => Debug.Log("own " + _value);

    public void ChangeBase()
    {
        AddToBase();
        RequestSerialization();
    }

    public void ChangeOwn()
    {
        _value += 10;
        RequestSerialization();
    }
}
