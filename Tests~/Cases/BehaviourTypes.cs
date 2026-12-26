using BetterUdon;
using BetterUdon.Testing;
using UnityEngine;

public abstract class TypedBase : BetterUdonBehaviour
{
    public string Own() => GetType().Name;
}

public class TypedChild : TypedBase { }

/// <summary><c>GetType</c> of behaviours, which are all an UdonBehaviour to Udon.</summary>
public class BehaviourTypes : BetterUdonBehaviour
{
    public TypedChild child;

    public void TestName()
    {
        TypedBase other = child;
        Debug.Log(GetType().Name + " " + this.GetType().FullName);
        Debug.Log(other.GetType().Name + " " + other.Own());
    }

    public void TestCompare()
    {
        TypedBase other = child;
        Debug.Log(other.GetType() == typeof(TypedChild));
        Debug.Log(other.GetType() == typeof(TypedBase));
        Debug.Log(other.GetType() != GetType());
        Debug.Log(GetType() == typeof(BehaviourTypes));
    }
}
