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
        private const string UdonReceiverType = "VRCUdonCommonInterfacesIUdonEventReceiver";

        #region Calls

        private static string GetFullName(ITypeSymbol type) => type?.ToDisplayString() ?? string.Empty;

        private static readonly string[] _udonEventApiNames =
        {
            "SendCustomEvent",
            "SendCustomEventDelayedSeconds",
            "SendCustomEventDelayedFrames",
            "GetProgramVariable",
            "SetProgramVariable",
            "RequestSerialization",
            "SendCustomNetworkEvent",
        };

        private bool IsCompilerIntrinsic(IMethodSymbol method)
        {
            if (method.ContainingType == null)
                return false;

            string containingType = GetFullName(method.ContainingType);

            if (containingType == "BetterUdon.BetterUdonBehaviour")
                return true;

            // The same API on a raw UdonBehaviour is lowered identically. This also avoids binding to
            // the generic SetProgramVariable<T>/GetProgramVariable<T> overloads, which would produce a
            // signature Udon does not expose.
            return containingType == "VRC.Udon.UdonBehaviour" && _udonEventApiNames.Contains(method.Name);
        }

        private bool IsUserDefinedMethod(IMethodSymbol method)
        {
            if (method == null)
                return false;

            return method.DeclaringSyntaxReferences.Length > 0 &&
                   !UdonTypeSystem.IsExternAssembly(method.ContainingAssembly);
        }

        private void BindExtensionReceiver(IMethodSymbol method, InvocationExpressionSyntax invocation, Slot forcedReceiver,
            bool hold, Slot[] bound, LValue[] refTargets)
        {
            if (forcedReceiver != null)
            {
                bound[0] = forcedReceiver;
                return;
            }

            ExpressionSyntax receiver = ((MemberAccessExpressionSyntax)invocation.Expression).Expression;

            if (method.Parameters[0].RefKind == RefKind.Ref)
            {
                refTargets[0] = EmitHeldLValue(receiver, true);
                bound[0] = refTargets[0]?.Get(false);
                return;
            }

            bound[0] = Hold(EmitExpression(receiver), hold);
        }

        private Slot EmitInvocation(InvocationExpressionSyntax invocation)
        {
            // 'a?.M()' is called on the value of 'a', which has been evaluated already.
            bool hasForcedReceiver = invocation.Expression is MemberBindingExpressionSyntax;
            Slot forcedReceiver = hasForcedReceiver ? _conditionalReceiver : null;

            IMethodSymbol method = GetSymbolInfo(invocation).Symbol as IMethodSymbol;
            if (method == null)
            {
                SymbolInfo info = GetSymbolInfo(invocation);
                method = info.CandidateSymbols.OfType<IMethodSymbol>().FirstOrDefault();
            }

            if (method == null)
            {
                AddError($"Unable to resolve the method '{invocation.Expression}'.", invocation);
                return NewSlot(_objectType, "bad");
            }

            // In a generic method 'list.Add' belongs to a List<T>. The code below looks at the type of the elements.
            if (!method.IsStatic && method.ContainingType.IsGenericType && !IsUserDefinedMethod(method))
                method = SubstituteMember(method);

            bool isExtensionCall = method.ReducedFrom != null;

            if (isExtensionCall)
                method = UnreduceExtension(method);

            if (IsLinq(method))
                return EmitLinqResult(method, invocation);

            if (IsCompilerIntrinsic(method))
                return EmitIntrinsic(method, invocation, forcedReceiver);

            if (!ValidateStaticNetworkEvent(method, invocation))
                return null;

            if (IsCoroutineMethod(method))
                return EmitCoroutineMethod(method, invocation, forcedReceiver);

            if (TryEmitTaskMethod(method, invocation, out Slot taskResult))
                return taskResult;

            if (TryEmitInstantiate(method, invocation, out Slot instantiateResult))
                return instantiateResult;

            if (method.IsGenericMethod && TryEmitGenericUnityMethod(method, invocation, forcedReceiver, out Slot genericResult))
                return genericResult;

            if (IsDelegateInvoke(method))
                return EmitDelegateInvocation(method, invocation, forcedReceiver);

            if (TryEmitEnumeratorMethod(method, invocation, out Slot enumeratorResult))
                return enumeratorResult;

            if (TryEmitEnumMethod(method, invocation, out Slot enumResult))
                return enumResult;

            if (TryEmitNullableMethod(method, invocation, out Slot nullableResult))
                return nullableResult;

            if (TryEmitArrayAlgorithm(method, invocation, out Slot arrayResult))
                return arrayResult;

            if (TryEmitListMethod(method, invocation, out Slot listResult))
                return listResult;

            if (TryEmitDictionaryMethod(method, invocation, out Slot dictionaryResult))
                return dictionaryResult;

            if (TryEmitDictionaryCollectionMethod(method, invocation, out Slot dictionaryCollectionResult))
                return dictionaryCollectionResult;

            if (TryEmitQueueMethod(method, invocation, out Slot queueResult))
                return queueResult;

            if (TryEmitStackMethod(method, invocation, out Slot stackResult))
                return stackResult;

            if (TryEmitHashSetMethod(method, invocation, out Slot hashSetResult))
                return hashSetResult;

            // Struct instances have no heap identity, so Equals is lowered to a member-wise comparison.
            if (method.Name == "Equals" &&
                method.Parameters.Length == 1 &&
                invocation.ArgumentList.Arguments.Count == 1 &&
                !method.IsStatic &&
                invocation.Expression is MemberAccessExpressionSyntax equalsAccess)
            {
                ITypeSymbol receiverType = GetType(equalsAccess.Expression);

                if (UdonTypeSystem.IsUserStruct(receiverType))
                {
                    Slot receiverValue = EmitExpression(equalsAccess.Expression);
                    Slot argumentValue = EmitExpression(invocation.ArgumentList.Arguments[0].Expression);
                    return EmitStructEquality(receiverValue, argumentValue, receiverType, false, invocation);
                }
            }

            if (method.Name == "Equals" && method.IsStatic && method.ContainingType.SpecialType == SpecialType.System_Object)
                return EmitStaticEquals(invocation);

            List<Slot> arguments = new List<Slot>(invocation.ArgumentList.Arguments.Count);
            Slot instance = null;
            LValue changedContainer = null;
            Slot structReceiver = null;

            int lastSideEffect = LastSideEffect(invocation.ArgumentList);

            if (hasForcedReceiver && !isExtensionCall)
            {
                instance = forcedReceiver;
            }
            else if (!method.IsStatic && method.ContainingType != null && GetFullName(method.ContainingType) != "BetterUdon.BetterUdonBehaviour")
            {
                // 'points[i].Normalize()' changes the element.
                if (invocation.Expression is MemberAccessExpressionSyntax memberAccess)
                    instance = method.ReturnsVoid && !IsUserDefinedMethod(method)
                        ? EmitExternReceiver(memberAccess.Expression, method.ContainingType, lastSideEffect >= 0, out changedContainer)
                        : EmitMethodReceiver(memberAccess.Expression, method);
                else
                    instance = _thisSlot;

                structReceiver = instance;
                instance = Hold(instance, lastSideEffect >= 0);
            }

            bool isUserMethod = IsUserDefinedMethod(method);

            // Bind arguments to parameters, honouring named arguments, ref/out and optional values.
            int parameterCount = method.Parameters.Length;
            Slot[] bound = new Slot[parameterCount];
            LValue[] refTargets = new LValue[parameterCount];

            if (isExtensionCall)
                BindExtensionReceiver(method, invocation, hasForcedReceiver ? forcedReceiver : null, lastSideEffect >= 0, bound, refTargets);

            int nextPositional = isExtensionCall ? 1 : 0;
            int paramsStartArgument = -1;
            int paramsIndex = parameterCount > 0 && method.Parameters[parameterCount - 1].IsParams
                ? parameterCount - 1
                : -1;

            for (int argumentIndex = 0; argumentIndex < invocation.ArgumentList.Arguments.Count; argumentIndex++)
            {
                ArgumentSyntax argument = invocation.ArgumentList.Arguments[argumentIndex];
                int target;

                if (argument.NameColon != null)
                {
                    target = IndexOfParameter(method, argument.NameColon.Name.Identifier.ValueText);

                    if (target < 0)
                    {
                        AddError($"'{method.Name}' has no parameter named '{argument.NameColon.Name.Identifier.ValueText}'.", argument);
                        continue;
                    }
                }
                else
                {
                    target = nextPositional;
                }

                // Everything from the params parameter onwards goes into the packed array.
                if (paramsIndex >= 0 && target >= paramsIndex)
                {
                    if (paramsStartArgument < 0)
                        paramsStartArgument = argumentIndex;

                    continue;
                }

                nextPositional = target + 1;

                if (target >= parameterCount)
                    continue;

                IParameterSymbol parameter = method.Parameters[target];

                if (IsReference(parameter))
                {
                    bound[target] = EmitReferenceArgument(argument, parameter, out refTargets[target]);
                    continue;
                }

                if (TryEmitDelegateValue(argument.Expression, parameter.Type, argument, out Slot delegateArgument))
                {
                    bound[target] = delegateArgument;
                    continue;
                }

                bound[target] = Hold(EmitExpression(argument.Expression), argumentIndex < lastSideEffect);
            }

            // Fill in optional parameters and pack params arrays.
            for (int i = 0; i < parameterCount; i++)
            {
                if (bound[i] != null)
                    continue;

                IParameterSymbol parameter = method.Parameters[i];

                if (parameter.IsParams && Substitute(parameter.Type) is IArrayTypeSymbol paramsArrayType)
                {
                    bound[i] = PackParams(invocation.ArgumentList, paramsStartArgument >= 0 ? paramsStartArgument : invocation.ArgumentList.Arguments.Count, paramsArrayType, PrintsArguments(method));
                    continue;
                }

                if (parameter.HasExplicitDefaultValue)
                {
                    bound[i] = EmitDefaultArgument(parameter, Substitute(parameter.Type));
                    continue;
                }

                AddError($"Missing argument for parameter '{parameter.Name}' of '{method.Name}'.", invocation);
                bound[i] = EmitDefaultValueSlot(Substitute(parameter.Type));
            }

            arguments.AddRange(bound);

            if (FindValueImplementation(method, instance?.Type) is IMethodSymbol implementation)
            {
                method = implementation;
                isUserMethod = IsUserDefinedMethod(method);
            }

            if (TryEmitCompareTo(method, instance, arguments, invocation, out Slot compareResult))
                return compareResult;

            if (UdonTypeSystem.IsUserEnum(instance?.Type) && method.Name == "ToString" && arguments.Count == 0)
                return EmitEnumText(instance, (INamedTypeSymbol)instance.Type, invocation);

            if (instance != null && TryEmitObjectInvocation(ref method, instance, arguments, invocation, out Slot objectCall))
            {
                WriteReferences(refTargets, arguments);
                return objectCall;
            }

            if (NeedsClosedWorldDispatch(method, instance, invocation))
            {
                Slot dispatched = EmitClosedWorldDispatch(method, instance, arguments, invocation);
                WriteReferences(refTargets, arguments);
                return dispatched;
            }

            if (isUserMethod)
            {
                ITypeSymbol containingType = method.ContainingType;

                // A call on another BetterUdon behaviour is inlined with that behaviour bound as 'this':
                // its fields become Get/SetProgramVariable on its heap, so arguments, return values and
                // private state all work synchronously.
                // Inside an inlined remote body 'this' is the receiver, so calls to members of that type
                // are still remote calls even though the syntax says 'this'.
                bool remoteCall = DerivesFromBetterUdon(containingType) && instance != null &&
                                  (!IsThisReceiver(invocation) || (InRemoteBody && IsRemoteMemberOf(method)));

                if (!remoteCall && !method.IsStatic && !IsOwnOrBaseType(containingType) &&
                    !UdonTypeSystem.HasLayout(containingType))
                {
                    AddError(DescribeUnsupportedCrossBehaviourCall(method), invocation);
                    return NewSlot(method.ReturnType, "bad");
                }

                Slot result = remoteCall
                    ? InlineRemoteMethod(method, instance, arguments, invocation)
                    : InlineMethod(method, instance, arguments, invocation);

                WriteReferences(refTargets, arguments);
                return result;
            }

            if (method.Name == "Clamp" && GetFullName(method.ContainingType) == "System.Math")
                return EmitClamp(method, arguments, invocation);

            if (instance != null && ChangesUnityStruct(method))
            {
                EmitUnityStructChange(method, structReceiver ?? instance, changedContainer, arguments, invocation);
                return null;
            }

            if (TryEmitJoin(method, arguments, invocation, out Slot joined) ||
                TryEmitAppendJoin(method, instance, arguments, invocation, out joined))
                return joined;

            if (TryEmitStoredArrayMethod(method, instance, arguments, invocation, out Slot storedArrayResult))
                return storedArrayResult;

            string signature = UdonExternSignatures.Method(method);

            if (method.Parameters.Any(p => IsListType(p.Type, out _)) || IsListType(method.ReturnType, out _))
            {
                if (!TryGetArrayOverload(method, out signature))
                {
                    AddError($"'{method.ContainingType.Name}.{method.Name}' uses a List<T>, which Udon cannot create, and " +
                             "there is no matching array overload to call instead. Use a member of " +
                             $"'{method.ContainingType.Name}' that works with arrays.", invocation);
                    return method.ReturnsVoid ? null : NewSlot(method.ReturnType, "bad");
                }

                for (int i = 0; i < arguments.Count; i++)
                {
                    if (IsListType(method.Parameters[i].Type, out ITypeSymbol listElementType))
                        arguments[i] = EmitListToArray(arguments[i], listElementType, invocation);
                }
            }

            // The program has its own form of an IEnumerable<T>, which the object that the function returns has not.
            bool returnsSequence = method.ReturnType.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T;

            if (returnsSequence && ((INamedTypeSymbol)method.ReturnType).TypeArguments[0].SpecialType != SpecialType.System_String)
            {
                AddError($"'{method.ContainingType.Name}.{method.Name}' returns an IEnumerable<T>, and Udon has no function to read one.", invocation);
                return NewSlot(method.ReturnType, "bad");
            }

            Slot externResult = method.ReturnsVoid ? null : NewSlot(returnsSequence ? _objectType : method.ReturnType, "call");

            List<int> byRefInputs = new List<int>();
            int operandIndex = 0;

            if (instance != null)
            {
                _asm.Push(instance);
                operandIndex++;
            }

            for (int i = 0; i < arguments.Count && i < method.Parameters.Length; i++)
            {
                // ref/out arguments are passed as the caller's heap slot so the extern writes back into it.
                bool byReference = method.Parameters[i].RefKind == RefKind.Ref || method.Parameters[i].RefKind == RefKind.Out;

                if (byReference)
                    byRefInputs.Add(operandIndex);

                // A list argument was already replaced by an array of its elements.
                bool converted = byReference || IsListType(method.Parameters[i].Type, out _);

                _asm.Push(converted ? arguments[i]
                    : ConvertTo(PrintsArguments(method) ? EmitPrintable(arguments[i], invocation) : arguments[i], method.Parameters[i].Type));
                operandIndex++;
            }

            if (externResult != null)
                _asm.Push(externResult);

            if (byRefInputs.Count > 0)
                Extern(signature, $"call to '{method.Name}'", byRefInputs.ToArray());
            else
                Extern(signature, $"call to '{method.Name}'");

            changedContainer?.Set(instance);

            // A plain variable was written in place; anything else was passed as a temporary.
            for (int i = 0; i < refTargets.Length; i++)
            {
                if (refTargets[i] != null && !(refTargets[i] is SlotLValue))
                    refTargets[i].Set(bound[i]);
            }

            return returnsSequence ? EmitReadTexts(externResult, method.ReturnType) : externResult;
        }

        /// <summary>
        /// Reads an <c>IEnumerable&lt;string&gt;</c> of the SDK, such as the keys of PlayerData. The only functions that
        /// take one are Join and Concat, so the texts are joined and split again.
        /// </summary>
        private Slot EmitReadTexts(Slot sequence, ITypeSymbol type)
        {
            Slot separator = ConstantSlot(_stringType, "\u0001");
            Slot joined = NewSlot(_stringType, "joined");
            _asm.Push(separator);
            _asm.Push(sequence);
            _asm.Push(joined);
            Extern("SystemString.__Join__SystemString_SystemCollectionsGenericIEnumerableSystemString__SystemString", "reading an IEnumerable<string>");

            Slot texts = NewSlot(_model.Compilation.CreateArrayTypeSymbol(_stringType), "texts");
            _asm.Push(joined);
            _asm.Push(separator);
            _asm.Push(ConstantSlot(_model.Compilation.GetTypeByMetadataName("System.StringSplitOptions"), StringSplitOptions.RemoveEmptyEntries));
            _asm.Push(texts);
            Extern("SystemString.__Split__SystemString_SystemStringSplitOptions__SystemStringArray", "reading an IEnumerable<string>");
            return ConvertTo(texts, type);
        }

        /// <summary>
        /// Finds the overload of an extern that takes <c>T[]</c> wherever <paramref name="method"/> takes
        /// <c>List&lt;T&gt;</c>, e.g. <c>Mesh.SetVertices</c>. A compiled list is an <c>object[]</c>, not a
        /// real <c>List&lt;T&gt;</c>, so the list overload itself can never be called.
        ///
        /// Only void setters qualify: other methods may write into the list, and those results would be
        /// lost in the temporary array.
        /// </summary>
        private static bool TryGetArrayOverload(IMethodSymbol method, out string signature)
        {
            signature = null;

            if (!method.ReturnsVoid || !method.Name.StartsWith("Set", StringComparison.Ordinal))
                return false;

            foreach (IMethodSymbol candidate in method.ContainingType.GetMembers(method.Name).OfType<IMethodSymbol>())
            {
                if (candidate.IsStatic != method.IsStatic || candidate.IsGenericMethod || !candidate.ReturnsVoid ||
                    candidate.DeclaredAccessibility != Accessibility.Public ||
                    candidate.Parameters.Length != method.Parameters.Length)
                    continue;

                bool matches = true;

                for (int i = 0; i < method.Parameters.Length && matches; i++)
                {
                    IParameterSymbol wanted = method.Parameters[i];
                    IParameterSymbol actual = candidate.Parameters[i];

                    matches = wanted.RefKind == actual.RefKind &&
                              (IsListType(wanted.Type, out ITypeSymbol elementType)
                                  ? actual.Type is IArrayTypeSymbol array && array.Rank == 1 &&
                                    SymbolEqualityComparer.Default.Equals(array.ElementType, elementType)
                                  : SymbolEqualityComparer.Default.Equals(wanted.Type, actual.Type));
                }

                if (!matches)
                    continue;

                string candidateSignature = UdonExternSignatures.Method(candidate);

                if (!UdonRegistry.Instance.HasExtern(candidateSignature))
                    continue;

                signature = candidateSignature;
                return true;
            }

            return false;
        }

        private static string DescribeUnsupportedCrossBehaviourCall(IMethodSymbol method)
        {
            if (method.IsStatic)
                return $"'{method.Name}' is static; static methods are not exposed across behaviours.";

            if (method.Parameters.Length > 0)
            {
                return $"'{method.Name}' takes arguments. Udon cannot pass arguments between behaviours: " +
                       "write the value to a public field first, then raise the event.";
            }

            if (!method.ReturnsVoid)
            {
                return $"'{method.Name}' returns a value. Udon cannot return values between behaviours: " +
                       "raise an event and read the result from a public field.";
            }

            return $"'{method.Name}' is not an Udon entry point. Only public, parameterless void methods " +
                   "can be raised across behaviours.";
        }

        private static int IndexOfParameter(IMethodSymbol method, string name)
        {
            for (int i = 0; i < method.Parameters.Length; i++)
            {
                if (method.Parameters[i].Name == name)
                    return i;
            }

            return -1;
        }

        private Slot EmitDefaultValueSlot(ITypeSymbol type)
        {
            Slot slot = NewSlot(type, "default");
            EmitDefaultValue(slot, type);
            return slot;
        }

        /// <summary>
        /// Collects the arguments from <paramref name="startArgument"/> onwards into an array.
        /// </summary>
        /// <summary>
        /// Externs that turn their arguments into text. They would print the array behind an object.
        /// </summary>
        private static bool PrintsArguments(IMethodSymbol method)
        {
            return method.ContainingType.SpecialType == SpecialType.System_String && method.Name != "Equals" ||
                   GetFullName(method.ContainingType) == "UnityEngine.Debug" ||
                   GetFullName(method.ContainingType) == "System.Text.StringBuilder";
        }

        private Slot PackParams(ArgumentListSyntax argumentList, int startArgument, IArrayTypeSymbol arrayType, bool isPrinted = false)
        {
            List<ExpressionSyntax> values = new List<ExpressionSyntax>();

            // With 'Log(values: 1, prefix: "a")' the other arguments that follow belong to other parameters.
            for (int i = startArgument; i < (argumentList?.Arguments.Count ?? 0); i++)
            {
                values.Add(argumentList.Arguments[i].Expression);

                if (argumentList.Arguments[i].NameColon != null)
                    break;
            }

            // A single argument that can be the array itself is passed through unchanged. That includes an array of a
            // derived type, such as a string[] for 'params object[]'.
            if (values.Count == 1 && GetType(values[0]) is ITypeSymbol given &&
                ((CSharpCompilation)_model.Compilation).ClassifyConversion(given, arrayType).IsImplicit)
            {
                return ConvertTo(EmitExpression(values[0]), arrayType);
            }

            Slot arraySlot = NewSlot(arrayType, "params");
            CreateArray(arraySlot, arrayType, IntConstant(values.Count));

            for (int i = 0; i < values.Count; i++)
            {
                ArrayElementLValue element = new ArrayElementLValue(this, arraySlot, IntConstant(i), arrayType, arrayType.ElementType);
                Slot value = EmitCollectionArgument(values[i], arrayType.ElementType);
                element.Set(isPrinted ? EmitPrintable(value, values[i]) : value);
            }

            return arraySlot;
        }

        private ITypeSymbol _componentTypeSymbol => _model.Compilation.GetTypeByMetadataName("UnityEngine.Component");

        /// <summary>
        /// Lowers <c>Instantiate</c> for GameObjects and BetterUdon behaviours.
        ///
        /// Udon only exposes <c>VRCInstantiate</c> for GameObjects. A behaviour reference is expanded
        /// to its backing GameObject, cloned, and resolved back to the matching UdonBehaviour with the
        /// same type-marker lookup used by <c>GetComponent&lt;T&gt;()</c>.
        /// </summary>
        private bool TryEmitInstantiate(IMethodSymbol method, InvocationExpressionSyntax invocation, out Slot result)
        {
            result = null;

            if (method.Name != "Instantiate" ||
                !method.IsStatic ||
                GetFullName(method.ContainingType) != "UnityEngine.Object")
            {
                return false;
            }

            if (invocation.ArgumentList.Arguments.Count == 0)
                return false;

            if (invocation.ArgumentList.Arguments.Count != 1)
            {
                AddError("Instantiate with parent, position or rotation arguments is not supported yet. " +
                         "Instantiate the object first and then set its transform.", invocation);
                result = method.ReturnsVoid ? null : NewSlot(method.ReturnType, "bad");
                return true;
            }

            ExpressionSyntax argumentExpression = invocation.ArgumentList.Arguments[0].Expression;
            ITypeSymbol argumentType = GetType(argumentExpression);
            Slot argument = EmitExpression(argumentExpression);

            if (argumentType == null)
                return false;

            if (DerivesFromBetterUdon(argumentType))
            {
                Slot sourceObject = EmitGetGameObject(argument);
                Slot cloneObject = EmitInstantiateGameObject(sourceObject);

                ITypeSymbol behaviourType = method.IsGenericMethod && method.TypeArguments.Length == 1
                    ? Substitute(method.TypeArguments[0])
                    : argumentType;

                Slot clone = EmitFindBehaviour(cloneObject, "UnityEngineGameObject", behaviourType, invocation);
                result = ConvertTo(clone, Substitute(method.ReturnType));
                return true;
            }

            if (GetFullName(argumentType) == "UnityEngine.GameObject")
            {
                Slot cloneObject = EmitInstantiateGameObject(argument);
                result = ConvertTo(cloneObject, Substitute(method.ReturnType));
                return true;
            }

            AddError("Instantiate is supported for GameObjects and BetterUdon behaviours.", invocation);
            result = NewSlot(method.ReturnType, "bad");
            return true;
        }

        private Slot EmitGetGameObject(Slot component)
        {
            Slot gameObject = NewSlot(_model.Compilation.GetTypeByMetadataName("UnityEngine.GameObject"), "instantiateSource");
            _asm.Push(component);
            _asm.Push(gameObject);
            Extern("UnityEngineComponent.__get_gameObject__UnityEngineGameObject", "gameObject");
            return gameObject;
        }

        private Slot EmitInstantiateGameObject(Slot source)
        {
            Slot clone = NewSlot(_model.Compilation.GetTypeByMetadataName("UnityEngine.GameObject"), "instantiateClone");
            _asm.Push(source);
            _asm.Push(clone);
            Extern("VRCInstantiate.__Instantiate__UnityEngineGameObject__UnityEngineGameObject", "Instantiate");
            return clone;
        }

        /// <summary>
        /// Udon exposes a handful of generic Unity methods with an extra <c>SystemType</c> parameter and
        /// a <c>Component</c> return value. These are the ones worth supporting.
        /// </summary>
        private bool TryEmitGenericUnityMethod(IMethodSymbol method, InvocationExpressionSyntax invocation,
            Slot forcedReceiver, out Slot result)
        {
            result = null;

            if (!method.IsGenericMethod || method.TypeArguments.Length != 1)
                return false;

            ITypeSymbol typeArgument = method.TypeArguments[0];

            if (typeArgument.IsValueType)
                return false;

            string containingTypeName = UdonTypeSystem.GetUdonTypeName(method.ContainingType);

            string signature;

            switch (method.Name)
            {
                case "GetComponent":
                    signature = $"{containingTypeName}.__GetComponent__SystemType__UnityEngineComponent";
                    break;

                case "GetComponentInChildren":
                    signature = $"{containingTypeName}.__GetComponentInChildren__SystemType{(method.Parameters.Length > 0 ? "_SystemBoolean" : string.Empty)}__UnityEngineComponent";
                    break;

                case "GetComponentInParent":
                    signature = $"{containingTypeName}.__GetComponentInParent__SystemType{(method.Parameters.Length > 0 ? "_SystemBoolean" : string.Empty)}__UnityEngineComponent";
                    break;

                default:
                    return false;
            }

            Type systemType;
            bool isBehaviour = DerivesFromBetterUdon(typeArgument);

            if (isBehaviour)
            {
                // The C# component is removed from a built world. Looking the behaviour up by its own
                // type would return null there, so the backing UdonBehaviour is resolved instead; that
                // is the object that owns the variables.
                if (method.Name != "GetComponent")
                {
                    AddError($"'{method.Name}<{typeArgument.Name}>' is not supported for BetterUdon behaviours. " +
                             "Use GetComponent on the object itself, or keep a public UdonBehaviour reference.", invocation);
                    result = NewSlot(method.ReturnType, "bad");
                    return true;
                }

                systemType = typeof(VRC.Udon.UdonBehaviour);
            }
            else
            {
                systemType = UdonTypeSystem.ToSystemType(typeArgument);
            }

            if (systemType == null)
            {
                AddError($"Unable to resolve the component type '{typeArgument}'.", invocation);
                result = NewSlot(method.ReturnType, "bad");
                return true;
            }

            Slot instance = invocation.Expression is MemberAccessExpressionSyntax memberAccess
                ? EmitExpression(memberAccess.Expression)
                : forcedReceiver ?? _thisSlot;

            // A GameObject can host several behaviours, so a typed lookup scans the UdonBehaviours and
            // picks the one whose type marker matches.
            if (isBehaviour)
            {
                result = EmitFindBehaviour(instance, containingTypeName, typeArgument, invocation);
                return true;
            }

            // GetComponentInChildren<T>(includeInactive)
            Slot includeInactive = null;

            if (method.Parameters.Length > 0)
            {
                includeInactive = invocation.ArgumentList.Arguments.Count > 0
                    ? ConvertTo(EmitExpression(invocation.ArgumentList.Arguments[0].Expression), _boolType)
                    : EmitDefaultArgument(method.Parameters[0], _boolType);
            }

            Slot typeSlot = ConstantSlot(_systemTypeSymbol, systemType, "SystemType");
            Slot componentSlot = NewSlot(_componentTypeSymbol, "component");

            _asm.Push(instance);
            _asm.Push(typeSlot);
            if (includeInactive != null)
                _asm.Push(includeInactive);
            _asm.Push(componentSlot);
            Extern(signature, $"'{method.Name}<{typeArgument.Name}>'");

            result = ConvertTo(componentSlot, method.ReturnType);
            return true;
        }

        /// <summary>
        /// Finds the UdonBehaviour whose hidden type marker is <paramref name="typeArgument"/>, scanning
        /// every UdonBehaviour on the object (a GameObject may host several BetterUdon behaviours).
        /// </summary>
        private Slot EmitFindBehaviour(Slot instance, string containingTypeName, ITypeSymbol typeArgument, SyntaxNode node)
        {
            ITypeSymbol componentArrayType = _model.Compilation.CreateArrayTypeSymbol(_componentTypeSymbol);
            bool anyBehaviour = typeArgument.ToDisplayString() == BetterUdonBaseTypeName;

            string lookupType = containingTypeName == "UnityEngineGameObject"
                ? "UnityEngineGameObject"
                : "UnityEngineComponent";

            Slot array = NewSlot(componentArrayType, "components");
            Slot udonType = ConstantSlot(_systemTypeSymbol, typeof(VRC.Udon.UdonBehaviour), "SystemType");

            _asm.Push(instance);
            _asm.Push(udonType);
            _asm.Push(array);
            Extern($"{lookupType}.__GetComponents__SystemType__UnityEngineComponentArray", "GetComponents(UdonBehaviour)");

            Slot result = NewSlot(_componentTypeSymbol, "component");
            Copy(ConstantSlot(_objectType, null), result);

            Slot length = NewSlot(_intType, "count");
            _asm.Push(array);
            _asm.Push(length);
            Extern("UnityEngineComponentArray.__get_Length__SystemInt32", "component count");

            Slot index = NewSlot(_intType, "index");
            Copy(IntConstant(0), index);

            string condition = NewLabel("componentCondition");
            string end = NewLabel("componentEnd");
            string next = NewLabel("componentNext");

            _asm.MarkLabel(condition);
            Slot isLess = EmitBinaryOperator(index, length, _intType, "op_LessThan", _boolType, node);
            _asm.JumpIfFalse(isLess, end);

            Slot candidate = NewSlot(_componentTypeSymbol, "candidate");
            _asm.Push(array);
            _asm.Push(index);
            _asm.Push(candidate);
            Extern("UnityEngineComponentArray.__Get__SystemInt32__UnityEngineComponent", "component read");

            if (anyBehaviour)
            {
                Copy(candidate, result);
                _asm.Jump(end);
                return result;
            }

            Slot marker = EmitGetProgramVariable(candidate, TypeMarkerSymbol, "behaviour type");
            Slot expected = ConstantSlot(_stringType, typeArgument.ToDisplayString());
            Slot matches = EmitBinaryOperator(marker, expected, _stringType, "op_Equality", _boolType, node);

            _asm.JumpIfFalse(matches, next);
            Copy(candidate, result);
            _asm.Jump(end);

            _asm.MarkLabel(next);
            Slot incremented = EmitBinaryOperator(index, IntConstant(1), _intType, "op_Addition", _intType, null);
            Copy(incremented, index);
            _asm.Jump(condition);
            _asm.MarkLabel(end);

            return result;
        }

        private const string EventTimingType = "VRCUdonCommonEnumsEventTiming";

        /// <summary>C# leaves out this optional argument of the delayed events; Udon has to pass it.</summary>
        private Slot UpdateTiming() =>
            ConstantSlot(_objectType, VRC.Udon.Common.Enums.EventTiming.Update, EventTimingType);

        /// <summary>The arguments of a call by parameter. Optional ones that the call leaves out are null.</summary>
        private static ExpressionSyntax[] OrderArguments(IMethodSymbol method, InvocationExpressionSyntax invocation)
        {
            ExpressionSyntax[] result = new ExpressionSyntax[method.Parameters.Length];

            for (int i = 0; i < invocation.ArgumentList.Arguments.Count; i++)
            {
                ArgumentSyntax argument = invocation.ArgumentList.Arguments[i];
                result[argument.NameColon == null ? i : IndexOfParameter(method, argument.NameColon.Name.Identifier.ValueText)] = argument.Expression;
            }

            return result;
        }

        private Slot EmitIntrinsic(IMethodSymbol method, InvocationExpressionSyntax invocation, Slot forcedReceiver)
        {
            // These APIs are also callable on *another* behaviour, which is how BetterUdon behaviours
            // talk to each other.
            Slot receiver = forcedReceiver ?? _thisSlot;

            if (invocation.Expression is MemberAccessExpressionSyntax receiverAccess)
            {
                Slot target = EmitCallReceiver(invocation);

                if (target != null)
                    receiver = target;
            }

            // Evaluated in the order they are written, and passed in the order of the parameters.
            int lastSideEffect = LastSideEffect(invocation.ArgumentList);
            ExpressionSyntax[] ordered = OrderArguments(method, invocation);
            Slot[] arguments = new Slot[ordered.Length];

            for (int i = 0; i < invocation.ArgumentList.Arguments.Count; i++)
            {
                ExpressionSyntax argument = invocation.ArgumentList.Arguments[i].Expression;
                arguments[System.Array.IndexOf(ordered, argument)] = Hold(EmitExpression(argument), i < lastSideEffect);
            }

            if (method.Name.StartsWith("SendCustomEvent", StringComparison.Ordinal) && !ResolveEventName(invocation, arguments))
                return null;

            if (method.Name.EndsWith("ProgramVariable", StringComparison.Ordinal) && !ResolveVariableName(invocation, arguments))
                return method.ReturnsVoid ? null : NewSlot(_objectType, "bad");

            string signature;

            switch (method.Name)
            {
                case "SendCustomEvent":
                    signature = $"{UdonReceiverType}.__SendCustomEvent__SystemString__SystemVoid";
                    _asm.Push(receiver);
                    _asm.Push(ConvertTo(arguments[0], _stringType));
                    Extern(signature, "SendCustomEvent");
                    return null;

                case "SendCustomEventDelayedSeconds":
                    _asm.Push(receiver);
                    _asm.Push(ConvertTo(arguments[0], _stringType));
                    _asm.Push(ConvertTo(arguments[1], _floatType));
                    _asm.Push(arguments.ElementAtOrDefault(2) ?? UpdateTiming());
                    Extern($"{UdonReceiverType}.__SendCustomEventDelayedSeconds__SystemString_SystemSingle_{EventTimingType}__SystemVoid", "SendCustomEventDelayedSeconds");
                    return null;

                case "SendCustomEventDelayedFrames":
                    _asm.Push(receiver);
                    _asm.Push(ConvertTo(arguments[0], _stringType));
                    _asm.Push(ConvertTo(arguments[1], _intType));
                    _asm.Push(arguments.ElementAtOrDefault(2) ?? UpdateTiming());
                    Extern($"{UdonReceiverType}.__SendCustomEventDelayedFrames__SystemString_SystemInt32_{EventTimingType}__SystemVoid", "SendCustomEventDelayedFrames");
                    return null;

                case "GetProgramVariable":
                {
                    Slot result = NewSlot(_objectType, "progvar");
                    _asm.Push(receiver);
                    _asm.Push(ConvertTo(arguments[0], _stringType));
                    _asm.Push(result);
                    Extern($"{UdonReceiverType}.__GetProgramVariable__SystemString__SystemObject", "GetProgramVariable");
                    return result;
                }

                case "SetProgramVariable":
                    _asm.Push(receiver);
                    _asm.Push(ConvertTo(arguments[0], _stringType));
                    _asm.Push(ConvertTo(arguments[1], _objectType));
                    Extern($"{UdonReceiverType}.__SetProgramVariable__SystemString_SystemObject__SystemVoid", "SetProgramVariable");
                    return null;

                case "RequestSerialization":
                    EmitPackBeforeStart(receiver);
                    _asm.Push(receiver);
                    Extern($"{UdonReceiverType}.__RequestSerialization__SystemVoid", "RequestSerialization");
                    return null;

                case "SendCustomNetworkEvent":
                {
                    // SendCustomNetworkEvent(NetworkEventTarget target, string eventName[, params object[]])
                    const string targetType = "VRCUdonCommonInterfacesNetworkEventTarget";

                    int parameterCount = arguments.Length - 2;

                    ExpressionSyntax sentBy = invocation.Expression switch
                    {
                        MemberAccessExpressionSyntax access => access.Expression,
                        MemberBindingExpressionSyntax _ => invocation.FirstAncestorOrSelf<ConditionalAccessExpressionSyntax>()?.Expression,
                        _ => null
                    };

                    if (!ValidateNetworkEvent(sentBy, ordered, invocation))
                        return null;

                    if (parameterCount > 8)
                    {
                        AddError("SendCustomNetworkEvent supports at most 8 parameters.", invocation);
                        return null;
                    }

                    System.Text.StringBuilder networkSignature = new System.Text.StringBuilder();
                    networkSignature.Append(UdonReceiverType).Append(".__SendCustomNetworkEvent__").Append(targetType).Append("_SystemString");

                    for (int i = 0; i < parameterCount; i++)
                        networkSignature.Append("_SystemObject");

                    networkSignature.Append("__SystemVoid");

                    _asm.Push(receiver);
                    _asm.Push(arguments[0]);
                    _asm.Push(ConvertTo(arguments[1], _stringType));

                    for (int i = 0; i < parameterCount; i++)
                        _asm.Push(ConvertTo(arguments[i + 2], _objectType));

                    Extern(networkSignature.ToString(), "SendCustomNetworkEvent");
                    return null;
                }

                case "TakeOwnership":
                {
                    // Networking.SetOwner(Networking.LocalPlayer, gameObject)
                    Slot player = NewSlot(_model.Compilation.GetTypeByMetadataName("VRC.SDKBase.VRCPlayerApi"), "ownerPlayer");
                    _asm.Push(player);
                    Extern("VRCSDKBaseNetworking.__get_LocalPlayer__VRCSDKBaseVRCPlayerApi", "Networking.LocalPlayer");

                    Slot target = NewSlot(_model.Compilation.GetTypeByMetadataName("UnityEngine.GameObject"), "ownerTarget");
                    _asm.Push(receiver);
                    _asm.Push(target);
                    Extern("UnityEngineComponent.__get_gameObject__UnityEngineGameObject", "gameObject");

                    _asm.Push(player);
                    _asm.Push(target);
                    Extern("VRCSDKBaseNetworking.__SetOwner__VRCSDKBaseVRCPlayerApi_UnityEngineGameObject__SystemVoid", "Networking.SetOwner");
                    return null;
                }

                // 'base.OnDeserialization(result)': the versions of BetterUdonBehaviour do nothing.
                case "OnPreSerialization":
                case "OnDeserialization":
                case "OnPostSerialization":
                    return null;

                default:
                    AddError($"'{method.Name}' is not supported inside Udon code.", invocation);
                    return method.ReturnsVoid ? null : NewSlot(method.ReturnType, "bad");
            }
        }

        /// <summary>
        /// Expands a call to a user method inline. Udon has no call stack, so every user method call is
        /// inlined into the calling entry point.
        /// </summary>
        private Slot InlineMethod(IMethodSymbol method, Slot instance, List<Slot> arguments, SyntaxNode node, out List<Slot> parameterSlots)
        {
            parameterSlots = null;
            return InlineMethodCore(method, instance, arguments, node, out parameterSlots);
        }

        private Slot InlineMethod(IMethodSymbol method, Slot instance, List<Slot> arguments, SyntaxNode node)
        {
            Slot result = InlineMethodCore(method, instance, arguments, node, out List<Slot> parameterSlots);
            ReplaceReferences(method, arguments, parameterSlots);
            return result;
        }

        /// <summary>
        /// The current value of a ref or out argument, and the variable that gets the new one. The reference
        /// is taken here: neither later arguments nor the called method can redirect it.
        /// </summary>
        private Slot EmitReferenceArgument(ArgumentSyntax argument, IParameterSymbol parameter, out LValue target)
        {
            // Nothing reads the old value of an out argument, and a struct variable without a value has no array to copy.
            bool isUnassigned = parameter.RefKind == RefKind.Out && UdonTypeSystem.IsUserStruct(Substitute(parameter.Type));

            if (argument.Expression is DeclarationExpressionSyntax { Designation: SingleVariableDesignationSyntax _ } declaration)
            {
                // out var x
                ILocalSymbol variable = (ILocalSymbol)GetDeclaredSymbol(declaration.Designation);
                Slot local = DeclareLocal(variable, Substitute(variable.Type), variable.Name);
                BoxIfCaptured(variable);
                target = LocalLValue(FindLocal(variable));
                return isUnassigned ? EmitDefaultValueSlot(local.Type) : local;
            }

            target = EmitHeldLValue(argument.Expression, true);

            if (target != null)
                return isUnassigned ? EmitDefaultValueSlot(target.Type) : target.Get(false);

            AddError($"The argument for '{parameter.Name}' must be a variable because it is passed by reference.", argument);
            return EmitExpression(argument.Expression);
        }

        /// <summary>
        /// Puts the final values of ref and out parameters into the list of arguments, where the caller of
        /// a method finds them.
        /// </summary>
        private static void ReplaceReferences(IMethodSymbol method, List<Slot> arguments, List<Slot> parameterSlots)
        {
            for (int i = 0; parameterSlots != null && i < parameterSlots.Count && i < arguments.Count; i++)
            {
                if (IsReference(method.Parameters[i]))
                    arguments[i] = parameterSlots[i];
            }
        }

        /// <summary>Writes the final values of ref and out parameters to the caller's variables.</summary>
        private static void WriteReferences(LValue[] targets, List<Slot> values)
        {
            for (int i = 0; i < targets.Length && i < values.Count; i++)
            {
                if (targets[i] != null && values[i] != null)
                    targets[i].Set(values[i]);
            }
        }

        private const int MaxTypeNesting = 12;

        private static int NestingDepth(ITypeSymbol type)
        {
            switch (type)
            {
                case IArrayTypeSymbol array:
                    return 1 + NestingDepth(array.ElementType);
                case INamedTypeSymbol named when named.IsGenericType:
                    return 1 + named.TypeArguments.Select(NestingDepth).DefaultIfEmpty().Max();
                default:
                    return 0;
            }
        }

        private Slot InlineMethodCore(IMethodSymbol method, Slot instance, List<Slot> arguments, SyntaxNode node, out List<Slot> parameterSlots)
        {
            parameterSlots = null;

            if (method.IsStatic || method.MethodKind == MethodKind.Constructor)
                RunStaticConstructor(method.ContainingType);

            PushTypeParameterMap(method);

            if (method.IsGenericMethod)
            {
                _genericInstantiations.Add(method);

                bool tooDeep = method.TypeArguments.Any(type => NestingDepth(type) > MaxTypeNesting);

                if ((tooDeep || _genericInstantiations.Count > BetterUdonComplexity.GenericBudget) && !_genericExplosionReported)
                {
                    _genericExplosionReported = true;
                    AddError(tooDeep
                        ? $"The generic method '{method.Name}' calls itself with a larger type every time, which is not supported."
                        : $"This behaviour contains more than {_genericInstantiations.Count} generic " +
                          "method instantiations. Reduce generic breadth or split the behaviour.",
                        node);
                }
            }

            try
            {
                if (method.DeclaringSyntaxReferences.Length == 0)
                {
                    AddError($"'{method.Name}' has no source code available to inline.", node);
                    return method.ReturnsVoid ? null : NewSlot(method.ReturnType, "bad");
                }

                if (MakesEnumerator(method))
                    return CreateEnumerator(method, instance, arguments, node, out parameterSlots);

                if (IsRecursiveMethod(method))
                    return EmitRecursiveCall(method, instance, arguments, out parameterSlots);

                if (_methodsInProgress.Contains(method))
                {
                    ReportRecursion(method);
                    return method.ReturnsVoid ? null : NewSlot(method.ReturnType, "bad");
                }

                Slot result = method.ReturnsVoid ? null : NewSlot(method.ReturnType, "ret");
                string endLabel = NewLabel("callEnd");

                Slot previousThis = _thisSlot;
                bool previousThisIsStruct = _thisIsStruct;

                _methodsInProgress.Add(method);

                try
                {
                    using (PushScope())
                    {
                        parameterSlots = new List<Slot>(method.Parameters.Length);
                        IMethodSymbol parameterDefinition = method.OriginalDefinition ?? method;

                        for (int i = 0; i < method.Parameters.Length; i++)
                        {
                            IParameterSymbol parameter = parameterDefinition.Parameters[i];
                            ITypeSymbol parameterType = Substitute(method.Parameters[i].Type);
                            Slot parameterSlot = DeclareLocal(parameter, parameterType, parameter.Name);
                            parameterSlots.Add(parameterSlot);

                            // Parameters inside an inlined method can be assigned to, so they need a private copy.
                            if (i < arguments.Count)
                                Copy(ConvertTo(arguments[i], parameterType), parameterSlot);
                            else
                                EmitDefaultValue(parameterSlot, parameterType);

                            if (method.Name == "Equals" && i < arguments.Count && UdonTypeSystem.IsUserStruct(arguments[i]?.Type))
                                _structsInObjects[parameterSlot] = arguments[i].Type;

                            BoxIfCaptured(parameter);
                        }

                        if (instance != null)
                        {
                            ITypeSymbol instanceType = Substitute(method.ContainingType);

                            // The method can assign the variable that the object was called through.
                            if (UdonTypeSystem.IsUserClass(instanceType) && instance != _thisSlot)
                                instance = Rebox(instance, instanceType);

                            _thisSlot = instance;
                            _thisIsStruct = UdonTypeSystem.HasLayout(instanceType);
                        }
                        else if (_thisIsStruct && method.IsStatic)
                        {
                            _thisIsStruct = false;
                        }

                        ReturnContext returnContext = new ReturnContext { ReturnSlot = result, EndLabel = endLabel };
                        EmitMethodBody(method, returnContext);

                        _thisSlot = previousThis;
                        _thisIsStruct = previousThisIsStruct;
                    }
                }
                finally
                {
                    _methodsInProgress.Remove(method);
                }

                _asm.MarkLabel(endLabel);

                if (UdonTypeSystem.IsUserStruct(result?.Type))
                    _unsharedStructs.Add(result);

                return result;
            }
            finally
            {
                PopTypeParameterMap();
            }
        }

        #endregion

        #region Object and array creation

        private Slot EmitObjectCreation(ExpressionSyntax creationExpression, ArgumentListSyntax argumentList, InitializerExpressionSyntax initializer)
        {
            ITypeSymbol type = GetType(creationExpression);

            // 'new Action(Method)'
            if (type?.TypeKind == TypeKind.Delegate && argumentList?.Arguments.Count == 1)
                return EmitDelegateOperand(Unwrap(argumentList.Arguments[0].Expression), type);


            IMethodSymbol constructor = GetSymbolInfo(creationExpression).Symbol as IMethodSymbol;

            if (constructor != null && !IsUserDefinedMethod(constructor) && constructor.Parameters.Any(parameter => IsComparer(parameter.Type)))
            {
                AddError(UdonAlternatives.Comparers, creationExpression);
                return NewSlot(type, "bad");
            }

            List<Slot> arguments = EmitConstructorArguments(constructor, argumentList, creationExpression, out LValue[] references);
            Slot created = EmitObjectCreation(creationExpression, type, constructor, arguments, argumentList, initializer);
            WriteReferences(references, arguments);
            return created;
        }

        private Slot EmitObjectCreation(ExpressionSyntax creationExpression, ITypeSymbol type, IMethodSymbol constructor,
            List<Slot> arguments, ArgumentListSyntax argumentList, InitializerExpressionSyntax initializer)
        {
            if (IsPairType(type))
                return arguments.Count == 2 ? CreatePair(arguments[0], arguments[1], (INamedTypeSymbol)type) : EmitDefaultValueSlot(type);

            // Dictionary<K,V> is lowered to [ keys, values, count ].
            if (TryGetDictionaryTypes(type, out ITypeSymbol dictionaryKeyType, out ITypeSymbol dictionaryValueType))
            {
                bool isCopy = arguments.Count > 0 && constructor?.Parameters[0].Type.SpecialType != SpecialType.System_Int32;
                Slot dictionary = CreateDictionary(dictionaryKeyType, dictionaryValueType,
                    arguments.Count > 0 && !isCopy ? ConvertTo(arguments[0], _intType) : IntConstant(0));

                if (isCopy)
                    EmitDictionaryCopy(dictionary, dictionaryKeyType, dictionaryValueType, arguments[0],
                        GetType(argumentList.Arguments[0].Expression), creationExpression);

                ApplyDictionaryInitializer(dictionary, dictionaryKeyType, dictionaryValueType, initializer);
                return dictionary;
            }

            Slot CreateSequence(ITypeSymbol elementType, bool unique)
            {
                if (arguments.Count == 0 || constructor?.Parameters[0].Type.SpecialType == SpecialType.System_Int32)
                    return CreateList(elementType, arguments.Count > 0 ? ConvertTo(arguments[0], _intType) : IntConstant(0));

                Slot copy = CreateList(elementType, IntConstant(0));
                EmitCopyConstructor(copy, elementType, arguments[0], GetType(argumentList.Arguments[0].Expression), unique, creationExpression);
                return copy;
            }

            // List<T> is lowered to a two element object[] by the compiler.
            if (TryGetListElementType(type, out ITypeSymbol listElementType))
            {
                Slot list = CreateSequence(listElementType, false);
                ApplySequenceInitializer(list, listElementType, initializer, false);
                return list;
            }

            // Queue<T> and Stack<T> share the same [items, count] representation.
            if (TryGetQueueElementType(type, out ITypeSymbol queueElementType))
                return CreateSequence(queueElementType, false);

            if (TryGetStackElementType(type, out ITypeSymbol stackElementType))
                return CreateSequence(stackElementType, false);

            if (TryGetHashSetElementType(type, out ITypeSymbol hashSetElementType))
            {
                Slot set = CreateSequence(hashSetElementType, true);
                ApplySequenceInitializer(set, hashSetElementType, initializer, true);
                return set;
            }

            if (UdonTypeSystem.IsNullable(type, out _))
            {
                Slot nullable = NewSlot(type, "nullable");
                Copy(arguments.Count > 0 ? ConvertTo(arguments[0], type) : ConstantSlot(_objectType, null), nullable);
                return nullable;
            }

            // 'new T()' does not name the constructor.
            if (constructor == null && UdonTypeSystem.IsUserClass(type))
                constructor = ((INamedTypeSymbol)type).InstanceConstructors.FirstOrDefault(candidate => candidate.Parameters.Length == 0);

            if (UdonTypeSystem.IsUserClass(type))
                return EmitClassCreation((INamedTypeSymbol)type, constructor, arguments, initializer, creationExpression);

            if (IsTaskType(type) && (arguments.Count > 0 || type.Name == "Task"))
            {
                AddError(type.Name == "Task" ? "Udon has no threads, so a Task cannot be created. Call an async method." : $"'{type.Name}' only works without arguments.", creationExpression);
                return NewSlot(type, "bad");
            }

            if (GetCompiledClass(type) is INamedTypeSymbol replacement)
                return Rebox(EmitClassCreation(replacement, replacement.InstanceConstructors[0], arguments, null, creationExpression), type);

            if (UdonTypeSystem.IsUserStruct(type))
            {
                StructLayout layout = GetStructLayout(type);
                Slot slot = NewObjectArraySlot(layout.Fields.Count, type);
                bool assignsAll = AssignsAllFields(constructor);

                foreach (IFieldSymbol field in layout.Fields)
                {
                    if (assignsAll && !UdonTypeSystem.IsUserStruct(field.Type))
                        continue;

                    Slot fieldValue = NewSlot(field.Type);
                    EmitDefaultValue(fieldValue, field.Type);
                    StoreStructField(slot, layout.GetIndex(field), fieldValue);
                }

                if (constructor != null && constructor.Parameters.Length > 0)
                    InlineMethod(constructor, slot, arguments, creationExpression);

                if (initializer != null)
                    ApplyInitializer(slot, type, initializer);

                _unsharedStructs.Add(slot);
                return slot;
            }

            // new T() / new SomeStruct() with no arguments is the default value, not an extern call.
            if (type != null && type.IsValueType && arguments.Count == 0 &&
                (constructor == null || constructor.Parameters.Length == 0))
            {
                Slot defaultValue = NewSlot(type, "new");
                EmitDefaultValue(defaultValue, type);
                ApplyMemberInitializer(defaultValue, initializer);
                return defaultValue;
            }

            Slot result = NewSlot(type, "new");

            if (constructor == null)
            {
                AddError($"Unable to resolve a constructor for '{type}'.", creationExpression);
                return result;
            }

            for (int i = 0; i < arguments.Count; i++)
            {
                ITypeSymbol parameterType = constructor != null && i < constructor.Parameters.Length
                    ? constructor.Parameters[i].Type
                    : null;
                _asm.Push(ConvertTo(arguments[i], parameterType));
            }

            _asm.Push(result);
            Extern(UdonExternSignatures.Method(constructor), $"constructor for '{type?.Name}'");

            ApplyMemberInitializer(result, initializer);
            return result;
        }

        /// <summary>Lowers <c>new Vector3 { x = 1 }</c> and <c>new GameObject { name = "a" }</c>.</summary>
        private void ApplyMemberInitializer(Slot target, InitializerExpressionSyntax initializer)
        {
            if (initializer == null)
                return;

            foreach (ExpressionSyntax expression in initializer.Expressions)
            {
                AssignmentExpressionSyntax assignment = expression as AssignmentExpressionSyntax;
                ISymbol member = assignment != null ? GetSymbolInfo(assignment.Left).Symbol : null;

                if (member is IFieldSymbol field)
                {
                    InitializeMember(new ExternMemberLValue(this, target, UdonExternSignatures.FieldGet(field),
                        UdonExternSignatures.FieldSet(field), field.Type), assignment.Right);
                }
                else if (member is IPropertySymbol property && !property.IsIndexer)
                {
                    InitializeMember(new ExternMemberLValue(this, target, UdonExternSignatures.PropertyGet(property),
                        UdonExternSignatures.PropertySet(property), property.Type), assignment.Right);
                }
                else
                {
                    AddError("This initializer entry is not supported. Assign it after creating the object.", expression);
                }
            }
        }

        /// <summary><c>member = value</c>, or <c>member = { ... }</c>, which fills the object that is already there.</summary>
        private void InitializeMember(LValue member, ExpressionSyntax value)
        {
            if (!(value is InitializerExpressionSyntax nested))
            {
                member.Set(ConvertTo(EmitCollectionArgument(value, member.Type), member.Type));
                return;
            }

            ITypeSymbol type = member.Type;
            Slot current = member.Get(false);

            if (nested.Expressions.All(entry => entry is AssignmentExpressionSyntax { Left: ImplicitElementAccessSyntax _ }) &&
                nested.Expressions.Count > 0 && (type is IArrayTypeSymbol { Rank: 1 } || TryGetListElementType(type, out _)))
            {
                TryGetSequence(current, type, out Sequence elements);

                foreach (AssignmentExpressionSyntax entry in nested.Expressions.Cast<AssignmentExpressionSyntax>())
                {
                    ArgumentSyntax index = ((ImplicitElementAccessSyntax)entry.Left).ArgumentList.Arguments[0];
                    InitializeMember(ItemAt(elements, Hold(ConvertTo(EmitExpression(index.Expression), _intType))), entry.Right);
                }
            }
            else if (TryGetDictionaryTypes(type, out ITypeSymbol keyType, out ITypeSymbol valueType))
                ApplyDictionaryInitializer(current, keyType, valueType, nested);
            else if (TryGetListElementType(type, out ITypeSymbol elementType))
                ApplySequenceInitializer(current, elementType, nested, false);
            else if (TryGetHashSetElementType(type, out elementType))
                ApplySequenceInitializer(current, elementType, nested, true);
            else if (UdonTypeSystem.HasLayout(type))
                ApplyInitializer(current, type, nested);
            else
                ApplyMemberInitializer(current, nested);

            // Vector3 and the like are copies, so the changed value has to go back.
            if (UdonTypeSystem.IsExternStruct(type))
                member.Set(current);
        }

        /// <summary>Lowers <c>new List&lt;T&gt; { a, b }</c> and <c>new HashSet&lt;T&gt; { a, b }</c>.</summary>
        private void ApplySequenceInitializer(Slot collection, ITypeSymbol elementType,
            InitializerExpressionSyntax initializer, bool unique)
        {
            if (initializer == null)
                return;

            foreach (ExpressionSyntax expression in initializer.Expressions)
            {
                if (expression is AssignmentExpressionSyntax || expression is InitializerExpressionSyntax)
                {
                    AddError("Only element values are supported in this collection initializer.", expression);
                    continue;
                }

                Slot value = ConvertTo(EmitCollectionArgument(expression, elementType), elementType);

                if (!unique)
                {
                    EmitSequencePush(collection, elementType, value, expression);
                    continue;
                }

                string endLabel = NewLabel("setInitEnd");
                Slot index = EmitListIndexOf(collection, elementType, value, expression);
                Slot missing = EmitBinaryOperator(index, IntConstant(0), _intType, "op_LessThan", _boolType, expression);
                _asm.JumpIfFalse(missing, endLabel);
                EmitSequencePush(collection, elementType, value, expression);
                _asm.MarkLabel(endLabel);
            }
        }

        /// <summary>Lowers <c>{ { key, value } }</c> and <c>{ [key] = value }</c>.</summary>
        private void ApplyDictionaryInitializer(Slot dictionary, ITypeSymbol keyType, ITypeSymbol valueType,
            InitializerExpressionSyntax initializer)
        {
            if (initializer == null)
                return;

            foreach (ExpressionSyntax expression in initializer.Expressions)
            {
                ExpressionSyntax keySyntax = null;
                ExpressionSyntax valueSyntax = null;

                if (expression is InitializerExpressionSyntax pair && pair.Expressions.Count == 2)
                {
                    keySyntax = pair.Expressions[0];
                    valueSyntax = pair.Expressions[1];
                }
                else if (expression is AssignmentExpressionSyntax assignment &&
                         assignment.Left is ImplicitElementAccessSyntax access &&
                         access.ArgumentList.Arguments.Count == 1 &&
                         !(assignment.Right is InitializerExpressionSyntax))
                {
                    keySyntax = access.ArgumentList.Arguments[0].Expression;
                    valueSyntax = assignment.Right;
                }

                if (keySyntax == null)
                {
                    AddError("Unsupported dictionary initializer entry.", expression);
                    continue;
                }

                Slot key = ConvertTo(EmitCollectionArgument(keySyntax, keyType), keyType);
                Slot value = ConvertTo(EmitCollectionArgument(valueSyntax, valueType), valueType);

                // { key, value } calls Add, and [key] = value replaces.
                if (expression is InitializerExpressionSyntax)
                    EmitDictionaryAdd(dictionary, keyType, valueType, key, value, expression);
                else
                    EmitDictionarySet(dictionary, keyType, valueType, key, value, expression);
            }
        }

        /// <summary><c>new Bag { "a", "b" }</c> calls <c>Add</c> for each value.</summary>
        private void EmitInitializerAdd(Slot target, IMethodSymbol add, ExpressionSyntax expression)
        {
            List<ExpressionSyntax> values = expression is InitializerExpressionSyntax several
                ? several.Expressions.ToList()
                : new List<ExpressionSyntax> { expression };
            List<Slot> arguments = new List<Slot>();

            for (int i = 0; i < add.Parameters.Length; i++)
            {
                IParameterSymbol parameter = add.Parameters[i];
                ITypeSymbol parameterType = Substitute(parameter.Type);
                arguments.Add(i < values.Count
                    ? CopyToTemporary(ConvertTo(EmitCollectionArgument(values[i], parameterType), parameterType))
                    : EmitDefaultArgument(parameter, parameterType));
            }

            if (UdonTypeSystem.IsUserClass(target.Type))
                EmitObjectCall(add, target, arguments, expression);
            else
                InlineMethod(add, target, arguments, expression);
        }

        private void ApplyInitializer(Slot target, ITypeSymbol type, InitializerExpressionSyntax initializer)
        {
            StructLayout layout = GetStructLayout(type);
            if (layout == null)
                return;

            foreach (ExpressionSyntax expression in initializer.Expressions)
            {
                if (ModelFor(expression).GetCollectionInitializerSymbolInfo(expression).Symbol is IMethodSymbol { ReducedFrom: null } add)
                {
                    EmitInitializerAdd(target, add, expression);
                    continue;
                }

                if (!(expression is AssignmentExpressionSyntax assignment))
                {
                    AddError("This initializer entry is not supported. Assign it after creating the object.", expression);
                    continue;
                }

                ISymbol member = GetSymbolInfo(assignment.Left).Symbol;

                // 'new Grid { [3] = 9 }'
                if (assignment.Left is ImplicitElementAccessSyntax access && member is IPropertySymbol indexer)
                {
                    List<Slot> position = access.ArgumentList.Arguments.Select(argument => Hold(EmitExpression(argument.Expression))).ToList();
                    InitializeMember(ObjectPropertyLValue(target, indexer, assignment, position), assignment.Right);
                    continue;
                }
                IPropertySymbol property = member as IPropertySymbol;
                IFieldSymbol field = member as IFieldSymbol ??
                    (property != null && !IsVirtualObjectProperty(property) ? GetBackingField(property) : null);
                int index = field != null ? GetFieldIndex(type, field) : -1;

                if (index >= 0)
                {
                    InitializeMember(new StructFieldLValue(this, target, index, Substitute(field.Type)), assignment.Right);
                }
                else if (property != null && (AccessorHasBody(property.SetMethod) || IsVirtualObjectProperty(property)))
                {
                    InitializeMember(ObjectPropertyLValue(target, property, assignment), assignment.Right);
                }
                else
                {
                    AddError($"'{assignment.Left}' cannot be set in an initializer.", assignment);
                }
            }
        }

        private Slot EmitArrayCreation(InitializerExpressionSyntax initializer, ExpressionSyntax node)
        {
            ITypeSymbol arrayType = GetType(node);

            if (!(arrayType is IArrayTypeSymbol arraySymbol))
            {
                AddError("Unable to determine the array type.", node);
                return NewSlot(_objectType, "bad");
            }

            if (initializer != null)
                return EmitArrayInitializer(initializer, arrayType, node);

            if (arraySymbol.Rank > 1)
                return EmitGridCreation(arraySymbol, ((ArrayCreationExpressionSyntax)node).Type.RankSpecifiers[0].Sizes, node);

            Slot arraySlot = NewSlot(arrayType, "arr");

            SyntaxNode rankNode = node;
            ExpressionSyntax sizeExpression = null;

            if (rankNode is ArrayCreationExpressionSyntax arrayCreation)
                sizeExpression = arrayCreation.Type.RankSpecifiers.FirstOrDefault()?.Sizes.FirstOrDefault();
            else if (rankNode is ImplicitArrayCreationExpressionSyntax)
                sizeExpression = null;

            if (sizeExpression == null)
            {
                AddError("Array creation requires a size or an initializer.", node);
                return arraySlot;
            }

            Slot sizeSlot = ConvertTo(EmitExpression(sizeExpression), _intType);
            CreateArray(arraySlot, arrayType, sizeSlot);

            // Arrays of value types that are stored in an object[] would start with null elements.
            if (StartsAsNull(arraySymbol.ElementType))
                FillDefaultStructs(arraySlot, arrayType, sizeSlot, arraySymbol.ElementType, node);

            return arraySlot;
        }

        private Slot EmitArrayInitializer(InitializerExpressionSyntax initializer, ITypeSymbol arrayType, SyntaxNode node)
        {
            if (!(arrayType is IArrayTypeSymbol arraySymbol))
            {
                AddError("Unable to determine the array type.", node);
                return NewSlot(arrayType, "bad");
            }

            return arraySymbol.Rank > 1 ? EmitGridInitializer(initializer, arraySymbol) : EmitArrayOf(initializer.Expressions, arraySymbol);
        }

        private Slot EmitArrayOf(IReadOnlyList<ExpressionSyntax> values, IArrayTypeSymbol arrayType)
        {
            Slot arraySlot = NewSlot(arrayType, "arr");
            int size = values.Count;
            CreateArray(arraySlot, arrayType, IntConstant(size));

            for (int i = 0; i < size; i++)
            {
                ArrayElementLValue element = new ArrayElementLValue(this, arraySlot, IntConstant(i), arrayType, arrayType.ElementType);

                if (!TryEmitDelegateValue(values[i], arrayType.ElementType, values[i], out Slot value))
                    value = EmitExpression(values[i]);

                element.Set(value);
            }

            return arraySlot;
        }

        private void CreateArray(Slot target, ITypeSymbol arrayType, Slot size)
        {
            _asm.Push(size);
            _asm.Push(target);
            Extern(UdonExternSignatures.ArrayConstructor(arrayType), "array allocation");
        }

        /// <summary>True for a value type whose arrays are an <c>object[]</c>.</summary>
        private static bool StartsAsNull(ITypeSymbol elementType)
        {
            return UdonTypeSystem.IsUserStruct(elementType) || UdonTypeSystem.HasNoArrayType(elementType);
        }

        private void FillDefaultStructs(Slot array, ITypeSymbol arrayType, Slot size, ITypeSymbol elementType, SyntaxNode node)
        {
            Slot index = NewSlot(_intType, "fillIdx");
            Copy(IntConstant(0), index);

            string conditionLabel = NewLabel("fillCond");
            string endLabel = NewLabel("fillEnd");

            _asm.MarkLabel(conditionLabel);
            Slot isLess = EmitBinaryOperator(index, size, _intType, "op_LessThan", _boolType, node);
            _asm.JumpIfFalse(isLess, endLabel);

            Slot defaultValue = NewSlot(elementType, "elemDefault");
            EmitDefaultValue(defaultValue, elementType);

            ArrayElementLValue element = new ArrayElementLValue(this, array, index, arrayType, elementType);
            element.Set(defaultValue);

            Slot next = EmitBinaryOperator(index, IntConstant(1), _intType, "op_Addition", _intType, node);
            Copy(next, index);

            _asm.Jump(conditionLabel);
            _asm.MarkLabel(endLabel);
        }

        #endregion

        #region Field initializers

        private object EvaluateFieldInitializer(IFieldSymbol field)
        {
            object defaultValue = GetDefaultValueForField(field.Type);

            ExpressionSyntax initializer = GetFieldInitializer(field);
            return initializer == null ? defaultValue : EvaluateStaticExpression(initializer, field.Type);
        }

        private object GetDefaultValueForField(ITypeSymbol type)
        {
            // Heap initial values are applied after assembly, so this must be a plain CLR value.
            return GetDefaultValue(type);
        }

        /// <summary>
        /// Evaluates an expression at compile time so it can be baked into the initial heap values.
        /// </summary>
        private object EvaluateStaticExpression(ExpressionSyntax expression, ITypeSymbol targetType)
        {
            expression = Unwrap(expression);

            if (expression is DefaultExpressionSyntax)
                return GetDefaultValue(targetType);

            if (UdonTypeSystem.IsNullable(targetType, out ITypeSymbol underlying))
                return IsNullExpression(expression) ? null : EvaluateStaticExpression(expression, underlying);

            if (expression is InitializerExpressionSyntax arrayInitializer && targetType is IArrayTypeSymbol)
                return BuildStaticArray(targetType, arrayInitializer);

            if (expression is TupleExpressionSyntax tuple &&
                TryGetTupleElements(targetType ?? GetType(tuple), tuple.Arguments.Count, out List<IFieldSymbol> elements))
            {
                return elements.Select((element, i) => EvaluateStaticExpression(tuple.Arguments[i].Expression, element.Type)).ToArray();
            }

            Optional<object> constant;
            try
            {
                constant = GetConstantValue(expression);
            }
            catch (Exception e)
            {
                AddError($"Internal compiler error evaluating '{expression}' ({e.Message}); model tree '{_model.SyntaxTree.FilePath}', node tree '{expression.SyntaxTree.FilePath}'.", expression);
                return GetDefaultValue(targetType);
            }
            if (constant.HasValue)
                return MaterializeConstant(constant.Value, targetType);

            if (expression is ObjectCreationExpressionSyntax objectCreation)
            {
                // The type of the whole creation is more reliable than the type reference node: an
                // unbound identifier yields no symbol while the expression still has its type.
                ITypeSymbol type = GetType(objectCreation) ?? Substitute(GetTypeInfo(objectCreation.Type).Type);

                if (UdonTypeSystem.IsUserStruct(type) && !IsPairType(type))
                    return BuildStaticStruct(type, objectCreation);

                // Extern value types (Color, Vector3, ...) are ordinary CLR structs, so their
                // constructor can just be invoked while compiling.
                object constructed = objectCreation.Initializer == null && !IsPairType(type)
                    ? TryConstructExternValue(type, objectCreation.ArgumentList)
                    : null;

                if (constructed != null)
                    return constructed;

                AddError($"The field initializer '{expression}' cannot be evaluated at compile time. " +
                         "Assign it in Start instead.", expression);

                return GetDefaultValue(type);
            }

            if (expression is ArrayCreationExpressionSyntax arrayCreation)
            {
                if (arrayCreation.Initializer != null)
                    return BuildStaticArray(GetType(arrayCreation), arrayCreation.Initializer);

                ExpressionSyntax sizeExpression = arrayCreation.Type.RankSpecifiers.FirstOrDefault()?.Sizes.FirstOrDefault();
                Optional<object> sizeConstant = sizeExpression != null ? GetConstantValue(sizeExpression) : default;

                if (sizeConstant.HasValue && sizeConstant.Value is int size && GetType(arrayCreation) is IArrayTypeSymbol sizedArrayType)
                {
                    bool storedAsObject = UdonTypeSystem.HasLayout(sizedArrayType.ElementType) ||
                                          UdonTypeSystem.IsUserInterface(sizedArrayType.ElementType) ||
                                          UdonTypeSystem.IsBehaviour(sizedArrayType.ElementType) ||
                                          UdonTypeSystem.HasNoArrayType(sizedArrayType.ElementType);
                    Type elementType = storedAsObject ? null : UdonTypeSystem.ToSystemType(sizedArrayType.ElementType);
                    Array array = elementType != null ? Array.CreateInstance(elementType, size) : new object[size];

                    for (int i = 0; i < size; i++)
                        array.SetValue(GetDefaultValue(sizedArrayType.ElementType), i);

                    return array;
                }
            }

            if (expression is ImplicitArrayCreationExpressionSyntax implicitArray && implicitArray.Initializer != null)
                return BuildStaticArray(GetType(implicitArray), implicitArray.Initializer);

            AddError($"The field initializer '{expression}' must be a compile time constant. Assign it in _start instead.", expression);
            return GetDefaultValue(targetType);
        }

        /// <summary>
        /// Evaluates <c>new SomeStruct(args)</c> for a struct that Udon already knows about by
        /// invoking its real constructor in the editor. Returns null when the arguments are not
        /// compile time values or no constructor matches.
        /// </summary>
        private object TryConstructExternValue(ITypeSymbol type, ArgumentListSyntax arguments)
        {
            if (arguments == null)
                return null;

            Type systemType = UdonTypeSystem.ToSystemType(type);

            if (systemType == null || !systemType.IsValueType)
                return null;

            object[] values = new object[arguments.Arguments.Count];

            for (int i = 0; i < values.Length; i++)
            {
                ExpressionSyntax argument = arguments.Arguments[i].Expression;
                values[i] = EvaluateStaticExpression(argument, GetType(argument));

                if (values[i] == null)
                    return null;
            }

            foreach (System.Reflection.ConstructorInfo constructor in systemType.GetConstructors())
            {
                System.Reflection.ParameterInfo[] parameters = constructor.GetParameters();

                if (parameters.Length != values.Length)
                    continue;

                object[] converted = new object[values.Length];
                bool matches = true;

                for (int i = 0; i < values.Length; i++)
                {
                    try
                    {
                        converted[i] = Convert.ChangeType(values[i], parameters[i].ParameterType,
                            System.Globalization.CultureInfo.InvariantCulture);
                    }
                    catch
                    {
                        matches = false;
                        break;
                    }
                }

                if (!matches)
                    continue;

                try
                {
                    return constructor.Invoke(converted);
                }
                catch
                {
                    return null;
                }
            }

            return null;
        }

        private object BuildStaticStruct(ITypeSymbol type, ObjectCreationExpressionSyntax creation)
        {
            StructLayout layout = GetStructLayout(type);
            if (layout == null)
                return null;

            object[] fields = (object[])GetDefaultValue(type);
            IMethodSymbol constructor = GetSymbolInfo(creation).Symbol as IMethodSymbol;

            if (constructor != null && constructor.DeclaringSyntaxReferences.Length > 0)
                RunStaticConstructor(constructor, creation.ArgumentList, null, layout, fields, creation);

            if (creation.Initializer == null)
                return fields;

            foreach (ExpressionSyntax expression in creation.Initializer.Expressions)
            {
                int index = -1;

                if (expression is AssignmentExpressionSyntax assignment)
                    index = StaticFieldIndex(assignment.Left, layout);

                if (index < 0)
                {
                    AddStaticConstructorError(creation, expression);
                    return fields;
                }

                fields[index] = EvaluateStaticExpression(((AssignmentExpressionSyntax)expression).Right,
                    layout.Fields[index].Type);
            }

            return fields;
        }

        private void AddStaticConstructorError(SyntaxNode creation, SyntaxNode cause)
        {
            AddError($"The field initializer '{creation}' cannot be evaluated at compile time because of '{cause}'. " +
                     "Assign it in Start instead.", creation);
        }

        /// <summary>The struct field that <c>x</c>, <c>this.x</c> or an auto property refers to, or -1.</summary>
        private int StaticFieldIndex(ExpressionSyntax target, StructLayout layout)
        {
            if (target is MemberAccessExpressionSyntax memberAccess && !(memberAccess.Expression is ThisExpressionSyntax))
                return -1;

            ISymbol member = GetSymbolInfo(target).Symbol;
            IFieldSymbol field = member as IFieldSymbol ?? (member is IPropertySymbol property ? GetBackingField(property) : null);
            return field != null ? layout.GetIndex(field) : -1;
        }

        /// <summary>
        /// Runs a constructor that only assigns parameters and constants to fields while compiling.
        /// Anything else is reported, because the initial heap value would differ from C#.
        /// </summary>
        private bool RunStaticConstructor(IMethodSymbol constructor, ArgumentListSyntax argumentList,
            Dictionary<ISymbol, object> outerValues, StructLayout layout, object[] fields, SyntaxNode creation)
        {
            Dictionary<ISymbol, object> values = new Dictionary<ISymbol, object>(SymbolEqualityComparer.Default);

            object Evaluate(ExpressionSyntax expression, ITypeSymbol type, Dictionary<ISymbol, object> known)
            {
                ISymbol symbol = known != null ? GetSymbolInfo(expression).Symbol : null;
                return symbol is IParameterSymbol && known.TryGetValue(symbol, out object value)
                    ? MaterializeConstant(value, type)
                    : EvaluateStaticExpression(expression, type);
            }

            if (argumentList != null)
            {
                for (int i = 0; i < argumentList.Arguments.Count; i++)
                {
                    ArgumentSyntax argument = argumentList.Arguments[i];
                    int target = argument.NameColon != null
                        ? IndexOfParameter(constructor, argument.NameColon.Name.Identifier.ValueText)
                        : i;

                    if (target < 0 || target >= constructor.Parameters.Length || constructor.Parameters[target].IsParams)
                    {
                        AddStaticConstructorError(creation, argument);
                        return false;
                    }

                    IParameterSymbol parameter = constructor.Parameters[target];
                    values[parameter.OriginalDefinition] = Evaluate(argument.Expression, Substitute(parameter.Type), outerValues);
                }
            }

            foreach (IParameterSymbol parameter in constructor.Parameters)
            {
                if (values.ContainsKey(parameter.OriginalDefinition))
                    continue;

                ITypeSymbol parameterType = Substitute(parameter.Type);
                values[parameter.OriginalDefinition] = parameter.HasExplicitDefaultValue && parameter.ExplicitDefaultValue != null
                    ? MaterializeConstant(parameter.ExplicitDefaultValue, parameterType)
                    : GetDefaultValue(parameterType);
            }

            ConstructorDeclarationSyntax declaration =
                (ConstructorDeclarationSyntax)constructor.DeclaringSyntaxReferences[0].GetSyntax();

            if (declaration.Initializer != null &&
                GetSymbolInfo(declaration.Initializer).Symbol is IMethodSymbol chained &&
                chained.DeclaringSyntaxReferences.Length > 0 &&
                !RunStaticConstructor(chained, declaration.Initializer.ArgumentList, values, layout, fields, creation))
                return false;

            IEnumerable<SyntaxNode> statements = declaration.ExpressionBody != null
                ? new SyntaxNode[] { declaration.ExpressionBody.Expression }
                : declaration.Body.Statements.Select(s => s is ExpressionStatementSyntax e ? (SyntaxNode)e.Expression : s);

            foreach (SyntaxNode statement in statements)
            {
                int index = -1;
                ExpressionSyntax right = null;

                if (statement is AssignmentExpressionSyntax assignment && assignment.IsKind(SyntaxKind.SimpleAssignmentExpression))
                {
                    index = StaticFieldIndex(assignment.Left, layout);
                    right = assignment.Right;
                }

                bool known = right != null &&
                             (GetConstantValue(right).HasValue || GetSymbolInfo(right).Symbol is IParameterSymbol);

                if (index < 0 || !known)
                {
                    AddStaticConstructorError(creation, statement);
                    return false;
                }

                object value = Evaluate(right, layout.Fields[index].Type, values);
                fields[index] = value is object[] nested && UdonTypeSystem.IsUserStruct(layout.Fields[index].Type)
                    ? CloneStaticStruct(nested, layout.Fields[index].Type)
                    : value;
            }

            return true;
        }

        private object CloneStaticStruct(object[] source, ITypeSymbol type)
        {
            StructLayout layout = GetStructLayout(type);
            if (layout == null)
                return source;

            object[] result = new object[layout.Fields.Count];
            for (int i = 0; i < result.Length && i < source.Length; i++)
            {
                if (UdonTypeSystem.IsUserStruct(layout.Fields[i].Type) && source[i] is object[] nested)
                    result[i] = CloneStaticStruct(nested, layout.Fields[i].Type);
                else
                    result[i] = source[i];
            }

            return result;
        }

        private object BuildStaticArray(ITypeSymbol arrayType, InitializerExpressionSyntax initializer)
        {
            ITypeSymbol elementType = (arrayType as IArrayTypeSymbol)?.ElementType;
            bool elementIsStruct = UdonTypeSystem.IsUserStruct(elementType);
            Type systemType = UdonTypeSystem.HasLayout(elementType) || UdonTypeSystem.IsUserInterface(elementType) ||
                              UdonTypeSystem.HasNoArrayType(elementType)
                ? null
                : UdonTypeSystem.ToSystemType(elementType);

            Array array = systemType != null
                ? Array.CreateInstance(systemType, initializer.Expressions.Count)
                : new object[initializer.Expressions.Count];

            for (int i = 0; i < initializer.Expressions.Count; i++)
            {
                object value = EvaluateStaticExpression(initializer.Expressions[i], elementType);

                if (elementIsStruct && value is object[] structValue)
                    value = CloneStaticStruct(structValue, elementType);

                array.SetValue(value, i);
            }

            return array;
        }

        #endregion
    }
}
