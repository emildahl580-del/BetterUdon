using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEditor;
using UnityEngine;

namespace BetterUdon.Editor
{
    /// <summary>
    /// Stops Unity from running the event methods of the C# components in editor play mode.
    ///
    /// The component stays on the object in play mode so its inspector keeps working, but the backing
    /// UdonBehaviour already runs the same events from the compiled program. Without this both copies run,
    /// each with its own state. A built world has no C# component, so only the program runs there.
    ///
    /// Harmony is part of the VRChat SDK and UdonSharp uses the same approach.
    /// </summary>
    [InitializeOnLoad]
    internal static class BetterUdonPlayModeEvents
    {
        private const string HarmonyId = "BetterUdon.Editor.PlayModeEvents";

        // Unity messages that run at play time. Editor-only messages (OnValidate, Reset, OnDrawGizmos)
        // are left alone.
        private static readonly HashSet<string> _eventNames = new HashSet<string>
        {
            "Awake", "Start", "OnEnable", "OnDisable", "OnDestroy",
            "Update", "LateUpdate", "FixedUpdate", "OnGUI",
            "OnTriggerEnter", "OnTriggerStay", "OnTriggerExit",
            "OnTriggerEnter2D", "OnTriggerStay2D", "OnTriggerExit2D",
            "OnCollisionEnter", "OnCollisionStay", "OnCollisionExit",
            "OnCollisionEnter2D", "OnCollisionStay2D", "OnCollisionExit2D",
            "OnControllerColliderHit", "OnJointBreak", "OnJointBreak2D",
            "OnAnimatorIK", "OnAnimatorMove", "OnAudioFilterRead",
            "OnMouseDown", "OnMouseDrag", "OnMouseEnter", "OnMouseExit", "OnMouseOver", "OnMouseUp",
            "OnMouseUpAsButton",
            "OnParticleCollision", "OnParticleSystemStopped", "OnParticleTrigger",
            "OnParticleUpdateJobScheduled",
            "OnBecameVisible", "OnBecameInvisible",
            "OnPreCull", "OnPreRender", "OnPostRender", "OnRenderImage", "OnRenderObject",
            "OnWillRenderObject",
            "OnTransformChildrenChanged", "OnTransformParentChanged",
        };

        static BetterUdonPlayModeEvents()
        {
            Harmony harmony = new Harmony(HarmonyId);
            HarmonyMethod prefix = new HarmonyMethod(
                typeof(BetterUdonPlayModeEvents).GetMethod(nameof(ShouldRunEvent), BindingFlags.Static | BindingFlags.NonPublic));

            foreach (Type type in TypeCache.GetTypesDerivedFrom<BetterUdonBehaviour>())
            {
                // An open generic method has no single body to patch.
                if (type.ContainsGenericParameters)
                    continue;

                foreach (MethodInfo method in type.GetMethods(BindingFlags.Instance | BindingFlags.Public |
                                                              BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                {
                    if (method.IsAbstract || method.ContainsGenericParameters ||
                        method.ReturnType != typeof(void) || !_eventNames.Contains(method.Name))
                        continue;

                    try
                    {
                        harmony.Patch(method, prefix);
                    }
                    catch (Exception e)
                    {
                        Debug.LogWarning($"[BetterUdon] '{type.Name}.{method.Name}' will also run as C# in play mode: {e.Message}");
                    }
                }
            }
        }

        /// <summary>
        /// Harmony prefix: returning false skips the C# method. A component without a backing
        /// UdonBehaviour has no program to run instead, so it is left alone.
        /// </summary>
        private static bool ShouldRunEvent(BetterUdonBehaviour __instance)
        {
            return !Application.isPlaying || __instance.udonBehaviour == null;
        }
    }
}
