using BetterUdon;
using BetterUdon.Testing;
using UnityEngine;

public abstract class PartBase : BetterUdonBehaviour { public int number; }
public class PartA : PartBase { }
public class PartB : PartBase { }
public class PartC : PartB { }

/// <summary>GetComponent and its variants with a type parameter, for Unity components and for behaviours.</summary>
public class ComponentLookups : BetterUdonBehaviour
{
    [Use(typeof(PartA), typeof(PartB), typeof(PartC), typeof(PartA))] public PartBase[] parts;
    private Transform[] _found;

    private void Attach()
    {
        for (int i = 0; i < parts.Length; i++)
        {
            parts[i].number = i + 1;
            parts[i].transform.SetParent(transform);
        }
    }

    private static int CountOf(Transform[] transforms) => transforms.Length;

    public void TestUnityComponents()
    {
        // Every object has three children.
        _found = GetComponentsInChildren<Transform>();
        Debug.Log(CountOf(_found) + " " + (_found[0] == transform) + " " + _found[1].name);
        object any = _found;
        Debug.Log(any is Transform[]);

        Transform child = transform.GetChild(0);
        child.gameObject.SetActive(false);
        Debug.Log(GetComponentsInChildren<Transform>().Length + " " + GetComponentsInChildren<Transform>(true).Length);
        Debug.Log(gameObject.GetComponentsInChildren<Transform>(includeInactive: false).Length);
        Debug.Log(transform.GetComponents<Transform>().Length);
        Debug.Log(child.GetComponentsInParent<Transform>().Length + " " + child.GetComponentsInParent<Transform>(true).Length);
        Debug.Log(child.GetComponentInParent<Transform>(true) == child);

        foreach (Transform t in child.GetComponentsInParent<Transform>(true))
            Debug.Log(t.name);

        Debug.Log(GetComponentsInChildren<Collider>().Length);
    }

    public void TestInactiveChild()
    {
        Attach();

        foreach (PartBase part in parts)
            part.gameObject.SetActive(false);

        Debug.Log(GetComponentInChildren<PartB>() == null);
        Debug.Log(GetComponentInChildren<PartB>(true).number);
        Debug.Log(GetComponentsInChildren<PartBase>().Length + " " + GetComponentsInChildren<PartBase>(true).Length);
    }

    public void TestBehaviours()
    {
        Attach();

        foreach (PartA part in GetComponentsInChildren<PartA>())
            Debug.Log("A " + part.number);

        PartB[] found = gameObject.GetComponentsInChildren<PartB>(true);
        Debug.Log(found.Length);

        foreach (PartB part in found)
            Debug.Log("B " + part.number);

        Debug.Log(GetComponentsInChildren<PartC>()[0].number);
        Debug.Log(GetComponentsInChildren<BetterUdonBehaviour>().Length);
        Debug.Log(GetComponents<PartBase>().Length);
        Debug.Log(parts[3].GetComponentsInParent<ComponentLookups>().Length);
    }

    public void TestSingleBehaviours()
    {
        Attach();
        Debug.Log(GetComponentInChildren<PartC>().number);
        Debug.Log(parts[1].transform.GetChild(2).GetComponentInParent<PartB>().number);
        Debug.Log(parts[1].GetComponentInParent<ComponentLookups>() == this);
        Debug.Log(parts[1].GetComponentInParent<PartA>() == null);
    }

    /// <summary>The type marker holds the exact type, so a search for a base type once found nothing.</summary>
    public void TestBaseType()
    {
        Debug.Log(parts[2].gameObject.GetComponent<PartBase>().number == parts[2].number);
        Debug.Log(parts[2].gameObject.GetComponent<PartB>() == parts[2]);
        Debug.Log(parts[0].gameObject.GetComponent<PartB>() == null);
    }
}

[ExpectCompileError("GetComponentsInChildren")]
public class ComponentLists : BetterUdonBehaviour
{
    public void Fill()
    {
        System.Collections.Generic.List<Transform> list = new System.Collections.Generic.List<Transform>();
        GetComponentsInChildren(true, list);
    }
}
