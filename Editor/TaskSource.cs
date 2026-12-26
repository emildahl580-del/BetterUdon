namespace BetterUdon.Editor
{
    /// <summary>
    /// The part of .NET that runs <c>async</c> methods, written in C# and compiled into behaviours that use them.
    ///
    /// An <c>async</c> method is an enumerator that stops at each task that is not ready yet. The task then holds
    /// a list of what goes on after it, in the order in which .NET runs it. Everything runs on one thread, as it
    /// does in Unity.
    /// </summary>
    internal static class TaskSource
    {
        public const string FilePath = "BetterUdon/Tasks.generated.cs";

        /// <summary>The class that compiled programs use for a type of .NET, or null.</summary>
        public static string FindReplacement(string type)
        {
            switch (type)
            {
                case "System.Threading.Tasks.Task":
                case "System.Threading.Tasks.Task<TResult>": return "BetterUdon.Compiled.Work";
                case "System.Threading.Tasks.TaskCompletionSource<TResult>": return "BetterUdon.Compiled.WorkSource";
                default: return null;
            }
        }

        public const string Text = @"
using System;
using System.Collections;
using System.Threading.Tasks;
using UnityEngine;

namespace BetterUdon.Compiled
{
    internal sealed class Work
    {
        public bool Done;
        public object Result;

        // What goes on when this has ended.
        public Continuation First;
        public Continuation Last;

        // How many tasks 'WhenAll' still waits for. 0 for 'WhenAny'.
        public int Missing;

        // The next one that waits for time, and until when.
        public Work Next;
        public double Due;
    }

    internal sealed class Continuation
    {
        // Null for 'WhenAll' and 'WhenAny'.
        public IEnumerator Code;
        public Work Owner;
        public Continuation Next;
    }

    internal sealed class WorkSource
    {
        public Work Task = new Work();
    }

    internal static class Works
    {
        private static Work _firstTimed;
        private static Work _firstFrame;
        private static Work _lastFrame;

        [RecursiveMethod]
        public static Work Run(IEnumerator code)
        {
            Work work = new Work();
            Continue(code, work);
            return work;
        }

        [RecursiveMethod]
        private static void Continue(IEnumerator code, Work owner)
        {
            while (code.MoveNext())
            {
                Work awaited = (Work)code.Current;

                if (awaited == null)
                    throw new NullReferenceException(""The task of 'await' is null."");

                if (!awaited.Done)
                {
                    Add(awaited, code, owner);
                    return;
                }
            }

            Finish(owner, code.Current);
        }

        private static void Add(Work awaited, IEnumerator code, Work owner)
        {
            Continuation next = new Continuation();
            next.Code = code;
            next.Owner = owner;

            if (awaited.Last == null)
                awaited.First = next;
            else
                awaited.Last.Next = next;

            awaited.Last = next;
        }

        [RecursiveMethod]
        private static void Finish(Work work, object result)
        {
            work.Done = true;
            work.Result = result;
            Continuation next = work.First;
            work.First = null;
            work.Last = null;

            while (next != null)
            {
                Work owner = next.Owner;

                if (next.Code != null)
                    Continue(next.Code, owner);
                else if (!owner.Done && owner.Missing <= 0)
                    Finish(owner, work);
                else if (!owner.Done && --owner.Missing == 0)
                    Finish(owner, null);

                next = next.Next;
            }
        }

        [RecursiveMethod]
        public static Work From(object result)
        {
            Work work = new Work();
            work.Done = true;
            work.Result = result;
            return work;
        }

        [RecursiveMethod]
        public static Work Delay(BetterUdonBehaviour host, int milliseconds)
        {
            if (milliseconds < -1)
                throw new ArgumentOutOfRangeException(""millisecondsDelay"");

            Work work = new Work();

            if (milliseconds == 0)
                work.Done = true;

            // -1 waits for ever.
            if (milliseconds <= 0)
                return work;

            float seconds = milliseconds / 1000f;
            double due = Time.timeAsDouble + seconds;
            work.Due = due;

            if (_firstTimed == null || due < _firstTimed.Due)
            {
                work.Next = _firstTimed;
                _firstTimed = work;
            }
            else
            {
                Work before = _firstTimed;

                while (before.Next != null && !(due < before.Next.Due))
                    before = before.Next;

                work.Next = before.Next;
                before.Next = work;
            }

            host.SendCustomEventDelayedSeconds(""__taskTime"", seconds);
            return work;
        }

        [RecursiveMethod]
        public static Work Yield(BetterUdonBehaviour host)
        {
            Work work = new Work();

            if (_firstFrame == null)
                _firstFrame = work;
            else
                _lastFrame.Next = work;

            _lastFrame = work;
            host.SendCustomEventDelayedFrames(""__taskFrame"", 1);
            return work;
        }

        // There is one event for each task, and they arrive in the order of the lists.
        [RecursiveMethod]
        public static void TimeEnded()
        {
            Work work = _firstTimed;

            if (work == null)
                return;

            _firstTimed = work.Next;
            Finish(work, null);
        }

        [RecursiveMethod]
        public static void FrameEnded()
        {
            Work work = _firstFrame;

            if (work == null)
                return;

            _firstFrame = work.Next;
            Finish(work, null);
        }

        [RecursiveMethod]
        public static Work All(object[] works)
        {
            Work all = new Work();

            // One more, so that it does not end while the tasks are counted.
            all.Missing = 1;

            foreach (object item in works)
            {
                Work work = (Work)item;

                if (work == null)
                    throw new ArgumentException(""The tasks argument included a null value."");

                if (!work.Done)
                {
                    all.Missing++;
                    Add(work, null, all);
                }
            }

            if (--all.Missing == 0)
                all.Done = true;

            return all;
        }

        public static async Task<T[]> AllResults<T>(Task all, Task<T>[] tasks)
        {
            await all;
            T[] results = new T[tasks.Length];

            for (int i = 0; i < results.Length; i++)
                results[i] = tasks[i].Result;

            return results;
        }

        [RecursiveMethod]
        public static Work Any(object[] works)
        {
            if (works.Length == 0)
                throw new ArgumentException(""The tasks argument contains no tasks."");

            foreach (object item in works)
            {
                if (item == null)
                    throw new ArgumentException(""The tasks argument included a null value."");
            }

            foreach (object item in works)
            {
                if (((Work)item).Done)
                    return From(item);
            }

            Work any = new Work();

            foreach (object item in works)
                Add((Work)item, null, any);

            return any;
        }

        [RecursiveMethod]
        public static void CheckDone(Work work)
        {
            if (!work.Done)
                throw new InvalidOperationException(""'Result' was read before the task ended, which waits for ever. Use await."");
        }

        [RecursiveMethod]
        public static bool TryEnd(WorkSource source, object result)
        {
            if (source.Task.Done)
                return false;

            Finish(source.Task, result);
            return true;
        }

        [RecursiveMethod]
        public static void End(WorkSource source, object result)
        {
            if (!TryEnd(source, result))
                throw new InvalidOperationException(""An attempt was made to transition a task to a final state when it had already completed."");
        }
    }
}
";
    }
}
