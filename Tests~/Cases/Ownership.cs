// Behaviours for HostTests/Ownership.cs: what happens around requests, transfers and players who leave.
using System.Collections.Generic;
using BetterUdon;
using BetterUdon.Testing;
using UnityEngine;
using VRC.SDKBase;

/// <summary>TakeOwnership raises events in the middle of a method, which must keep its variables.</summary>
public class OwnNested : BetterUdonBehaviour
{
    [BetterUdonSynced] public int turn;
    public int minimum;
    private readonly List<string> _asked = new List<string>();

    public bool OnOwnershipRequest(VRCPlayerApi requester, VRCPlayerApi newOwner)
    {
        int sum = 0;
        for (int i = 0; i < 4; i++)
            sum += i * requester.playerId;
        _asked.Add(requester.displayName + sum);
        if (Allows(newOwner))
            return true;
        Debug.Log("refused " + newOwner.displayName);
        return false;
    }

    private bool Allows(VRCPlayerApi player)
    {
        foreach (string name in _asked)
        {
            if (name.StartsWith("Bad"))
                return false;
        }

        return player.playerId >= minimum;
    }

    public void OnOwnershipTransferred(VRCPlayerApi player)
    {
        string text = "";
        for (int i = 0; i < 3; i++)
            text += player.displayName[i];
        Debug.Log("transferred " + text + " " + Networking.IsOwner(gameObject));
    }

    public void Take()
    {
        int total = 0;
        string text = "";
        for (int i = 1; i <= 3; i++)
        {
            total += i;
            if (i == 2)
                TakeOwnership();
            text += i + (Networking.IsOwner(gameObject) ? "+" : "-");
        }

        turn = total;
        RequestSerialization();
        Debug.Log(text + " " + total + " " + string.Join(",", _asked));
    }

    public void Close() { minimum = 100; }
    public void Print() => Debug.Log(turn + " " + Networking.GetOwner(gameObject).displayName);
}

/// <summary>Whoever becomes the owner goes on with the game, also when the last one left.</summary>
public class OwnTakeover : BetterUdonBehaviour
{
    [BetterUdonSynced(OnChange = nameof(TurnChanged))] public int turn;
    [BetterUdonSynced] public int[] playerIds = new int[0];
    private readonly Dictionary<int, string> _names = new Dictionary<int, string>();
    private readonly List<VRCPlayerApi> _players = new List<VRCPlayerApi>();

    private void TurnChanged() => Debug.Log("turn " + turn + " of " + playerIds.Length);

    public void OnPlayerJoined(VRCPlayerApi player)
    {
        _names[player.playerId] = player.displayName;
        _players.Add(player);
        if (Networking.IsOwner(gameObject))
            Share();
    }

    public void OnPlayerLeft(VRCPlayerApi player)
    {
        bool known = _players.Remove(player) && _names.Remove(player.playerId);
        Debug.Log(player.displayName + " left " + known + " " + _players.Count + " " + _names.Count);
        if (Networking.IsOwner(gameObject))
            Share();
    }

    public void OnOwnershipTransferred(VRCPlayerApi player)
    {
        if (player.isLocal)
            Share();
    }

    private void Share()
    {
        playerIds = new int[_players.Count];
        for (int i = 0; i < playerIds.Length; i++)
            playerIds[i] = _players[i].playerId;
        turn++;
        RequestSerialization();
    }

    public void Print()
    {
        string text = turn + ":";
        foreach (int id in playerIds)
            text += " " + (_names.TryGetValue(id, out string name) ? name : "?" + id);
        Debug.Log(text);
    }
}

/// <summary>A callback that answers by taking the object and sending again.</summary>
public class OwnAnswer : BetterUdonBehaviour
{
    [BetterUdonSynced(OnChange = nameof(Asked))] public int question;
    [BetterUdonSynced(OnChange = nameof(Answer))] public string answer = "";
    [BetterUdonSynced(OnChange = nameof(Scored))] public LateScore score;

    public string Answer
    {
        get => answer;
        set
        {
            string before = answer;
            answer = value;
            Debug.Log("[" + before + "] -> [" + answer + "]");
        }
    }

    private void Asked()
    {
        int asked = question;
        if (asked % 2 == 0 || Networking.LocalPlayer.playerId != 2)
            return;
        TakeOwnership();
        question = asked + 1;
        score.points += asked;
        Answer = "answer " + asked;
        RequestSerialization();
        Debug.Log("answered " + asked + " " + question);
    }

    private void Scored() => Debug.Log("points " + score.points);
    public void Ask() { TakeOwnership(); question++; RequestSerialization(); }
}

public struct LateScore
{
    public int points;
}

/// <summary>Another behaviour writes the synced variables, before and after somebody else owns them.</summary>
public class OwnRemote : BetterUdonBehaviour
{
    public OwnLamp lamp;
    public void On() { lamp.TakeOwnership(); lamp.level = 1; lamp.RequestSerialization(); }
    public void Off() { lamp.TakeOwnership(); lamp.level = 0; lamp.RequestSerialization(); }
    public void Print() => Debug.Log(lamp.level);
}

public class OwnLamp : BetterUdonBehaviour
{
    [BetterUdonSynced(OnChange = nameof(Changed))] public int level;
    private void Changed() => Debug.Log("lamp " + level);
}

/// <summary>Players that are gone are null, or still there as an object without a player.</summary>
public class OwnMissingPlayers : BetterUdonBehaviour
{
    private VRCPlayerApi _last;
    private VRCPlayerApi[] _seats = new VRCPlayerApi[3];
    private readonly Dictionary<VRCPlayerApi, int> _points = new Dictionary<VRCPlayerApi, int>();
    private readonly HashSet<VRCPlayerApi> _ready = new HashSet<VRCPlayerApi>();

    private static VRCPlayerApi Find(VRCPlayerApi[] players, int id)
    {
        foreach (VRCPlayerApi player in players)
        {
            if (player != null && player.playerId == id)
                return player;
        }

        return null;
    }

    public void TestNobody()
    {
        Debug.Log(_last == null);
        Debug.Log(_last?.displayName ?? "nobody");
        Debug.Log((_last?.playerId ?? -1) + " " + (_last?.isLocal ?? false));
        Debug.Log(_last is null || !_last.isLocal);
        Debug.Log(Find(_seats, 1) == Networking.LocalPlayer);
        _seats[1] = Networking.LocalPlayer;
        Debug.Log(Find(_seats, 1) == Networking.LocalPlayer);
        Debug.Log(Find(_seats, 2)?.displayName);
        Debug.Log(System.Array.IndexOf(_seats, Networking.LocalPlayer));
        _last = Find(_seats, 1);
        Debug.Log(_last is VRCPlayerApi found ? found.displayName : "none");
        _last = null;
        Debug.Log(_last is VRCPlayerApi);
    }

    public void TestKeys()
    {
        VRCPlayerApi me = Networking.LocalPlayer;
        _points[me] = 3;
        _points[me] += 2;
        _ready.Add(me);
        _ready.Add(me);
        Debug.Log(_points.Count + " " + _points[me] + " " + _ready.Count + " " + _ready.Contains(null));
        Debug.Log(_points.Remove(me) + " " + _points.ContainsKey(me) + " " + _ready.Remove(me) + " " + _ready.Count);
    }

    public void TestList()
    {
        List<VRCPlayerApi> players = new List<VRCPlayerApi> { null, Networking.LocalPlayer, null };
        Debug.Log(players.RemoveAll(player => player == null) + " " + players.Count + " " + players[0].displayName);
        Debug.Log(players.Find(player => player.playerId == 7) == null);
        Debug.Log(players.Contains(null) + " " + players.IndexOf(Networking.LocalPlayer));
    }
}

/// <summary>Takes the object in Start. What arrived before that still has to be shown.</summary>
public class OwnAtStart : BetterUdonBehaviour
{
    [BetterUdonSynced(OnChange = nameof(Changed))] public int level;
    public void Start() => TakeOwnership();
    private void Changed() => Debug.Log("level " + level);
    public void Add() { TakeOwnership(); level++; RequestSerialization(); }
}
