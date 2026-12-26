using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace BetterUdon.Editor
{
    /// <summary>
    /// Methods that change a Unity struct in place, such as <c>v.Normalize()</c>. Udon passes the struct to
    /// the extern as a copy and drops the change, so the new value is computed and assigned instead.
    /// </summary>
    internal sealed partial class BehaviourCodeGenerator
    {
        private const string Vector3Name = "UnityEngineVector3";

        /// <summary>Methods whose result a property of the same type has.</summary>
        private static readonly Dictionary<string, string> _structChangeProperties = new Dictionary<string, string>
        {
            ["Normalize"] = "normalized",
            ["Flip"] = "flipped",
        };

        /// <summary>Methods whose result a static method returns that takes only the arguments.</summary>
        private static readonly Dictionary<string, string> _structChangeFactories = new Dictionary<string, string>
        {
            ["SetTRS"] = "TRS",
            ["SetFromToRotation"] = "FromToRotation",
            ["SetLookRotation"] = "LookRotation",
        };

        /// <summary>Methods that assign what a constructor with the same parameters creates.</summary>
        private static readonly HashSet<string> _structChangeConstructors = new HashSet<string>
        {
            "Set", "SetNormalAndPosition", "Set3Points",
        };

        private static readonly HashSet<string> _otherStructChanges = new HashSet<string>
        {
            "Scale", "Translate", "Clamp", "Encapsulate", "Expand", "SetMinMax", "SetColumn", "SetRow", "ClampToBounds",
        };

        private static readonly HashSet<string> _changeableStructs = new HashSet<string>
        {
            "UnityEngine.Vector2", "UnityEngine.Vector3", "UnityEngine.Vector4", "UnityEngine.Vector2Int",
            "UnityEngine.Vector3Int", "UnityEngine.Quaternion", "UnityEngine.Matrix4x4", "UnityEngine.Plane",
            "UnityEngine.Bounds", "UnityEngine.BoundsInt", "UnityEngine.Rect", "UnityEngine.RectInt",
        };

        private static bool ChangesUnityStruct(IMethodSymbol method)
        {
            return !method.IsStatic && method.ReturnsVoid && method.ContainingType?.IsValueType == true &&
                   _changeableStructs.Contains(GetFullName(method.ContainingType)) &&
                   (_structChangeProperties.ContainsKey(method.Name) || _structChangeFactories.ContainsKey(method.Name) ||
                    _structChangeConstructors.Contains(method.Name) || _otherStructChanges.Contains(method.Name));
        }

        private void EmitUnityStructChange(IMethodSymbol method, Slot receiver, LValue container, List<Slot> arguments,
            InvocationExpressionSyntax invocation)
        {
            Slot[] converted = arguments.Take(method.Parameters.Length)
                .Select((argument, i) => ConvertTo(argument, method.Parameters[i].Type)).ToArray();

            // The arguments may have changed the struct, so it is read after them.
            Slot current = container?.Get(false) ?? receiver;
            Slot changed = EmitChangedUnityStruct(method, current, converted);

            if (changed == null)
            {
                AddError($"'{method.ContainingType.Name}.{method.Name}' has no effect in Udon, which changes only a copy. " +
                         "Create the new value and assign it instead.", invocation);
                return;
            }

            if (container != null)
                container.Set(changed);
            else if (!receiver.IsConstant && !IsReadOnlyField(invocation))
                Copy(changed, receiver);
        }

        /// <summary>C# calls the method on a copy of a readonly field.</summary>
        private bool IsReadOnlyField(InvocationExpressionSyntax invocation)
        {
            return invocation.Expression is MemberAccessExpressionSyntax access &&
                   GetSymbolInfo(Unwrap(access.Expression)).Symbol is IFieldSymbol { IsReadOnly: true };
        }

        private Slot EmitChangedUnityStruct(IMethodSymbol method, Slot current, Slot[] arguments)
        {
            ITypeSymbol type = method.ContainingType;
            string typeName = UdonExternSignatures.GetContainingTypeName(type);
            string[] parameters = method.Parameters.Select(p => UdonTypeSystem.GetUdonTypeName(p.Type)).ToArray();

            if (_structChangeProperties.TryGetValue(method.Name, out string property))
                return EmitUnityCall($"{typeName}.__get_{property}__{typeName}", type, current);

            if (_structChangeFactories.TryGetValue(method.Name, out string factory))
                return EmitUnityCall($"{typeName}.__{factory}__{string.Join("_", parameters)}__{typeName}", type, arguments);

            if (_structChangeConstructors.Contains(method.Name))
                return EmitUnityCall($"{typeName}.__ctor__{string.Join("_", parameters)}__{typeName}", type, arguments);

            switch (method.Name)
            {
                case "Scale":
                case "Translate":
                    return EmitUnityCall($"{typeName}.__{method.Name}__{typeName}_{parameters[0]}__{typeName}", type, current, arguments[0]);

                case "Clamp":
                    Slot raised = EmitUnityMinMax("Max", typeName, type, arguments[0], current);
                    return EmitUnityMinMax("Min", typeName, type, arguments[1], raised);

                case "SetMinMax" when typeName == "UnityEngineBounds":
                    return EmitBounds(type, arguments[0], arguments[1]);

                case "Encapsulate":
                    ITypeSymbol vector = _model.Compilation.GetTypeByMetadataName("UnityEngine.Vector3");
                    bool isBounds = parameters[0] == typeName;
                    Slot lower = isBounds ? EmitBoundsPart("min", vector, arguments[0]) : arguments[0];
                    Slot upper = isBounds ? EmitBoundsPart("max", vector, arguments[0]) : arguments[0];
                    return EmitBounds(type,
                        EmitUnityMinMax("Min", Vector3Name, vector, EmitBoundsPart("min", vector, current), lower),
                        EmitUnityMinMax("Max", Vector3Name, vector, EmitBoundsPart("max", vector, current), upper));

                case "Expand":
                    ITypeSymbol sizeType = _model.Compilation.GetTypeByMetadataName("UnityEngine.Vector3");
                    Slot amount = parameters[0] == Vector3Name
                        ? arguments[0]
                        : EmitUnityCall($"{Vector3Name}.__ctor__SystemSingle_SystemSingle_SystemSingle__{Vector3Name}", sizeType,
                            arguments[0], arguments[0], arguments[0]);
                    Slot size = EmitUnityOperator("op_Addition", sizeType, EmitBoundsPart("size", sizeType, current), amount);
                    return EmitUnityCall($"{typeName}.__ctor__{Vector3Name}_{Vector3Name}__{typeName}", type,
                        EmitBoundsPart("center", sizeType, current), size);

                default:
                    return null;
            }
        }

        private Slot EmitBounds(ITypeSymbol boundsType, Slot min, Slot max)
        {
            ITypeSymbol vector = min.Type;
            Slot size = EmitUnityOperator("op_Subtraction", vector, max, min);
            Slot sum = EmitUnityOperator("op_Addition", vector, min, max);
            Slot center = EmitUnityCall($"{Vector3Name}.__op_Multiply__{Vector3Name}_SystemSingle__{Vector3Name}", vector,
                sum, ConstantSlot(_model.Compilation.GetSpecialType(SpecialType.System_Single), 0.5f));
            return EmitUnityCall($"UnityEngineBounds.__ctor__{Vector3Name}_{Vector3Name}__UnityEngineBounds", boundsType, center, size);
        }

        private Slot EmitBoundsPart(string part, ITypeSymbol vector, Slot bounds) =>
            EmitUnityCall($"UnityEngineBounds.__get_{part}__{Vector3Name}", vector, bounds);

        private Slot EmitUnityMinMax(string name, string typeName, ITypeSymbol type, Slot left, Slot right) =>
            EmitUnityCall($"{typeName}.__{name}__{typeName}_{typeName}__{typeName}", type, left, right);

        private Slot EmitUnityOperator(string name, ITypeSymbol vector, Slot left, Slot right) =>
            EmitUnityMinMax(name, Vector3Name, vector, left, right);

        private Slot EmitUnityCall(string signature, ITypeSymbol resultType, params Slot[] operands)
        {
            foreach (Slot operand in operands)
                _asm.Push(operand);

            Slot result = NewSlot(resultType, "changed");
            _asm.Push(result);
            Extern(signature, "changing a Unity struct");
            return result;
        }
    }
}
