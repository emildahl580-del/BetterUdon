using System;
using BetterUdon;
using BetterUdon.Testing;
using UnityEngine;
using VRC.SDKBase;

// Played by several players in HostTests/SyncedVariables.cs.

public struct SyncedStats
{
    public int speed;
    public string label;
}

public class SyncedLateStruct : BetterUdonBehaviour
{
    [BetterUdonSynced(OnChange = nameof(Changed))] public SyncedStats stats = new SyncedStats { speed = 5, label = "slow" };
    [BetterUdonSynced(OnChange = nameof(ScoreChanged))] public int score;
    [BetterUdonSynced] public SyncedStats[] all = { new SyncedStats { speed = 1, label = "one" } };

    public void Start() => Debug.Log("start " + stats.speed + " " + stats.label + " " + all.Length);
    public void Changed() => Debug.Log("changed " + stats.speed + " " + stats.label);
    public void ScoreChanged() => Debug.Log("score " + score);

    public void Change()
    {
        stats.speed = 9;
        stats.label = "fast";
        score++;
        all = new SyncedStats[3];
        RequestSerialization();
    }

    public void Send() => RequestSerialization();
    public void Print() => Debug.Log(stats.speed + " " + stats.label + " " + score + " " + all.Length);
}

public class SyncedLateEnable : BetterUdonBehaviour
{
    [BetterUdonSynced] public SyncedStats stats;

    public void OnEnable() => Debug.Log("enable " + stats.speed);
    public void Change() { stats.speed = 9; RequestSerialization(); }
}

public class SyncedLateReturn : BetterUdonBehaviour
{
    [BetterUdonSynced(OnChange = nameof(Changed))] public int score;
    private int _factor;

    public void Start()
    {
        _factor = 10;
        if (score > 0)
            return;
        Debug.Log("start");
    }

    public void Changed() => Debug.Log("score " + score * _factor);
    public void Change() { score++; RequestSerialization(); }
}

public class SyncedNulls : BetterUdonBehaviour
{
    [BetterUdonSynced] public string title = "a";
    [BetterUdonSynced] public int[] numbers = { 1 };
    [BetterUdonSynced] public string[] names = { "a" };
    [BetterUdonSynced] public VRCUrl url;
    [BetterUdonSynced] public VRCUrl[] urls;

    public void Clear()
    {
        title = null;
        numbers = null;
        names = new string[3];
        names[1] = "b";
        url = null;
        urls = new VRCUrl[2];
        RequestSerialization();
    }

    public void Print() => Debug.Log("[" + title + "] " + numbers.Length + " [" + names[0] + names[1] + names[2] + "] [" + url.Get() + "] " + urls.Length + " " + (urls[1] != null));
}

public struct SyncedInner
{
    public int c;
}

public struct SyncedOuter
{
    public SyncedInner b;
    public int length;
}

public class SyncedNamesBase : BetterUdonBehaviour
{
    [BetterUdonSynced] private SyncedInner _card;
    public void SetBase(int value) => _card.c = value;
    public int GetBase() => _card.c;
}

public class SyncedNames : SyncedNamesBase
{
    [BetterUdonSynced] public SyncedOuter a;
    [BetterUdonSynced] public SyncedInner a_b;
    [BetterUdonSynced] public SyncedOuter[] hand = new SyncedOuter[0];
    [BetterUdonSynced] private SyncedInner _card;

    public void Change()
    {
        a.b.c = 1;
        a_b.c = 2;
        hand = new SyncedOuter[2];
        hand[0].length = 7;
        hand[1].length = 8;
        _card.c = 3;
        SetBase(4);
        RequestSerialization();
    }

    public void Print() => Debug.Log(a.b.c + " " + a_b.c + " " + hand.Length + " " + hand[0].length + hand[1].length + " " + _card.c + " " + GetBase());
}

public struct SyncedTeam
{
    public string name;
    public int[] scores;
}

public class SyncedArrayInStruct : BetterUdonBehaviour
{
    [BetterUdonSynced] public SyncedTeam team;

    public void Change()
    {
        team.name = "red";
        team.scores = new int[] { 1, 2 };
        RequestSerialization();
    }

    public void Print() => Debug.Log(team.name + " " + team.scores.Length + " " + team.scores[1]);
}

[ExpectCompileError("which Udon cannot synchronise")]
public class SyncedArrayInStructArray : BetterUdonBehaviour
{
    [BetterUdonSynced] public SyncedTeam[] teams;
}

[ExpectCompileError("static")]
public class SyncedStatic : BetterUdonBehaviour
{
    [BetterUdonSynced] public static int count;
    public void Change() => count++;
}

[ExpectCompileError("array")]
public class SyncedContinuousArray : BetterUdonBehaviour
{
    [BetterUdonSynced] public int[] numbers;
    [BetterUdonSynced(BetterUdonSyncMode.Linear)] public float height;
}

[ExpectCompileError("OnChange")]
public class SyncedWrongOverload : BetterUdonBehaviour
{
    [BetterUdonSynced(OnChange = nameof(Changed))] public int count;
    public void Changed(int value) => Debug.Log(value);
}

public abstract class SyncedShapeBase : BetterUdonBehaviour
{
    [BetterUdonSynced(OnChange = nameof(ColorChanged))] public Color32 color = new Color32(1, 2, 3, 4);
    [BetterUdonSynced(OnChange = nameof(Height))] protected float _height;

    public virtual float Height
    {
        get => _height;
        set { _height = value; Debug.Log("base height " + value); }
    }

    protected virtual void ColorChanged() => Debug.Log("base color");
}

public class SyncedShape : SyncedShapeBase
{
    [BetterUdonSynced(OnChange = nameof(StatsChanged))] private SyncedStats[] _stats;
    [BetterUdonSynced(OnChange = nameof(Turn))] private Quaternion _turn;
    [BetterUdonSynced(OnChange = nameof(Loud))] private SyncedStats _loud;

    public Quaternion Turn { get => _turn; set { Debug.Log("turn " + _turn.w + " -> " + value.w); _turn = value; } }
    public SyncedStats Loud { get => _loud; set { Debug.Log("loud " + _loud.speed + " -> " + value.speed); _loud = value; } }

    public override float Height
    {
        get => _height;
        set { base.Height = value; Debug.Log("height " + value); }
    }

    protected override void ColorChanged() { base.ColorChanged(); Debug.Log("color " + color.r); }

    private void StatsChanged()
    {
        Debug.Log("stats " + _stats.Length);
        SendCustomEvent(nameof(Nested));
        Debug.Log("done " + _stats.Length);
    }

    public void Nested()
    {
        SyncedStats[] copy = (SyncedStats[])_stats.Clone();
        copy[0].speed++;
        Debug.Log("nested " + copy[0].speed + " " + _stats[0].speed);
    }

    public void OnDeserialization() => Debug.Log("arrived " + _loud.speed);

    public void OnPreSerialization()
    {
        _loud.speed++;
        if (_loud.speed > 0)
            return;
        Debug.Log("never");
    }

    public void Change()
    {
        color = new Color32(9, 9, 9, 9);
        _height = 2f;
        _stats = new SyncedStats[2];
        _stats[0].speed = 4;
        _turn = new Quaternion(0f, 0f, 0f, 1f);
        RequestSerialization();
    }

    public void ChangeStats() { _stats[0].speed = 6; RequestSerialization(); }
}

public class SyncedScore : BetterUdonBehaviour
{
    [BetterUdonSynced(OnChange = nameof(CountChanged))] public int count;
    [BetterUdonSynced] public string title = "";

    public void CountChanged() => Debug.Log("count " + count);
    public void OnDeserialization() => Debug.Log("title " + title);
}

public class SyncedScoreKeeper : BetterUdonBehaviour
{
    public SyncedScore score;

    public void Count()
    {
        Networking.SetOwner(Networking.LocalPlayer, score.gameObject);
        score.count = 5;
        score.RequestSerialization();
    }

    public void Rename()
    {
        Networking.SetOwner(Networking.LocalPlayer, score.gameObject);
        score.title = "new";
        score.RequestSerialization();
    }
}

[ExpectCompileError("but not both")]
public class SyncedTwoDeserializations : BetterUdonBehaviour
{
    [BetterUdonSynced] public int count;
    public void OnDeserialization() => Debug.Log("a");
    public void OnDeserialization(VRC.Udon.Common.DeserializationResult result) => Debug.Log("b");
}
