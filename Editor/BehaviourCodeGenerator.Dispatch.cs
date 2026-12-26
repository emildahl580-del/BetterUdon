using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace BetterUdon.Editor
{
    /// <summary>
    /// Closed-world dispatch for virtual and interface calls.
    ///
    /// Every BetterUdon behaviour in the project is visible to the compiler, so a polymorphic call can
    /// be turned into a type-marker switch. Each branch inlines the concrete implementation with the
    /// receiver bound as <c>this</c>, which keeps the call synchronous and preserves return values.
    /// </summary>
    internal sealed partial class BehaviourCodeGenerator
    {
        private sealed class DispatchTarget
        {
            public INamedTypeSymbol Type;
            public IMethodSymbol Method;
        }

        private sealed class PropertyDispatchTarget
        {
            public INamedTypeSymbol Type;
            public IPropertySymbol Property;
        }

        private List<INamedTypeSymbol> _dispatchBehaviourTypes;
        private readonly Dictionary<IMethodSymbol, List<DispatchTarget>> _dispatchTargets =
            new Dictionary<IMethodSymbol, List<DispatchTarget>>(SymbolEqualityComparer.Default);
        private readonly Dictionary<IPropertySymbol, List<PropertyDispatchTarget>> _propertyDispatchTargets =
            new Dictionary<IPropertySymbol, List<PropertyDispatchTarget>>(SymbolEqualityComparer.Default);

        private bool NeedsClosedWorldDispatch(IMethodSymbol method, Slot instance, InvocationExpressionSyntax invocation)
        {
            if (method == null || method.IsStatic)
                return false;

            if (!(method.ContainingType is INamedTypeSymbol containing))
                return false;

            if (containing.TypeKind == TypeKind.Struct || UdonTypeSystem.IsUserClass(containing))
                return false;

            bool onObject = IsObjectInterface(Substitute(containing)) && instance?.Type.TypeKind == TypeKind.Interface;

            // base.Method() is a statically bound call, not virtual dispatch.
            if (invocation.Expression is MemberAccessExpressionSyntax memberAccess &&
                memberAccess.Expression is BaseExpressionSyntax)
                return false;

            bool polymorphic = containing.TypeKind == TypeKind.Interface ||
                               ((method.IsVirtual || method.IsAbstract || method.IsOverride) && !method.IsSealed);

            if (!polymorphic)
                return false;

            // Only project-declared members can be dispatched; BCL virtuals still take the normal
            // unsupported-extern path.
            return onObject || method.DeclaringSyntaxReferences.Length > 0 &&
                   !UdonTypeSystem.IsExternAssembly(method.ContainingAssembly);
        }

        private Slot EmitClosedWorldDispatch(IMethodSymbol method, Slot instance, List<Slot> arguments, SyntaxNode node)
        {
            if (TryFindImplementation(method, instance, out IMethodSymbol implementation))
                return InlineMethod(implementation, instance, arguments, node);

            method = SubstituteMember(method);
            Slot[] references = NewReferenceSlots(method);

            Slot result = EmitForReceiver(method.ContainingType, instance, method.ReturnType,
                () => WithReferences(references, arguments, list => EmitObjectCall(method, instance, list, node)),
                () => EmitBehaviourDispatch(method, instance, arguments, references, node), node);

            TakeReferences(references, arguments);
            return result;
        }

        /// <summary>Variables for the ref and out parameters of a call that has several branches. The other entries are null.</summary>
        private Slot[] NewReferenceSlots(IMethodSymbol method)
        {
            return method.Parameters.Select(p => IsReference(p) ? NewSlot(p.Type, "reference") : null).ToArray();
        }

        /// <summary>Makes one of the calls and stores its ref and out parameters in the shared variables.</summary>
        private Slot WithReferences(Slot[] references, List<Slot> arguments, Func<List<Slot>, Slot> call)
        {
            List<Slot> own = new List<Slot>(arguments);
            Slot result = call(own);

            for (int i = 0; i < references.Length && i < own.Count; i++)
            {
                if (references[i] != null)
                    Copy(ConvertTo(own[i], references[i].Type), references[i]);
            }

            return result;
        }

        private static void TakeReferences(Slot[] references, List<Slot> arguments)
        {
            for (int i = 0; i < references.Length && i < arguments.Count; i++)
                arguments[i] = references[i] ?? arguments[i];
        }

        private Slot EmitBehaviourDispatch(IMethodSymbol method, Slot instance, List<Slot> arguments, Slot[] references,
            SyntaxNode node)
        {
            List<DispatchTarget> targets = GetDispatchTargets(method);

            if (targets.Count == 0)
            {
                AddError($"No concrete BetterUdon implementation of '{method.Name}' was found for closed-world " +
                         "dispatch. Add a behaviour or a class that implements it.",
                    node);
                return method.ReturnsVoid ? null : NewSlot(method.ReturnType, "bad");
            }

            Slot result = method.ReturnsVoid ? null : NewSlot(method.ReturnType, "dispatch");
            string endLabel = NewLabel("dispatchEnd");

            // A null receiver behaves like a null reference call: no branch runs.
            Slot isNull = EmitBinaryOperator(instance, ConstantSlot(_objectType, null), _objectType,
                "op_Equality", _boolType, node);
            string notNull = NewLabel("dispatchNotNull");
            _asm.JumpIfFalse(isNull, notNull);
            _asm.Jump(endLabel);
            _asm.MarkLabel(notNull);

            Slot marker = EmitGetProgramVariable(instance, TypeMarkerSymbol, "dispatch type");

            foreach (DispatchTarget target in targets)
            {
                Slot expected = ConstantSlot(_stringType, target.Type.ToDisplayString());
                Slot matches = EmitBinaryOperator(marker, expected, _stringType, "op_Equality", _boolType, node);
                string nextLabel = NewLabel("dispatchNext");

                _asm.JumpIfFalse(matches, nextLabel);

                Slot branchResult = WithReferences(references, arguments, list => InlineRemoteMethod(target.Method, instance, list, node));

                if (result != null && branchResult != null)
                    Copy(ConvertTo(branchResult, result.Type), result);

                _asm.Jump(endLabel);
                _asm.MarkLabel(nextLabel);
            }

            _asm.MarkLabel(endLabel);
            return result;
        }

        /// <summary>True for a member that the body of an interface method uses on its own object.</summary>
        private static bool IsInterfaceMember(ISymbol member)
        {
            return !member.IsStatic && member.ContainingType?.TypeKind == TypeKind.Interface;
        }

        private bool NeedsClosedWorldPropertyDispatch(IPropertySymbol property, ExpressionSyntax receiver)
        {
            if (property == null || property.IsStatic ||
                !(property.ContainingType is INamedTypeSymbol containing))
                return false;

            if (receiver is BaseExpressionSyntax)
                return false;

            if (containing.TypeKind == TypeKind.Struct || UdonTypeSystem.IsUserClass(containing))
                return IsVirtualObjectProperty(property);

            bool polymorphic = containing.TypeKind == TypeKind.Interface ||
                               ((property.IsVirtual || property.IsAbstract || property.IsOverride) &&
                                !property.IsSealed);

            if (!polymorphic)
                return false;

            return property.DeclaringSyntaxReferences.Length > 0 &&
                   !UdonTypeSystem.IsExternAssembly(property.ContainingAssembly);
        }

        /// <summary>
        /// A virtual property of a behaviour that its own code uses, as <c>Name</c> or <c>this.Name</c>. A base
        /// behaviour has to reach the override of the behaviour that runs. False when there is no other one.
        /// </summary>
        private bool TryGetOverriddenProperty(IPropertySymbol property, ExpressionSyntax receiver, SyntaxNode node, out LValue lvalue)
        {
            lvalue = null;

            if (property.IsIndexer || !DerivesFromBetterUdon(property.ContainingType) || !NeedsClosedWorldPropertyDispatch(property, receiver))
                return false;

            if (IsRemoteMemberOf(property))
            {
                Slot behaviour = _remoteReceiver;
                lvalue = new CallbackLValue(property.Type,
                    clone => EmitClosedWorldPropertyGet(property, behaviour, node),
                    value => EmitClosedWorldPropertySet(property, behaviour, value, node));
                return true;
            }

            if (!IsOwnOrBaseType(property.ContainingType) || !(FindPropertyImplementation(_behaviourType, property) is IPropertySymbol own) ||
                SymbolEqualityComparer.Default.Equals(own, property) && own.GetMethod != null && (own.SetMethod != null || !own.IsOverride))
                return false;

            lvalue = new CallbackLValue(property.Type,
                clone => MaybeCloneStruct(TryGetBehaviourPropertySlot(WithAccessor(own, false), out Slot source)
                    ? source
                    : InlineMethod(WithAccessor(own, false).GetMethod, _thisSlot, new List<Slot>(), node)),
                value =>
                {
                    if (TryGetBehaviourPropertySlot(WithAccessor(own, true), out Slot target))
                        Copy(ConvertTo(value, target.Type), target);
                    else
                        InlineMethod(WithAccessor(own, true).SetMethod, _thisSlot, new List<Slot> { value }, node);
                });
            return true;
        }

        /// <summary>An override can have only a getter or a setter. The other one is that of the base type.</summary>
        private static IPropertySymbol WithAccessor(IPropertySymbol property, bool setter)
        {
            IPropertySymbol current = property;

            while (current != null && (setter ? current.SetMethod : current.GetMethod) == null)
                current = current.OverriddenProperty;

            return current ?? property;
        }

        private Slot EmitClosedWorldPropertyGet(IPropertySymbol property, Slot receiver, SyntaxNode node,
            IReadOnlyList<Slot> indexArguments = null)
        {
            if (TryFindImplementation(property, receiver, out IPropertySymbol implementation))
                return ObjectPropertyLValue(receiver, implementation, node, indexArguments).Get(true);

            Func<Slot> onObject = () => ObjectPropertyLValue(receiver, property, node, indexArguments).Get(true);

            return UdonTypeSystem.HasLayout(property.ContainingType)
                ? onObject()
                : EmitForReceiver(Substitute(property.ContainingType), receiver, property.Type, onObject,
                    () => EmitBehaviourPropertyGet(property, receiver, node, indexArguments), node);
        }

        private Slot EmitBehaviourPropertyGet(IPropertySymbol property, Slot receiver, SyntaxNode node,
            IReadOnlyList<Slot> indexArguments)
        {
            List<PropertyDispatchTarget> targets = GetPropertyDispatchTargets(property);

            if (targets.Count == 0)
            {
                AddError($"No concrete BetterUdon implementation of property '{property.Name}' was found for " +
                         "closed-world dispatch.", node);
                return NewSlot(property.Type, "bad");
            }

            Slot result = NewSlot(property.Type, "dispatchProperty");
            EmitDefaultValue(result, property.Type);
            string endLabel = NewLabel("propDispatchEnd");

            Slot isNull = EmitBinaryOperator(receiver, ConstantSlot(_objectType, null), _objectType,
                "op_Equality", _boolType, node);
            string notNull = NewLabel("propDispatchNotNull");
            _asm.JumpIfFalse(isNull, notNull);
            _asm.Jump(endLabel);
            _asm.MarkLabel(notNull);

            Slot marker = EmitGetProgramVariable(receiver, TypeMarkerSymbol, "property dispatch type");

            foreach (PropertyDispatchTarget target in targets)
            {
                Slot expected = ConstantSlot(_stringType, target.Type.ToDisplayString());
                Slot matches = EmitBinaryOperator(marker, expected, _stringType, "op_Equality", _boolType, node);
                string nextLabel = NewLabel("propDispatchNext");
                _asm.JumpIfFalse(matches, nextLabel);

                Slot value = null;
                IPropertySymbol implementation = WithAccessor(target.Property, false);

                if (implementation.GetMethod != null && GetBackingField(implementation) != null)
                {
                    value = EmitReadBehaviourMember(receiver, HeapName(implementation), implementation.Type, node);
                }
                else if (implementation.GetMethod != null &&
                         implementation.GetMethod.DeclaringSyntaxReferences.Length > 0)
                {
                    value = InlineRemoteMethod(implementation.GetMethod, receiver,
                        indexArguments != null ? new List<Slot>(indexArguments) : new List<Slot>(), node);
                }
                else if (implementation.GetMethod != null)
                {
                    value = EmitReadBehaviourMember(receiver, HeapName(implementation), implementation.Type, node);
                }

                if (value != null)
                    Copy(ConvertTo(value, result.Type), result);

                _asm.Jump(endLabel);
                _asm.MarkLabel(nextLabel);
            }

            _asm.MarkLabel(endLabel);
            return result;
        }

        private void EmitClosedWorldPropertySet(IPropertySymbol property, Slot receiver, Slot value, SyntaxNode node,
            IReadOnlyList<Slot> indexArguments = null)
        {
            if (TryFindImplementation(property, receiver, out IPropertySymbol implementation))
            {
                ObjectPropertyLValue(receiver, implementation, node, indexArguments).Set(value);
                return;
            }

            Func<Slot> onObject = () =>
            {
                ObjectPropertyLValue(receiver, property, node, indexArguments).Set(value);
                return null;
            };

            if (UdonTypeSystem.HasLayout(property.ContainingType))
            {
                onObject();
                return;
            }

            EmitForReceiver(Substitute(property.ContainingType), receiver, null, onObject, () =>
            {
                EmitBehaviourPropertySet(property, receiver, value, node, indexArguments);
                return null;
            }, node);
        }

        private void EmitBehaviourPropertySet(IPropertySymbol property, Slot receiver, Slot value, SyntaxNode node,
            IReadOnlyList<Slot> indexArguments)
        {
            List<PropertyDispatchTarget> targets = GetPropertyDispatchTargets(property);

            if (targets.Count == 0)
            {
                AddError($"No concrete BetterUdon implementation of property '{property.Name}' was found for " +
                         "closed-world dispatch.", node);
                return;
            }

            string endLabel = NewLabel("propSetDispatchEnd");

            Slot isNull = EmitBinaryOperator(receiver, ConstantSlot(_objectType, null), _objectType,
                "op_Equality", _boolType, node);
            string notNull = NewLabel("propSetDispatchNotNull");
            _asm.JumpIfFalse(isNull, notNull);
            _asm.Jump(endLabel);
            _asm.MarkLabel(notNull);

            Slot marker = EmitGetProgramVariable(receiver, TypeMarkerSymbol, "property dispatch type");

            foreach (PropertyDispatchTarget target in targets)
            {
                Slot expected = ConstantSlot(_stringType, target.Type.ToDisplayString());
                Slot matches = EmitBinaryOperator(marker, expected, _stringType, "op_Equality", _boolType, node);
                string nextLabel = NewLabel("propSetDispatchNext");
                _asm.JumpIfFalse(matches, nextLabel);
                IPropertySymbol implementation = WithAccessor(target.Property, true);

                if (implementation.SetMethod != null && GetBackingField(implementation) != null)
                {
                    EmitWriteBehaviourMember(receiver, HeapName(implementation),
                        ConvertTo(value, implementation.Type));
                }
                else if (implementation.SetMethod != null &&
                         implementation.SetMethod.DeclaringSyntaxReferences.Length > 0)
                {
                    List<Slot> setterArguments = new List<Slot>();
                    if (indexArguments != null)
                        setterArguments.AddRange(indexArguments);
                    setterArguments.Add(value);

                    InlineRemoteMethod(implementation.SetMethod, receiver, setterArguments, node);
                }
                else if (implementation.SetMethod != null)
                {
                    EmitWriteBehaviourMember(receiver, HeapName(implementation),
                        ConvertTo(value, implementation.Type));
                }

                _asm.Jump(endLabel);
                _asm.MarkLabel(nextLabel);
            }

            _asm.MarkLabel(endLabel);
        }

        private List<PropertyDispatchTarget> GetPropertyDispatchTargets(IPropertySymbol property)
        {
            if (_propertyDispatchTargets.TryGetValue(property, out List<PropertyDispatchTarget> cached))
                return cached;

            List<PropertyDispatchTarget> targets = new List<PropertyDispatchTarget>();

            foreach (INamedTypeSymbol type in GetDispatchBehaviourTypes())
            {
                IPropertySymbol implementation = FindPropertyImplementation(type, property);

                if (implementation == null || implementation.IsAbstract)
                    continue;

                bool hasGetter = implementation.GetMethod != null &&
                                 (implementation.GetMethod.DeclaringSyntaxReferences.Length > 0 ||
                                  GetBackingField(implementation) != null);
                bool hasSetter = implementation.SetMethod != null &&
                                 (implementation.SetMethod.DeclaringSyntaxReferences.Length > 0 ||
                                  GetBackingField(implementation) != null);

                if (!hasGetter && !hasSetter)
                    continue;

                targets.Add(new PropertyDispatchTarget { Type = type, Property = implementation });
            }

            _propertyDispatchTargets[property] = targets;
            return targets;
        }

        private IPropertySymbol FindPropertyImplementation(INamedTypeSymbol type, IPropertySymbol property)
        {
            if (property.ContainingType.TypeKind == TypeKind.Interface)
            {
                IPropertySymbol implementation =
                    type.FindImplementationForInterfaceMember(property) as IPropertySymbol;

                if (implementation == null)
                    return null;

                if (implementation.ContainingType.TypeKind == TypeKind.Interface)
                    return implementation.IsAbstract ? null : implementation;

                return FindMostDerivedPropertyOverride(type, implementation) ?? implementation;
            }

            IPropertySymbol mostDerived = FindMostDerivedPropertyOverride(type, property);
            if (mostDerived != null)
                return mostDerived;

            return property.IsAbstract ? null : property;
        }

        private static IPropertySymbol FindMostDerivedPropertyOverride(INamedTypeSymbol type, IPropertySymbol property)
        {
            for (INamedTypeSymbol current = type; current != null; current = current.BaseType)
            {
                foreach (IPropertySymbol candidate in current.GetMembers(property.Name).OfType<IPropertySymbol>())
                {
                    if (!candidate.IsOverride)
                        continue;

                    if (SymbolEqualityComparer.Default.Equals(candidate.Type, property.Type) &&
                        candidate.Parameters.Length == property.Parameters.Length)
                    {
                        bool sameParameters = true;
                        for (int i = 0; i < candidate.Parameters.Length; i++)
                        {
                            if (!SymbolEqualityComparer.Default.Equals(candidate.Parameters[i].Type,
                                    property.Parameters[i].Type))
                            {
                                sameParameters = false;
                                break;
                            }
                        }

                        if (sameParameters)
                            return candidate;
                    }
                }
            }

            return null;
        }

        private Slot EmitTypeTest(BinaryExpressionSyntax binary, bool asExpression)
        {
            ITypeSymbol targetType = Substitute(GetTypeInfo(binary.Right).Type);
            return EmitTypeTest(binary.Left, targetType, binary, asExpression);
        }

        private Slot EmitTypeTest(ExpressionSyntax valueExpression, ITypeSymbol targetType, SyntaxNode node,
            bool asExpression)
        {
            ITypeSymbol sourceType = GetType(valueExpression);
            Slot value = EmitExpression(valueExpression);

            if (!asExpression && UdonTypeSystem.IsNullable(sourceType, out _))
                return EmitTypeTest(value, sourceType, targetType, node);

            if (targetType == null)
            {
                AddError($"Unable to resolve the type of '{valueExpression}'.", node);
                return asExpression ? NewSlot(_objectType, "bad") : NewSlot(_boolType, "bad");
            }

            Slot result = asExpression ? NewSlot(targetType, "asType") : NewSlot(_boolType, "isType");

            if (asExpression)
                EmitDefaultValue(result, targetType);
            else
                Copy(ConstantSlot(_boolType, false), result);

            if (value == null)
                return result;

            if (_structsInObjects.TryGetValue(value, out ITypeSymbol structType))
                sourceType = structType;

            if (targetType.SpecialType == SpecialType.System_Object)
            {
                if (asExpression)
                    Copy(ConvertTo(value, targetType), result);
                else
                    Copy(EmitBinaryOperator(value, ConstantSlot(_objectType, null), _objectType,
                        "op_Inequality", _boolType, node), result);

                return result;
            }

            if (TryEmitObjectTypeTest(value, sourceType, targetType, node, out Slot isObjectOfType))
            {
                if (!asExpression)
                    return isObjectOfType;

                string mismatchLabel = NewLabel("asClassEnd");
                _asm.JumpIfFalse(isObjectOfType, mismatchLabel);
                Copy(value, result);
                _asm.MarkLabel(mismatchLabel);
                return result;
            }

            if (UdonTypeSystem.IsUserStruct(targetType))
            {
                if (asExpression)
                {
                    AddError("\x27as\x27 cannot be used with a struct type.", node);
                    return result;
                }

                if (NeedsRuntimeTypeTest(sourceType, targetType))
                    return EmitRuntimeTypeTest(value, targetType, node);

                bool same = SymbolEqualityComparer.Default.Equals(sourceType, targetType);
                Copy(ConstantSlot(_boolType, same), result);
                return result;
            }

            bool isBehaviourType = targetType.TypeKind == TypeKind.Interface || DerivesFromBetterUdon(targetType);

            if (!isBehaviourType)
            {
                if (asExpression && targetType.IsValueType)
                {
                    AddError("\x27as\x27 cannot be used with a value type.", node);
                    return result;
                }

                if (NeedsRuntimeTypeTest(sourceType, targetType))
                {
                    Slot isInstance = EmitRuntimeTypeTest(value, targetType, node);
                    if (!asExpression)
                        return isInstance;

                    string otherLabel = NewLabel("asEnd");
                    _asm.JumpIfFalse(isInstance, otherLabel);
                    Copy(value, result);
                    _asm.MarkLabel(otherLabel);
                    return result;
                }

                bool same = IsAssignableTo(sourceType, targetType);
                if (same && asExpression)
                    Copy(ConvertTo(value, targetType), result);
                else if (same)
                    Copy(EmitPatternTypeTest(value, sourceType, targetType, node), result);

                return result;
            }

            string endLabel = NewLabel("typeTestEnd");
            string notNull = NewLabel("typeTestNotNull");
            Slot isNull = EmitBinaryOperator(value, ConstantSlot(_objectType, null), _objectType,
                "op_Equality", _boolType, node);
            _asm.JumpIfFalse(isNull, notNull);
            _asm.Jump(endLabel);
            _asm.MarkLabel(notNull);

            Slot marker = EmitGetProgramVariable(value, TypeMarkerSymbol, "type test");
            bool emitted = false;

            foreach (INamedTypeSymbol candidate in GetDispatchBehaviourTypes())
            {
                if (!IsAssignableTo(candidate, targetType))
                    continue;

                Slot expected = ConstantSlot(_stringType, candidate.ToDisplayString());
                Slot matches = EmitBinaryOperator(marker, expected, _stringType, "op_Equality", _boolType, node);
                string next = NewLabel("typeTestNext");
                _asm.JumpIfFalse(matches, next);

                if (asExpression)
                    Copy(ConvertTo(value, targetType), result);
                else
                    Copy(ConstantSlot(_boolType, true), result);

                _asm.Jump(endLabel);
                _asm.MarkLabel(next);
                emitted = true;
            }

            if (!emitted && sourceType != null && IsAssignableTo(sourceType, targetType))
            {
                if (asExpression)
                    Copy(ConvertTo(value, targetType), result);
                else
                    Copy(ConstantSlot(_boolType, true), result);
            }

            _asm.MarkLabel(endLabel);
            return result;
        }

        private static bool IsAssignableTo(ITypeSymbol type, ITypeSymbol target)
        {
            if (type == null || target == null)
                return false;

            if (SymbolEqualityComparer.Default.Equals(type, target))
                return true;

            for (INamedTypeSymbol current = (type as INamedTypeSymbol)?.BaseType; current != null; current = current.BaseType)
            {
                if (SymbolEqualityComparer.Default.Equals(current, target))
                    return true;
            }

            if (target.TypeKind == TypeKind.Interface && type is INamedTypeSymbol named)
            {
                foreach (INamedTypeSymbol implemented in named.AllInterfaces)
                {
                    if (SymbolEqualityComparer.Default.Equals(implemented, target))
                        return true;
                }
            }

            return false;
        }


        private List<DispatchTarget> GetDispatchTargets(IMethodSymbol method)
        {
            if (_dispatchTargets.TryGetValue(method, out List<DispatchTarget> cached))
                return cached;

            List<DispatchTarget> targets = new List<DispatchTarget>();

            foreach (INamedTypeSymbol type in GetDispatchBehaviourTypes())
            {
                IMethodSymbol implementation = FindDispatchImplementation(type, method);

                if (implementation == null || implementation.IsAbstract ||
                    implementation.DeclaringSyntaxReferences.Length == 0)
                    continue;

                targets.Add(new DispatchTarget { Type = type, Method = implementation });
            }

            _dispatchTargets[method] = targets;
            return targets;
        }

        private IMethodSymbol FindDispatchImplementation(INamedTypeSymbol type, IMethodSymbol method)
        {
            return ConstructLike(FindDispatchDefinition(type, method.ConstructedFrom), method);
        }

        private static IMethodSymbol FindDispatchDefinition(INamedTypeSymbol type, IMethodSymbol method)
        {
            if (method.ContainingType.TypeKind == TypeKind.Interface)
            {
                IMethodSymbol implementation = type.FindImplementationForInterfaceMember(method) as IMethodSymbol;
                if (implementation == null)
                    return null;

                // The interface has a body for it that the type does not replace.
                if (implementation.ContainingType.TypeKind == TypeKind.Interface)
                    return implementation.IsAbstract ? null : implementation;

                // FindImplementationForInterfaceMember can point at the base implementation even when
                // a derived type overrides it. Pick the most-derived override for this exact type.
                return FindMostDerivedOverride(type, implementation) ?? implementation;
            }

            IMethodSymbol mostDerived = FindMostDerivedOverride(type, method);
            if (mostDerived != null)
                return mostDerived;

            return method.IsAbstract ? null : method;
        }

        private static IMethodSymbol FindMostDerivedOverride(INamedTypeSymbol type, IMethodSymbol method)
        {
            for (INamedTypeSymbol current = type; current != null; current = current.BaseType)
            {
                foreach (IMethodSymbol candidate in current.GetMembers(method.Name).OfType<IMethodSymbol>())
                {
                    if (candidate.MethodKind != MethodKind.Ordinary || !candidate.IsOverride)
                        continue;

                    if (HasSameSignature(candidate, method))
                        return candidate;
                }
            }

            return null;
        }

        private static bool HasSameSignature(IMethodSymbol left, IMethodSymbol right)
        {
            if (left.Parameters.Length != right.Parameters.Length || left.Arity != right.Arity)
                return false;

            // Compares 'T' of one method with 'T' of the other.
            if (left.IsGenericMethod)
                right = right.ConstructedFrom.Construct(left.TypeArguments.ToArray());

            for (int i = 0; i < left.Parameters.Length; i++)
            {
                if (!SymbolEqualityComparer.Default.Equals(left.Parameters[i].Type, right.Parameters[i].Type))
                    return false;
            }

            return true;
        }

        private List<INamedTypeSymbol> GetDispatchBehaviourTypes()
        {
            if (_dispatchBehaviourTypes != null)
                return _dispatchBehaviourTypes;

            _dispatchBehaviourTypes = new List<INamedTypeSymbol>();
            CollectBehaviourTypes(_model.Compilation.Assembly.GlobalNamespace, _dispatchBehaviourTypes);
            return _dispatchBehaviourTypes;
        }

        private static void CollectBehaviourTypes(INamespaceSymbol namespaceSymbol, List<INamedTypeSymbol> types)
        {
            foreach (INamespaceOrTypeSymbol member in namespaceSymbol.GetMembers())
            {
                if (member is INamespaceSymbol childNamespace)
                {
                    CollectBehaviourTypes(childNamespace, types);
                    continue;
                }

                if (!(member is INamedTypeSymbol type))
                    continue;

                if (type.TypeKind == TypeKind.Class && !type.IsAbstract &&
                    type.DeclaringSyntaxReferences.Length > 0 && DerivesFromBetterUdon(type))
                {
                    types.Add(type);
                }

                foreach (INamedTypeSymbol nested in type.GetTypeMembers())
                {
                    if (nested.TypeKind == TypeKind.Class && !nested.IsAbstract &&
                        nested.DeclaringSyntaxReferences.Length > 0 && DerivesFromBetterUdon(nested))
                    {
                        types.Add(nested);
                    }
                }
            }
        }
    }
}
