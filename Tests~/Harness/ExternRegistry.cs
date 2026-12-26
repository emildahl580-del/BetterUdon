using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using UnityEngine;
using VRC.Udon.Common.Interfaces;
using Debug = UnityEngine.Debug;
using Object = UnityEngine.Object;
using Random = System.Random;

namespace BetterUdon.Tests
{
    /// <summary>A function that a Udon program can call with EXTERN.</summary>
    internal sealed class Extern
    {
        public string Signature;
        public Type[] Inputs;

        /// <summary>Inputs that the call writes back into: ref, out, and the receiver of a struct setter. Other struct
        /// methods get a copy, as in the real VM, where <c>v.Normalize()</c> changes nothing.</summary>
        public bool[] WritesBack;
        public bool[] IsOut;
        public bool HasOutput;
        public Func<object[], object> Body;

        public int InputCount => Inputs.Length;
    }

    /// <summary>
    /// Stand-in for the SDK's node registry. Names are built from reflection, independently of the
    /// compiler's own <c>UdonExternSignatures</c>, over a fixed list of types. It is not VRChat's real list:
    /// see "What a green run does not prove" in the README.
    /// </summary>
    internal static class ExternRegistry
    {
        private static readonly Type[] _numeric =
        {
            typeof(byte), typeof(sbyte), typeof(short), typeof(ushort), typeof(int), typeof(uint),
            typeof(long), typeof(ulong), typeof(float), typeof(double),
        };

        private static readonly Type[] _exposed = _numeric.Concat(new[]
        {
            typeof(object), typeof(bool), typeof(char), typeof(string), typeof(Type), typeof(Array),
            typeof(Convert), typeof(Math), typeof(decimal), typeof(StringSplitOptions), typeof(StringComparison), typeof(MidpointRounding),
            typeof(StringBuilder), typeof(Random), typeof(DateTime), typeof(DateTimeKind), typeof(DayOfWeek), typeof(TimeSpan), typeof(Guid),
            typeof(Stopwatch), typeof(BitConverter), typeof(CultureInfo), typeof(NumberStyles),
            typeof(Regex), typeof(RegexOptions), typeof(Match), typeof(MatchCollection), typeof(Group), typeof(GroupCollection), typeof(Capture),
            typeof(Object), typeof(Component), typeof(Behaviour), typeof(GameObject), typeof(Transform), typeof(Collider),
            typeof(Mesh), typeof(Debug), typeof(Mathf), typeof(Time), typeof(Vector2), typeof(Vector3), typeof(Vector4),
            typeof(Quaternion), typeof(Bounds), typeof(Plane), typeof(Color), typeof(Color32), typeof(IUdonEventReceiver), typeof(NetworkEventTarget),
            typeof(VRC.Udon.Common.Enums.EventTiming), typeof(TMPro.TextMeshPro),
            typeof(VRC.SDKBase.Networking), typeof(VRC.SDK3.UdonNetworkCalling.NetworkCalling), typeof(VRC.SDKBase.VRCPlayerApi), typeof(VRC.SDKBase.VRCUrl),
            typeof(VRC.Udon.Common.DeserializationResult), typeof(VRC.Udon.Common.SerializationResult),
            typeof(VRC.SDK3.Persistence.PlayerData), typeof(VRC.SDK3.Persistence.PlayerData.Info), typeof(VRC.SDK3.Persistence.PlayerData.State),
            typeof(VRC.SDK3.Data.DataToken), typeof(VRC.SDK3.Data.DataList), typeof(VRC.SDK3.Components.VRCObjectPool),
            typeof(VRC.SDK3.Components.VRCPickup), typeof(VRC.SDK3.Video.Components.Base.BaseVRCVideoPlayer), typeof(IEnumerable<string>),
        }).ToArray();

        /// <summary>Members that the stand-ins have but Udon does not, for tests of the resulting error.</summary>
        private static readonly HashSet<string> _notExposed = new HashSet<string> { "UnityEngineMesh.__GetVertices", "SystemMath.__Clamp", "UnityEngineGameObject.__ctor" };

        private static readonly Dictionary<string, Extern> _externs = new Dictionary<string, Extern>();
        private static readonly Dictionary<string, Type> _types = new Dictionary<string, Type>();

        public static IEnumerable<Extern> All => _externs.Values;
        public static bool TryGet(string signature, out Extern result) => _externs.TryGetValue(signature, out result);
        public static bool TryGetType(string udonName, out Type type) => _types.TryGetValue(udonName, out type);

        static ExternRegistry()
        {
            _types["VRCUdonUdonBehaviour"] = typeof(VRC.Udon.UdonBehaviour);

            foreach (Type type in _exposed)
            {
                _types[NameOf(type)] = type;
                AddMembers(type);

                bool isStatic = type.IsAbstract && type.IsSealed;
                // Udon has arrays of hardly any enum.
                if (!isStatic && (!type.IsEnum || type == typeof(System.Text.RegularExpressions.RegexOptions)))
                    AddArray(type);
            }

            foreach (Type type in _numeric)
                AddNumericOperators(type);

            AddOperator(typeof(bool), "op_UnaryNegation", 1, typeof(bool), a => !(bool)a[0]);
            AddOperator(typeof(bool), "op_LogicalAnd", 2, typeof(bool), a => (bool)a[0] & (bool)a[1]);
            AddOperator(typeof(bool), "op_LogicalOr", 2, typeof(bool), a => (bool)a[0] | (bool)a[1]);
            AddOperator(typeof(bool), "op_LogicalXor", 2, typeof(bool), a => (bool)a[0] ^ (bool)a[1]);

            foreach (Type type in new[] { typeof(bool), typeof(char), typeof(string) })
            {
                AddOperator(type, "op_Equality", 2, typeof(bool), a => Equals(a[0], a[1]));
                AddOperator(type, "op_Inequality", 2, typeof(bool), a => !Equals(a[0], a[1]));
            }

            // object == object compares references, so equal numbers in two boxes are different.
            AddOperator(typeof(object), "op_Equality", 2, typeof(bool), a => ReferenceEquals(a[0], a[1]));
            AddOperator(typeof(object), "op_Inequality", 2, typeof(bool), a => !ReferenceEquals(a[0], a[1]));
        }

        /// <summary>The name Udon gives a type: the full name without punctuation.</summary>
        private static string NameOf(Type type)
        {
            if (type.IsByRef)
                return NameOf(type.GetElementType()) + "Ref";
            if (type.IsArray)
                return NameOf(type.GetElementType()) + "Array";
            if (type.IsGenericParameter)
                return type.Name;
            if (type == typeof(IUdonEventReceiver) || type == typeof(VRC.Udon.UdonBehaviour))
                return "VRCUdonCommonInterfacesIUdonEventReceiver";
            if (type.IsGenericType)
                return Strip(type.GetGenericTypeDefinition().FullName.Split('`')[0]) + string.Concat(type.GetGenericArguments().Select(NameOf));

            return Strip(type.FullName);
        }

        private static string Strip(string name) => name.Replace(".", string.Empty).Replace("+", string.Empty);

        private static void AddMembers(Type type)
        {
            string typeName = NameOf(type);
            const BindingFlags flags = BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.FlattenHierarchy;

            foreach (MethodInfo method in type.GetMethods(flags))
            {
                ParameterInfo[] parameters = method.GetParameters();
                if (method.IsGenericMethod || _notExposed.Contains(typeName + ".__" + method.Name) || method.Name.StartsWith("op_Explicit") ||
                    parameters.Any(p => !IsUsable(p.ParameterType)) || !IsUsable(method.ReturnType))
                    continue;

                Add(typeName + ".__" + method.Name + ParameterNames(parameters) + "__" + NameOf(method.ReturnType),
                    method.IsStatic ? null : type, parameters, method.ReturnType != typeof(void), method.Invoke);
            }

            foreach (ConstructorInfo constructor in type.GetConstructors())
            {
                ParameterInfo[] parameters = constructor.GetParameters();
                if (type.IsAbstract || _notExposed.Contains(typeName + ".__ctor") || parameters.Any(p => !IsUsable(p.ParameterType)))
                    continue;

                string names = parameters.Length == 0 ? "__" : ParameterNames(parameters);
                Add(typeName + ".__ctor" + names + "__" + typeName, null, parameters, true, (_, a) => Activator.CreateInstance(type, a));
            }

            foreach (FieldInfo field in type.GetFields(flags))
            {
                // Object.name and friends are properties; only public data such as Vector3.x or VRCObjectPool.Pool lands here.
                if (field.IsLiteral || !type.IsValueType && !field.IsStatic && type.Assembly.GetName().Name != "VRCSDK3")
                    continue;

                Type receiver = field.IsStatic ? null : type;
                string fieldType = NameOf(field.FieldType);
                Add(typeName + ".__get_" + field.Name + "__" + fieldType, receiver, new Type[0], true, (o, a) => field.GetValue(o));

                if (!field.IsInitOnly)
                {
                    Add(typeName + ".__set_" + field.Name + "__" + fieldType, receiver, new[] { field.FieldType }, false,
                        (o, a) => { field.SetValue(o, a[0]); return null; });
                }
            }
        }

        private static bool IsUsable(Type type) => !type.IsPointer && !type.IsByRefLike && !(type.HasElementType && !IsUsable(type.GetElementType()));

        private static string ParameterNames(ParameterInfo[] parameters) =>
            parameters.Length == 0 ? string.Empty : "__" + string.Join("_", parameters.Select(p => NameOf(p.ParameterType)));

        private static void AddArray(Type element)
        {
            Type array = element.MakeArrayType();
            string arrayName = NameOf(array), elementName = NameOf(element);
            _types[arrayName] = array;

            Add(arrayName + ".__ctor__SystemInt32__" + arrayName, null, new[] { typeof(int) }, true, (_, a) => Array.CreateInstance(element, (int)a[0]));
            Add(arrayName + ".__get_Length__SystemInt32", array, new Type[0], true, (o, _) => ((Array)o).Length);
            Add(arrayName + ".__Get__SystemInt32__" + elementName, array, new[] { typeof(int) }, true, (o, a) => ((Array)o).GetValue((int)a[0]));
            Add(arrayName + ".__Set__SystemInt32_" + elementName + "__SystemVoid", array, new[] { typeof(int), element }, false,
                (o, a) => { ((Array)o).SetValue(a[1], (int)a[0]); return null; });
        }

        private static void AddNumericOperators(Type type)
        {
            AddOperator(type, "op_Equality", 2, typeof(bool), a => (dynamic)a[0] == (dynamic)a[1]);
            AddOperator(type, "op_Inequality", 2, typeof(bool), a => (dynamic)a[0] != (dynamic)a[1]);
            AddOperator(type, "op_LessThan", 2, typeof(bool), a => (dynamic)a[0] < (dynamic)a[1]);
            AddOperator(type, "op_LessThanOrEqual", 2, typeof(bool), a => (dynamic)a[0] <= (dynamic)a[1]);
            AddOperator(type, "op_GreaterThan", 2, typeof(bool), a => (dynamic)a[0] > (dynamic)a[1]);
            AddOperator(type, "op_GreaterThanOrEqual", 2, typeof(bool), a => (dynamic)a[0] >= (dynamic)a[1]);

            // C# calculates with small numbers as int, and Udon has no operators that return them.
            if (type == typeof(byte) || type == typeof(sbyte) || type == typeof(short) || type == typeof(ushort) || type == typeof(char))
                return;

            AddOperator(type, "op_Addition", 2, type, a => Narrow((dynamic)a[0] + (dynamic)a[1], type));
            AddOperator(type, "op_Subtraction", 2, type, a => Narrow((dynamic)a[0] - (dynamic)a[1], type));
            AddOperator(type, "op_Multiplication", 2, type, a => Narrow((dynamic)a[0] * (dynamic)a[1], type));
            AddOperator(type, "op_Division", 2, type, a => Narrow((dynamic)a[0] / (dynamic)a[1], type));

            if (type == typeof(int) || type == typeof(float) || type == typeof(double))
                AddOperator(type, "op_Remainder", 2, type, a => Narrow((dynamic)a[0] % (dynamic)a[1], type));

            if (type != typeof(uint) && type != typeof(ulong))
                AddOperator(type, "op_UnaryMinus", 1, type, a => Narrow(-(dynamic)a[0], type));

            if (type == typeof(float) || type == typeof(double))
                return;

            AddOperator(type, "op_LogicalAnd", 2, type, a => Narrow((dynamic)a[0] & (dynamic)a[1], type));
            AddOperator(type, "op_LogicalOr", 2, type, a => Narrow((dynamic)a[0] | (dynamic)a[1], type));
            AddOperator(type, "op_LogicalXor", 2, type, a => Narrow((dynamic)a[0] ^ (dynamic)a[1], type));

            // The shift count is an int whatever is being shifted.
            string name = NameOf(type);
            Add($"{name}.__op_LeftShift__{name}_SystemInt32__{name}", null, new[] { type, typeof(int) }, true,
                (_, a) => Narrow((dynamic)a[0] << (int)a[1], type));
            Add($"{name}.__op_RightShift__{name}_SystemInt32__{name}", null, new[] { type, typeof(int) }, true,
                (_, a) => Narrow((dynamic)a[0] >> (int)a[1], type));
        }

        /// <summary>Wraps the result the way unchecked C# arithmetic does.</summary>
        private static object Narrow(dynamic value, Type type)
        {
            unchecked
            {
                if (type == typeof(byte)) return (byte)value;
                if (type == typeof(sbyte)) return (sbyte)value;
                if (type == typeof(short)) return (short)value;
                if (type == typeof(ushort)) return (ushort)value;
                return value;
            }
        }

        private static void AddOperator(Type type, string name, int operands, Type result, Func<object[], object> body)
        {
            string typeName = NameOf(type);
            string operandNames = string.Join("_", Enumerable.Repeat(typeName, operands));
            Add($"{typeName}.__{name}__{operandNames}__{NameOf(result)}", null, Enumerable.Repeat(type, operands).ToArray(), true, (_, a) => body(a));
        }

        private static void Add(string signature, Type receiver, ParameterInfo[] parameters, bool hasOutput, Func<object, object[], object> body)
        {
            Add(signature, receiver, parameters.Select(p => p.ParameterType.IsByRef ? p.ParameterType.GetElementType() : p.ParameterType).ToArray(),
                hasOutput, body, parameters.Select(p => p.ParameterType.IsByRef).ToArray(), parameters.Select(p => p.IsOut).ToArray());
        }

        private static void Add(string signature, Type receiver, Type[] parameters, bool hasOutput, Func<object, object[], object> body,
            bool[] byRef = null, bool[] isOut = null)
        {
            byRef = byRef ?? new bool[parameters.Length];
            isOut = isOut ?? new bool[parameters.Length];
            bool hasReceiver = receiver != null;

            _externs[signature] = new Extern
            {
                Signature = signature,
                Inputs = hasReceiver ? parameters.Prepend(receiver).ToArray() : parameters,
                WritesBack = hasReceiver ? byRef.Prepend(receiver.IsValueType && signature.Contains(".__set_")).ToArray() : byRef,
                IsOut = hasReceiver ? isOut.Prepend(false).ToArray() : isOut,
                HasOutput = hasOutput,
                Body = inputs =>
                {
                    if (!hasReceiver)
                        return body(null, inputs);

                    object[] arguments = inputs.Skip(1).ToArray();
                    object result = body(inputs[0], arguments);
                    arguments.CopyTo(inputs, 1); // ref and out values
                    return result;
                },
            };
        }

        /// <summary>A separate box, so that changing one heap value never changes another.</summary>
        public static object Unshare(object value) => RuntimeHelpers.GetObjectValue(value);
    }
}
