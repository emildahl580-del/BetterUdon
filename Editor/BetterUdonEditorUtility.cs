using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;
using VRC.Udon;
using VRC.Udon.Common;
using VRC.Udon.Common.Interfaces;

namespace BetterUdon.Editor
{
    internal static class BetterUdonEditorUtility
    {
        public const string ProgramAssetFolder = "Assets/BetterUdonPrograms";

        private static readonly FieldInfo _serializedProgramAssetField =
            typeof(UdonBehaviour).GetField("serializedProgramAsset", BindingFlags.NonPublic | BindingFlags.Instance);

        public static string GetProgramAssetPath(Type behaviourType)
        {
            return $"{ProgramAssetFolder}/{behaviourType.Name}.asset";
        }

        public static BetterUdonProgramAsset GetProgramAsset(Type behaviourType, bool createIfMissing = true)
        {
            string path = GetProgramAssetPath(behaviourType);
            BetterUdonProgramAsset asset = AssetDatabase.LoadAssetAtPath<BetterUdonProgramAsset>(path);

            // Another namespace can have a behaviour with the same name, which needs a program of its own.
            Type owner = asset != null && asset.sourceScript != null ? asset.sourceScript.GetClass() : null;

            if (owner != null && owner != behaviourType && owner.Name == behaviourType.Name)
            {
                path = $"{ProgramAssetFolder}/{behaviourType.FullName}.asset";
                asset = AssetDatabase.LoadAssetAtPath<BetterUdonProgramAsset>(path);
            }

            if (asset != null || !createIfMissing)
                return asset;

            if (!AssetDatabase.IsValidFolder(ProgramAssetFolder))
            {
                if (!AssetDatabase.IsValidFolder("Assets"))
                    return null;

                AssetDatabase.CreateFolder("Assets", "BetterUdonPrograms");
            }

            asset = ScriptableObject.CreateInstance<BetterUdonProgramAsset>();
            asset.name = behaviourType.Name;
            AssetDatabase.CreateAsset(asset, path);
            AssetDatabase.SaveAssets();
            return asset;
        }

        public static MonoScript FindScriptForType(Type behaviourType)
        {
            foreach (string guid in AssetDatabase.FindAssets($"t:MonoScript {behaviourType.Name}"))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                MonoScript script = AssetDatabase.LoadAssetAtPath<MonoScript>(path);

                if (script != null && script.GetClass() == behaviourType)
                    return script;
            }

            return null;
        }

        /// <summary>
        /// Ensures the behaviour has a backing UdonBehaviour with an up to date program asset.
        /// </summary>
        public static UdonBehaviour SetupBackingBehaviour(BetterUdonBehaviour behaviour, bool recompile = true)
        {
            if (behaviour == null)
                return null;

            Type behaviourType = behaviour.GetType();
            BetterUdonProgramAsset programAsset = GetProgramAsset(behaviourType);

            UdonBehaviour udonBehaviour = behaviour.udonBehaviour;

            // A GameObject can host several BetterUdon behaviours, so the backing belongs to this
            // proxy's program, not "the UdonBehaviour on this object".
            if (udonBehaviour == null || (programAsset != null && udonBehaviour.programSource != programAsset))
            {
                udonBehaviour = programAsset != null
                    ? FindBackingBehaviour(behaviour, programAsset)
                    : null;
            }

            if (udonBehaviour == null)
            {
                // Nothing to attach to yet (the program asset could not be created). Reuse whatever
                // this proxy already had instead of adding a component on every pass.
                udonBehaviour = behaviour.udonBehaviour;

                if (udonBehaviour == null)
                {
                    udonBehaviour = behaviour.gameObject.AddComponent<UdonBehaviour>();
                    udonBehaviour.hideFlags = HideFlags.HideInInspector;
                }
            }

            if (!ReferenceEquals(behaviour.udonBehaviour, udonBehaviour))
            {
                behaviour.udonBehaviour = udonBehaviour;
                EditorUtility.SetDirty(behaviour);
            }

            if (programAsset == null)
                return udonBehaviour;

            if (programAsset.sourceScript == null)
                programAsset.SetSource(FindScriptForType(behaviourType), behaviourType.Name);

            if (recompile && programAsset.sourceScript != null)
                programAsset.RefreshProgram();

            if (udonBehaviour.programSource != programAsset)
            {
                udonBehaviour.programSource = programAsset;
                EditorUtility.SetDirty(udonBehaviour);
            }

            if (_serializedProgramAssetField != null && programAsset.SerializedProgramAsset != null &&
                !ReferenceEquals(_serializedProgramAssetField.GetValue(udonBehaviour), programAsset.SerializedProgramAsset))
            {
                _serializedProgramAssetField.SetValue(udonBehaviour, programAsset.SerializedProgramAsset);
                EditorUtility.SetDirty(udonBehaviour);
            }

            ApplySyncMode(udonBehaviour, programAsset);

            if (udonBehaviour.enabled != behaviour.enabled)
                udonBehaviour.enabled = behaviour.enabled;

            return udonBehaviour;
        }

        /// <summary>
        /// Finds the backing UdonBehaviour for a proxy: the one whose program is this proxy's asset.
        /// </summary>
        private static UdonBehaviour FindBackingBehaviour(BetterUdonBehaviour behaviour, BetterUdonProgramAsset programAsset)
        {
            BetterUdonBehaviour[] proxies = behaviour.GetComponents<BetterUdonBehaviour>();

            foreach (UdonBehaviour candidate in behaviour.GetComponents<UdonBehaviour>())
            {
                if (candidate == null || !ReferenceEquals(candidate.programSource, programAsset))
                    continue;

                // Two proxies of the same type share a program asset, so a backing already claimed by
                // another proxy on this object is not ours.
                bool claimed = false;

                foreach (BetterUdonBehaviour other in proxies)
                {
                    if (other == null || ReferenceEquals(other, behaviour))
                        continue;

                    if (ReferenceEquals(other.udonBehaviour, candidate))
                    {
                        claimed = true;
                        break;
                    }
                }

                if (!claimed)
                    return candidate;
            }

            return null;
        }

        private static readonly HashSet<int> _reportedSyncConflicts = new HashSet<int>();

        /// <summary>
        /// Selects the synchronisation mode the program needs. A program with synced variables uses
        /// manual sync, so values are sent by <c>RequestSerialization()</c>; interpolation can only be
        /// done by continuous sync. Setting the mode changes every synced behaviour on the GameObject.
        /// </summary>
        private static void ApplySyncMode(UdonBehaviour udonBehaviour, BetterUdonProgramAsset programAsset)
        {
            bool objectSync = udonBehaviour.GetComponent<VRC.SDK3.Components.VRCObjectSync>() != null;
            SyncNeed need = GetSyncNeed(udonBehaviour, programAsset, objectSync);

            List<(SyncNeed, VRC.SDKBase.Networking.SyncType)> others = udonBehaviour.GetComponents<UdonBehaviour>()
                .Where(other => other != null && other != udonBehaviour)
                .Select(other => (other.programSource is BetterUdonProgramAsset asset ? GetSyncNeed(other, asset, objectSync) : SyncNeed.Any, other.SyncMethod))
                .ToList();

            VRC.SDKBase.Networking.SyncType desired =
                BetterUdonSyncModes.Choose(need, udonBehaviour.SyncMethod, others, out bool conflict);

            if (conflict)
            {
                if (_reportedSyncConflicts.Add(udonBehaviour.gameObject.GetInstanceID()))
                    Debug.LogWarning($"[BetterUdon] '{udonBehaviour.gameObject.name}' has behaviours that need manual sync and others that need " +
                                     "continuous sync. VRChat has one mode per GameObject: put them on different objects.", udonBehaviour.gameObject);

                // Changing it would only take the mode away from the other one.
                return;
            }

            if (objectSync && need == SyncNeed.Manual && _reportedSyncConflicts.Add(udonBehaviour.gameObject.GetInstanceID()))
                Debug.LogWarning($"[BetterUdon] '{programAsset.name}' on '{udonBehaviour.gameObject.name}' needs manual sync, which VRChat does not " +
                                 "allow next to VRCObjectSync. Put it on another object.", udonBehaviour.gameObject);

            if (udonBehaviour.SyncMethod == desired)
                return;

            udonBehaviour.SyncMethod = desired;

            // The setter changes the other behaviours on the object too.
            foreach (UdonBehaviour changed in udonBehaviour.GetComponents<UdonBehaviour>())
                MarkChanged(changed);
        }

        /// <summary>Unity only saves a change to an instance of a prefab after it was told to look for it.</summary>
        private static void MarkChanged(UnityEngine.Object changed)
        {
            EditorUtility.SetDirty(changed);

            if (PrefabUtility.IsPartOfPrefabInstance(changed))
                PrefabUtility.RecordPrefabInstancePropertyModifications(changed);
        }

        private static SyncNeed GetSyncNeed(UdonBehaviour behaviour, BetterUdonProgramAsset asset, bool objectSync)
        {
            SyncNeed need = BetterUdonSyncModes.GetNeed(asset.SyncModeOverride, asset.HasSyncedVariables, asset.SyncNeedsContinuous);
            return objectSync ? BetterUdonSyncModes.WithObjectSync(need, behaviour.SyncMethod, asset.SyncModeOverride, asset.SyncNeedsManual) : need;
        }

        private static readonly Dictionary<string, FieldInfo[]> _fieldCache = new Dictionary<string, FieldInfo[]>();

        public static IEnumerable<FieldInfo> GetUserFields(Type behaviourType)
        {
            if (_fieldCache.TryGetValue(behaviourType.AssemblyQualifiedName ?? behaviourType.Name, out FieldInfo[] cached))
                return cached;

            List<FieldInfo> fields = new List<FieldInfo>();

            foreach (FieldInfo field in behaviourType.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            {
                if (field.IsInitOnly || field.IsLiteral)
                    continue;

                if (!field.IsPublic && !field.IsDefined(typeof(SerializeField), true))
                    continue;

                fields.Add(field);
            }

            Type baseType = behaviourType.BaseType;
            if (baseType != null && baseType != typeof(BetterUdonBehaviour) && baseType != typeof(MonoBehaviour))
            {
                // Inherited user fields (a behaviour deriving from another behaviour) are handled by the
                // base type's own enumeration.
                fields.AddRange(GetUserFields(baseType));
            }

            FieldInfo[] result = fields.ToArray();
            _fieldCache[behaviourType.AssemblyQualifiedName ?? behaviourType.Name] = result;
            return result;
        }

        /// <summary>
        /// Copies the C# field values into the Udon public variable table so the program sees them.
        /// </summary>
        public static void SyncFieldsToUdon(BetterUdonBehaviour behaviour)
        {
            UdonBehaviour udonBehaviour = behaviour.udonBehaviour;
            if (udonBehaviour == null)
                return;

            BetterUdonProgramAsset programAsset = udonBehaviour.programSource as BetterUdonProgramAsset;

            // Without a stored program there are no symbols to write into, and the UdonBehaviour will
            // refuse to run anyway.
            if (programAsset == null || programAsset.GetProgram() == null)
                return;

            HashSet<string> structTypeNames = programAsset?.GetStructTypeNames() ?? new HashSet<string>();

            bool changed = false;

            foreach (FieldInfo field in GetUserFields(behaviour.GetType()))
            {
                if (field.IsDefined(typeof(BetterUdonNoExportAttribute), true))
                    continue;

                try
                {
                    object value = field.GetValue(behaviour);
                    object heapValue = ToHeapValue(value, field.FieldType, structTypeNames);

                    // Only exported symbols become public variables; everything else keeps the value
                    // baked into the program's heap.
                    Type declaredType = programAsset?.GetExportedSymbolType(field.Name);

                    if (declaredType == null)
                    {
                        // Drop stale entries left behind by an earlier compile.
                        if (udonBehaviour.publicVariables.TryGetVariableType(field.Name, out _))
                        {
                            udonBehaviour.publicVariables.RemoveVariable(field.Name);
                            changed = true;
                        }

                        continue;
                    }

                    // Null would replace the empty value in the program, and VRChat does not send the
                    // behaviour at all while a synced variable is null.
                    if (heapValue == null && field.IsDefined(typeof(BetterUdonSyncedAttribute), true))
                    {
                        if (udonBehaviour.publicVariables.TryGetVariableType(field.Name, out _))
                        {
                            udonBehaviour.publicVariables.RemoveVariable(field.Name);
                            changed = true;
                        }

                        continue;
                    }

                    if (SetPublicVariable(udonBehaviour, field.Name, heapValue, declaredType))
                        changed = true;
                }
                catch (Exception e)
                {
                    Debug.LogWarning($"[BetterUdon] Failed to sync field '{field.Name}': {e.Message}");
                }
            }

            if (changed)
            {
                MarkChanged(udonBehaviour);
                if (!Application.isPlaying)
                    UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(behaviour.gameObject.scene);
            }
        }

        private static bool SetPublicVariable(UdonBehaviour udonBehaviour, string name, object value, Type declaredType)
        {
            IUdonVariableTable publicVariables = udonBehaviour.publicVariables;
            if (publicVariables == null)
                return false;

            // Udon cannot resolve a null GameObject/Component reference in the public variable table, so
            // such variables are removed and fall back to the heap default instead.
            if (value == null && declaredType != null && typeof(UnityEngine.Object).IsAssignableFrom(declaredType))
            {
                if (!publicVariables.TryGetVariableType(name, out _))
                    return false;

                publicVariables.RemoveVariable(name);
                return true;
            }

            bool hasVariable = publicVariables.TryGetVariableType(name, out Type variableType);
            bool typeMatches = hasVariable && (value == null || variableType.IsInstanceOfType(value));

            if (typeMatches)
            {
                publicVariables.TryGetVariableValue(name, out object existing);

                if (Equals(existing, value))
                    return false;

                publicVariables.TrySetVariableValue(name, value);
                return true;
            }

            // The stored variable has the wrong type (for example after a struct layout change), so
            // recreate it with a type that can hold the new value.
            Type newType = declaredType != null && (value == null || declaredType.IsInstanceOfType(value))
                ? declaredType
                : UdonTypeSystem.GetHeapType(value) ?? typeof(object);

            IUdonVariable variable;
            try
            {
                variable = (IUdonVariable)Activator.CreateInstance(typeof(UdonVariable<>).MakeGenericType(newType), name, value);
            }
            catch
            {
                variable = (IUdonVariable)Activator.CreateInstance(typeof(UdonVariable<object>), name, value);
            }

            publicVariables.RemoveVariable(name);

            if (!publicVariables.TryAddVariable(variable))
                return false;

            return true;
        }

        /// <summary>
        /// Converts a C# value into the representation used on the Udon heap. User structs become
        /// <c>object[]</c>s of their fields.
        /// </summary>
        public static object ToHeapValue(object value, Type type, HashSet<string> structTypeNames)
        {
            if (type == null)
                return value;

            // A reference to another BetterUdon behaviour is stored as its backing UdonBehaviour: the
            // C# component is removed from a built world, the UdonBehaviour is what survives and owns
            // the variables.
            if (value is BetterUdonBehaviour behaviourReference)
                return behaviourReference.udonBehaviour;

            // User enums live on the heap as their underlying integer.
            if (type.IsEnum && UdonTypeSystem.IsUserEnum(type))
            {
                if (value == null)
                    return null;

                return Convert.ChangeType(value, Enum.GetUnderlyingType(type));
            }

            if (IsStructType(type, structTypeNames))
            {
                if (value == null)
                    return null;

                FieldInfo[] fields = GetStructFields(type);
                object[] result = new object[fields.Length];

                for (int i = 0; i < fields.Length; i++)
                    result[i] = ToHeapValue(fields[i].GetValue(value), fields[i].FieldType, structTypeNames);

                return result;
            }

            // Unity can serialize an object inside a struct, but programs create their own.
            if (UdonTypeSystem.IsUserClass(type))
                return null;

            if (type.IsArray && type.GetArrayRank() == 1)
            {
                Type elementType = type.GetElementType();

                if (elementType == null)
                    return value;

                Array source = value as Array;
                if (source == null)
                    return null;

                bool elementIsStruct = IsStructType(elementType, structTypeNames);
                bool elementIsUnityObject = typeof(UnityEngine.Object).IsAssignableFrom(elementType);

                // Struct elements, Unity object references and most enums use the object[] storage form.
                if (!elementIsStruct && !elementIsUnityObject && !UdonTypeSystem.IsUserClass(elementType) &&
                    !UdonTypeSystem.HasNoArrayType(elementType))
                    return value;

                object[] arrayResult = new object[source.Length];
                for (int i = 0; i < source.Length; i++)
                    arrayResult[i] = ToHeapValue(source.GetValue(i), elementType, structTypeNames);

                return arrayResult;
            }

            return value;
        }

        private static bool IsStructType(Type type, HashSet<string> structTypeNames)
        {
            if (structTypeNames != null && structTypeNames.Count > 0)
                return structTypeNames.Contains(type.AssemblyQualifiedName);

            return UdonTypeSystem.IsUserStruct(type);
        }

        public static FieldInfo[] GetStructFields(Type structType)
        {
            return structType
                .GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                .Where(f => !f.IsStatic && !f.IsLiteral)
                .ToArray();
        }

        public static void CompileAll()
        {
            foreach (string guid in AssetDatabase.FindAssets("t:BetterUdonProgramAsset"))
            {
                BetterUdonProgramAsset asset = AssetDatabase.LoadAssetAtPath<BetterUdonProgramAsset>(AssetDatabase.GUIDToAssetPath(guid));
                asset?.RefreshProgram();
            }

            AssetDatabase.SaveAssets();
        }

        /// <summary>
        /// Logs every program that did not compile, with a link to its asset. Udon keeps running the last version
        /// that did compile, so without a message an error looks like a change that has no effect.
        /// </summary>
        public static int ReportErrors()
        {
            int count = 0;

            foreach (string guid in AssetDatabase.FindAssets("t:BetterUdonProgramAsset"))
            {
                BetterUdonProgramAsset asset = AssetDatabase.LoadAssetAtPath<BetterUdonProgramAsset>(AssetDatabase.GUIDToAssetPath(guid));

                // An asset whose script was deleted is only a leftover.
                if (asset == null || asset.sourceScript == null || string.IsNullOrEmpty(asset.AssemblyError))
                    continue;

                count++;
                Debug.LogError($"[BetterUdon] '{asset.name}' does not compile. Its last working program, if there is one, " +
                               $"stays in use.\n{asset.AssemblyError}", asset);
            }

            return count;
        }

        /// <summary>
        /// Runs the setup + sync pass over every BetterUdonBehaviour in the loaded scenes.
        /// </summary>
        public static void SyncAll(bool recompile)
        {
            BetterUdonBehaviour[] behaviours = Resources.FindObjectsOfTypeAll<BetterUdonBehaviour>();

            foreach (BetterUdonBehaviour behaviour in behaviours)
            {
                if (behaviour == null || EditorUtility.IsPersistent(behaviour) || !behaviour.gameObject.scene.IsValid())
                    continue;

                SetupBackingBehaviour(behaviour, recompile);
                SyncFieldsToUdon(behaviour);
            }
        }
    }
}
