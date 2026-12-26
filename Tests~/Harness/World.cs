using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BetterUdon.Editor;
using BetterUdon.Testing;
using UnityEngine;
using VRC.Udon;

namespace BetterUdon.Tests
{
    /// <summary>Lets SendCustomEvent and friends work on a behaviour that runs as ordinary C#.</summary>
    internal sealed class NativeBackend : IBehaviourBackend
    {
        private const BindingFlags Flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        private readonly BetterUdonBehaviour _target;

        public NativeBackend(BetterUdonBehaviour target) { _target = target; }

        public bool HasEvent(string eventName) => FindEvent(eventName) != null;

        /// <summary>Like Unity, an exception ends the event and is logged as an error.</summary>
        public void RunEvent(string eventName)
        {
            try
            {
                object result = null;
                World.Unwrap(() => result = FindEvent(eventName).Invoke(_target, null));

                // 'IEnumerator Start()'
                if (result is System.Collections.IEnumerator coroutine)
                    _target.Begin(coroutine, eventName);
            }
            catch (Exception e) when (!(e is UdonException))
            {
                UnityEngine.Debug.LogError(e.GetType().Name + ": " + e.Message);
            }
        }

        public bool HasVariable(string symbolName) => World.FindField(_target.GetType(), symbolName) != null;
        public object GetVariable(string symbolName) => World.FindField(_target.GetType(), symbolName).GetValue(_target);
        public void SetVariable(string symbolName, object value) => World.FindField(_target.GetType(), symbolName).SetValue(_target, value);

        /// <summary>Unity also calls private events of a base class, which reflection on the derived class leaves out.</summary>
        private MethodInfo FindEvent(string name)
        {
            for (Type type = _target.GetType(); type != typeof(BetterUdonBehaviour); type = type.BaseType)
            {
                MethodInfo method = type.GetMethod(name, Flags | BindingFlags.DeclaredOnly, null, Type.EmptyTypes, null);
                if (method != null)
                    return method;
            }

            return null;
        }
    }

    /// <summary>
    /// Builds the objects a case needs, either as C# or as Udon, with the same names and the same shape.
    /// Serialized fields are filled in the way someone would drag references into the inspector.
    /// </summary>
    internal sealed class World
    {
        private readonly Func<Type, BetterUdonCompileResult> _programFor;
        private readonly Action<UdonBehaviour> _created;

        /// <summary>Every behaviour that was created, by the name of its object. Names are the same for every player.</summary>
        public readonly Dictionary<string, UdonBehaviour> Behaviours = new Dictionary<string, UdonBehaviour>();

        /// <summary>False when the test raises OnEnable itself, together with Start as UdonBehaviour does.</summary>
        public bool RunsOnEnable = true;

        /// <param name="programFor">Finds the compiled program of a type, or null to run plain C#.</param>
        /// <param name="created">Called for each behaviour before its first event.</param>
        public World(Func<Type, BetterUdonCompileResult> programFor, Action<UdonBehaviour> created = null)
        {
            _programFor = programFor;
            _created = created;
        }

        /// <summary>Creates a behaviour and returns its <see cref="UdonBehaviour"/>.</summary>
        public UdonBehaviour Create(Type type, string name = "Host") => CreateBehaviour(type, name, 0).GetComponent<UdonBehaviour>();

        private Component CreateBehaviour(Type type, string name, int depth)
        {
            GameObject owner = CreateObject(name);
            UdonBehaviour udon = new UdonBehaviour();
            owner.Add(udon);
            Behaviours[name] = udon;
            Component result = udon;

            if (_programFor == null)
            {
                BetterUdonBehaviour native = (BetterUdonBehaviour)Activator.CreateInstance(type);
                native.udonBehaviour = udon;
                udon.Backend = new NativeBackend(native);
                owner.Add(native);
                result = native;
            }
            else
            {
                BetterUdonCompileResult compiled = _programFor(type);
                if (!compiled.Success)
                    throw new UdonException("compile error: " + string.Join(" | ", compiled.Diagnostics));

                udon.Backend = new UdonVm(new UdonProgram(compiled.Assembly, compiled.HeapSize), compiled.HeapInitialValues, udon);
                _created?.Invoke(udon);
            }

            foreach (FieldInfo field in FieldsOf(type).Where(IsSerialized))
            {
                object value = CreateReference(field, name + "." + field.Name, depth);
                if (value != null && udon.Backend is UdonVm vm && vm.HasVariable(field.Name))
                    vm.InitializeVariable(field.Name, value);
                else if (value != null)
                    udon.SetProgramVariable(field.Name, value);
            }

            string enabled = _programFor == null ? "OnEnable" : "_onEnable";
            if (RunsOnEnable && udon.Backend.HasEvent(enabled))
                udon.Backend.RunEvent(enabled);

            return result;
        }

        private object CreateReference(FieldInfo field, string name, int depth)
        {
            // References are followed one step, which also stops types that refer to themselves.
            if (depth > 1)
                return null;

            Type[] use = field.GetCustomAttribute<UseAttribute>()?.Types;

            if (field.FieldType.IsArray && use != null)
            {
                Component[] elements = use.Select((t, i) => CreateBehaviour(t, name + i, depth + 1)).ToArray();
                Array array = Array.CreateInstance(_programFor == null ? field.FieldType.GetElementType() : typeof(Component), elements.Length);
                elements.CopyTo(array, 0);
                return array;
            }

            if (typeof(BetterUdonBehaviour).IsAssignableFrom(field.FieldType))
                return CreateBehaviour(use?.Single() ?? field.FieldType, name, depth + 1);

            if (field.FieldType == typeof(GameObject))
                return CreateObject(name);

            return field.FieldType == typeof(Transform) ? CreateObject(name).transform : null;
        }

        /// <summary>Every object has three children, so tests can walk a hierarchy.</summary>
        private static GameObject CreateObject(string name)
        {
            GameObject result = new GameObject(name);
            for (int i = 0; i < 3; i++)
                new GameObject(name + "/child" + i).transform.SetParent(result.transform);
            return result;
        }

        private static bool IsSerialized(FieldInfo field) =>
            field.DeclaringType != typeof(BetterUdonBehaviour) && (field.IsPublic || field.GetCustomAttribute<SerializeField>() != null);

        private static IEnumerable<FieldInfo> FieldsOf(Type type)
        {
            for (Type current = type; current != typeof(BetterUdonBehaviour) && current != null; current = current.BaseType)
            {
                foreach (FieldInfo field in current.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                    yield return field;
            }
        }

        public static FieldInfo FindField(Type type, string name) =>
            FieldsOf(type).FirstOrDefault(f => f.Name == name || f.Name == "<" + name + ">k__BackingField");

        public static void Unwrap(Action action)
        {
            try
            {
                action();
            }
            catch (TargetInvocationException e)
            {
                throw e.InnerException;
            }
        }
    }
}
