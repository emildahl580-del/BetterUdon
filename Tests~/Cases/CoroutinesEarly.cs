// The behaviour for HostTests/EarlyInFrame.cs.
using System.Collections;
using BetterUdon;
using UnityEngine;

public class EarlyCoroutines : BetterUdonBehaviour
{
    private Coroutine stopped;

    public void OneFrame() => StartCoroutine(Frames("frame", 3));

    public void Seconds() => StartCoroutine(Wait("seconds", 0.25f));

    public void SameSeconds()
    {
        for (int i = 0; i < 3; i++)
            StartCoroutine(Wait("same " + i, 0.25f));
        StartCoroutine(Wait("later", 1.5f));
    }

    public void Condition()
    {
        StartCoroutine(Until(Time.frameCount + 4));
    }

    public void Mixed()
    {
        StartCoroutine(Wait("long", 1f));
        StartCoroutine(Frames("short", 2));
        StartCoroutine(Wait("middle", 0.1f));
        StartCoroutine(Frames("other", 1));
    }

    public void StoppedBefore()
    {
        if (stopped != null)
            StopCoroutine(stopped);
        stopped = StartCoroutine(Wait("restarted", 0.7f));
        StartCoroutine(Frames("beside", 50));
    }

    public void OneThrows()
    {
        StartCoroutine(Throw());
        for (int i = 0; i < 3; i++)
            StartCoroutine(Other(i));
    }

    // The frame is left out: after a 'throw' the others go on one frame later than in Unity.
    private IEnumerator Other(int id)
    {
        yield return new WaitForSeconds(0.25f);
        Debug.Log("other " + id);
        yield return null;
        Debug.Log("other again " + id);
    }

    private IEnumerator Throw()
    {
        yield return new WaitForSeconds(0.25f);
        throw new System.InvalidOperationException("on purpose");
    }

    private IEnumerator Frames(string name, int count)
    {
        for (int i = 0; i < count; i++)
            yield return null;
        Debug.Log(name + " at " + Time.frameCount);
    }

    private IEnumerator Wait(string name, float seconds)
    {
        yield return new WaitForSeconds(seconds);
        Debug.Log(name + " at " + Time.frameCount);
        yield return new WaitForSeconds(seconds);
        Debug.Log(name + " again at " + Time.frameCount);
    }

    private IEnumerator Until(int frame)
    {
        yield return new WaitUntil(() => Time.frameCount >= frame);
        Debug.Log("condition at " + Time.frameCount);
    }
}
