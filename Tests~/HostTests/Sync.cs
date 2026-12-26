using System.Linq;
using BetterUdon.Editor;
using BetterUdon.Testing;
using VRC.Udon;

namespace BetterUdon.Tests
{
    /// <summary>
    /// Sends a behaviour's synced variables from one player's copy to another's: the sender's
    /// _onPreSerialization, a copy of every .sync variable, then the receiver's _onDeserialization.
    /// </summary>
    internal static class Sync
    {
        private sealed class Player
        {
            public readonly UdonBehaviour Behaviour;
            private readonly string _name;

            public Player(string name, System.Type type, UdonOptimizationFlags level)
            {
                _name = name;
                Behaviour = new World(t => Program.Cases.Compile(t, level)).Create(type, name);
            }

            private UdonVm Vm => (UdonVm)Behaviour.Backend;

            public void Run(string eventName) => Vm.RunEvent(eventName);

            public void SendTo(Player other)
            {
                if (Vm.HasEvent("_onPreSerialization"))
                    Run("_onPreSerialization");

                foreach (string name in Vm.Program.SyncModes.Keys)
                {
                    object value = Vm.GetVariable(name);
                    if (value != null && !UdonNetworkTypes.CanSync(value.GetType()))
                        throw new UdonException($"'{name}' holds a {value.GetType().Name}, which Udon cannot sync");
                    other.Vm.SetVariable(name, value is System.Array array ? array.Clone() : value);
                }

                if (other.Vm.HasEvent("_onDeserialization"))
                    other.Run("_onDeserialization");
            }
        }

        private static void Transfer(string typeName, string expected, params string[] senderEvents)
        {
            System.Type type = Program.Cases.Behaviours.Single(t => t.Name == typeName);

            foreach (UdonOptimizationFlags level in CaseLibrary.Levels)
            {
                Player owner = new Player("Owner", type, level), other = new Player("Other", type, level);
                TestLog.Take();

                foreach (string eventName in senderEvents)
                {
                    owner.Run(eventName);
                    owner.SendTo(other);
                }

                other.Run("Print");
                string actual = string.Join(" | ", TestLog.Take());
                if (actual != expected)
                    throw new UdonException($"optimization {level}:\nexpected: {expected}\nreceived: {actual}");
            }
        }

        [HostTest] public static void Values() => Transfer("SyncedValues", "7 | hello | 1,2,3", "Change");
        [HostTest] public static void Struct() => Transfer("SyncedStruct", "Ann 30 (1.00, 2.00, 3.00)", "Change");
        [HostTest] public static void StructArray() => Transfer("SyncedStructArray", "2: Ann 1, Bob 2", "Change");
        [HostTest] public static void StructArrayShrinks() => Transfer("SyncedStructArray", "1: Cid 3", "Change", "Shrink");
        [HostTest] public static void OnChangeMethod() => Transfer("SyncedCallbackMethod", "changed to 4 | 4", "Change");
        [HostTest] public static void OnChangeProperty() => Transfer("SyncedCallbackProperty", "set 4 | 4", "Change");
        [HostTest] public static void UserOnDeserializationSeesStruct() => Transfer("SyncedHandler", "got Ann | Ann", "Change");
    }
}
