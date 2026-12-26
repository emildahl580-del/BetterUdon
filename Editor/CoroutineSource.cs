namespace BetterUdon.Editor
{
    /// <summary>
    /// The part of Unity that runs coroutines, written in C# and compiled into every behaviour that uses them.
    ///
    /// Unity's own <c>StartCoroutine</c> does not exist in Udon. What does exist is a delayed event, so each
    /// coroutine that waits asks for one event of its own. The events of one frame all arrive in that frame, but
    /// VRChat first runs those that wait for seconds. An event therefore does not say whose it is: each one goes on
    /// with the coroutine that is next in the order of Unity.
    /// </summary>
    internal static class CoroutineSource
    {
        public const string FilePath = "BetterUdon/Coroutines.generated.cs";

        /// <summary>The class that compiled programs use for a type of Unity, or null.</summary>
        public static string FindReplacement(string unityType)
        {
            switch (unityType)
            {
                case "UnityEngine.Coroutine": return "BetterUdon.Compiled.Routine";
                case "UnityEngine.WaitForSeconds": return "BetterUdon.Compiled.Seconds";
                case "UnityEngine.WaitForSecondsRealtime": return "BetterUdon.Compiled.RealSeconds";
                case "UnityEngine.WaitUntil": return "BetterUdon.Compiled.Until";
                case "UnityEngine.WaitWhile": return "BetterUdon.Compiled.While";
                default: return null;
            }
        }

        public const string Text = @"
using System;
using System.Collections;
using UnityEngine;

namespace BetterUdon.Compiled
{
    // Takes the place of CustomYieldInstruction as the base of the classes in the project.
    public abstract class OwnYieldInstruction : IEnumerator
    {
        public abstract bool keepWaiting { get; }
        public object Current { get { return null; } }
        public bool MoveNext() { return keepWaiting; }
        public virtual void Reset() { }
    }

    internal sealed class Seconds
    {
        public readonly float Length;
        public Seconds(float seconds) { Length = seconds; }
    }

    internal sealed class RealSeconds
    {
        public readonly float Length;
        public double End;
        public bool Started;
        public RealSeconds(float time) { Length = time; }
    }

    internal sealed class Until
    {
        public readonly Func<bool> Condition;
        public Until(Func<bool> predicate) { Condition = predicate; }
    }

    internal sealed class While
    {
        public readonly Func<bool> Condition;
        public While(Func<bool> predicate) { Condition = predicate; }
    }

    internal sealed class Routine
    {
        public BetterUdonBehaviour Host;
        public IEnumerator Code;
        public string Name;
        public bool Done;
        public bool Stopped;

        // The coroutine that goes on when this one has ended.
        public Routine Waiter;

        // The one that 'yield return Other()' made. It is stopped together with this one.
        public Routine Inner;

        // Whether it has waited for something.
        public bool Waited;

        // What is asked every frame.
        public object Condition;

        // The next one that waits, and since when or until when.
        public Routine Next;
        public int Frame;
        public double Due;

        // The neighbours in the list of all coroutines.
        public Routine Before;
        public Routine After;
    }

    internal static class Coroutines
    {
        private static Routine _all;
        private static Routine _firstFrame;
        private static Routine _lastFrame;
        private static Routine _firstTimed;

        // Whether another event is on its way for coroutines whose own event came too early, when it comes, and
        // until when they can be due.
        private static bool _asksForFrame;
        private static bool _missedFrame;
        private static bool _interrupted;
        private static bool _asksForTime;
        private static double _asksAt;
        private static double _missedUntil;

        [RecursiveMethod]
        public static Routine Start(BetterUdonBehaviour host, IEnumerator code, string name)
        {
            if (code == null)
                throw new NullReferenceException(""routine is null"");

            if (!host.gameObject.activeInHierarchy)
            {
                Debug.LogError(""Coroutine couldn't be started because the the game object '"" + host.gameObject.name + ""' is inactive!"");
                return null;
            }

            Routine routine = Create(host, code, name);
            Run(host, routine);
            return routine;
        }

        private static Routine Create(BetterUdonBehaviour host, IEnumerator code, string name)
        {
            // The first element is not a coroutine, so taking one out never changes the variable.
            if (_all == null)
                _all = new Routine();

            Routine routine = new Routine();
            routine.Host = host;
            routine.Code = code;
            routine.Name = name;
            routine.Before = _all;
            routine.After = _all.After;

            if (routine.After != null)
                routine.After.Before = routine;

            _all.After = routine;
            return routine;
        }

        private static void Remove(Routine routine)
        {
            if (routine.Before == null)
                return;

            routine.Before.After = routine.After;

            if (routine.After != null)
                routine.After.Before = routine.Before;

            routine.Before = null;
        }

        // Runs a coroutine until it has to wait, and then the ones that waited for it.
        [RecursiveMethod]
        public static void Run(BetterUdonBehaviour host, Routine routine)
        {
            while (true)
            {
                bool goesOn = routine.Code.MoveNext();

                if (routine.Stopped)
                    return;

                if (!goesOn)
                {
                    bool atOnce = !routine.Waited;
                    routine.Done = true;
                    Remove(routine);
                    routine = routine.Waiter;

                    if (routine == null || routine.Stopped)
                        return;

                    routine.Inner = null;

                    if (atOnce)
                    {
                        WaitForFrame(host, routine);
                        return;
                    }

                    if (routine.Host != host)
                    {
                        BetterUdonBehaviour other = routine.Host;
                        other.SetProgramVariable(""__coroutineContinue_routine"", routine);
                        other.SendCustomEvent(""__coroutineContinue"");
                        return;
                    }

                    continue;
                }

                object wait = routine.Code.Current;
                routine.Waited = true;

                if (wait == null)
                {
                    WaitForFrame(host, routine);
                    return;
                }

                if (wait is Seconds seconds)
                {
                    WaitForTime(host, routine, seconds.Length);
                    return;
                }

                if (wait is Routine started)
                {
                    if (started.Done)
                    {
                        WaitForFrame(host, routine);
                        return;
                    }

                    if (started.Waiter != null)
                    {
                        Debug.LogError(""Another coroutine is already waiting for this coroutine!\nCurrently only one coroutine can wait for another coroutine!"");
                        return;
                    }

                    started.Waiter = routine;
                    return;
                }

                if (wait is IEnumerator inner)
                {
                    Routine nested = Create(host, inner, null);
                    nested.Waiter = routine;
                    routine.Inner = nested;
                    routine = nested;
                    continue;
                }

                if ((wait is Until || wait is While || wait is RealSeconds) && KeepsWaiting(wait))
                    routine.Condition = wait;

                if (routine.Stopped)
                    return;

                WaitForFrame(host, routine);
                return;
            }
        }

        [RecursiveMethod]
        private static bool KeepsWaiting(object wait)
        {
            if (wait is Until until)
                return !until.Condition();

            if (wait is While during)
                return during.Condition();

            RealSeconds real = (RealSeconds)wait;
            double now = Time.realtimeSinceStartupAsDouble;

            if (!real.Started)
            {
                real.Started = true;
                real.End = now + real.Length;
            }

            // The same object can be waited for again.
            real.Started = now < real.End;
            return real.Started;
        }

        private static void WaitForFrame(BetterUdonBehaviour host, Routine routine)
        {
            routine.Frame = Time.frameCount;
            routine.Next = null;

            if (_firstFrame == null)
                _firstFrame = routine;
            else
                _lastFrame.Next = routine;

            _lastFrame = routine;
            host.SendCustomEventDelayedFrames(""__coroutineWait"", 1);
        }

        private static void WaitForTime(BetterUdonBehaviour host, Routine routine, float seconds)
        {
            // Less than this counts as due already. It is the next frame in any case.
            if (!(seconds > 0.001f))
            {
                WaitForFrame(host, routine);
                return;
            }

            routine.Due = Time.timeAsDouble + seconds;
            Insert(routine);
            host.SendCustomEventDelayedSeconds(""__coroutineWait"", seconds);
        }

        private static void Insert(Routine routine)
        {
            double due = routine.Due;

            if (_firstTimed == null || due < _firstTimed.Due)
            {
                routine.Next = _firstTimed;
                _firstTimed = routine;
                return;
            }

            Routine before = _firstTimed;

            while (before.Next != null && !(due < before.Next.Due))
                before = before.Next;

            routine.Next = before.Next;
            before.Next = routine;
        }

        // Goes on with the next coroutine that is due. Stopped ones stay in the lists until then.
        public static void WaitEnded(BetterUdonBehaviour host)
        {
            Routine routine = TakeDue();

            if (routine != null)
                GoOn(host, routine);
            else
                AskAgain(host, true);
        }

        // Runs everything that is due, because the events of all these coroutines may have come too early.
        [RecursiveMethod]
        public static void WaitEndedAgain(BetterUdonBehaviour host, bool forFrame)
        {
            if (forFrame)
            {
                _asksForFrame = false;

                if (!_missedFrame && !_interrupted)
                    return;

                _missedFrame = false;
            }
            else if (Time.timeAsDouble + 0.001 >= _asksAt)
            {
                _asksForTime = false;
            }

            Routine routine = TakeDue();

            while (routine != null)
            {
                // A 'throw' ends this event, and the others still have to go on. The next frame then does it.
                if (FindDue() != null)
                {
                    _interrupted = true;
                    AskForFrame(host);
                }

                GoOn(host, routine);
                routine = TakeDue();
            }

            _interrupted = false;
            AskAgain(host, false);
        }

        private static Routine TakeDue()
        {
            Routine routine = FindDue();

            if (routine == null)
                return null;

            if (routine == _firstFrame)
                _firstFrame = routine.Next;
            else
                _firstTimed = routine.Next;

            return routine;
        }

        private static Routine FindDue()
        {
            int frame = Time.frameCount;

            while (_firstFrame != null && _firstFrame.Stopped && _firstFrame.Frame < frame)
                _firstFrame = _firstFrame.Next;

            if (_firstFrame != null && _firstFrame.Frame < frame)
                return _firstFrame;

            while (_firstTimed != null && _firstTimed.Stopped)
                _firstTimed = _firstTimed.Next;

            // The clock of the events adds up the length of every frame, so it can differ a little.
            return _firstTimed == null || _firstTimed.Due > Time.timeAsDouble + 0.001 ? null : _firstTimed;
        }

        [RecursiveMethod]
        private static void GoOn(BetterUdonBehaviour host, Routine routine)
        {
            if (routine.Condition != null)
            {
                if (KeepsWaiting(routine.Condition))
                {
                    if (!routine.Stopped)
                        WaitForFrame(host, routine);

                    return;
                }

                routine.Condition = null;

                if (routine.Stopped)
                    return;
            }

            Run(host, routine);
        }

        // VRChat moves the clock of the events on in Update. What happens earlier in a frame, such as FixedUpdate, a
        // trigger or something from the network, still sees the clock of the frame before. An event that is asked for
        // there comes up to one frame too early, when nothing is due. It was the only one for its coroutine, which
        // would wait for ever. Which one that was is not known, only that it is in the lists now.
        private static void AskAgain(BetterUdonBehaviour host, bool missed)
        {
            if (missed && _firstFrame != null)
            {
                _missedFrame = true;
                AskForFrame(host);
            }

            if (_firstTimed == null)
                return;

            if (missed)
            {
                Routine last = _firstTimed;

                while (last.Next != null)
                    last = last.Next;

                _missedUntil = last.Due;
            }

            if (_firstTimed.Due > _missedUntil || (_asksForTime && !(_firstTimed.Due < _asksAt)))
                return;

            _asksForTime = true;
            _asksAt = _firstTimed.Due;
            host.SendCustomEventDelayedSeconds(""__coroutineAgain"", (float)(_firstTimed.Due - Time.timeAsDouble));
        }

        private static void AskForFrame(BetterUdonBehaviour host)
        {
            if (_asksForFrame)
                return;

            _asksForFrame = true;
            host.SendCustomEventDelayedFrames(""__coroutineAgainFrame"", 1);
        }

        [RecursiveMethod]
        public static void Stop(Routine routine)
        {
            if (routine == null)
                throw new NullReferenceException(""routine is null"");

            while (routine != null)
            {
                routine.Stopped = true;
                Remove(routine);
                routine = routine.Inner;
            }
        }

        [RecursiveMethod]
        public static void StopCode(IEnumerator code)
        {
            if (code == null)
                throw new NullReferenceException(""routine is null"");

            Routine routine = _all == null ? null : _all.After;

            while (routine != null)
            {
                if (routine.Code == code)
                {
                    Stop(routine);
                    return;
                }

                routine = routine.After;
            }
        }

        [RecursiveMethod]
        public static void StopNamed(string name)
        {
            Routine routine = _all == null ? null : _all.After;

            while (routine != null)
            {
                Routine after = routine.After;

                if (routine.Name == name)
                    Stop(routine);

                routine = after;
            }
        }

        [RecursiveMethod]
        public static void StopAll()
        {
            while (_all != null && _all.After != null)
                Stop(_all.After);
        }

        // Unity stops the coroutines of an object that becomes inactive, but not those of a disabled component.
        public static void Disabled(BetterUdonBehaviour host)
        {
            if (!host.gameObject.activeInHierarchy)
                StopAll();
        }
    }
}
";
    }
}
