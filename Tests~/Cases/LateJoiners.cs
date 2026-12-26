// Behaviours for HostTests/LateJoiners.cs: objects that are inactive in the scene, values that arrive before Start,
// and players who come and go.
using BetterUdon;
using BetterUdon.Testing;
using UnityEngine;
using VRC.SDKBase;

public struct LateItem
{
    public string label;
    public int amount;
}

/// <summary>Shows and hides itself, so it has to hear about changes while it is hidden.</summary>
public class LateDoor : BetterUdonBehaviour
{
    [BetterUdonSynced(OnChange = nameof(Apply))] public bool visible;

    public void Start() => Debug.Log("start");
    private void Apply() { Debug.Log("visible " + visible); gameObject.SetActive(visible); }
    public void Show() { TakeOwnership(); visible = true; RequestSerialization(); gameObject.SetActive(true); }
    public void Activate() => gameObject.SetActive(true);
}

public class LateStruct : BetterUdonBehaviour
{
    [BetterUdonSynced(OnChange = nameof(ItemChanged))] public LateItem item = new LateItem { label = "box", amount = 1 };
    [BetterUdonSynced] public LateItem[] items = { new LateItem { label = "first", amount = 5 } };
    private string _prefix;

    public void OnEnable() => Debug.Log("enabled with " + item.label);
    public void Start() { _prefix = "ready"; Debug.Log("start with " + item.label + " " + items.Length); }
    private void ItemChanged() => Debug.Log((_prefix ?? "not started") + ": " + item.label + " " + item.amount);

    public void Change()
    {
        TakeOwnership();
        item.label = "ball";
        item.amount++;
        items = new LateItem[3];
        RequestSerialization();
    }

    public void Send() { TakeOwnership(); RequestSerialization(); }
    public void Print() => Debug.Log(item.label + " " + item.amount + " " + items.Length);
    public void Activate() => gameObject.SetActive(true);
}

/// <summary>Changes an object that is inactive for everybody.</summary>
public class LateManager : BetterUdonBehaviour
{
    public LateStruct target;
    public void Start() => target.gameObject.SetActive(false);
    public void Change() => target.Change();
    public void Send() { target.TakeOwnership(); target.item.amount = 9; target.RequestSerialization(); }
    public void Print() => Debug.Log(target.item.label + " " + target.item.amount + " " + target.items.Length);
    public void Activate() => target.gameObject.SetActive(true);
}

/// <summary>What Start prepares is there in the callback, also when the value came first.</summary>
public class LatePrepared : BetterUdonBehaviour
{
    [BetterUdonSynced(OnChange = nameof(Changed))] public int score;
    private int[] _seen;
    public void Start() { _seen = new int[2]; Debug.Log("start " + score); }
    private void Changed() { _seen[0]++; Debug.Log("score " + score + " seen " + _seen[0]); }
    public void Add() { TakeOwnership(); score += 5; RequestSerialization(); }
}

/// <summary>Every kind of synced variable, and what the callbacks have shown of it.</summary>
public class LateBoard : BetterUdonBehaviour
{
    [BetterUdonSynced(OnChange = nameof(CountChanged))] public int count;
    [BetterUdonSynced(OnChange = nameof(Title))] public string title = "new";
    [BetterUdonSynced(OnChange = nameof(ItemChanged))] public LateItem item = new LateItem { label = "box", amount = 1 };
    [BetterUdonSynced(OnChange = nameof(ItemsChanged))] public LateItem[] items = { new LateItem { label = "first", amount = 5 } };
    [BetterUdonSynced(OnChange = nameof(NumbersChanged))] public int[] numbers = { 1, 2 };
    public LateRemote remote;

    private int _shownCount, _shownNumbers = 3;
    private string _shownTitle = "new", _shownItem = "box 1", _shownItems = "first 5;";

    public string Title
    {
        get => title;
        set { title = value; _shownTitle = value; }
    }

    private void CountChanged() => _shownCount = count;
    private void ItemChanged() => _shownItem = item.label + " " + item.amount;
    private void NumbersChanged() { _shownNumbers = 0; foreach (int number in numbers) _shownNumbers += number; }

    private void ItemsChanged()
    {
        _shownItems = "";
        foreach (LateItem shown in items)
            _shownItems += shown.label + " " + shown.amount + ";";
    }

    private void Send()
    {
        CountChanged();
        ItemChanged();
        ItemsChanged();
        NumbersChanged();
        RequestSerialization();
    }

    public void Add() { TakeOwnership(); count++; Title = "count " + count; Send(); }
    public void Reset() { TakeOwnership(); count = 0; Title = "new"; item = new LateItem { label = "box", amount = 1 }; Send(); }
    public void Change() { TakeOwnership(); item.amount += count + 1; item.label = item.label == "box" ? "ball" : "box"; numbers[count % 2]++; Send(); }
    public void Grow() { TakeOwnership(); items = new LateItem[count % 4]; if (items.Length > 1) items[1].amount = count; numbers = new int[2 + count % 3]; Send(); }
    public void Resend() { if (Networking.IsOwner(gameObject)) RequestSerialization(); }
    public void AddRemotely() => remote.Add(this);
    public void Toggle() => gameObject.SetActive(!gameObject.activeSelf);
    public void Activate() => gameObject.SetActive(true);

    public string State()
    {
        string text = count + "|" + title + "|" + item.label + " " + item.amount + "|";
        foreach (LateItem each in items)
            text += each.label + " " + each.amount + ";";
        int sum = 0;
        foreach (int number in numbers)
            sum += number;
        return text + "|" + sum;
    }

    public void Print() => Debug.Log(State() + (State() == _shownCount + "|" + _shownTitle + "|" + _shownItem + "|" + _shownItems + "|" + _shownNumbers
        ? "" : " but shows " + _shownCount + "|" + _shownTitle + "|" + _shownItem + "|" + _shownItems + "|" + _shownNumbers));
}

/// <summary>Changes the board from another behaviour, which writes its variables from outside.</summary>
public class LateRemote : BetterUdonBehaviour
{
    public void Add(LateBoard board)
    {
        board.TakeOwnership();
        board.item.amount += 3;
        board.Add();
    }
}
