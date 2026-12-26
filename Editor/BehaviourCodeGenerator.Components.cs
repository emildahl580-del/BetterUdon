using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace BetterUdon.Editor
{
    /// <summary>GetComponent and its variants with a type parameter.</summary>
    internal sealed partial class BehaviourCodeGenerator
    {
        private ITypeSymbol ComponentArrayType => _model.Compilation.CreateArrayTypeSymbol(_componentTypeSymbol);

        /// <summary>
        /// Udon has no generic methods, so these call the version that takes a <see cref="Type"/>. BetterUdon behaviours
        /// are all an UdonBehaviour in a built world and are told apart by their type marker.
        /// </summary>
        private bool TryEmitGenericUnityMethod(IMethodSymbol method, InvocationExpressionSyntax invocation,
            Slot forcedReceiver, out Slot result)
        {
            result = null;

            string plural;

            switch (method.Name)
            {
                case "GetComponent": case "GetComponents": plural = "GetComponents"; break;
                case "GetComponentInChildren": case "GetComponentsInChildren": plural = "GetComponentsInChildren"; break;
                case "GetComponentInParent": case "GetComponentsInParent": plural = "GetComponentsInParent"; break;
                default: return false;
            }

            // The versions that fill a List<T> are reported like other functions that Udon does not have.
            if (method.TypeArguments.Length != 1 || method.TypeArguments[0].IsValueType || method.ReturnsVoid)
                return false;

            ITypeSymbol typeArgument = method.TypeArguments[0];
            bool returnsArray = method.Name == plural;
            bool isBehaviour = DerivesFromBetterUdon(typeArgument);
            Type systemType = isBehaviour ? typeof(VRC.Udon.UdonBehaviour) : UdonTypeSystem.ToSystemType(typeArgument);

            if (systemType == null)
            {
                AddError($"Unable to resolve the component type '{typeArgument}'.", invocation);
                result = NewSlot(method.ReturnType, "bad");
                return true;
            }

            Slot instance = invocation.Expression is MemberAccessExpressionSyntax memberAccess
                ? EmitExpression(memberAccess.Expression)
                : forcedReceiver ?? _thisSlot;

            Slot includeInactive = null;

            if (method.Parameters.Length > 0)
            {
                bool isGiven = invocation.ArgumentList.Arguments.Count > 0;
                instance = Hold(instance, isGiven);
                includeInactive = isGiven
                    ? ConvertTo(EmitExpression(invocation.ArgumentList.Arguments[0].Expression), _boolType)
                    : EmitDefaultArgument(method.Parameters[0], _boolType);
            }

            string owner = UdonTypeSystem.GetUdonTypeName(method.ContainingType);

            if (returnsArray)
            {
                Slot components = EmitGetComponents(instance, owner, plural, systemType, includeInactive);
                result = isBehaviour
                    ? EmitSelectBehaviours(components, typeArgument, invocation)
                    : EmitTypedComponents(components, typeArgument);
                return true;
            }

            if (isBehaviour)
            {
                result = EmitFindBehaviour(instance, owner, typeArgument, invocation);

                if (plural != "GetComponents")
                {
                    // Unity looks at the object itself first, so only the search in the others is left.
                    string found = NewLabel("behaviourFound");
                    _asm.JumpIfFalse(EmitBinaryOperator(result, ConstantSlot(_objectType, null), _objectType, "op_Equality", _boolType, invocation), found);
                    EmitFirstBehaviour(EmitGetComponents(instance, owner, plural, systemType, includeInactive), typeArgument, result, invocation);
                    _asm.MarkLabel(found);
                }

                return true;
            }

            result = ConvertTo(EmitGetComponents(instance, owner, method.Name, systemType, includeInactive), method.ReturnType);
            return true;
        }

        /// <summary>Calls GetComponent or a variant with a <see cref="Type"/>, which returns a Component or a Component[].</summary>
        private Slot EmitGetComponents(Slot instance, string owner, string name, Type type, Slot includeInactive)
        {
            bool returnsArray = name.StartsWith("GetComponents", StringComparison.Ordinal);
            Slot result = NewSlot(returnsArray ? ComponentArrayType : _componentTypeSymbol, "component");

            _asm.Push(instance);
            _asm.Push(ConstantSlot(_systemTypeSymbol, type, "SystemType"));
            if (includeInactive != null)
                _asm.Push(includeInactive);
            _asm.Push(result);
            Extern($"{owner}.__{name}__SystemType{(includeInactive != null ? "_SystemBoolean" : string.Empty)}__UnityEngineComponent{(returnsArray ? "Array" : string.Empty)}",
                $"'{name}<{type.Name}>'");
            return result;
        }

        /// <summary>Copies a Component[] into a T[], which SDK functions and variables of that type need.</summary>
        private Slot EmitTypedComponents(Slot components, ITypeSymbol elementType)
        {
            if (SymbolEqualityComparer.Default.Equals(elementType, _componentTypeSymbol))
                return components;

            Slot length = EmitComponentCount(components);
            Slot result = EmitNewComponentArray(elementType, length);
            EmitArrayCopy(components, IntConstant(0), result, IntConstant(0), length);
            return result;
        }

        private Slot EmitSelectBehaviours(Slot components, ITypeSymbol behaviourType, SyntaxNode node)
        {
            Slot length = EmitComponentCount(components);
            Slot found = EmitNewComponentArray(behaviourType, length);
            Slot count = NewSlot(_intType, "found");
            Copy(IntConstant(0), count);

            EmitCountedLoop(length, node, index =>
            {
                Slot candidate = EmitReadComponent(components, index);
                string next = NewLabel("behaviourNext");
                _asm.JumpIfFalse(EmitIsBehaviour(candidate, behaviourType, node), next);
                ITypeSymbol arrayType = _model.Compilation.CreateArrayTypeSymbol(behaviourType);
                new ArrayElementLValue(this, found, count, arrayType, behaviourType).Set(ConvertTo(candidate, behaviourType));
                Copy(EmitBinaryOperator(count, IntConstant(1), _intType, "op_Addition", _intType, null), count);
                _asm.MarkLabel(next);
            });

            Slot result = EmitNewComponentArray(behaviourType, count);
            EmitArrayCopy(found, IntConstant(0), result, IntConstant(0), count);
            return result;
        }

        /// <summary>
        /// Finds a behaviour on the object itself. In a built world the C# component is gone, so the result is the
        /// UdonBehaviour, which owns the variables.
        /// </summary>
        private Slot EmitFindBehaviour(Slot instance, string containingTypeName, ITypeSymbol typeArgument, SyntaxNode node)
        {
            string owner = containingTypeName == "UnityEngineGameObject" ? "UnityEngineGameObject" : "UnityEngineComponent";
            Slot result = NewSlot(_componentTypeSymbol, "component");
            Copy(ConstantSlot(_objectType, null), result);
            EmitFirstBehaviour(EmitGetComponents(instance, owner, "GetComponents", typeof(VRC.Udon.UdonBehaviour), null), typeArgument, result, node);
            return result;
        }

        /// <summary>Writes the first behaviour of the type into <paramref name="result"/>, or leaves it as it is.</summary>
        private void EmitFirstBehaviour(Slot components, ITypeSymbol behaviourType, Slot result, SyntaxNode node)
        {
            string end = NewLabel("behaviourEnd");

            EmitCountedLoop(EmitComponentCount(components), node, index =>
            {
                Slot candidate = EmitReadComponent(components, index);
                string next = NewLabel("behaviourNext");

                // A prefab has no program yet, so its marker cannot be read. Any behaviour will do here.
                if (behaviourType.ToDisplayString() != BetterUdonBaseTypeName)
                    _asm.JumpIfFalse(EmitIsBehaviour(candidate, behaviourType, node), next);

                Copy(candidate, result);
                _asm.Jump(end);
                _asm.MarkLabel(next);
            });

            _asm.MarkLabel(end);
        }

        /// <summary>Whether the type marker names the type or one that inherits from it.</summary>
        private Slot EmitIsBehaviour(Slot candidate, ITypeSymbol behaviourType, SyntaxNode node)
        {
            Slot marker = EmitGetProgramVariable(candidate, TypeMarkerSymbol, "behaviour type");

            if (behaviourType.ToDisplayString() == BetterUdonBaseTypeName)
                return EmitBinaryOperator(marker, ConstantSlot(_objectType, null), _objectType, "op_Inequality", _boolType, node);

            List<string> names = GetDispatchBehaviourTypes().Where(type => IsAssignableTo(type, behaviourType))
                .Select(type => type.ToDisplayString()).Append(behaviourType.ToDisplayString()).Distinct().ToList();

            Slot result = NewSlot(_boolType, "isBehaviour");
            string end = NewLabel("isBehaviourEnd");
            string next = null;

            foreach (string name in names)
            {
                if (next != null)
                    _asm.MarkLabel(next);

                next = NewLabel("isBehaviourNext");
                Copy(EmitBinaryOperator(marker, ConstantSlot(_stringType, name), _stringType, "op_Equality", _boolType, node), result);
                _asm.JumpIfFalse(result, next);
                _asm.Jump(end);
            }

            _asm.MarkLabel(next);
            _asm.MarkLabel(end);
            return result;
        }

        private Slot EmitNewComponentArray(ITypeSymbol elementType, Slot length)
        {
            ITypeSymbol arrayType = _model.Compilation.CreateArrayTypeSymbol(elementType);
            Slot result = NewSlot(arrayType, "components");
            _asm.Push(length);
            _asm.Push(result);
            Extern(UdonExternSignatures.ArrayConstructor(arrayType), "component array");
            return result;
        }

        private Slot EmitComponentCount(Slot components)
        {
            Slot length = NewSlot(_intType, "count");
            _asm.Push(components);
            _asm.Push(length);
            Extern("UnityEngineComponentArray.__get_Length__SystemInt32", "component count");
            return length;
        }

        private Slot EmitReadComponent(Slot components, Slot index)
        {
            Slot candidate = NewSlot(_componentTypeSymbol, "candidate");
            _asm.Push(components);
            _asm.Push(index);
            _asm.Push(candidate);
            Extern("UnityEngineComponentArray.__Get__SystemInt32__UnityEngineComponent", "component read");
            return candidate;
        }
    }
}
