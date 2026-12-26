// Frames, delayed events and coroutines. The coroutines here are what the compiled ones are compared with, so they
// are written after Unity and not after the code in Editor/CoroutineSource.cs.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;

namespace UnityEngine
{
    public static class Time
    {
        /// <summary>A power of two, so that adding up frames is exact.</summary>
        public const float FrameLength = 1f / 64f;

        public static int frameCount { get; internal set; }
        public static double timeAsDouble => frameCount * (double)FrameLength;
        public static float time => (float)timeAsDouble;
        public static float deltaTime => FrameLength;
        public static double realtimeSinceStartupAsDouble => timeAsDouble;
        public static float realtimeSinceStartup => time;
    }

    /// <summary>What Unity installs, so that 'await' goes on in a later frame of the main thread.</summary>
    public sealed class FrameContext : System.Threading.SynchronizationContext
    {
        public override void Post(System.Threading.SendOrPostCallback callback, object state) => PlayerLoop.NextFrame(() => callback(state));
    }

    /// <summary>
    /// Runs what waits for a later frame. Unity goes by the time at which something is due, and then by who came first.
    /// VRChat first runs the events that wait for seconds, and then those that wait for frames.
    /// </summary>
    public static class PlayerLoop
    {
        private sealed class Waiting
        {
            public int Frame;
            public double Time;
            public int Group;
            public Action Run;
        }

        private static readonly List<Waiting> _waiting = new List<Waiting>();

        private static readonly List<Waiting> _early = new List<Waiting>();

        /// <summary>
        /// The clock of VRChat's delayed events. UdonManager moves it on in Update, so what happens earlier in a frame,
        /// such as FixedUpdate, still sees the frame before.
        /// </summary>
        private static int _eventFrame;

        public static void Reset()
        {
            _waiting.Clear();
            _early.Clear();
            Time.frameCount = _eventFrame = 100;
        }

        /// <summary>Runs something in a later frame before Update, such as in FixedUpdate.</summary>
        public static void BeforeUpdate(int frames, Action run) => _early.Add(new Waiting { Frame = Time.frameCount + frames, Run = run });

        internal static void DelayedEvent(int frames, float seconds, Action run, int group) => _waiting.Add(new Waiting
        {
            Frame = _eventFrame + frames, Time = _eventFrame * (double)Time.FrameLength + seconds, Group = group, Run = run,
        });

        internal static void NextFrame(Action run, int group = 0) => Add(0f, run, group);
        internal static void After(float seconds, Action run) => Add(Math.Max(seconds, 0f), run, 0);

        private static void Add(float seconds, Action run, int group) =>
            _waiting.Add(new Waiting { Frame = Time.frameCount + 1, Time = Time.timeAsDouble + seconds, Group = group, Run = run });

        public static System.Threading.Tasks.Task Delay(TimeSpan time) => Delay((int)time.TotalMilliseconds);

        /// <summary>'Task.Delay', with the frames of this class as its clock.</summary>
        public static System.Threading.Tasks.Task Delay(int milliseconds)
        {
            System.Threading.Tasks.TaskCompletionSource<bool> source = new System.Threading.Tasks.TaskCompletionSource<bool>();

            if (milliseconds == 0)
                source.SetResult(true);
            else if (milliseconds > 0)
                After(milliseconds / 1000f, () => source.SetResult(true));

            return source.Task;
        }

        /// <summary>Runs frames until nothing waits any more. False when that does not happen.</summary>
        public static bool RunFrames(int limit)
        {
            for (int i = 0; i < limit && _waiting.Count + _early.Count > 0; i++)
            {
                Time.frameCount++;

                foreach (Waiting due in _early.Where(w => w.Frame <= Time.frameCount).ToList())
                {
                    _early.Remove(due);
                    due.Run();
                }

                _eventFrame = Time.frameCount;

                foreach (Waiting due in _waiting.Where(w => w.Frame <= Time.frameCount && w.Time <= Time.timeAsDouble).OrderBy(w => w.Group).ThenBy(w => w.Time).ToList())
                {
                    _waiting.Remove(due);
                    due.Run();
                }
            }

            return _waiting.Count + _early.Count == 0;
        }
    }

    public class YieldInstruction { }

    public sealed class WaitForSeconds : YieldInstruction
    {
        internal readonly float Seconds;
        public WaitForSeconds(float seconds) { Seconds = seconds; }
    }

    public sealed class WaitForFixedUpdate : YieldInstruction { }
    public sealed class WaitForEndOfFrame : YieldInstruction { }

    public abstract class CustomYieldInstruction : IEnumerator
    {
        public abstract bool keepWaiting { get; }
        public object Current => null;
        public bool MoveNext() => keepWaiting;
        public virtual void Reset() { }
    }

    public sealed class WaitUntil : CustomYieldInstruction
    {
        private readonly Func<bool> _predicate;
        public WaitUntil(Func<bool> predicate) { _predicate = predicate; }
        public override bool keepWaiting => !_predicate();
    }

    public sealed class WaitWhile : CustomYieldInstruction
    {
        private readonly Func<bool> _predicate;
        public WaitWhile(Func<bool> predicate) { _predicate = predicate; }
        public override bool keepWaiting => _predicate();
    }

    public class WaitForSecondsRealtime : CustomYieldInstruction
    {
        private double _until = -1;
        public float waitTime { get; set; }
        public WaitForSecondsRealtime(float time) { waitTime = time; }

        public override bool keepWaiting
        {
            get
            {
                if (_until < 0)
                    _until = Time.realtimeSinceStartupAsDouble + waitTime;

                bool wait = Time.realtimeSinceStartupAsDouble < _until;
                if (!wait)
                    _until = -1;
                return wait;
            }
        }
    }

    public sealed class Coroutine : YieldInstruction
    {
        internal IEnumerator Code;
        internal string Name;
        internal bool Done, Stopped;
        internal Coroutine Inner;
        internal Action WhenDone;
    }

    public class MonoBehaviour : Behaviour
    {
        private readonly List<Coroutine> _coroutines = new List<Coroutine>();

        public Coroutine StartCoroutine(IEnumerator routine) => Begin(routine, null);
        public Coroutine StartCoroutine(string methodName) => StartCoroutine(methodName, null);

        public Coroutine StartCoroutine(string methodName, object value)
        {
            System.Reflection.MethodInfo method = GetType().GetMethod(methodName, System.Reflection.BindingFlags.Instance |
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
            return Begin((IEnumerator)method.Invoke(this, method.GetParameters().Length == 0 ? null : new[] { value }), methodName);
        }

        internal Coroutine Begin(IEnumerator routine, string name)
        {
            if (routine == null)
                throw new NullReferenceException("routine is null");

            if (!gameObject.activeInHierarchy)
            {
                Debug.LogError("Coroutine couldn't be started because the the game object '" + gameObject.name + "' is inactive!");
                return null;
            }

            Coroutine coroutine = new Coroutine { Code = routine, Name = name };
            _coroutines.Add(coroutine);
            Continue(coroutine);
            return coroutine;
        }

        public void StopCoroutine(Coroutine routine)
        {
            if (routine == null)
                throw new NullReferenceException("routine is null");

            Stop(routine);
        }

        /// <summary>Also stops what 'yield return Other()' runs, but not what StartCoroutine started.</summary>
        private static void Stop(Coroutine routine)
        {
            for (; routine != null; routine = routine.Inner)
                routine.Stopped = true;
        }

        public void StopCoroutine(IEnumerator routine)
        {
            if (routine == null)
                throw new NullReferenceException("routine is null");

            Coroutine found = _coroutines.LastOrDefault(c => c.Code == routine && !c.Stopped);
            if (found != null)
                Stop(found);
        }

        public void StopCoroutine(string methodName) => _coroutines.Where(c => c.Name == methodName).ToList().ForEach(Stop);
        public void StopAllCoroutines() => _coroutines.ForEach(c => c.Stopped = true);

        internal override void ActiveChanged(bool active)
        {
            if (!active)
                StopAllCoroutines();
        }

        private void Continue(Coroutine coroutine)
        {
            _coroutines.RemoveAll(c => c.Stopped || c.Done);
            if (coroutine.Stopped)
                return;

            bool more;

            try
            {
                more = coroutine.Code.MoveNext();
            }
            catch (Exception e) when (e.GetType().Name != "UdonException")
            {
                Debug.LogError(e.GetType().Name + ": " + e.Message);
                return;
            }

            if (coroutine.Stopped)
                return;

            if (!more)
            {
                coroutine.Done = true;
                coroutine.WhenDone?.Invoke();
                return;
            }

            switch (coroutine.Code.Current)
            {
                case WaitForSeconds wait:
                    PlayerLoop.After(wait.Seconds, () => Continue(coroutine));
                    break;

                // Even something that has ended already costs a frame.
                case Coroutine other when other.Done:
                    PlayerLoop.NextFrame(() => Continue(coroutine));
                    break;

                case Coroutine other when other.WhenDone != null:
                    Debug.LogError("Another coroutine is already waiting for this coroutine!\nCurrently only one coroutine can wait for another coroutine!");
                    break;

                case Coroutine other:
                    other.WhenDone = () => Continue(coroutine);
                    break;

                case IEnumerator inner:
                    Coroutine nested = new Coroutine { Code = inner };
                    coroutine.Inner = nested;
                    _coroutines.Add(nested);
                    Continue(nested);

                    if (nested.Done)
                        PlayerLoop.NextFrame(() => Continue(coroutine));
                    else
                        nested.WhenDone = () => Continue(coroutine);

                    break;

                default:
                    PlayerLoop.NextFrame(() => Continue(coroutine));
                    break;
            }
        }
    }
}
