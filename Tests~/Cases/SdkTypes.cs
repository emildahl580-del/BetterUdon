using System.Collections.Generic;
using BetterUdon;
using BetterUdon.Testing;
using UnityEngine;
using VRC.SDK3.Components;
using VRC.SDK3.Data;
using VRC.SDK3.Persistence;
using VRC.SDK3.Video.Components;
using VRC.SDKBase;

/// <summary>Structs, arrays and inherited members of VRCSDK3.dll and VRCSDKBase.dll.</summary>
public class SdkStructs : BetterUdonBehaviour
{
    private DataToken _last;

    public void TestPlayerDataInfo()
    {
        PlayerData.Info[] infos = { new PlayerData.Info("coins", PlayerData.State.Changed), new PlayerData.Info("level", PlayerData.State.Added) };

        foreach (PlayerData.Info info in infos)
            Debug.Log(info.Key + " " + (info.State == PlayerData.State.Changed));
    }

    public void TestDataTokens()
    {
        DataList list = new DataList();
        list.Add(3);
        list.Add("text");
        _last = list[0];
        Debug.Log(_last.Int + 1);

        if (list.TryGetValue(1, out DataToken token))
            Debug.Log(token.String);

        foreach (DataToken item in list.ToArray())
            Debug.Log(item == _last);

        list[0] = 8;
        Debug.Log(list[0].Int + " " + _last.Int);
    }

    public void TestListOfTokens()
    {
        List<DataToken> tokens = new List<DataToken> { 4, "a" };
        Debug.Log(tokens[0].Int + tokens[1].String);
    }

    public void TestPlayerDataKeys()
    {
        VRCPlayerApi player = Networking.LocalPlayer;

        foreach (string key in PlayerData.GetKeys(player))
        {
            if (PlayerData.TryGetInt(player, key, out int value))
                Debug.Log(key + " " + value);
        }
    }
}

public class SdkMembers : BetterUdonBehaviour
{
    public GameObject target;
    private VRCPickup _pickup;
    private VRCUnityVideoPlayer _video;
    private VRCObjectPool _pool;


    /// <summary>Compiles only if every member has a function. HostTests/SdkMembers.cs runs it.</summary>
    public void Use()
    {
        _pickup.InteractionText = "Take";
        _pickup.Drop();
        Debug.Log(_pickup.InteractionText + " " + _pickup.IsHeld);

        _video.Play();
        Debug.Log(_video.IsPlaying);

        _pool.Pool = new GameObject[3];
        Debug.Log(_pool.Pool.Length);
        _pool.Pool = new[] { target, gameObject };
        Debug.Log(_pool.Pool[0] == target);
        _pool.Pool = new List<GameObject> { target }.ToArray();
        Debug.Log(_pool.Pool.Length);
    }
}

public class SdkBaseEvents : BetterUdonBehaviour
{
    public override void OnPreSerialization() { base.OnPreSerialization(); Debug.Log("before"); }
    public override void OnDeserialization(VRC.Udon.Common.DeserializationResult result) { base.OnDeserialization(result); Debug.Log("after"); }
    public void TestBaseVersionsDoNothing() { OnPreSerialization(); OnDeserialization(default); }
}

public class InactiveComponents : BetterUdonBehaviour
{
    public void TestGetComponentInChildren()
    {
        Debug.Log(GetComponentInChildren<Transform>() == transform);
        gameObject.SetActive(false);
        Debug.Log(GetComponentInChildren<Transform>() == null);
        Debug.Log(GetComponentInChildren<Transform>(true) == transform);
        Debug.Log(gameObject.GetComponentInChildren<Transform>(false) == null);
        bool all = true;
        Debug.Log(gameObject.GetComponentInChildren<Transform>(includeInactive: all) == transform);
    }
}
