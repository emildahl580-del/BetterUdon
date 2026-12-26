using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace BetterUdon.Editor
{
    internal sealed partial class BehaviourCodeGenerator
    {
        #region Types

        private ITypeSymbol _intType => _model.Compilation.GetSpecialType(SpecialType.System_Int32);
        private ITypeSymbol _floatType => _model.Compilation.GetSpecialType(SpecialType.System_Single);
        private ITypeSymbol _boolType => _model.Compilation.GetSpecialType(SpecialType.System_Boolean);
        private ITypeSymbol _objectType => _model.Compilation.GetSpecialType(SpecialType.System_Object);
        private ITypeSymbol _stringType => _model.Compilation.GetSpecialType(SpecialType.System_String);
        private ITypeSymbol _uintType => _model.Compilation.GetSpecialType(SpecialType.System_UInt32);
        private ITypeSymbol _objectArrayType => _model.Compilation.CreateArrayTypeSymbol(_objectType);

        private Slot ArrayLength(Slot collection)
        {
            Slot result = NewSlot(_intType, "length");
            _asm.Push(collection);
            _asm.Push(result);
            Extern("SystemArray.__get_Length__SystemInt32", "array length");
            return result;
        }

        private Slot PropertyAccess(Slot collection, ITypeSymbol collectionType, string propertyName, ITypeSymbol resultType, SyntaxNode node)
        {
            if (propertyName == "Length" && collectionType is IArrayTypeSymbol)
                return ArrayLength(collection);

            AddError($"Property '{propertyName}' is not readable by the BetterUdon compiler.", node);
            return NewSlot(resultType, "bad");
        }

        #endregion

        #region Expressions

        private static ExpressionSyntax Unwrap(ExpressionSyntax expression)
        {
            while (expression is ParenthesizedExpressionSyntax parenthesized)
                expression = parenthesized.Expression;

            return expression;
        }

        private Slot EmitExpression(ExpressionSyntax expression)
        {
            if (expression == null)
                return null;

            SyntaxNode outerNode = _currentNode;
            _currentNode = expression;

            Slot value = IsQuery(expression) && !IsEnumerator(GetType(expression)) ? EmitQueryValue(expression) : EmitExpressionCore(Unwrap(expression));

            // A new collection is only an array to the code that creates it.
            if (value != null && value.Type == null && GetType(expression) is ITypeSymbol type)
                value = Rebox(value, type);

            value = ApplyImplicitConversion(expression, value);
            _currentNode = outerNode;
            return value;
        }

        private Slot EmitExpressionCore(ExpressionSyntax expression)
        {

            // nameof(...) is an invocation node but a compile time string.
            if (expression is InvocationExpressionSyntax nameOf &&
                nameOf.Expression is IdentifierNameSyntax nameOfIdentifier &&
                nameOfIdentifier.Identifier.ValueText == "nameof")
            {
                Optional<object> nameOfValue = GetConstantValue(nameOf);
                object text = nameOfValue.HasValue ? nameOfValue.Value : nameOfIdentifier.Identifier.ValueText;
                return EmitConstant(null, text, _stringType);
            }

            if (expression is DefaultExpressionSyntax defaultExpression)
            {
                ITypeSymbol defaultType = GetType(defaultExpression) ?? Substitute(GetTypeInfo(defaultExpression.Type).Type);
                Slot slot = NewSlot(defaultType, "default");
                EmitDefaultValue(slot, defaultType);
                return slot;
            }

            if (expression is ThisExpressionSyntax || expression is BaseExpressionSyntax)
                return MaybeCloneStruct(_thisSlot);

            if (!(expression is InvocationExpressionSyntax) &&
                !(expression is ObjectCreationExpressionSyntax) &&
                !(expression is ImplicitObjectCreationExpressionSyntax) &&
                !(expression is AssignmentExpressionSyntax) &&
                !(expression is ConditionalExpressionSyntax))
            {
                Optional<object> constantValue = GetConstantValue(expression);
                if (constantValue.HasValue)
                {
                    ITypeSymbol constantType = GetType(expression);
                    return EmitConstant(null, constantValue.Value, constantType);
                }
            }

            switch (expression)
            {
                // A method name on its own, such as 'return OnHit;'.
                case SimpleNameSyntax _:
                case MemberAccessExpressionSyntax _:
                    if (GetSymbolInfo(expression).Symbol is IMethodSymbol &&
                        TryEmitDelegateValue(expression, Substitute(GetTypeInfo(expression).ConvertedType), expression, out Slot methodGroup))
                        return methodGroup;
                    break;
            }

            switch (expression)
            {
                case IdentifierNameSyntax identifier:
                    return EmitIdentifier(identifier);

                case MemberAccessExpressionSyntax memberAccess:
                    return EmitMemberAccess(memberAccess);

                case InvocationExpressionSyntax invocation:
                    return EmitInvocation(invocation);

                case BinaryExpressionSyntax binary:
                    return EmitBinary(binary);

                case RangeExpressionSyntax _:
                case PrefixUnaryExpressionSyntax index when index.IsKind(SyntaxKind.IndexExpression):
                    AddError("'^' and '..' are only supported directly inside '[...]' of an array, a list or a string.", expression);
                    return NewSlot(GetType(expression) ?? _objectType, "bad");

                case PrefixUnaryExpressionSyntax prefix:
                    return EmitUnary(prefix, prefix.Operand, true);

                case PostfixUnaryExpressionSyntax postfix:
                    return EmitUnary(postfix, postfix.Operand, false);

                case AssignmentExpressionSyntax assignment:
                    return EmitAssignment(assignment);

                case ObjectCreationExpressionSyntax objectCreation:
                    return EmitObjectCreation(objectCreation, objectCreation.ArgumentList, objectCreation.Initializer);
                case ImplicitObjectCreationExpressionSyntax implicitCreation:
                    return EmitObjectCreation(implicitCreation, implicitCreation.ArgumentList, implicitCreation.Initializer);

                case ArrayCreationExpressionSyntax arrayCreation:
                    return EmitArrayCreation(arrayCreation.Initializer, arrayCreation);

                case ImplicitArrayCreationExpressionSyntax implicitArray:
                    return EmitArrayCreation(implicitArray.Initializer, implicitArray);

                case AwaitExpressionSyntax await:
                    return EmitAwait(await);

                case AnonymousFunctionExpressionSyntax lambda
                    when TryEmitDelegateValue(lambda, GetType(lambda), lambda, out Slot delegateValue):
                    return delegateValue;

                case LiteralExpressionSyntax literal when literal.IsKind(SyntaxKind.DefaultLiteralExpression):
                    return EmitDefaultValueSlot(GetType(literal));

                case TupleExpressionSyntax tuple:
                    return EmitTuple(tuple);

                case ElementAccessExpressionSyntax elementAccess:
                    return TryEmitRange(elementAccess, out Slot range) ? range : EmitElementRead(elementAccess);

                case ThrowExpressionSyntax throwExpression:
                    EmitThrow(throwExpression.Expression, throwExpression);
                    return NewSlot(Substitute(GetTypeInfo(throwExpression).ConvertedType) ?? _objectType, "thrown");

                case CheckedExpressionSyntax checkedExpression:
                    return EmitExpression(checkedExpression.Expression);


                case CastExpressionSyntax cast:
                    return EmitCast(cast);

                case ConditionalExpressionSyntax conditional:
                    return EmitConditional(conditional);

                case SwitchExpressionSyntax switchExpression:
                    return EmitSwitchExpression(switchExpression);

                case InterpolatedStringExpressionSyntax interpolated:
                    return EmitInterpolatedString(interpolated);

                case TypeOfExpressionSyntax typeOf:
                    return EmitTypeOf(typeOf);

                case IsPatternExpressionSyntax isPattern:
                    return EmitIsPattern(isPattern);

                case AnonymousObjectCreationExpressionSyntax anonymous:
                    return EmitAnonymousObject(anonymous);

                case WithExpressionSyntax with:
                    return EmitWith(with);

                case ConditionalAccessExpressionSyntax conditionalAccess:
                    return EmitConditionalAccess(conditionalAccess);

                case MemberBindingExpressionSyntax _:
                case ElementBindingExpressionSyntax _:
                    return EmitConditionalAccessValue(expression, _conditionalReceiver,
                        expression.FirstAncestorOrSelf<ConditionalAccessExpressionSyntax>());
            }

            AddError(expression is RefExpressionSyntax
                ? "'ref' is only supported for arguments and for the first value of a 'ref' variable."
                : $"Unsupported expression '{expression.Kind()}'.", expression);
            return NewSlot(GetType(expression) ?? _objectType, "bad");
        }

        private Slot EmitIdentifier(IdentifierNameSyntax identifier)
        {
            ISymbol symbol = GetSymbolInfo(identifier).Symbol;

            if (symbol is ILocalSymbol || symbol is IParameterSymbol || symbol is IRangeVariableSymbol)
            {
                if (TryGetVariable(symbol, out LValue variable))
                    return variable.Get(true);

                AddError($"Unable to resolve the local variable '{identifier.Identifier.ValueText}'.", identifier);
                return NewSlot(GetType(identifier) ?? _objectType, "bad");
            }

            if (IsUdonBehaviourField(symbol))
                return Rebox(_remoteReceiver ?? _thisSlot, GetType(identifier));

            if (TryGetStaticSlot(symbol, out Slot staticSlot))
                return MaybeCloneStruct(staticSlot);

            if (symbol is IEventSymbol remoteEvent && IsRemoteMemberOf(remoteEvent))
                return EmitReadBehaviourMember(_remoteReceiver, remoteEvent, remoteEvent.Type, identifier);

            if (symbol is IEventSymbol eventSymbol && _fieldSlots.TryGetValue(eventSymbol, out Slot eventSlot))
                return eventSlot;

            if (symbol is IEventSymbol objectEvent && TryGetObjectEvent(objectEvent, _thisSlot, false, out LValue eventLValue))
                return eventLValue.Get(true);

            if (symbol is IFieldSymbol field)
            {
                // Inside an inlined body 'this' is the other behaviour, so its fields live in its heap.
                if (IsRemoteMemberOf(field))
                    return EmitReadBehaviourField(_remoteReceiver, field, identifier);

                if (_fieldSlots.TryGetValue(field, out Slot fieldSlot))
                    return MaybeCloneStruct(fieldSlot);

                if (TryGetStructThisField(field, out int thisFieldIndex))
                {
                    Slot result = NewSlot(field.Type, "field");
                    PushObjectArrayIndex(_thisSlot, thisFieldIndex, result);
                    return MaybeCloneStruct(result);
                }

                // A bare identifier can only refer to a member of 'this'.
                Slot instance = field.IsStatic ? null : _thisSlot;
                return ReadExternMember(instance, UdonExternSignatures.FieldGet(field), field.Type, identifier);
            }

            if (symbol is IPropertySymbol property)
            {
                if (TryGetOverriddenProperty(property, null, identifier, out LValue overridden))
                    return overridden.Get(true);

                if (!property.IsStatic && IsRemoteMemberOf(property))
                    return EmitRemotePropertyRead(property, identifier);

                if (!property.IsStatic && TryGetBehaviourPropertySlot(property, out Slot propertyValueSlot))
                    return MaybeCloneStruct(propertyValueSlot);

                if (IsVirtualObjectProperty(property))
                    return ObjectPropertyLValue(_thisSlot, property, identifier).Get(true);

                if (IsInterfaceMember(property))
                    return EmitClosedWorldPropertyGet(property, _thisSlot, identifier);

                if (TryGetStructThisProperty(property, out StructFieldLValue structProperty))
                    return structProperty.Get(true);

                // Implicit 'this' property with an explicit accessor body.
                if (GetBackingField(property) == null && AccessorHasBody(property.GetMethod))
                {
                    Slot accessorInstance = property.IsStatic ? null : _thisSlot;
                    return Unshare(InlineMethod(property.GetMethod, accessorInstance, new List<Slot>(), identifier));
                }

                // Inherited Unity members such as transform, gameObject and enabled.
                Slot instance = property.IsStatic ? null : _thisSlot;
                return ReadExternMember(instance, UdonExternSignatures.PropertyGet(property), property.Type, identifier);
            }

            AddError($"Unsupported identifier '{identifier.Identifier.ValueText}'.", identifier);
            return NewSlot(GetType(identifier) ?? _objectType, "bad");
        }

        /// <summary>A behaviour and its <c>udonBehaviour</c> are the same thing in the program.</summary>
        private static bool IsUdonBehaviourField(ISymbol symbol) =>
            symbol is IFieldSymbol { Name: "udonBehaviour" } && symbol.ContainingType?.ToDisplayString() == BetterUdonBaseTypeName;

        private Slot ReadExternMember(Slot instance, string signature, ITypeSymbol type, SyntaxNode node)
        {
            Slot result = NewSlot(type, "memb");
            if (instance != null)
                _asm.Push(instance);

            _asm.Push(result);
            Extern(signature, "member read");
            return result;
        }

        private Slot EmitMemberAccess(MemberAccessExpressionSyntax memberAccess)
        {
            ISymbol symbol = GetSymbolInfo(memberAccess).Symbol;
            ExpressionSyntax receiverSyntax = memberAccess.Expression;
            bool isStatic = symbol is IFieldSymbol f && f.IsStatic || symbol is IPropertySymbol p && p.IsStatic;

            if (symbol == null)
            {
                // A private member of another behaviour has no symbol here, only a candidate; name the
                // real problem instead of reporting an unsupported expression.
                ISymbol candidate = GetSymbolInfo(memberAccess).CandidateSymbols.FirstOrDefault();

                if (candidate is IFieldSymbol candidateField && DerivesFromBetterUdon(candidateField.ContainingType))
                {
                    AddError($"'{candidateField.Name}' is not accessible from another behaviour because it is not public.", memberAccess);
                    return NewSlot(candidateField.Type, "bad");
                }
            }

            if (IsUdonBehaviourField(symbol))
                return Rebox(IsBehaviourReceiver(receiverSyntax) ? _remoteReceiver ?? _thisSlot : EmitExpression(receiverSyntax), GetType(memberAccess));

            if (TryGetStaticSlot(symbol, out Slot staticSlot))
                return MaybeCloneStruct(staticSlot);

            if (symbol is IEventSymbol otherEvent && !otherEvent.IsStatic && DerivesFromBetterUdon(otherEvent.ContainingType) &&
                (IsRemoteMemberOf(otherEvent) || !IsBehaviourReceiver(receiverSyntax)))
            {
                Slot eventOwner = IsBehaviourReceiver(receiverSyntax) ? _remoteReceiver : EmitExpression(receiverSyntax);
                return EmitReadBehaviourMember(eventOwner, otherEvent, otherEvent.Type, memberAccess);
            }

            if (symbol is IEventSymbol eventSymbol && IsBehaviourReceiver(receiverSyntax) &&
                _fieldSlots.TryGetValue(eventSymbol, out Slot eventSlot))
                return eventSlot;

            if (symbol is IEventSymbol objectEvent &&
                TryGetObjectEvent(objectEvent, EmitExpression(receiverSyntax), false, out LValue eventLValue))
                return eventLValue.Get(true);

            if (symbol is IFieldSymbol field)
            {
                // Inside an inlined remote body every member of 'this' belongs to the receiver.
                if (IsBehaviourReceiver(receiverSyntax) && IsRemoteMemberOf(field))
                    return EmitReadBehaviourField(_remoteReceiver, field, memberAccess);

                if (_fieldSlots.TryGetValue(field, out Slot fieldSlot) && IsBehaviourReceiver(receiverSyntax))
                    return MaybeCloneStruct(fieldSlot);

                if (UdonTypeSystem.HasLayout(Substitute(field.ContainingType)))
                {
                    ITypeSymbol structType = Substitute(field.ContainingType);
                    Slot container = EmitStructContainer(receiverSyntax, structType);
                    StructLayout layout = GetStructLayout(structType);
                    int index = layout?.GetIndex(field) ?? -1;

                    if (index < 0)
                    {
                        AddError($"Field '{field.Name}' is not part of the struct layout.", memberAccess);
                        return NewSlot(field.Type, "bad");
                    }

                    Slot result = NewSlot(field.Type, "field");
                    PushObjectArrayIndex(container, index, result);
                    return MaybeCloneStruct(result);
                }

                // Fields of another BetterUdon behaviour live in that behaviour's own heap, so they are
                // read through its public variables instead of an extern member access.
                if (!isStatic && DerivesFromBetterUdon(field.ContainingType))
                    return EmitReadBehaviourField(EmitExpression(receiverSyntax), field, memberAccess);

                Slot instance = isStatic ? null : EmitExpression(receiverSyntax);
                return ReadExternMember(instance, UdonExternSignatures.FieldGet(field), field.Type, memberAccess);
            }

            if (symbol is IPropertySymbol property)
            {
                if (property.ContainingType.IsAnonymousType)
                    return ReadAnonymousPart(EmitExpression(receiverSyntax), property);

                if (TryEmitTaskProperty(property, () => EmitExpression(receiverSyntax), memberAccess, out Slot taskProperty))
                    return taskProperty;

                if (TryEmitNullableMember(property, receiverSyntax, memberAccess, out Slot nullableMember))
                    return nullableMember;

                if (TryGetDictionaryPairValue(property, receiverSyntax, out Slot pairValue))
                    return MaybeCloneStruct(pairValue);

                if (TryEmitNameOfType(property, receiverSyntax, out Slot typeName))
                    return typeName;

                if (property.IsIndexer)
                {
                    AddError("Indexers are not supported, use an array or a field instead.", memberAccess);
                    return NewSlot(property.Type, "bad");
                }

                if (IsBehaviourReceiver(receiverSyntax) &&
                    TryGetOverriddenProperty(property, receiverSyntax, memberAccess, out LValue overridden))
                    return overridden.Get(true);

                // Inside an inlined remote body, 'this.Prop' is the receiver's property. Any other
                // receiver (child.gameObject) keeps its own object, even for an inherited member.
                if (!property.IsStatic && IsBehaviourReceiver(receiverSyntax) && IsRemoteMemberOf(property))
                    return EmitRemotePropertyRead(property, memberAccess);

                // Auto properties declared on the behaviour itself compile to their backing field. Another
                // instance of the same type has its own heap.
                if (!property.IsStatic && IsBehaviourReceiver(receiverSyntax) && TryGetBehaviourPropertySlot(property, out Slot propertySlot))
                    return MaybeCloneStruct(propertySlot);

                if (NeedsClosedWorldPropertyDispatch(property, receiverSyntax))
                    return EmitClosedWorldPropertyGet(property, EmitExpression(receiverSyntax), memberAccess);

                // A property on another behaviour is read from its heap (auto property) or by inlining
                // its accessor with that behaviour as 'this'.
                if (!property.IsStatic && !IsBehaviourReceiver(receiverSyntax) && DerivesFromBetterUdon(property.ContainingType))
                {
                    Slot receiver = EmitExpression(receiverSyntax);

                    if (GetBackingField(property) != null)
                        return EmitReadBehaviourMember(receiver, property, property.Type, memberAccess);

                    if (AccessorHasBody(property.GetMethod))
                        return MaybeCloneStruct(InlineRemoteMethod(property.GetMethod, receiver, new List<Slot>(), memberAccess));

                    AddError($"'{property.Name}' is a property of another behaviour that has no body to inline.", memberAccess);
                    return NewSlot(property.Type, "bad");
                }

                if (IsCollectionProperty(property))
                    return EmitCollectionProperty(EmitExpression(receiverSyntax), property, memberAccess);

                if (IsEnumerator(property.ContainingType))
                    return ReadEnumeratorValue(EmitExpression(receiverSyntax), property);

                if (!property.IsStatic && IsMultidimensional(GetType(receiverSyntax)) &&
                    TryEmitGridProperty(EmitExpression(receiverSyntax), property, memberAccess, out Slot gridProperty))
                    return gridProperty;

                // Properties that declare their own accessor body are inlined like methods.
                if (GetBackingField(property) == null && AccessorHasBody(property.GetMethod))
                {
                    Slot accessorInstance = property.IsStatic ? null : EmitMethodReceiver(receiverSyntax, property.GetMethod);
                    return Unshare(InlineMethod(property.GetMethod, accessorInstance, new List<Slot>(), memberAccess));
                }

                if (UdonTypeSystem.HasLayout(Substitute(property.ContainingType)))
                {
                    if (!TryGetBackingField(property, out _))
                    {
                        AddError($"Struct property '{property.Name}' must be an auto property to be compiled.", memberAccess);
                        return NewSlot(property.Type, "bad");
                    }

                    IFieldSymbol backing = GetBackingField(property);
                    ITypeSymbol structType = Substitute(property.ContainingType);
                    Slot container = EmitStructContainer(receiverSyntax, structType);
                    StructLayout layout = GetStructLayout(structType);
                    int index = layout?.GetIndex(backing) ?? -1;

                    Slot result = NewSlot(property.Type, "prop");
                    PushObjectArrayIndex(container, index, result);
                    return MaybeCloneStruct(result);
                }

                if (IsBehaviourReceiver(receiverSyntax) && property.Name == "enabled" && property.IsStatic == false)
                {
                    Slot instanceValue = EmitExpression(receiverSyntax);
                    return ReadExternMember(instanceValue, UdonExternSignatures.PropertyGet(property), property.Type, memberAccess);
                }

                Slot instance = isStatic ? null : EmitExpression(receiverSyntax);
                return ReadExternMember(instance, UdonExternSignatures.PropertyGet(property), property.Type, memberAccess);
            }

            AddError($"Unsupported member access '{memberAccess}'.", memberAccess);
            return NewSlot(GetType(memberAccess) ?? _objectType, "bad");
        }

        private bool IsBehaviourReceiver(ExpressionSyntax expression)
        {
            expression = Unwrap(expression);
            return expression is ThisExpressionSyntax || expression is BaseExpressionSyntax;
        }

        private Slot EmitStructContainer(ExpressionSyntax receiverSyntax, ITypeSymbol structType)
        {
            if (TryEmitLValue(receiverSyntax, out LValue receiver))
                return receiver.Get(false);

            return EmitExpression(receiverSyntax);
        }

        private Slot EmitBinary(BinaryExpressionSyntax binary)
        {
            RejectAnonymousComparison(binary);

            SyntaxKind kind = binary.Kind();

            if (kind == SyntaxKind.LogicalAndExpression || kind == SyntaxKind.LogicalOrExpression)
                return EmitShortCircuit(binary, kind == SyntaxKind.LogicalAndExpression);

            if (binary.IsKind(SyntaxKind.CoalesceExpression))
                return EmitCoalesce(binary);

            if (binary.IsKind(SyntaxKind.IsExpression))
                return EmitTypeTest(binary, false);

            if (binary.IsKind(SyntaxKind.AsExpression))
                return EmitTypeTest(binary, true);

            if (GetType(binary) is ITypeSymbol { TypeKind: TypeKind.Delegate } delegateType)
            {
                Slot first = Hold(EmitDelegateOperand(binary.Left, delegateType), MayHaveSideEffects(binary.Right));
                return EmitDelegateUpdate(first, EmitDelegateOperand(binary.Right, delegateType), kind == SyntaxKind.AddExpression);
            }

            if (TryEmitTypeComparison(binary, out Slot sameType))
                return sameType;

            Slot left = Hold(EmitExpression(binary.Left), MayHaveSideEffects(binary.Right));
            Slot right = EmitExpression(binary.Right);

            if (TryEmitLiftedBinary(binary, left, right, out Slot lifted))
                return lifted;

            IMethodSymbol operatorMethod = GetSymbolInfo(binary).Symbol as IMethodSymbol;
            ITypeSymbol leftType = GetType(binary.Left);

            // Structs without an operator overload compare member-wise, like C# does.
            if (operatorMethod == null &&
                UdonTypeSystem.IsUserStruct(leftType) &&
                (kind == SyntaxKind.EqualsExpression || kind == SyntaxKind.NotEqualsExpression))
            {
                return EmitStructEquality(left, right, leftType, kind == SyntaxKind.NotEqualsExpression, binary);
            }

            if (operatorMethod == null)
            {
                ITypeSymbol leftReference = GetType(binary.Left);
                ITypeSymbol rightReference = GetType(binary.Right);

                if ((kind == SyntaxKind.EqualsExpression || kind == SyntaxKind.NotEqualsExpression) &&
                    (IsReferenceType(leftReference) || leftReference?.TypeKind == TypeKind.Delegate ||
                     IsReferenceType(rightReference) || rightReference?.TypeKind == TypeKind.Delegate))
                {
                    string comparison = kind == SyntaxKind.EqualsExpression ? "op_Equality" : "op_Inequality";
                    return EmitBinaryOperator(left, right, _objectType, comparison, _boolType, binary);
                }

                AddError($"Unable to resolve the operator '{binary.OperatorToken.ValueText}'.", binary);
                return NewSlot(GetType(binary) ?? _objectType, "bad");
            }

            if (IsRecordMember(operatorMethod))
            {
                bool withNull = Unwrap(binary.Left).IsKind(SyntaxKind.NullLiteralExpression) ||
                                Unwrap(binary.Right).IsKind(SyntaxKind.NullLiteralExpression);
                Slot equal = withNull
                    ? EmitBinaryOperator(left, right, _objectType, "op_Equality", _boolType, binary)
                    : EmitObjectEquality(left, right, Substitute(operatorMethod.ContainingType), binary);
                return kind == SyntaxKind.EqualsExpression ? equal : EmitLogicalNot(equal);
            }

            if (IsUserDefinedMethod(operatorMethod))
                return InlineMethod(operatorMethod, null, new List<Slot> { left, right }, binary);

            // Delegates are invocation arrays. C# compares their method, target and closure entries,
            // not just the heap reference, so list/dictionary membership behaves like C#.
            if ((kind == SyntaxKind.EqualsExpression || kind == SyntaxKind.NotEqualsExpression) &&
                (leftType?.TypeKind == TypeKind.Delegate || GetType(binary.Right)?.TypeKind == TypeKind.Delegate))
            {
                Slot equal = EmitDelegateEquality(left, right, binary);
                return kind == SyntaxKind.EqualsExpression ? equal : EmitLogicalNot(equal);
            }

            return EmitPredefinedOperator(operatorMethod, left, right, binary);
        }

        private Slot EmitStructEquality(Slot left, Slot right, ITypeSymbol structType, bool negate, SyntaxNode node)
        {
            if (FindStructEquals(structType) is IMethodSymbol equals)
            {
                Slot equal = InlineMethod(equals, left, new List<Slot> { right }, node);
                return negate ? EmitLogicalNot(equal) : equal;
            }

            Slot result = NewSlot(_boolType, "structEq");
            Copy(ConstantSlot(_boolType, !negate), result);

            StructLayout layout = GetStructLayout(structType);

            if (layout == null || layout.Fields.Count == 0)
                return result;

            string differentLabel = NewLabel("seDiff");
            string endLabel = NewLabel("seEnd");

            foreach (IFieldSymbol field in layout.Fields)
            {
                int index = layout.GetIndex(field);

                Slot leftField = NewSlot(field.Type);
                PushObjectArrayIndex(left, index, leftField);

                Slot rightField = NewSlot(field.Type);
                PushObjectArrayIndex(right, index, rightField);

                Slot equal = UdonTypeSystem.IsUserStruct(field.Type)
                    ? EmitStructEquality(leftField, rightField, field.Type, false, node)
                    : EmitBinaryOperator(leftField, rightField, field.Type, "op_Equality", _boolType, node);

                _asm.JumpIfFalse(equal, differentLabel);
            }

            _asm.Jump(endLabel);

            _asm.MarkLabel(differentLabel);
            Copy(ConstantSlot(_boolType, negate), result);

            _asm.MarkLabel(endLabel);
            return result;
        }

        private Slot EmitBinaryOperator(Slot left, Slot right, ITypeSymbol operandType, string roslynOperator, ITypeSymbol resultType, SyntaxNode node)
        {
            if (UdonTypeSystem.IsNullable(operandType, out ITypeSymbol underlying))
                return EmitLiftedOperator(left, right, underlying, roslynOperator, StripNullable(resultType), node);

            if (TryEmitNumericOperator(left, right, operandType, roslynOperator, resultType, node, out Slot calculated))
                return calculated;

            string signature = UdonExternSignatures.BuiltinOperator(operandType, roslynOperator, operandType, resultType, false);

            Slot result = NewSlot(resultType, "op");
            _asm.Push(ConvertTo(left, operandType));
            _asm.Push(ConvertTo(right, operandType));
            _asm.Push(result);
            Extern(signature, $"operator '{roslynOperator}'");
            return result;
        }

        private Slot EmitShortCircuit(BinaryExpressionSyntax binary, bool isAnd)
        {
            Slot result = NewSlot(_boolType, "logic");
            string endLabel = NewLabel("scEnd");

            Slot left = EmitCondition(binary.Left);
            _asm.Copy(left, result);

            // && : if !left jump end;  || : if left jump end
            if (isAnd)
            {
                _asm.JumpIfFalse(result, endLabel);
            }
            else
            {
                // Udon only has JUMP_IF_FALSE, so a true left side falls through to the jump.
                string rightLabel = NewLabel("scRight");
                _asm.JumpIfFalse(result, rightLabel);
                _asm.Jump(endLabel);
                _asm.MarkLabel(rightLabel);
            }

            Slot right = EmitCondition(binary.Right);
            _asm.Copy(right, result);

            _asm.MarkLabel(endLabel);
            return result;
        }

        private Slot EmitCoalesce(BinaryExpressionSyntax binary)
        {
            Slot result = NewSlot(GetType(binary) ?? _objectType, "coal");
            string endLabel = NewLabel("coalEnd");
            string rightLabel = NewLabel("coalRight");

            Slot left = EmitExpression(binary.Left);
            Slot isNull = EmitBinaryOperator(left, ConstantSlot(_objectType, null), _objectType, "op_Equality", _boolType, binary);
            _asm.JumpIfFalse(isNull, rightLabel);

            Slot right = EmitExpression(binary.Right);
            Copy(ConvertTo(right, result.Type), result);
            _asm.Jump(endLabel);

            _asm.MarkLabel(rightLabel);
            Copy(ConvertTo(left, result.Type), result);
            _asm.MarkLabel(endLabel);

            return result;
        }

        private Slot EmitUnary(ExpressionSyntax node, ExpressionSyntax operandSyntax, bool isPrefix)
        {
            SyntaxKind kind = node.Kind();

            if (kind == SyntaxKind.UnaryPlusExpression)
                return EmitExpression(operandSyntax);

            if (kind == SyntaxKind.PreIncrementExpression || kind == SyntaxKind.PreDecrementExpression ||
                kind == SyntaxKind.PostIncrementExpression || kind == SyntaxKind.PostDecrementExpression)
            {
                return EmitIncrement(node, operandSyntax, kind, isPrefix);
            }

            Slot operand = EmitExpression(operandSyntax);
            IMethodSymbol operatorMethod = GetSymbolInfo(node).Symbol as IMethodSymbol;

            if (operatorMethod == null)
            {
                AddError($"Unable to resolve unary operator '{node}'.", node);
                return NewSlot(GetType(node) ?? _objectType, "bad");
            }

            // The operator's own type, not the operand's: '-b' on a byte is an int negation.
            ITypeSymbol operandType = Substitute(operatorMethod.Parameters[0].Type);

            if (UdonTypeSystem.IsNullable(GetType(operandSyntax), out ITypeSymbol underlying))
                return EmitLiftedUnary(node, operand, underlying, operatorMethod);

            if (IsUserDefinedMethod(operatorMethod))
                return InlineMethod(operatorMethod, null, new List<Slot> { operand }, node);

            if (operatorMethod.Name == "op_UnaryNegation" && IsWhole(operandType) && IsChecked(node))
                return EmitCheckedOperator(ZeroFor(operandType), operand, operandType, "op_Subtraction");

            if (operatorMethod.Name == "op_OnesComplement")
                return EmitComplement(operand, operandType, node);

            string signature = UdonExternSignatures.Operator(operatorMethod);

            Slot result = NewSlot(operatorMethod.ReturnType, "unop");
            _asm.Push(ConvertTo(operand, operandType));
            _asm.Push(result);
            Extern(signature, "unary operator");
            return result;
        }

        private Slot EmitIncrement(ExpressionSyntax node, ExpressionSyntax operandSyntax, SyntaxKind kind, bool isPrefix)
        {
            LValue target = EmitLValue(operandSyntax);
            if (target == null)
            {
                AddError(DescribeUnassignable(operandSyntax), node);
                return NewSlot(_intType, "bad");
            }

            Slot oldValue = target.Get(false);
            ITypeSymbol type = target.Type;

            Slot newValue;

            if (UdonTypeSystem.IsNullable(type, out ITypeSymbol underlying))
            {
                string liftedName = kind == SyntaxKind.PreIncrementExpression || kind == SyntaxKind.PostIncrementExpression
                    ? "op_Addition"
                    : "op_Subtraction";
                ITypeSymbol promoted = PromotedType(underlying);

                if (GetSymbolInfo(node).Symbol is IMethodSymbol liftedOperator && IsUserDefinedMethod(liftedOperator))
                    newValue = EmitLiftedUserOperator(liftedOperator, new List<Slot> { oldValue }, node);
                else
                    newValue = ConvertResult(EmitLiftedOperator(oldValue, OneFor(promoted), promoted, liftedName, promoted, node), type, node);
            }
            else if (GetSymbolInfo(node).Symbol is IMethodSymbol userOperator && IsUserDefinedMethod(userOperator))
            {
                oldValue = MaybeCloneStruct(oldValue);
                newValue = InlineMethod(userOperator, null, new List<Slot> { oldValue }, node);
            }
            else
            {
                // C# increments the types narrower than int as int and converts the result back.
                ITypeSymbol operandType = PromotedType(type);
                Slot one = OneFor(operandType);
                string operatorName = kind == SyntaxKind.PreIncrementExpression || kind == SyntaxKind.PostIncrementExpression
                    ? "op_Addition"
                    : "op_Subtraction";

                newValue = ConvertResult(EmitBinaryOperator(oldValue, one, operandType, operatorName, operandType, node), type, node);
            }

            string joinLabel = NewLabel("incJoin");
            Slot result = NewSlot(type, "inc");

            if (isPrefix)
            {
                target.Set(newValue);
                Copy(newValue, result);
            }
            else
            {
                Copy(oldValue, result);
                Slot oldCopy = NewSlot(type, "incOld");
                Copy(oldValue, oldCopy);
                target.Set(newValue);
                Copy(oldCopy, result);
            }

            _asm.MarkLabel(joinLabel);
            return result;
        }

        private static bool IsNarrowerThanInt(ITypeSymbol type)
        {
            switch (type.SpecialType)
            {
                case SpecialType.System_Byte:
                case SpecialType.System_SByte:
                case SpecialType.System_Int16:
                case SpecialType.System_UInt16:
                case SpecialType.System_Char:
                    return true;
                default:
                    return false;
            }
        }

        private Slot OneFor(ITypeSymbol type)
        {
            switch (type.SpecialType)
            {
                case SpecialType.System_Single: return ConstantSlot(type, 1f);
                case SpecialType.System_Double: return ConstantSlot(type, 1d);
                case SpecialType.System_UInt32: return ConstantSlot(type, 1u);
                case SpecialType.System_Int64: return ConstantSlot(type, 1L);
                case SpecialType.System_UInt64: return ConstantSlot(type, 1UL);
                case SpecialType.System_Decimal: return ConstantSlot(type, 1m);
                default: return ConstantSlot(type, 1);
            }
        }

        private Slot EmitAssignment(AssignmentExpressionSyntax assignment)
        {
            if (IsDeconstruction(assignment))
                return EmitDeconstruction(assignment);

            if (TryEmitEventAccessor(assignment))
                return null;

            LValue target = EmitHeldLValue(assignment.Left, MayHaveSideEffects(assignment.Right));

            if (target == null)
            {
                AddError(DescribeUnassignable(assignment.Left), assignment);
                return NewSlot(GetType(assignment) ?? _objectType, "bad");
            }

            if (assignment.IsKind(SyntaxKind.SimpleAssignmentExpression))
            {
                if (TryEmitDelegateAssignment(target, assignment.Right, assignment))
                    return target.Get(true);

                Slot value = EmitExpression(assignment.Right);

                if (value == null)
                {
                    AddError($"Unable to evaluate the right-hand side of '{assignment.Left}'.", assignment);
                    return null;
                }

                return EmitStore(target, value, assignment);
            }

            if (assignment.IsKind(SyntaxKind.AddAssignmentExpression) &&
                TryEmitDelegateAdd(target, assignment.Right, true, assignment))
                return target.Get(true);

            if (assignment.IsKind(SyntaxKind.SubtractAssignmentExpression) &&
                TryEmitDelegateAdd(target, assignment.Right, false, assignment))
                return target.Get(true);

            if (assignment.IsKind(SyntaxKind.CoalesceAssignmentExpression))
            {
                // a ??= b  ->  if (a == null) a = b
                Slot currentValue = target.Get(false);
                Slot coalesced = NewSlot(target.Type, "coalAssign");
                Copy(currentValue, coalesced);
                string endLabel = NewLabel("coalAssignEnd");

                Slot isNull = EmitBinaryOperator(currentValue, ConstantSlot(_objectType, null), _objectType, "op_Equality", _boolType, assignment);
                _asm.JumpIfFalse(isNull, endLabel);

                Slot assigned = ConvertTo(EmitCollectionArgument(assignment.Right, target.Type), target.Type);
                target.Set(assigned);
                Copy(assigned, coalesced);

                _asm.MarkLabel(endLabel);
                return coalesced;
            }

            Slot current = Hold(target.Get(true), MayHaveSideEffects(assignment.Right));

            if (target.Type?.TypeKind == TypeKind.Delegate)
            {
                bool add = assignment.IsKind(SyntaxKind.AddAssignmentExpression);
                return EmitStore(target, EmitDelegateUpdate(current, EmitDelegateOperand(assignment.Right, target.Type), add), assignment);
            }

            Slot rightValue = EmitExpression(assignment.Right);

            IMethodSymbol operatorMethod = GetSymbolInfo(assignment).Symbol as IMethodSymbol;

            // a += b is a = a + b, and compound assignment on arrays works on the element in place.
            Slot newValue;
            if (UdonTypeSystem.IsNullable(target.Type, out ITypeSymbol underlying))
            {
                if (operatorMethod == null || operatorMethod.Parameters.Length != 2)
                {
                    AddError($"'{assignment.OperatorToken.ValueText}' is not supported on '{target.Type}'.", assignment);
                    return target.Get(true);
                }

                newValue = IsUserDefinedMethod(operatorMethod)
                    ? EmitLiftedUserOperator(operatorMethod, new List<Slot> { current, rightValue }, assignment)
                    : EmitLiftedOperator(current, rightValue, StripNullable(Substitute(operatorMethod.Parameters[0].Type)),
                    operatorMethod.Name, StripNullable(operatorMethod.ReturnType), assignment);
            }
            else if (IsUserDefinedMethod(operatorMethod))
            {
                newValue = InlineMethod(operatorMethod, null, new List<Slot> { current, rightValue }, assignment);
            }
            else if (operatorMethod != null && operatorMethod.Parameters.Length == 2)
            {
                // The operator can work in a wider type than the variable: 'b += 10' on a byte adds as
                // int and converts the sum back.
                newValue = EmitPredefinedOperator(operatorMethod, current, rightValue, assignment);
            }
            else
            {
                string opName = GetCompoundOperatorName(assignment.Kind());
                if (opName == null)
                {
                    AddError($"Unsupported compound assignment '{assignment.OperatorToken.ValueText}'.", assignment);
                    return target.Get(true);
                }

                newValue = EmitBinaryOperator(current, rightValue, target.Type, opName, target.Type, assignment);
            }

            return EmitStore(target, MayOverflowOnStore(assignment) ? ConvertResult(newValue, target.Type, assignment) : newValue, assignment);
        }

        /// <summary>
        /// Writes the value and returns it as the value of the assignment. The target is not read back:
        /// C# does not run a property's getter for <c>P = value</c>.
        /// </summary>
        private Slot EmitStore(LValue target, Slot value, AssignmentExpressionSyntax assignment)
        {
            if (IsResultDiscarded(assignment))
            {
                Move(value, target.Set);
                return value;
            }

            Slot converted = ConvertTo(value, target.Type);
            target.Set(converted);
            return converted;
        }

        private static string GetCompoundOperatorName(SyntaxKind kind)
        {
            switch (kind)
            {
                case SyntaxKind.AddAssignmentExpression: return "op_Addition";
                case SyntaxKind.SubtractAssignmentExpression: return "op_Subtraction";
                case SyntaxKind.MultiplyAssignmentExpression: return "op_Multiply";
                case SyntaxKind.DivideAssignmentExpression: return "op_Division";
                case SyntaxKind.ModuloAssignmentExpression: return "op_Modulus";
                case SyntaxKind.AndAssignmentExpression: return "op_BitwiseAnd";
                case SyntaxKind.OrAssignmentExpression: return "op_BitwiseOr";
                case SyntaxKind.ExclusiveOrAssignmentExpression: return "op_ExclusiveOr";
                case SyntaxKind.LeftShiftAssignmentExpression: return "op_LeftShift";
                case SyntaxKind.RightShiftAssignmentExpression: return "op_RightShift";
                default: return null;
            }
        }

        private Slot EmitConditional(ConditionalExpressionSyntax conditional)
        {
            ITypeSymbol resultType = GetType(conditional);
            Slot result = NewSlot(resultType, "cond");
            string elseLabel = NewLabel("condElse");
            string endLabel = NewLabel("condEnd");

            Slot condition = EmitCondition(conditional.Condition);
            _asm.JumpIfFalse(condition, elseLabel);

            Slot whenTrue = EmitExpression(conditional.WhenTrue);
            Copy(ConvertTo(whenTrue, resultType), result);
            _asm.Jump(endLabel);

            _asm.MarkLabel(elseLabel);
            Slot whenFalse = EmitExpression(conditional.WhenFalse);
            Copy(ConvertTo(whenFalse, resultType), result);

            _asm.MarkLabel(endLabel);
            return result;
        }

        /// <summary>
        /// <c>a?.b</c> and <c>a?.M()</c>. The member is only evaluated when the receiver is not null,
        /// and the result stays at its default otherwise.
        /// </summary>
        /// <summary>The value that <c>.b</c> and <c>.M()</c> belong to while the part after <c>a?</c> is evaluated.</summary>
        private Slot _conditionalReceiver;

        private Slot EmitConditionalAccess(ConditionalAccessExpressionSyntax conditionalAccess)
        {
            ITypeSymbol resultType = GetType(conditionalAccess);
            bool isVoid = resultType == null || resultType.SpecialType == SpecialType.System_Void;

            // 'a?.VoidMethod()' does not produce a value.
            Slot result = isVoid ? null : NewSlot(resultType, "condAccess");
            string endLabel = NewLabel("caEnd");

            // The slot still holds the previous value when this runs again, for example in a loop.
            if (result != null)
                EmitDefaultValue(result, result.Type);

            Slot receiver = Hold(EmitExpression(conditionalAccess.Expression), MayHaveSideEffects(conditionalAccess.WhenNotNull));
            Slot notNull = EmitBinaryOperator(receiver, ConstantSlot(_objectType, null), _objectType, "op_Inequality", _boolType, conditionalAccess);
            _asm.JumpIfFalse(notNull, endLabel);

            // The slot of 'default(Stats?)' is a null without a type.
            if (UdonTypeSystem.IsNullable(GetType(conditionalAccess.Expression) ?? receiver.Type, out ITypeSymbol underlying))
                receiver = receiver.IsConstant ? Rebox(receiver, underlying) : ConvertTo(receiver, underlying, false);

            Slot previousReceiver = _conditionalReceiver;
            _conditionalReceiver = receiver;
            Slot value = EmitConditionalAccessValue(conditionalAccess.WhenNotNull, receiver, conditionalAccess);
            _conditionalReceiver = previousReceiver;

            if (result != null && value != null)
                Copy(ConvertTo(value, resultType), result);

            _asm.MarkLabel(endLabel);
            return result;
        }

        private Slot EmitConditionalAccessValue(ExpressionSyntax whenNotNull, Slot receiver, ConditionalAccessExpressionSyntax conditionalAccess)
        {
            if (whenNotNull is MemberBindingExpressionSyntax memberBinding)
            {
                ISymbol symbol = GetSymbolInfo(memberBinding).Symbol;

                if (symbol is IPropertySymbol property)
                {
                    return EmitPropertyFromSlot(receiver, property, conditionalAccess);
                }

                if (IsUdonBehaviourField(symbol))
                    return Rebox(receiver, GetType(memberBinding));

                if (symbol is IFieldSymbol field)
                {
                    if (UdonTypeSystem.HasLayout(receiver.Type))
                        return MaybeCloneStruct(ReadStructField(receiver, receiver.Type, field));

                    if (DerivesFromBetterUdon(field.ContainingType))
                        return EmitReadBehaviourField(receiver, field, conditionalAccess);

                    return ReadExternMember(receiver, UdonExternSignatures.FieldGet(field), field.Type, conditionalAccess);
                }

                if (symbol is IEventSymbol eventSymbol && TryGetObjectEvent(eventSymbol, receiver, false, out LValue eventLValue))
                    return eventLValue.Get(true);

                AddError($"Unable to resolve '{memberBinding}' after '?.'.", conditionalAccess);
                return NewSlot(_objectType, "bad");
            }

            if (whenNotNull is ElementBindingExpressionSyntax elementBinding)
                return EmitElementRead(elementBinding);

            // 'a?.M()', 'a?.b.c' and 'a?.b?.c' lead back here through the '.b' at their start.
            return EmitExpression(whenNotNull);
        }

        private ITypeSymbol _systemTypeSymbolCache;

        /// <summary>
        /// <c>System.Type</c> is declared in several referenced assemblies (mscorlib, netstandard, the
        /// facade assemblies), so <c>GetTypeByMetadataName</c> can return null when it is ambiguous.
        /// Falling back to a direct lookup keeps <c>typeof</c> constants typed as <c>SystemType</c>.
        /// </summary>
        private ITypeSymbol _systemTypeSymbol
        {
            get
            {
                if (_systemTypeSymbolCache != null)
                    return _systemTypeSymbolCache;

                ITypeSymbol resolved = _model.Compilation.GetTypeByMetadataName("System.Type");

                // An ambiguous lookup yields an error type rather than null.
                if (resolved == null || resolved.TypeKind == TypeKind.Error)
                {
                    resolved = null;

                    foreach (MetadataReference reference in _model.Compilation.References)
                    {
                        if (!(_model.Compilation.GetAssemblyOrModuleSymbol(reference) is IAssemblySymbol assembly))
                            continue;

                        ITypeSymbol candidate = assembly.GetTypeByMetadataName("System.Type");

                        if (candidate != null && candidate.TypeKind != TypeKind.Error)
                        {
                            resolved = candidate;
                            break;
                        }
                    }
                }

                _systemTypeSymbolCache = resolved ?? _objectType;
                return _systemTypeSymbolCache;
            }
        }

        /// <summary>
        /// <c>typeof(T)</c> becomes a heap constant holding the CLR <see cref="Type"/>, which is what
        /// Udon's <c>SystemType</c> heap values are.
        /// </summary>
        private Slot EmitTypeOf(TypeOfExpressionSyntax typeOf)
        {
            ITypeSymbol type = Substitute(GetTypeInfo(typeOf.Type).Type ?? GetSymbolInfo(typeOf.Type).Symbol as ITypeSymbol);

            if (type == null)
            {
                AddError("Unable to resolve the type inside typeof().", typeOf);
                return NewSlot(_objectType, "bad");
            }

            Type systemType = UdonTypeSystem.ToSystemType(type);

            if (systemType == null)
            {
                AddError($"typeof({type}) cannot be resolved to a runtime type.", typeOf);
                return NewSlot(_objectType, "bad");
            }

            return ConstantSlot(_systemTypeSymbol, systemType, "SystemType");
        }

        private Slot EmitTypeTest(Slot value, ITypeSymbol sourceType, ITypeSymbol targetType, SyntaxNode node)
        {
            if (targetType == null)
                return ConstantSlot(_boolType, false);

            if (value != null && _structsInObjects.TryGetValue(value, out ITypeSymbol structType))
                sourceType = structType;

            if (UdonTypeSystem.IsNullable(sourceType, out ITypeSymbol underlying))
                return SymbolEqualityComparer.Default.Equals(underlying, StripNullable(targetType))
                    ? EmitIsNotNull(value, node)
                    : ConstantSlot(_boolType, false);

            if (TryEmitObjectTypeTest(value, sourceType, targetType, node, out Slot objectResult))
                return objectResult;

            if (targetType.SpecialType != SpecialType.System_Object && targetType.TypeKind != TypeKind.Interface &&
                !DerivesFromBetterUdon(targetType) && NeedsRuntimeTypeTest(sourceType, targetType))
                return EmitRuntimeTypeTest(value, targetType, node);

            if (UdonTypeSystem.IsUserStruct(targetType))
                return ConstantSlot(_boolType, SymbolEqualityComparer.Default.Equals(sourceType, targetType));

            if (targetType.SpecialType == SpecialType.System_Object)
                return EmitBinaryOperator(value, ConstantSlot(_objectType, null), _objectType,
                    "op_Inequality", _boolType, node);

            if (targetType.TypeKind != TypeKind.Interface && !DerivesFromBetterUdon(targetType))
                return ConstantSlot(_boolType, IsAssignableTo(sourceType, targetType));

            return EmitBehaviourTypeTest(value, targetType, node);
        }

        private Slot EmitBehaviourTypeTest(Slot value, ITypeSymbol targetType, SyntaxNode node)
        {
            Slot result = NewSlot(_boolType, "typePattern");
            Copy(ConstantSlot(_boolType, false), result);
            string endLabel = NewLabel("typePatternEnd");
            string notNullLabel = NewLabel("typePatternNotNull");
            Slot isNull = EmitBinaryOperator(value, ConstantSlot(_objectType, null), _objectType,
                "op_Equality", _boolType, node);
            _asm.JumpIfFalse(isNull, notNullLabel);
            _asm.Jump(endLabel);
            _asm.MarkLabel(notNullLabel);

            Slot marker = EmitGetProgramVariable(value, TypeMarkerSymbol, "type pattern");
            foreach (INamedTypeSymbol candidate in GetDispatchBehaviourTypes())
            {
                if (!IsAssignableTo(candidate, targetType))
                    continue;

                Slot expected = ConstantSlot(_stringType, candidate.ToDisplayString());
                Slot matches = EmitBinaryOperator(marker, expected, _stringType, "op_Equality", _boolType, node);
                string next = NewLabel("typePatternNext");
                _asm.JumpIfFalse(matches, next);
                Copy(ConstantSlot(_boolType, true), result);
                _asm.Jump(endLabel);
                _asm.MarkLabel(next);
            }

            _asm.MarkLabel(endLabel);
            return result;
        }

        /// <summary>Count and similar properties of the collections that the compiler lowers itself.</summary>
        private bool IsCollectionProperty(IPropertySymbol property)
        {
            ITypeSymbol type = property.ContainingType;

            return TryGetListElementType(type, out _) || TryGetQueueElementType(type, out _) ||
                   TryGetStackElementType(type, out _) || TryGetHashSetElementType(type, out _) ||
                   TryGetDictionaryTypes(type, out _, out _) || TryGetDictionaryCollectionTypes(type, out _, out _, out _);
        }

        private Slot EmitCollectionProperty(Slot collection, IPropertySymbol property, SyntaxNode node)
        {
            ITypeSymbol type = OwnerOf(property, collection.Type);

            if (TryGetListElementType(type, out ITypeSymbol elementType))
                return EmitListProperty(node, property, collection, elementType);

            if (TryGetDictionaryTypes(type, out _, out _))
                return EmitDictionaryProperty(node, property, collection);

            if (TryGetDictionaryCollectionTypes(type, out _, out _, out _))
                return EmitDictionaryCollectionProperty(node, property, collection);

            if (!TryGetQueueElementType(type, out elementType) && !TryGetStackElementType(type, out elementType))
                TryGetHashSetElementType(type, out elementType);

            return EmitSequenceProperty(node, property, collection, elementType);
        }

        private Slot EmitPropertyFromSlot(Slot receiver, IPropertySymbol property, SyntaxNode node)
        {
            ITypeSymbol receiverType = receiver.Type;

            if (IsCollectionProperty(property))
                return EmitCollectionProperty(receiver, property, node);

            if (IsEnumerator(property.ContainingType))
                return ReadEnumeratorValue(receiver, property);

            if (TryEmitTaskProperty(property, () => receiver, node, out Slot taskProperty))
                return taskProperty;

            if (property.ContainingType.IsAnonymousType)
                return ReadAnonymousPart(receiver, property);

            if (IsPairType(receiverType))
                return MaybeCloneStruct(ReadPairPart(receiver, property.Name));

            if (UdonTypeSystem.IsUserClass(receiverType))
                return ObjectPropertyLValue(receiver, property, node).Get(true);

            if (UdonTypeSystem.IsUserStruct(receiverType))
            {
                if (GetBackingField(property) != null || AccessorHasBody(property.GetMethod))
                    return MaybeCloneStruct(ObjectPropertyLValue(receiver, property, node).Get(true));

                AddError($"Property '{property.Name}' has no body to evaluate here.", node);
                return NewSlot(property.Type, "bad");
            }

            if (TryEmitGridProperty(receiver, property, node, out Slot gridProperty))
                return gridProperty;

            if (receiverType is IArrayTypeSymbol && property.Name == "Length")
                return ArrayLength(receiver);

            if (property.ContainingType?.TypeKind == TypeKind.Interface ||
                (property.IsVirtual || property.IsAbstract || property.IsOverride) && !property.IsSealed)
                return EmitClosedWorldPropertyGet(property, receiver, node);

            if (DerivesFromBetterUdon(receiverType) || DerivesFromBetterUdon(property.ContainingType))
            {
                if (GetBackingField(property) != null)
                    return EmitReadBehaviourMember(receiver, property, property.Type, node);

                if (property.GetMethod != null && AccessorHasBody(property.GetMethod))
                    return MaybeCloneStruct(InlineRemoteMethod(property.GetMethod, receiver, new List<Slot>(), node));
            }

            return ReadExternMember(receiver, UdonExternSignatures.PropertyGet(property), property.Type, node);
        }

        private static IPropertySymbol FindPatternProperty(ITypeSymbol type, string name)
        {
            for (INamedTypeSymbol current = type as INamedTypeSymbol; current != null; current = current.BaseType)
            {
                foreach (IPropertySymbol property in current.GetMembers(name).OfType<IPropertySymbol>())
                {
                    if (!property.IsStatic && !property.IsIndexer)
                        return property;
                }
            }

            if (type.TypeKind == TypeKind.Interface)
            {
                foreach (IPropertySymbol property in type.AllInterfaces.Prepend((INamedTypeSymbol)type)
                             .SelectMany(i => i.GetMembers(name)).OfType<IPropertySymbol>())
                {
                    if (!property.IsStatic && !property.IsIndexer)
                        return property;
                }
            }

            return null;
        }

        private Slot EmitLogicalNot(Slot value)
        {
            string signature = UdonExternSignatures.BuiltinOperator(_boolType, "op_LogicalNot", _boolType, _boolType, true);
            Slot result = NewSlot(_boolType, "not");
            _asm.Push(value);
            _asm.Push(result);
            Extern(signature, "logical not");
            return result;
        }

        private bool IsNullExpression(ExpressionSyntax expression)
        {
            if (expression == null)
                return false;

            if (expression.IsKind(SyntaxKind.NullLiteralExpression))
                return true;

            Optional<object> constant = GetConstantValue(expression);
            return constant.HasValue && constant.Value == null;
        }

        private Slot EmitInterpolatedString(InterpolatedStringExpressionSyntax interpolated)
        {
            Slot result = null;

            foreach (InterpolatedStringContentSyntax content in interpolated.Contents)
            {
                Slot part;

                if (content is InterpolatedStringTextSyntax text)
                {
                    // ValueText keeps the doubled braces of an escaped '{{'.
                    part = ConstantSlot(_stringType, text.TextToken.ValueText.Replace("{{", "{").Replace("}}", "}"));
                }
                else if (content is InterpolationSyntax interpolation)
                {
                    Slot value = EmitExpression(interpolation.Expression);

                    if (UdonTypeSystem.IsUserEnum(value?.Type) && interpolation.FormatClause != null)
                        AddError("Formats for enum values are not supported. Convert the value to int first.", interpolation);

                    value = EmitPrintable(value, interpolation);

                    // Converting an object is a cast, which would leave a number a number.
                    if (value?.Type?.SpecialType == SpecialType.System_Object && interpolation.FormatClause == null)
                        value = EmitToString(value, value.Type, _stringType);

                    part = interpolation.FormatClause == null && interpolation.AlignmentClause == null
                        ? ConvertTo(value, _stringType)
                        : EmitFormattedInterpolation(interpolation, value);

                    // $"{text}" is empty, not null, when text is null. Longer strings get this from Concat.
                    if (interpolated.Contents.Count == 1)
                        part = EmitBinaryOperator(ConstantSlot(_stringType, string.Empty), part, _stringType, "op_Addition", _stringType, interpolated);
                }
                else
                {
                    continue;
                }

                if (result == null)
                {
                    result = NewSlot(_stringType, "interp");
                    Copy(part, result);
                }
                else
                {
                    Slot concatenated = EmitBinaryOperator(result, part, _stringType, "op_Addition", _stringType, interpolated);
                    Copy(concatenated, result);
                }
            }

            return result ?? ConstantSlot(_stringType, string.Empty);
        }

        /// <summary>Lowers <c>{value,alignment:format}</c> to <c>string.Format</c>.</summary>
        private Slot EmitFormattedInterpolation(InterpolationSyntax interpolation, Slot value)
        {
            string format = "{0";

            if (interpolation.AlignmentClause != null)
                format += "," + Convert.ToString(GetConstantValue(interpolation.AlignmentClause.Value).Value,
                    System.Globalization.CultureInfo.InvariantCulture);

            if (interpolation.FormatClause != null)
                format += ":" + interpolation.FormatClause.FormatStringToken.ValueText;

            Slot result = NewSlot(_stringType, "format");
            _asm.Push(ConstantSlot(_stringType, format + "}"));
            _asm.Push(value);
            _asm.Push(result);
            Extern("SystemString.__Format__SystemString_SystemObject__SystemString", "interpolation format");
            return result;
        }

        #endregion

        #region LValues

        private LValue EmitLValue(ExpressionSyntax expression)
        {
            if (TryEmitLValue(expression, out LValue lvalue))
                return lvalue;

            return null;
        }

        /// <summary>A variable that nothing reads, for <c>_</c>.</summary>
        private LValue DiscardLValue(ITypeSymbol type)
        {
            Slot slot = NewSlot(type, "discard");
            EmitDefaultValue(slot, type);
            return new SlotLValue(this, slot);
        }

        /// <summary>
        /// <c>this</c> in a struct. Its slot refers to the struct where it is stored, such as an array element, so
        /// <c>this = other</c> replaces the fields there.
        /// </summary>
        private LValue ThisStructLValue(Slot self)
        {
            return new CallbackLValue(self.Type,
                clone => clone ? MaybeCloneStruct(self) : self,
                value =>
                {
                    _asm.Push(ConvertTo(value, self.Type));
                    _asm.Push(self);
                    _asm.Push(IntConstant(GetStructLayout(self.Type).Fields.Count));
                    Extern("SystemArray.__Copy__SystemArray_SystemArray_SystemInt32__SystemVoid", "assigning this");
                });
        }

        private bool TryEmitLValue(ExpressionSyntax expression, out LValue lvalue)
        {
            lvalue = null;
            expression = Unwrap(expression);

            bool hold = _holdLValueOperands;
            _holdLValueOperands = false;

            switch (expression)
            {
                case ThisExpressionSyntax _:
                case BaseExpressionSyntax _:
                    lvalue = UdonTypeSystem.IsUserStruct(_thisSlot.Type) ? ThisStructLValue(_thisSlot) : new SlotLValue(this, _thisSlot);
                    return true;

                // 'out var _'
                case DeclarationExpressionSyntax { Designation: DiscardDesignationSyntax _ }:
                    lvalue = DiscardLValue(GetType(expression));
                    return true;

                case IdentifierNameSyntax identifier:
                {
                    ISymbol symbol = GetSymbolInfo(identifier).Symbol;

                    if (symbol is IDiscardSymbol discard)
                    {
                        lvalue = DiscardLValue(Substitute(discard.Type));
                        return true;
                    }

                    if (symbol is ILocalSymbol || symbol is IParameterSymbol || symbol is IRangeVariableSymbol)
                    {
                        return TryGetVariable(symbol, out lvalue);
                    }

                    if (TryGetStaticSlot(symbol, out Slot staticSlot))
                    {
                        lvalue = new SlotLValue(this, staticSlot);
                        return true;
                    }

                    if (symbol is IEventSymbol remoteEvent && IsRemoteMemberOf(remoteEvent))
                    {
                        lvalue = CreateEventLValue(remoteEvent, _remoteReceiver, identifier);
                        return true;
                    }

                    if (symbol is IEventSymbol eventSymbol && _fieldSlots.TryGetValue(eventSymbol, out Slot eventSlot))
                    {
                        lvalue = new SlotLValue(this, eventSlot);
                        return true;
                    }

                    if (symbol is IEventSymbol objectEvent && TryGetObjectEvent(objectEvent, _thisSlot, false, out lvalue))
                        return true;

                    if (symbol is IFieldSymbol remoteField && IsRemoteMemberOf(remoteField))
                    {
                        IFieldSymbol captured = remoteField;
                        lvalue = new CallbackLValue(captured.Type,
                            clone => EmitReadBehaviourField(_remoteReceiver, captured, identifier, clone),
                            value => EmitWriteBehaviourField(_remoteReceiver, captured, value, identifier));
                        return true;
                    }

                    if (symbol is IPropertySymbol overridable && TryGetOverriddenProperty(overridable, null, identifier, out lvalue))
                        return true;

                    if (symbol is IPropertySymbol remoteProperty && !remoteProperty.IsStatic && IsRemoteMemberOf(remoteProperty))
                    {
                        lvalue = CreateRemotePropertyLValue(remoteProperty, identifier);
                        return true;
                    }

                    if (symbol is IFieldSymbol field && _fieldSlots.TryGetValue(field, out Slot fieldSlot))
                    {
                        lvalue = new SlotLValue(this, fieldSlot);
                        return true;
                    }

                    if (symbol is IFieldSymbol structField && TryGetStructThisField(structField, out int structFieldIndex))
                    {
                        lvalue = new StructFieldLValue(this, _thisSlot, structFieldIndex, structField.Type);
                        return true;
                    }

                    if (symbol is IPropertySymbol propertySymbol && !propertySymbol.IsStatic &&
                        TryGetBehaviourPropertySlot(propertySymbol, out Slot behaviourPropertySlot))
                    {
                        lvalue = new SlotLValue(this, behaviourPropertySlot);
                        return true;
                    }

                    if (symbol is IPropertySymbol virtualProperty && IsVirtualObjectProperty(virtualProperty))
                    {
                        lvalue = ObjectPropertyLValue(Hold(_thisSlot, hold), virtualProperty, identifier);
                        return true;
                    }

                    if (symbol is IPropertySymbol interfaceProperty && IsInterfaceMember(interfaceProperty))
                    {
                        Slot self = _thisSlot;
                        lvalue = new CallbackLValue(interfaceProperty.Type,
                            clone => EmitClosedWorldPropertyGet(interfaceProperty, self, identifier),
                            value => EmitClosedWorldPropertySet(interfaceProperty, self, value, identifier));
                        return true;
                    }

                    if (symbol is IPropertySymbol structAutoProperty &&
                        TryGetStructThisProperty(structAutoProperty, out StructFieldLValue structProperty))
                    {
                        lvalue = structProperty;
                        return true;
                    }

                    if (symbol is IPropertySymbol accessorProperty && GetBackingField(accessorProperty) == null &&
                        (AccessorHasBody(accessorProperty.GetMethod) || AccessorHasBody(accessorProperty.SetMethod)))
                    {
                        Slot accessorReceiver = accessorProperty.IsStatic ? null : _thisSlot;
                        IPropertySymbol capturedProperty = accessorProperty;

                        lvalue = new CallbackLValue(accessorProperty.Type,
                            clone =>
                            {
                                if (!AccessorHasBody(capturedProperty.GetMethod))
                                {
                                    AddError($"'{capturedProperty.Name}' has no getter.", identifier);
                                    return NewSlot(capturedProperty.Type, "bad");
                                }

                                Slot value = InlineMethod(capturedProperty.GetMethod, accessorReceiver, new List<Slot>(), identifier);
                                return clone ? MaybeCloneStruct(value) : value;
                            },
                            newValue =>
                            {
                                if (!AccessorHasBody(capturedProperty.SetMethod))
                                {
                                    AddError($"'{capturedProperty.Name}' has no setter.", identifier);
                                    return;
                                }

                                InlineMethod(capturedProperty.SetMethod, accessorReceiver, new List<Slot> { newValue }, identifier);
                            });

                        return true;
                    }

                    // Inherited Unity members such as enabled can be assigned through this.
                    if (symbol is IPropertySymbol externProperty && externProperty.SetMethod != null)
                    {
                        Slot instance = externProperty.IsStatic ? null : _thisSlot;
                        lvalue = new ExternMemberLValue(this, instance,
                            UdonExternSignatures.PropertyGet(externProperty), UdonExternSignatures.PropertySet(externProperty), externProperty.Type);
                        return true;
                    }

                    if (symbol is IFieldSymbol externField && !externField.IsStatic)
                    {
                        lvalue = new ExternMemberLValue(this, _thisSlot,
                            UdonExternSignatures.FieldGet(externField), UdonExternSignatures.FieldSet(externField), externField.Type);
                        return true;
                    }

                    return false;
                }

                case ElementAccessExpressionSyntax _:
                case ElementBindingExpressionSyntax _:
                {
                    // The container of '?[...]' has been evaluated by the '?'.
                    ExpressionSyntax containerSyntax = (expression as ElementAccessExpressionSyntax)?.Expression;
                    BracketedArgumentListSyntax argumentList = (expression as ElementAccessExpressionSyntax)?.ArgumentList ??
                                                               ((ElementBindingExpressionSyntax)expression).ArgumentList;
                    ExpressionSyntax elementAccess = expression;
                    Slot boundContainer = _conditionalReceiver;
                    ITypeSymbol containerType = containerSyntax != null ? GetType(containerSyntax) : boundContainer.Type;
                    Func<Slot> emitContainer = () => containerSyntax != null ? EmitExpression(containerSyntax) : boundContainer;
                    int lastSideEffect = LastSideEffect(argumentList);
                    bool holdContainer = hold || lastSideEffect >= 0;

                    IPropertySymbol indexerProperty = GetSymbolInfo(elementAccess).Symbol as IPropertySymbol;
                    if (indexerProperty != null && indexerProperty.IsIndexer &&
                        (UdonTypeSystem.HasLayout(Substitute(indexerProperty.ContainingType)) ||
                         NeedsClosedWorldPropertyDispatch(indexerProperty, containerSyntax)))
                    {
                        Slot indexerReceiver = Hold(containerSyntax != null
                            ? EmitMethodReceiver(containerSyntax, indexerProperty.GetMethod)
                            : boundContainer, holdContainer);
                        List<Slot> indexerArguments = argumentList.Arguments
                            .Select((argument, i) => Hold(EmitExpression(argument.Expression), hold || i < lastSideEffect))
                            .ToList();

                        // 'base[i]' is the indexer of the base class, not the override that contains it.
                        if (containerSyntax is BaseExpressionSyntax)
                        {
                            lvalue = new CallbackLValue(indexerProperty.Type,
                                clone => InlineMethod(WithAccessor(indexerProperty, false).GetMethod, indexerReceiver,
                                    indexerArguments.ToList(), elementAccess),
                                value => InlineMethod(WithAccessor(indexerProperty, true).SetMethod, indexerReceiver,
                                    indexerArguments.Append(value).ToList(), elementAccess));
                            return true;
                        }

                        lvalue = new CallbackLValue(indexerProperty.Type,
                            clone => EmitClosedWorldPropertyGet(indexerProperty, indexerReceiver,
                                elementAccess, indexerArguments),
                            value => EmitClosedWorldPropertySet(indexerProperty, indexerReceiver, value,
                                elementAccess, indexerArguments));
                        return true;
                    }

                    // An indexer that a behaviour declares.
                    if (indexerProperty != null && indexerProperty.IsIndexer && DerivesFromBetterUdon(indexerProperty.ContainingType) &&
                        indexerProperty.DeclaringSyntaxReferences.Length > 0)
                    {
                        bool isOwn = containerSyntax != null && IsBehaviourReceiver(containerSyntax) && !IsRemoteMemberOf(indexerProperty);
                        Slot behaviour = isOwn ? _thisSlot : Hold(emitContainer(), holdContainer);
                        List<Slot> position = argumentList.Arguments
                            .Select((argument, i) => Hold(EmitExpression(argument.Expression), hold || i < lastSideEffect))
                            .ToList();

                        Slot CallAccessor(IMethodSymbol accessor, List<Slot> values)
                        {
                            if (accessor != null)
                                return isOwn
                                    ? InlineMethod(accessor, behaviour, values, elementAccess)
                                    : InlineRemoteMethod(accessor, behaviour, values, elementAccess);

                            AddError($"'{elementAccess}' cannot be changed.", elementAccess);
                            return null;
                        }

                        lvalue = new CallbackLValue(indexerProperty.Type,
                            clone => MaybeCloneStruct(CallAccessor(indexerProperty.GetMethod, position.ToList())),
                            value => CallAccessor(indexerProperty.SetMethod, position.Append(value).ToList()));
                        return true;
                    }

                    if (IsLookup(containerType, out _, out _, out _))
                    {
                        Slot lookup = Hold(emitContainer(), holdContainer);
                        Slot wanted = Hold(EmitExpression(argumentList.Arguments[0].Expression), hold);
                        ITypeSymbol valuesType = GetType(elementAccess);
                        lvalue = new CallbackLValue(valuesType, clone => EmitLookupGet(lookup, wanted, valuesType, elementAccess), null);
                        return true;
                    }

                    if (TryGetListElementType(containerType, out ITypeSymbol listElementType))
                    {
                        Slot listSlot = Hold(emitContainer(), holdContainer);
                        Slot indexSlot = Hold(EmitIndex(argumentList.Arguments[0].Expression, () => ListCount(listSlot)), hold);

                        lvalue = new CallbackLValue(listElementType,
                            clone => ListElementGet(listSlot, listElementType, indexSlot),
                            value => ListElementSet(listSlot, listElementType, indexSlot, value));
                        return true;
                    }

                    if (TryGetDictionaryTypes(containerType, out ITypeSymbol dictionaryKeyType, out ITypeSymbol dictionaryValueType))
                    {
                        Slot dictionarySlot = Hold(emitContainer(), holdContainer);
                        Slot keySlot = Hold(ConvertTo(EmitExpression(argumentList.Arguments[0].Expression), dictionaryKeyType), hold);

                        lvalue = new CallbackLValue(dictionaryValueType,
                            clone => EmitDictionaryGet(dictionarySlot, dictionaryKeyType, dictionaryValueType, keySlot, elementAccess),
                            value => EmitDictionarySet(dictionarySlot, dictionaryKeyType, dictionaryValueType, keySlot, value, elementAccess));
                        return true;
                    }

                    if (containerType?.SpecialType == SpecialType.System_String)
                    {
                        Slot text = Hold(emitContainer(), holdContainer);
                        Slot position = Hold(EmitIndex(argumentList.Arguments[0].Expression, () => StringLength(text)), hold);

                        lvalue = new CallbackLValue(Special(SpecialType.System_Char),
                            clone => EmitCharAt(text, position),
                            value => AddError("The characters of a string cannot be changed.", elementAccess));
                        return true;
                    }

                    if (IsMultidimensional(containerType))
                    {
                        Slot grid = Hold(emitContainer(), holdContainer);
                        List<Slot> position = argumentList.Arguments
                            .Select((argument, i) => Hold(ConvertTo(EmitExpression(argument.Expression), _intType), hold || i < lastSideEffect))
                            .ToList();
                        lvalue = GridElementLValue(grid, position, elementAccess);
                        return true;
                    }

                    // The indexers of StringBuilder, Vector3, Matrix4x4 and the like.
                    if (indexerProperty != null && indexerProperty.IsIndexer && !(containerType is IArrayTypeSymbol))
                    {
                        LValue structLocation = null;
                        Slot owner = Hold(containerSyntax != null
                            ? EmitExternReceiver(containerSyntax, indexerProperty.ContainingType, holdContainer, out structLocation)
                            : boundContainer, holdContainer && !indexerProperty.ContainingType.IsValueType);
                        Slot[] position = argumentList.Arguments
                            .Select((argument, i) => Hold(ConvertTo(EmitExpression(argument.Expression), indexerProperty.Parameters[i].Type),
                                hold || i < lastSideEffect))
                            .Prepend(owner).ToArray();

                        lvalue = new CallbackLValue(indexerProperty.Type,
                            clone => CallExtern(indexerProperty.GetMethod, position),
                            value =>
                            {
                                if (indexerProperty.SetMethod != null)
                                    CallExtern(indexerProperty.SetMethod, position.Append(ConvertTo(value, indexerProperty.Type)).ToArray());
                                else
                                    AddError($"'{elementAccess}' cannot be changed.", elementAccess);
                            });

                        if (structLocation != null)
                            lvalue = new NestedMemberLValue(this, structLocation, owner, lvalue, hold);

                        return true;
                    }

                    if (!(containerType is IArrayTypeSymbol { Rank: 1 } arrayElementType))
                        return false;

                    Slot array = Hold(emitContainer(), holdContainer);
                    Slot index = Hold(EmitIndex(argumentList.Arguments[0].Expression, () => ArrayLength(array)), hold);

                    lvalue = new ArrayElementLValue(this, array, index, containerType, arrayElementType.ElementType);
                    return true;
                }

                case MemberAccessExpressionSyntax memberAccess:
                {
                    ISymbol symbol = GetSymbolInfo(memberAccess).Symbol;

                    if (TryGetStaticSlot(symbol, out Slot memberStaticSlot))
                    {
                        lvalue = new SlotLValue(this, memberStaticSlot);
                        return true;
                    }

                    if (symbol is IEventSymbol otherEvent && !otherEvent.IsStatic && DerivesFromBetterUdon(otherEvent.ContainingType) &&
                        (IsRemoteMemberOf(otherEvent) || !IsBehaviourReceiver(memberAccess.Expression)))
                    {
                        Slot eventOwner = IsBehaviourReceiver(memberAccess.Expression)
                            ? _remoteReceiver
                            : Hold(EmitExpression(memberAccess.Expression), hold);
                        lvalue = CreateEventLValue(otherEvent, eventOwner, memberAccess);
                        return true;
                    }

                    if (symbol is IEventSymbol memberEvent && IsBehaviourReceiver(memberAccess.Expression) &&
                        _fieldSlots.TryGetValue(memberEvent, out Slot memberEventSlot))
                    {
                        lvalue = new SlotLValue(this, memberEventSlot);
                        return true;
                    }

                    if (symbol is IEventSymbol objectEvent &&
                        TryGetObjectEvent(objectEvent, EmitExpression(memberAccess.Expression), hold, out lvalue))
                        return true;

                    if (symbol is IFieldSymbol { IsConst: true } constantField)
                    {
                        lvalue = new SlotLValue(this, EmitConstant(null, constantField.ConstantValue, constantField.Type));
                        return true;
                    }

                    if (symbol is IFieldSymbol field)
                    {
                        if (!field.IsStatic && IsBehaviourReceiver(memberAccess.Expression) && IsRemoteMemberOf(field))
                        {
                            IFieldSymbol captured = field;
                            lvalue = new CallbackLValue(captured.Type,
                                clone => EmitReadBehaviourField(_remoteReceiver, captured, memberAccess, clone),
                                value => EmitWriteBehaviourField(_remoteReceiver, captured, value, memberAccess));
                            return true;
                        }

                        // Only this behaviour's own instance maps to a heap slot; another instance of
                        // the same type has its own heap.
                        if (_fieldSlots.TryGetValue(field, out Slot fieldSlot) && IsBehaviourReceiver(memberAccess.Expression))
                        {
                            lvalue = new SlotLValue(this, fieldSlot);
                            return true;
                        }

                        if (UdonTypeSystem.HasLayout(Substitute(field.ContainingType)))
                        {
                            ITypeSymbol structType = Substitute(field.ContainingType);
                            StructLayout layout = GetStructLayout(structType);
                            int index = layout?.GetIndex(field) ?? -1;
                            if (index < 0)
                                return false;

                            lvalue = EmitLayoutMember(memberAccess.Expression, structType, index, Substitute(field.Type), hold);
                            return true;
                        }

                        bool isStatic = field.IsStatic;
                        LValue structLocation = null;

                        if (!isStatic && DerivesFromBetterUdon(field.ContainingType))
                        {
                            Slot receiver = Hold(EmitExpression(memberAccess.Expression), hold);

                            lvalue = new CallbackLValue(field.Type,
                                clone => EmitReadBehaviourField(receiver, field, memberAccess, clone),
                                value => EmitWriteBehaviourField(receiver, field, value, memberAccess));
                            return true;
                        }

                        Slot instance = isStatic ? null : EmitExternReceiver(memberAccess.Expression, field.ContainingType, hold, out structLocation);
                        lvalue = new ExternMemberLValue(this, instance,
                            UdonExternSignatures.FieldGet(field), UdonExternSignatures.FieldSet(field), field.Type);

                        if (structLocation != null)
                            lvalue = new NestedMemberLValue(this, structLocation, instance, lvalue, hold);

                        return true;
                    }

                    if (symbol is IPropertySymbol property)
                    {
                        if (IsBehaviourReceiver(memberAccess.Expression) &&
                            TryGetOverriddenProperty(property, memberAccess.Expression, memberAccess, out lvalue))
                            return true;

                        if (!property.IsStatic && IsBehaviourReceiver(memberAccess.Expression) && IsRemoteMemberOf(property))
                        {
                            lvalue = CreateRemotePropertyLValue(property, memberAccess);
                            return true;
                        }

                        if (property.Name == "Capacity" &&
                            TryGetListElementType(Substitute(property.ContainingType), out ITypeSymbol capacityElementType))
                        {
                            Slot capacityList = EmitExpression(memberAccess.Expression);
                            lvalue = new CallbackLValue(_intType,
                                clone => ArrayLength(ListItems(capacityList)),
                                newCapacity => EmitListSetCapacity(capacityList, capacityElementType, newCapacity));
                            return true;
                        }

                        if (property.Name == "Capacity" &&
                            (TryGetQueueElementType(Substitute(property.ContainingType), out ITypeSymbol sequenceElementType) ||
                             TryGetStackElementType(Substitute(property.ContainingType), out sequenceElementType) ||
                             TryGetHashSetElementType(Substitute(property.ContainingType), out sequenceElementType)))
                        {
                            Slot capacityCollection = EmitExpression(memberAccess.Expression);
                            lvalue = new CallbackLValue(_intType,
                                clone => ArrayLength(ListItems(capacityCollection)),
                                newCapacity => EmitListSetCapacity(capacityCollection, sequenceElementType, newCapacity));
                            return true;
                        }

                        if (property.Name == "Capacity" &&
                            TryGetDictionaryTypes(Substitute(property.ContainingType), out ITypeSymbol capacityKeyType,
                                out ITypeSymbol capacityValueType))
                        {
                            Slot capacityDictionary = EmitExpression(memberAccess.Expression);
                            lvalue = new CallbackLValue(_intType,
                                clone => ArrayLength(DictionaryKeys(capacityDictionary)),
                                newCapacity => EmitDictionarySetCapacity(capacityDictionary, capacityKeyType,
                                    capacityValueType, newCapacity));
                            return true;
                        }

                        if (NeedsClosedWorldPropertyDispatch(property, memberAccess.Expression))
                        {
                            Slot dispatchReceiver = Hold(EmitExpression(memberAccess.Expression), hold);
                            lvalue = new CallbackLValue(property.Type,
                                clone => EmitClosedWorldPropertyGet(property, dispatchReceiver, memberAccess),
                                value => EmitClosedWorldPropertySet(property, dispatchReceiver, value, memberAccess));
                            return true;
                        }

                        if (!property.IsStatic && IsBehaviourReceiver(memberAccess.Expression) &&
                            TryGetBehaviourPropertySlot(property, out Slot propertySlot))
                        {
                            lvalue = new SlotLValue(this, propertySlot);
                            return true;
                        }

                        if (!property.IsStatic && !IsBehaviourReceiver(memberAccess.Expression) &&
                            DerivesFromBetterUdon(property.ContainingType))
                        {
                            Slot receiver = Hold(EmitExpression(memberAccess.Expression), hold);

                            if (GetBackingField(property) != null)
                            {
                                lvalue = new CallbackLValue(property.Type,
                                    clone => EmitReadBehaviourMember(receiver, property, property.Type, memberAccess),
                                    value => EmitWriteBehaviourMember(receiver, property, ConvertTo(value, property.Type)));
                                return true;
                            }

                            // 'enemy.LastHit.damage' gets here too, and only needs the getter.
                            if (AccessorHasBody(property.GetMethod) || AccessorHasBody(property.SetMethod))
                            {
                                Slot CallAccessor(IMethodSymbol accessor, List<Slot> values)
                                {
                                    if (AccessorHasBody(accessor))
                                        return InlineRemoteMethod(accessor, receiver, values, memberAccess);

                                    AddError($"'{property.Name}' has no {(values.Count == 0 ? "getter" : "setter")}.", memberAccess);
                                    return NewSlot(property.Type, "bad");
                                }

                                lvalue = new CallbackLValue(property.Type,
                                    clone => MaybeCloneStruct(CallAccessor(property.GetMethod, new List<Slot>())),
                                    value => CallAccessor(property.SetMethod, new List<Slot> { value }));
                                return true;
                            }

                            AddError($"'{property.Name}' is a property of another behaviour that has no body to inline.", memberAccess);
                            return false;
                        }

                        // Properties with their own accessor bodies are inlined on get and set.
                        if (GetBackingField(property) == null &&
                            (AccessorHasBody(property.GetMethod) || AccessorHasBody(property.SetMethod)))
                        {
                            Slot accessorReceiver = property.IsStatic
                                ? null
                                : Hold(EmitMethodReceiver(memberAccess.Expression, property.GetMethod), hold);

                            IPropertySymbol capturedProperty = property;
                            MemberAccessExpressionSyntax capturedSyntax = memberAccess;

                            lvalue = new CallbackLValue(property.Type,
                                clone =>
                                {
                                    if (!AccessorHasBody(capturedProperty.GetMethod))
                                    {
                                        AddError($"'{capturedProperty.Name}' has no getter.", capturedSyntax);
                                        return NewSlot(capturedProperty.Type, "bad");
                                    }

                                    Slot value = InlineMethod(capturedProperty.GetMethod, accessorReceiver, new List<Slot>(), capturedSyntax);
                                    return clone ? MaybeCloneStruct(value) : value;
                                },
                                newValue =>
                                {
                                    if (!AccessorHasBody(capturedProperty.SetMethod))
                                    {
                                        AddError($"'{capturedProperty.Name}' has no setter.", capturedSyntax);
                                        return;
                                    }

                                    InlineMethod(capturedProperty.SetMethod, accessorReceiver, new List<Slot> { newValue }, capturedSyntax);
                                });

                            return true;
                        }

                        if (UdonTypeSystem.HasLayout(Substitute(property.ContainingType)))
                        {
                            IFieldSymbol backing = GetBackingField(property);
                            if (backing == null)
                                return false;

                            ITypeSymbol structType = Substitute(property.ContainingType);
                            StructLayout layout = GetStructLayout(structType);
                            int index = layout?.GetIndex(backing) ?? -1;
                            if (index < 0)
                                return false;

                            lvalue = EmitLayoutMember(memberAccess.Expression, structType, index, Substitute(property.Type), hold);
                            return true;
                        }

                        if (property.SetMethod == null)
                            return false;

                        bool isStatic = property.IsStatic;
                        LValue structLocation = null;
                        Slot instance = isStatic ? null : EmitExternReceiver(memberAccess.Expression, property.ContainingType, hold, out structLocation);
                        lvalue = new ExternMemberLValue(this, instance,
                            UdonExternSignatures.PropertyGet(property), UdonExternSignatures.PropertySet(property), property.Type);

                        if (structLocation != null)
                            lvalue = new NestedMemberLValue(this, structLocation, instance, lvalue, hold);

                        return true;
                    }

                    return false;
                }
            }

            return false;
        }

        /// <summary>A variable of one of the project's own structs or classes.</summary>
        private LValue EmitLayoutMember(ExpressionSyntax receiver, ITypeSymbol type, int index, ITypeSymbol memberType, bool hold)
        {
            // In 'unit.stats.hp -= Hit()', Hit can put another struct in unit.stats, so it is looked up again for the write.
            if (hold && type.IsValueType && IsStoredInside(receiver) && EmitHeldLValue(receiver, true) is LValue location)
            {
                return new CallbackLValue(memberType,
                    clone => new StructFieldLValue(this, location.Get(false), index, memberType).Get(clone),
                    value => new StructFieldLValue(this, location.Get(false), index, memberType).Set(value));
            }

            return new StructFieldLValue(this, Hold(EmitStructContainer(receiver, type), hold), index, memberType);
        }

        /// <summary>
        /// The object or Unity struct whose member is used. <paramref name="container"/> is set when the slot
        /// only holds a copy of a struct that is stored elsewhere.
        /// </summary>
        private Slot EmitExternReceiver(ExpressionSyntax receiver, ITypeSymbol type, bool hold, out LValue container)
        {
            container = null;

            if (type.IsValueType && IsStoredInside(receiver))
                container = EmitHeldLValue(receiver, hold);

            return container?.Get(false) ?? EmitExpression(receiver);
        }

        /// <summary>
        /// True for an array element, and for a variable of an object, a struct or another behaviour. Values
        /// from properties, methods and lists are copies in C# too.
        /// </summary>
        private bool IsStoredInside(ExpressionSyntax expression)
        {
            expression = Unwrap(expression);

            if (expression is ElementAccessExpressionSyntax element)
                return GetType(element.Expression) is IArrayTypeSymbol;

            ISymbol symbol = GetSymbolInfo(expression).Symbol;

            if (symbol is ILocalSymbol || symbol is IParameterSymbol)
                return IsCaptured(symbol) || _referenceVariables.ContainsKey(symbol);

            return symbol is IFieldSymbol { IsStatic: false, IsReadOnly: false } field &&
                   (IsRemoteMemberOf(field) || !_fieldSlots.ContainsKey(field) ||
                    expression is MemberAccessExpressionSyntax access && !IsBehaviourReceiver(access.Expression));
        }

        private bool TryGetStructThisField(IFieldSymbol field, out int index)
        {
            index = -1;

            if (!_thisIsStruct || _thisSlot?.Type == null)
                return false;

            if (!IsAssignableTo(_thisSlot.Type, Substitute(field.ContainingType)))
                return false;

            index = GetFieldIndex(_thisSlot.Type, field);
            return index >= 0;
        }

        /// <summary>An auto property of the struct whose method is being inlined, used without <c>this.</c></summary>
        private bool TryGetStructThisProperty(IPropertySymbol property, out StructFieldLValue lvalue)
        {
            lvalue = null;

            if (!property.IsStatic && GetBackingField(property) is IFieldSymbol backing &&
                TryGetStructThisField(backing, out int index))
                lvalue = new StructFieldLValue(this, _thisSlot, index, Substitute(property.Type));

            return lvalue != null;
        }

        private bool TryGetBackingField(IPropertySymbol property, out IFieldSymbol field)
        {
            field = GetBackingField(property);
            return field != null;
        }

        /// <summary>
        /// True when a property accessor declares its own body, i.e. it is not an auto property.
        /// </summary>
        private static bool AccessorHasBody(IMethodSymbol accessor)
        {
            if (accessor == null || accessor.IsImplicitlyDeclared)
                return false;

            foreach (SyntaxReference reference in accessor.DeclaringSyntaxReferences)
            {
                SyntaxNode node = reference.GetSyntax();

                if (node is AccessorDeclarationSyntax declaration &&
                    (declaration.Body != null || declaration.ExpressionBody != null))
                {
                    return true;
                }

                // The getter of an expression bodied property (public int X => ...) is declared by the
                // arrow clause, not by the property declaration.
                if (node is ArrowExpressionClauseSyntax)
                    return true;
            }

            return false;
        }

        /// <summary>
        /// Finds the heap slot of an auto property declared on the behaviour (or a base behaviour).
        /// </summary>
        private bool TryGetBehaviourPropertySlot(IPropertySymbol property, out Slot slot)
        {
            slot = null;

            IFieldSymbol backing = GetBackingField(property);
            return backing != null && _fieldSlots.TryGetValue(backing, out slot);
        }

        private IFieldSymbol GetBackingField(IPropertySymbol property)
        {
            if (property.ContainingType == null)
                return null;

            foreach (IFieldSymbol field in property.ContainingType.GetMembers().OfType<IFieldSymbol>())
            {
                if (field.AssociatedSymbol != null && SymbolEqualityComparer.Default.Equals(field.AssociatedSymbol, property))
                    return field;
            }

            return null;
        }

        #endregion
    }
}
