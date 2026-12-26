using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace BetterUdon.Editor
{
    /// <summary>
    /// <c>StartCoroutine</c> and what belongs to it. The coroutines themselves are the enumerators of
    /// <c>BehaviourCodeGenerator.Enumerators.cs</c>, and the code that decides when each one goes on is the C# in
    /// <see cref="CoroutineSource"/>. This part connects the two with the user's code and with Udon's events.
    ///
    /// A coroutine belongs to the behaviour whose <c>StartCoroutine</c> was called, and stops with it. A call on
    /// another behaviour is therefore an event on that behaviour.
    /// </summary>
    internal sealed partial class BehaviourCodeGenerator
    {
        private const string CompiledNamespace = "BetterUdon.Compiled";
        private const string CoroutineEvent = "__coroutine";

        private static readonly string[] _coroutineMethods = { "StartCoroutine", "StopCoroutine", "StopAllCoroutines" };

        /// <summary>The events that Unity can run as a coroutine. Not <c>Awake</c>, <c>OnEnable</c> or <c>Update</c>.</summary>
        private static readonly string[] _coroutineEvents = { "Start", "OnTrigger", "OnCollision", "OnMouse", "OnBecame" };

        /// <summary>Whether a project calls <c>StartCoroutine</c> on a variable.</summary>
        private static readonly ConditionalWeakTable<Compilation, object> _startsCoroutinesOnOthers = new ConditionalWeakTable<Compilation, object>();

        private bool? _runsCoroutines;

        private static bool IsCoroutineType(ITypeSymbol type) => type != null && CoroutineSource.FindReplacement(type.ToDisplayString()) != null;

        /// <summary>The class that stands for <c>WaitForSeconds</c> and similar types, or null.</summary>
        private INamedTypeSymbol GetCompiledClass(ITypeSymbol type)
        {
            return type != null && (CoroutineSource.FindReplacement(type.ToDisplayString()) ??
                                    TaskSource.FindReplacement(type.OriginalDefinition.ToDisplayString())) is string name
                ? _model.Compilation.GetTypeByMetadataName(name)
                : null;
        }

        /// <summary><c>value is Coroutine</c></summary>
        private Slot EmitCoroutineTypeTest(Slot value, ITypeSymbol sourceType, ITypeSymbol targetType, SyntaxNode node)
        {
            if (IsAssignableTo(sourceType, targetType))
                return EmitIsNotNull(value, node);

            if (!(targetType is INamedTypeSymbol { IsGenericType: true }) && GetCompiledClass(targetType) is INamedTypeSymbol type)
                return EmitClassTest(value, UdonTypeSystem.IsCompiledObject(sourceType) ? _objectType : sourceType, type, node);

            AddError($"Whether a value is a '{targetType.Name}' is not known at runtime. Test for a type without type arguments, such as Task or WaitForSeconds.", node);
            return NewSlot(_boolType, "bad");
        }

        private static bool IsCoroutineMethod(IMethodSymbol method) =>
            _coroutineMethods.Contains(method.Name) && method.ContainingType?.ToDisplayString() == "UnityEngine.MonoBehaviour";

        #region Calls

        private Slot EmitCoroutineMethod(IMethodSymbol method, InvocationExpressionSyntax invocation, Slot forcedReceiver)
        {
            Slot bad = method.ReturnsVoid ? null : NewSlot(method.ReturnType, "bad");
            Slot host = forcedReceiver ?? _remoteReceiver ?? _udonThisSlot;
            ITypeSymbol hostType = forcedReceiver?.Type ?? _remoteType ?? _behaviourType;

            if (invocation.Expression is MemberAccessExpressionSyntax access && !IsBehaviourReceiver(access.Expression))
            {
                hostType = GetType(access.Expression);
                host = EmitCallReceiver(invocation);
            }

            if (host == null)
                return bad;

            if (!DerivesFromBetterUdon(hostType))
            {
                AddError($"'{method.Name}' only works on BetterUdon behaviours.", invocation);
                return bad;
            }

            SeparatedSyntaxList<ArgumentSyntax> arguments = invocation.ArgumentList.Arguments;
            bool isNamed = method.Parameters.Length > 0 && method.Parameters[0].Type.SpecialType == SpecialType.System_String;
            string name = isNamed ? GetConstantValue(arguments[0].Expression).Value as string : null;

            if (isNamed && name == null)
            {
                AddError($"'{method.Name}' needs a name that is known while compiling, such as nameof(Fade). Better: {method.Name}(Fade()).", invocation);
                return bad;
            }

            Slot nameSlot = ConstantSlot(_stringType, name);
            Slot nothing = ConstantSlot(_objectType, null);

            if (method.Name == "StartCoroutine")
            {
                Slot code = isNamed
                    ? CreateNamedCoroutine(name, host, hostType, arguments.Count > 1 ? EmitExpression(arguments[1].Expression) : null, invocation)
                    : EmitExpression(arguments[0].Expression);

                return code == null ? bad : OnHost(host, "Start", new List<Slot> { code, nameSlot }, method.ReturnType);
            }

            if (method.Parameters.Length == 0)
                return OnHost(host, "StopAll", new List<Slot>(), null);

            if (isNamed)
                return OnHost(host, "StopNamed", new List<Slot> { nameSlot }, null);

            Slot stopped = EmitExpression(arguments[0].Expression);

            // The object says itself that it was stopped, whichever behaviour runs it.
            if (IsCoroutineType(method.Parameters[0].Type))
                return CallCoroutines("Stop", stopped);

            return OnHost(host, "StopCode", new List<Slot> { stopped ?? nothing }, null);
        }

        /// <summary><c>StartCoroutine("Fade", 2f)</c></summary>
        private Slot CreateNamedCoroutine(string name, Slot host, ITypeSymbol hostType, Slot argument, SyntaxNode node)
        {
            for (INamedTypeSymbol type = hostType as INamedTypeSymbol; type != null; type = type.BaseType)
            {
                IMethodSymbol method = type.GetMembers(name).OfType<IMethodSymbol>()
                    .FirstOrDefault(candidate => MakesEnumerator(candidate) && !candidate.IsGenericMethod && candidate.Parameters.Length <= 1);

                if (method == null)
                    continue;

                List<Slot> arguments = new List<Slot>();

                if (method.Parameters.Length == 1)
                {
                    ITypeSymbol parameterType = method.Parameters[0].Type;
                    arguments.Add(argument == null ? EmitDefaultValueSlot(parameterType)
                        : IsNumeric(argument.Type) && !SymbolEqualityComparer.Default.Equals(argument.Type, parameterType) ? null : CastItem(argument, parameterType));

                    if (arguments[0] == null)
                        break;
                }

                return host == _udonThisSlot
                    ? InlineMethod(method, _udonThisSlot, arguments, node)
                    : InlineRemoteMethod(method, host, arguments, node);
            }

            AddError($"'{hostType.Name}' has no method '{name}' with 'yield' that takes this argument.", node);
            return null;
        }

        private Slot CallCoroutines(string method, params Slot[] arguments)
        {
            INamedTypeSymbol type = _model.Compilation.GetTypeByMetadataName(CompiledNamespace + ".Coroutines");
            return InlineMethod(type.GetMembers(method).OfType<IMethodSymbol>().Single(), null, arguments.ToList(), null);
        }

        /// <summary>Calls a method of the coroutine code in the program that <paramref name="host"/> runs.</summary>
        private Slot OnHost(Slot host, string method, List<Slot> arguments, ITypeSymbol resultType)
        {
            Slot result = resultType == null ? null : NewSlot(resultType, "coroutine");

            void CallHere()
            {
                Slot value = CallCoroutines(method, (method == "Start" ? arguments.Prepend(_udonThisSlot) : arguments).ToArray());

                if (result != null)
                    Copy(value, result);
            }

            if (host == _udonThisSlot)
            {
                CallHere();
                return result;
            }

            string endLabel = NewLabel("coroutineEnd");

            // In a lambda or an object, the variable often refers to this same behaviour.
            if (RunsCoroutines())
            {
                string otherLabel = NewLabel("coroutineOther");
                _asm.JumpIfFalse(EmitBinaryOperator(host, _udonThisSlot, _objectType, "op_Equality", _boolType, null), otherLabel);
                CallHere();
                _asm.Jump(endLabel);
                _asm.MarkLabel(otherLabel);
            }

            string name = CoroutineEvent + method;

            for (int i = 0; i < arguments.Count; i++)
                EmitWriteBehaviourMember(host, name + "_" + i, arguments[i]);

            _asm.Push(host);
            _asm.Push(ConstantSlot(_stringType, name));
            Extern($"{UdonReceiverType}.__SendCustomEvent__SystemString__SystemVoid", "coroutine of another behaviour");

            if (result != null)
                Copy(EmitReadBehaviourMember(host, name + "_result", resultType, null), result);

            _asm.MarkLabel(endLabel);
            return result;
        }

        #endregion

        #region Events

        /// <summary>
        /// True when coroutines can belong to this behaviour: its own code starts them, or some code of the
        /// project calls <c>StartCoroutine</c> on a variable, which might refer to it.
        /// </summary>
        private bool RunsCoroutines()
        {
            if (_runsCoroutines == null)
                _runsCoroutines = _model.Compilation.GetTypeByMetadataName(CompiledNamespace + ".Coroutines") != null &&
                                  (StartsOwnCoroutines() || StartsCoroutinesOnOthers());

            return _runsCoroutines.Value;
        }

        private bool StartsOwnCoroutines()
        {
            for (INamedTypeSymbol type = _behaviourType; type != null && type.ToDisplayString() != BetterUdonBaseTypeName; type = type.BaseType)
            {
                if (type.GetMembers().OfType<IMethodSymbol>().Any(method => IsEnumerator(method.ReturnType) &&
                        UdonRegistry.Instance.TryGetEvent(method.Name, out _)) ||
                    type.DeclaringSyntaxReferences.Any(source => source.GetSyntax().DescendantTokens().Any(token => token.ValueText == "StartCoroutine")))
                    return true;
            }

            return false;
        }

        private bool StartsCoroutinesOnOthers()
        {
            return (bool)_startsCoroutinesOnOthers.GetValue(_model.Compilation, compilation => compilation.SyntaxTrees
                .Where(tree => tree.GetText().ToString().Contains("StartCoroutine"))
                .SelectMany(tree => tree.GetRoot().DescendantNodes().OfType<InvocationExpressionSyntax>())
                .Any(call => call.Expression is MemberAccessExpressionSyntax { Name: { Identifier: { ValueText: "StartCoroutine" } } } access &&
                             !(access.Expression is ThisExpressionSyntax || access.Expression is BaseExpressionSyntax) ||
                             call.Expression is MemberBindingExpressionSyntax { Name: { Identifier: { ValueText: "StartCoroutine" } } }));
        }

        private bool ProjectMentions(string text) => _model.Compilation.SyntaxTrees.Any(tree => tree.GetText().ToString().Contains(text));

        private void EmitCoroutinesOnDisable()
        {
            if (RunsCoroutines())
                CallCoroutines("Disabled", _udonThisSlot);
        }

        /// <summary><c>IEnumerator Start()</c></summary>
        private void EmitCoroutineEvent(UdonEventDefinition definition, IMethodSymbol method)
        {
            if (!MakesEnumerator(method) || !_coroutineEvents.Any(start => method.Name == start || start != "Start" && method.Name.StartsWith(start, StringComparison.Ordinal)))
            {
                AddError(MakesEnumerator(method)
                    ? $"'{method.Name}' cannot be a coroutine. Make it void and call StartCoroutine in it."
                    : $"'{method.Name}' has to be void, or a method with 'yield'.", method.DeclaringSyntaxReferences[0].GetSyntax());
                Halt();
                return;
            }

            if (definition.UdonName == "_start")
                EmitUnpackBeforeStart();

            List<Slot> arguments = method.Parameters.Select((parameter, i) => GetParameterSlot(definition.ArgumentSymbols[i], parameter.Type)).ToList();

            for (int i = 0; i < arguments.Count && definition.ArgumentTypes != null; i++)
                definition.ArgumentTypes[i] = method.Parameters[i].Type;

            CallCoroutines("Start", _udonThisSlot, InlineMethod(method, _udonThisSlot, arguments, null), ConstantSlot(_stringType, method.Name));

            if (definition.UdonName == "_start")
                EmitCallbacksAfterStart();

            Halt();
        }

        /// <summary>The events that <see cref="CoroutineSource"/> and other behaviours raise.</summary>
        private void EmitCoroutineEntryPoints()
        {
            if (!RunsCoroutines())
                return;

            ITypeSymbol routineType = _model.Compilation.GetTypeByMetadataName(CompiledNamespace + ".Routine");
            ITypeSymbol codeType = _model.Compilation.GetSpecialType(SpecialType.System_Collections_IEnumerator);

            AddEvent("Wait", () => CallCoroutines("WaitEnded", _udonThisSlot));
            AddEvent("Again", () => CallCoroutines("WaitEndedAgain", _udonThisSlot, ConstantSlot(_boolType, false)));
            AddEvent("AgainFrame", () => CallCoroutines("WaitEndedAgain", _udonThisSlot, ConstantSlot(_boolType, true)));
            AddEvent("Continue", () => CallCoroutines("Run", _udonThisSlot, Argument("Continue_routine", routineType)));
            AddEvent("Start", () => Copy(CallCoroutines("Start", _udonThisSlot, Argument("Start_0", codeType), Argument("Start_1", _stringType)),
                Argument("Start_result", routineType)));

            if (ProjectMentions("StopCoroutine"))
            {
                AddEvent("StopCode", () => CallCoroutines("StopCode", Argument("StopCode_0", codeType)));
                AddEvent("StopNamed", () => CallCoroutines("StopNamed", Argument("StopNamed_0", _stringType)));
            }

            if (ProjectMentions("StopAllCoroutines"))
                AddEvent("StopAll", () => CallCoroutines("StopAll"));

            if (!_exportedEntryPoints.Contains("_onDisable"))
            {
                _asm.MarkEntryPoint("_onDisable");
                _exportedEntryPoints.Add("_onDisable");
                EmitCoroutinesOnDisable();
                Halt();
            }

            Slot Argument(string name, ITypeSymbol type) => GetParameterSlot(CoroutineEvent + name, type);

            void AddEvent(string name, Action emitBody)
            {
                _asm.MarkEntryPoint(CoroutineEvent + name);
                emitBody();
                Halt();
            }
        }

        #endregion
    }
}
