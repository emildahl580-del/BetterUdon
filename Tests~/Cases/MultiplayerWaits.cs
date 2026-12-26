// Behaviours for HostTests/MultiplayerWaits.cs: coroutines and async methods while the network changes things.
using System.Collections;
using System.Collections.Generic;
using System.Threading.Tasks;
using BetterUdon;
using UnityEngine;
using VRC.SDK3.UdonNetworkCalling;
using VRC.SDKBase;
using VRC.Udon.Common.Interfaces;

public class WaitCountdown : BetterUdonBehaviour
{
    [BetterUdonSynced(OnChange = nameof(Shown))] public int left;
    [BetterUdonSynced] public string starter;

    private void Shown() => Debug.Log("left " + left);

    private IEnumerator Start()
    {
        yield return new WaitUntil(() => starter != "" && left < 3);
        Debug.Log("saw " + left + " by " + starter);
    }

    public void Begin()
    {
        TakeOwnership();
        left = 5;
        starter = Networking.LocalPlayer.displayName;
        StartCoroutine(Count());
    }

    public void OnOwnershipTransferred(VRCPlayerApi player)
    {
        Debug.Log("owner " + player.displayName);
        if (player.isLocal && left > 0 && left < 5)
            StartCoroutine(Count());
    }

    private IEnumerator Count()
    {
        while (left > 0 && Networking.IsOwner(gameObject))
        {
            left--;
            RequestSerialization();
            yield return new WaitForSeconds(0.25f);
        }
        Debug.Log("stopped at " + left);
    }
}

public class WaitArguments : BetterUdonBehaviour
{
    private int running;

    public void Send()
    {
        int[] numbers = { 1, 2, 3 };
        SendCustomNetworkEvent(NetworkEventTarget.All, nameof(Show), "a", numbers);
        numbers[0] = 9;
        SendCustomNetworkEvent(NetworkEventTarget.All, nameof(Show), "b", numbers);
        SendCustomNetworkEvent(NetworkEventTarget.All, nameof(Later), 1, new Vector3(1f, 2f, 3f));
        SendCustomNetworkEvent(NetworkEventTarget.All, nameof(Later), 2, new Vector3(4f, 5f, 6f));
    }

    [NetworkCallable]
    public async void Show(string title, int[] numbers)
    {
        running++;
        Debug.Log("in " + title + running);
        await Task.Delay(100);
        foreach (int number in numbers)
        {
            title += number;
            await Task.Yield();
        }
        running--;
        Debug.Log("out " + title + running);
    }

    [NetworkCallable]
    public void Later(int id, Vector3 position) => StartCoroutine(Move(id, position));

    private IEnumerator Move(int id, Vector3 position)
    {
        for (int i = 0; i < 2; i++)
        {
            yield return null;
            position.x += id;
        }
        yield return new WaitForSeconds(0.2f);
        Debug.Log("move " + id + " " + position.x + " " + position.z);
    }
}

public class WaitPlayers : BetterUdonBehaviour
{
    private readonly List<VRCPlayerApi> here = new List<VRCPlayerApi>();

    public async void OnPlayerJoined(VRCPlayerApi player)
    {
        here.Add(player);
        await Task.Delay(100);
        Debug.Log("hello " + player.displayName + " " + here.Contains(player));
    }

    public void OnPlayerLeft(VRCPlayerApi player)
    {
        here.Remove(player);
        StartCoroutine(Bye(player.displayName));
    }

    private IEnumerator Bye(string name)
    {
        foreach (VRCPlayerApi player in here.ToArray())
        {
            yield return null;
            Debug.Log("bye " + name + " from " + player.displayName + " " + here.Count);
        }
    }
}

public struct WaitItem
{
    public string name;
    public int amount;
    public WaitItem(string name, int amount) { this.name = name; this.amount = amount; }
    public void Add(int more) => amount += more;
}

public class WaitStructs : BetterUdonBehaviour
{
    [BetterUdonSynced(OnChange = nameof(BestChanged))] public WaitItem best;
    [BetterUdonSynced] public WaitItem[] items;
    [BetterUdonSynced] public int round;

    private void BestChanged() => StartCoroutine(Shine(best));

    private IEnumerator Shine(WaitItem item)
    {
        WaitItem old = item;
        item.Add(1000);
        yield return new WaitForSeconds(0.3f);
        Debug.Log("shine " + old.name + old.amount + " " + item.amount + " now " + best.name + best.amount);
    }

    public void Begin() => StartCoroutine(Fill());

    private IEnumerator Fill()
    {
        items = new WaitItem[2];
        for (int i = 0; i < items.Length; i++)
        {
            items[i] = new WaitItem("i" + i, i);
            items[i].Add(10);
            best = items[i];
            round++;
            RequestSerialization();
            yield return null;
            yield return null;
            items[i].amount++;
            best.Add(5);
        }
        RequestSerialization();
    }

    public void Watch() => StartCoroutine(List());

    private IEnumerator List()
    {
        foreach (WaitItem item in items)
        {
            Debug.Log("list " + item.name + " " + item.amount + " of " + items.Length);
            yield return new WaitForSeconds(0.1f);
        }
    }

    public void Replace()
    {
        items = new WaitItem[] { new WaitItem("new", 1) };
        RequestSerialization();
    }
}

public class WaitNested : BetterUdonBehaviour
{
    [BetterUdonSynced(OnChange = nameof(Score))] public int score;
    private Coroutine blink;
    private int depth;

    public int Score
    {
        get { return score; }
        set
        {
            score = value;
            if (blink != null)
                StopCoroutine(blink);
            blink = StartCoroutine(Blink(value));
        }
    }

    private IEnumerator Blink(int value)
    {
        for (int i = 0; i < 3; i++)
        {
            Debug.Log("blink " + value + " " + i);
            yield return null;
        }
        blink = null;
    }

    public void Play() => StartCoroutine(Rounds());

    private IEnumerator Rounds()
    {
        for (int i = 1; i <= 2; i++)
        {
            string text = "round " + i;
            TakeOwnership();
            text += " mine " + Networking.IsOwner(gameObject);
            SendCustomNetworkEvent(NetworkEventTarget.All, nameof(Ping), i);
            Score = i * 10 + depth;
            RequestSerialization();
            Debug.Log(text + " " + i);
            yield return new WaitForSeconds(0.1f);
        }
    }

    [NetworkCallable]
    public void Ping(int times)
    {
        depth++;
        StartCoroutine(Answer(times));
        if (times > 1)
            SendCustomNetworkEvent(NetworkEventTarget.Self, nameof(Ping), times - 1);
        Debug.Log("ping " + times + " depth " + depth);
    }

    private IEnumerator Answer(int times)
    {
        int before = depth;
        yield return null;
        Debug.Log("answer " + times + " " + before);
    }

    public void OnOwnershipTransferred(VRCPlayerApi player)
    {
        StartCoroutine(Greet(player));
    }

    private IEnumerator Greet(VRCPlayerApi player)
    {
        Debug.Log("greet " + player.displayName);
        yield return null;
        Debug.Log("greeted " + player.displayName + " " + (player == Networking.GetOwner(gameObject)));
    }

    public bool OnOwnershipRequest(VRCPlayerApi requester, VRCPlayerApi newOwner)
    {
        StartCoroutine(Asked(requester.displayName));
        return requester.playerId != 3;
    }

    private IEnumerator Asked(string name)
    {
        yield return null;
        Debug.Log("asked by " + name);
    }
}

public class WaitEvents : BetterUdonBehaviour
{
    [BetterUdonSynced] public WaitItem item;
    [BetterUdonSynced] public int number;

    public override async void OnPreSerialization()
    {
        item.amount = 5;
        await Task.Yield();
        item.amount = 6;
        Debug.Log("sent");
    }

    public override async void OnDeserialization(VRC.Udon.Common.DeserializationResult result)
    {
        int arrived = number;
        Debug.Log("got " + item.amount + " " + arrived);
        await Task.Delay(100);
        Debug.Log("later " + arrived + " " + number + " " + item.amount);
    }

    public void Send()
    {
        number++;
        RequestSerialization();
    }
}
