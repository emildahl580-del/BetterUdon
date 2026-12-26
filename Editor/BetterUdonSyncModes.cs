using System.Collections.Generic;
using System.Linq;
using SyncType = VRC.SDKBase.Networking.SyncType;

namespace BetterUdon.Editor
{
    /// <summary>What a program needs from the sync mode of its GameObject.</summary>
    internal enum SyncNeed
    {
        /// <summary>No synced variables and no attribute: any mode will do, also None.</summary>
        Any,

        /// <summary>[BetterUdonBehaviourSyncMode(None)]</summary>
        None,

        /// <summary>[BetterUdonBehaviourSyncMode(NoVariableSync)]: any mode that carries network events.</summary>
        Events,
        Continuous,
        Manual
    }

    /// <summary>
    /// Chooses sync modes. All behaviours of a GameObject that sync have to use the same one, so a behaviour
    /// without synced variables follows the others instead of choosing.
    /// </summary>
    internal static class BetterUdonSyncModes
    {
        public static SyncNeed GetNeed(int syncModeOverride, bool hasSyncedVariables, bool needsContinuous)
        {
            switch (syncModeOverride)
            {
                case 1: return SyncNeed.None;
                case 2: return SyncNeed.Events;
                case 3: return SyncNeed.Continuous;
                case 4: return SyncNeed.Manual;
                default: return !hasSyncedVariables ? SyncNeed.Any : needsContinuous ? SyncNeed.Continuous : SyncNeed.Manual;
            }
        }

        /// <summary>
        /// VRChat refuses to build a world with VRCObjectSync next to manual sync, so continuous sync is used there,
        /// unless the attribute or the variables ask for manual sync.
        /// </summary>
        /// <param name="needsManual">True with synced arrays or structs, which continuous sync cannot send.</param>
        public static SyncNeed WithObjectSync(SyncNeed need, SyncType current, int syncModeOverride, bool needsManual)
        {
            switch (need)
            {
                case SyncNeed.Any: return current == SyncType.None ? need : SyncNeed.Continuous;
                case SyncNeed.Events: return SyncNeed.Continuous;
                case SyncNeed.Manual: return syncModeOverride == 4 || needsManual ? need : SyncNeed.Continuous;
                default: return need;
            }
        }

        /// <param name="need">What the behaviour needs.</param>
        /// <param name="current">The mode that it has now.</param>
        /// <param name="others">The other behaviours on the GameObject. Those of other tools count as Any.</param>
        /// <param name="conflict">True when another behaviour needs a different mode, so that one of them cannot sync.</param>
        public static SyncType Choose(SyncNeed need, SyncType current, IReadOnlyList<(SyncNeed Need, SyncType Mode)> others, out bool conflict)
        {
            conflict = false;

            if (need == SyncNeed.None || need == SyncNeed.Any && current == SyncType.None)
                return SyncType.None;

            if (need == SyncNeed.Continuous || need == SyncNeed.Manual)
            {
                conflict = others.Any(o => o.Need == (need == SyncNeed.Manual ? SyncNeed.Continuous : SyncNeed.Manual));
                return need == SyncNeed.Manual ? SyncType.Manual : SyncType.Continuous;
            }

            if (others.Any(o => o.Need == SyncNeed.Manual))
                return SyncType.Manual;
            if (others.Any(o => o.Need == SyncNeed.Continuous))
                return SyncType.Continuous;

            // Nobody on the object syncs a variable, except perhaps a behaviour of another tool.
            foreach ((SyncNeed _, SyncType mode) in others.Where(o => o.Need == SyncNeed.Any))
            {
                if (mode == SyncType.Manual || mode == SyncType.Continuous)
                    return mode;
            }

            return current == SyncType.Manual ? SyncType.Manual : SyncType.Continuous;
        }
    }
}
