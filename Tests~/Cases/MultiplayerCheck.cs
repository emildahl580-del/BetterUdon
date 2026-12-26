// For a test with two real VRChat clients: put this on a cube with a collider, and drag a TextMeshPro object into "screen".
// HostTests/Multiplayer.cs runs it with simulated players.
using BetterUdon;
using UnityEngine;
using VRC.SDK3.UdonNetworkCalling;
using VRC.SDKBase;
using VRC.Udon.Common.Interfaces;

public struct CheckCard
{
    public string label;
    public int number;
    public Vector3 position;
}

public class MultiplayerCheck : BetterUdonBehaviour
{
    public TMPro.TextMeshPro screen;

    [BetterUdonSynced(OnChange = nameof(Clicks))] public int clicks;
    [BetterUdonSynced(OnChange = nameof(TitleChanged))] private string _title;
    [BetterUdonSynced] private CheckCard _card;
    [BetterUdonSynced] private CheckCard[] _hand;

    private int _arrivals, _changes, _events;
    private string _problems = "";

    public int Clicks
    {
        get { return clicks; }
        set
        {
            _changes++;
            if (value <= clicks)
                Problem("old value " + clicks + ", new value " + value);
            clicks = value;
        }
    }

    public void Start() => Show("start");

    public void Interact()
    {
        TakeOwnership();
        clicks++;
        _card.label = "card " + clicks;
        _card.number = clicks * 10;
        _card.position = new Vector3(clicks, 0f, 0f);
        _hand = new CheckCard[clicks % 3 + 1];
        for (int i = 0; i < _hand.Length; i++)
            _hand[i].number = clicks + i;
        RequestSerialization();
        SendCustomNetworkEvent(NetworkEventTarget.All, nameof(Clicked), clicks, Networking.LocalPlayer.displayName, 0.5f);
        Show("clicked");
    }

    [NetworkCallable]
    public void Clicked(int number, string by, float half)
    {
        _events++;
        if (number < 1 || by == "" || half != 0.5f)
            Problem("event " + number + " '" + by + "' " + half);
        Show("event " + number + " from " + by);
    }

    private void TitleChanged() => Problem("title changed, but nobody changes it");

    public override void OnDeserialization(VRC.Udon.Common.DeserializationResult result)
    {
        _arrivals++;

        if (clicks > 0)
        {
            if (_card.label != "card " + clicks || _card.number != clicks * 10 || _card.position.x != clicks)
                Problem("struct " + _card.label + " " + _card.number + " " + _card.position.x);
            if (_hand.Length != clicks % 3 + 1 || _hand[_hand.Length - 1].number != clicks + _hand.Length - 1)
                Problem("array of " + _hand.Length);
        }

        Show("values arrived");
    }

    public void OnOwnershipTransferred(VRCPlayerApi player) => Show("new owner");
    public void OnPlayerJoined(VRCPlayerApi player) => Show(player.displayName + " joined");
    public void OnPlayerLeft(VRCPlayerApi player) => Show("someone left");

    private void Problem(string text) => _problems += "\nWRONG: " + text;

    private void Show(string last)
    {
        string text = "clicks " + clicks + "\nowner " + Networking.GetOwner(gameObject).displayName + "\narrived " + _arrivals +
                      ", changes " + _changes + ", events " + _events + "\nlast: " + last + (_problems == "" ? "\nOK" : _problems);
        Debug.Log(text);
        if (screen != null)
            screen.text = text;
    }
}
