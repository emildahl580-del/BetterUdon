using BetterUdon;
using BetterUdon.Testing;
using UnityEngine;

public class FieldInitialisers : BetterUdonBehaviour
{
    public int counter = 5;
    [SerializeField] private float ratio = 0.5f;

    public void TestFieldInitialisers()
    {
        Debug.Log(counter);
        Debug.Log(ratio);
    }
}

public class LogicalOr : BetterUdonBehaviour
{
    public void TestRightSideRuns()
    {
        bool no = false, yes = true;
        Debug.Log(no || yes);
    }
}
