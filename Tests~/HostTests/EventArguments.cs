using System.Linq;
using BetterUdon.Editor;
using BetterUdon.Testing;
using UnityEngine;

namespace BetterUdon.Tests
{
    /// <summary>Raises events the way UdonBehaviour.cs of SDK 3.10.6 does, which drops arguments that the program does not have.</summary>
    internal static class EventArgumentNames
    {
        [HostTest]
        public static void ArgumentsArriveUnderTheNamesThatUdonBehaviourUses()
        {
            System.Type type = Program.Cases.Behaviours.Single(t => t.Name == "EventMethodArguments");

            foreach (UdonOptimizationFlags level in CaseLibrary.Levels)
            {
                UdonVm vm = (UdonVm)new World(t => Program.Cases.Compile(t, level)).Create(type).Backend;
                Raise(vm, "_onJointBreak", "onJointBreakForce", 12.5f, "broke at 12.5");
                Raise(vm, "_onJointBreak2D", "onJointBreak2DJoint", new Joint2D(), "broke True");
                Raise(vm, "_onTriggerEnter", "onTriggerEnterOther", new Collider(), "entered True");
                Raise(vm, "_onTriggerExit", "onTriggerExitOther", new Collider(), "left True");
                Raise(vm, "_onAnimatorIK", "onAnimatorIKLayerIndex", 3, "layer 3");
            }
        }

        private static void Raise(UdonVm vm, string eventName, string argument, object value, string expected)
        {
            TestLog.Take();

            if (vm.HasVariable(argument))
                vm.SetVariable(argument, value);

            vm.RunEvent(eventName);
            string actual = string.Join(" | ", TestLog.Take());

            if (actual != expected)
                throw new UdonException($"{eventName}\nexpected: {expected}\nreceived: {actual}");
        }
    }
}
