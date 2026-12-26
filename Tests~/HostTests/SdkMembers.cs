using System.Linq;
using BetterUdon.Editor;
using BetterUdon.Testing;
using VRC.SDK3.Components;
using VRC.SDK3.Video.Components;

namespace BetterUdon.Tests
{
    /// <summary>Components of the SDK, which a case cannot create.</summary>
    internal static class SdkComponents
    {
        [HostTest]
        public static void InheritedMembersAndArraysReachTheSdk()
        {
            System.Type type = Program.Cases.Behaviours.Single(t => t.Name == "SdkMembers");

            foreach (UdonOptimizationFlags level in CaseLibrary.Levels)
            {
                UdonVm vm = (UdonVm)new World(t => Program.Cases.Compile(t, level)).Create(type).Backend;
                vm.SetVariable("_pickup", new VRCPickup());
                vm.SetVariable("_video", new VRCUnityVideoPlayer());
                vm.SetVariable("_pool", new VRCObjectPool());
                TestLog.Take();
                vm.RunEvent("Use");

                string actual = string.Join(" | ", TestLog.Take());
                const string expected = "[Pickup] drop | Take False | True | 3 | True | 1";
                if (actual != expected)
                    throw new UdonException($"optimization {level}\nexpected: {expected}\nreceived: {actual}");
            }
        }

        /// <summary>The SDK lists an out parameter as an input and as an output. That once turned the optimizer off.</summary>
        [HostTest]
        public static void FunctionsWithOutParametersAreOptimized()
        {
            System.Type type = Program.Cases.Behaviours.Single(t => t.Name == "SdkStructs");
            int before = Program.Cases.Compile(type, UdonOptimizationFlags.None).Assembly.Length;
            int after = Program.Cases.Compile(type, UdonOptimizationFlags.Recommended).Assembly.Length;

            if (after >= before * 0.95)
                throw new UdonException($"the optimized program has {after} characters, the other one {before}");
        }
    }
}
