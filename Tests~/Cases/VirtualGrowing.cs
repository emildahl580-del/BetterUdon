using System.Collections.Generic;
using BetterUdon;
using BetterUdon.Testing;
using UnityEngine;

public class VpGrowing
{
    public virtual string Grow<T>(T value, int n) => n == 0 ? "" : Grow(new List<T> { value }, n - 1);
}

public class VpGrowingChild : VpGrowing
{
    public override string Grow<T>(T value, int n) => base.Grow(value, n);
}

[ExpectCompileError("generic")]
public class VirtualGrowing : BetterUdonBehaviour
{
    public void TestGrowing()
    {
        VpGrowing growing = new VpGrowingChild();
        Debug.Log(growing.Grow(1, 3));
    }
}
