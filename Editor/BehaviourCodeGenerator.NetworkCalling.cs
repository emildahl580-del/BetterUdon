using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using VRC.SDK3.UdonNetworkCalling;

namespace BetterUdon.Editor
{
    /// <summary>
    /// <c>[NetworkCallable]</c>: network events with parameters.
    ///
    /// The client sends the arguments, looks the entry point up by name and writes each parameter into
    /// a heap variable named after <see cref="NetworkCallingEntrypointMetadata.Parameters"/>. The
    /// compiler therefore declares an entry point whose parameter symbols are named
    /// <c>&lt;Method&gt;_&lt;parameter&gt;__param</c> and publishes matching metadata on the program asset.
    /// </summary>
    internal sealed partial class BehaviourCodeGenerator
    {
        private readonly List<NetworkCallingEntrypointMetadata> _networkMetadata =
            new List<NetworkCallingEntrypointMetadata>();

        private readonly HashSet<string> _networkCallableNames = new HashSet<string>();

        public IReadOnlyList<NetworkCallingEntrypointMetadata> NetworkMetadata => _networkMetadata;

        private static bool IsNetworkCallable(IMethodSymbol method)
        {
            return method.GetAttributes().Any(a => a.AttributeClass?.Name == "NetworkCallableAttribute");
        }

        /// <summary>Validates and registers a network callable method; returns false on error.</summary>
        private bool TryEmitNetworkCallableEntryPoint(IMethodSymbol method)
        {
            SyntaxNode location = method.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax();

            if (!ValidateNetworkCallable(method, location))
                return false;

            if (SyncModeOverride == 1)
            {
                AddError($"This behaviour is [BetterUdonBehaviourSyncMode(None)], so '{method.Name}' cannot be called over the network. " +
                         "Use NoVariableSync.", location);
                return false;
            }

            // The client finds the method by its name alone.
            if (!_networkCallableNames.Add(method.Name) || GetEntryPointCandidates(_behaviourType).Count(m => m.Name == method.Name) > 1)
            {
                AddError($"Duplicate network callable method name '{method.Name}'. Overloading is not supported.", location);
                return false;
            }

            AttributeData attribute = method.GetAttributes().First(a => a.AttributeClass?.Name == "NetworkCallableAttribute");
            int rate = attribute.ConstructorArguments.Length > 0 && attribute.ConstructorArguments[0].Value is int value ? value : 5;

            if (rate < 1 || rate > 100)
            {
                AddError($"[NetworkCallable({rate})] on '{method.Name}': the events per second must be between 1 and 100.", location);
                return false;
            }

            List<NetworkCallingParameterMetadata> parameters = new List<NetworkCallingParameterMetadata>();

            List<string> parameterNames = new List<string>();

            foreach (IParameterSymbol parameter in method.Parameters)
            {
                System.Type parameterType = UdonTypeSystem.ToSystemType(ToSentType(parameter.Type));

                if (parameterType == null || !VRC.Udon.UdonNetworkTypes.CanSync(parameterType))
                {
                    AddError($"Network callable parameter '{method.Name}({parameter.Name})' has type " +
                             $"'{parameter.Type.ToDisplayString()}', which cannot be sent over the network.", location);
                    return false;
                }

                // The name is per method so two network callables can use the same parameter name with
                // different types without sharing a heap variable.
                string symbol = method.Name + "_" + parameter.Name + "__param";
                while (_asm.Slots.Any(slot => slot.Name == symbol) || parameterNames.Contains(symbol))
                    symbol += "_";

                parameterNames.Add(symbol);
                parameters.Add(new NetworkCallingParameterMetadata(symbol, parameterType));
            }

            _networkMetadata.Add(new NetworkCallingEntrypointMetadata(
                method.Name, new NetworkCallableAttribute(rate), parameters.ToArray()));

            _usesNetworkEvents = true;
            _asm.MarkEntryPoint(method.Name);
            _exportedEntryPoints.Add(method.Name);

            ReturnContext returnContext = new ReturnContext { EndLabel = NewLabel("networkEnd") };

            using (PushScope())
            {
                List<Slot> arguments = new List<Slot>();

                for (int i = 0; i < method.Parameters.Length; i++)
                {
                    IParameterSymbol parameter = method.OriginalDefinition.Parameters[i];
                    Slot slot = GetParameterSlot(parameterNames[i], method.Parameters[i].Type);
                    arguments.Add(slot);

                    // An event that this one sends to the local player runs at once and writes its own
                    // arguments into the same variables, so the method works on copies.
                    slot.IsParameter = false;
                    slot.IsField = true;
                    Slot local = NewSlot(method.Parameters[i].Type, parameter.Name);
                    _asm.Copy(slot, local);
                    _scopes[_scopes.Count - 1][parameter] = local;
                }

                if (IsRecursiveMethod(method))
                {
                    EmitRecursiveEntryPoint(method, arguments, null);
                }
                else
                {
                    foreach (IParameterSymbol parameter in method.OriginalDefinition.Parameters)
                        BoxIfCaptured(parameter);

                    EmitMethodBody(method, returnContext);
                }
            }

            _asm.MarkLabel(returnContext.EndLabel);
            Halt();
            return true;
        }

        /// <summary>User enums and arrays of them are sent as their underlying numbers.</summary>
        private ITypeSymbol ToSentType(ITypeSymbol type)
        {
            if (type is IArrayTypeSymbol { Rank: 1 } array && UdonTypeSystem.IsUserEnum(array.ElementType))
                return _model.Compilation.CreateArrayTypeSymbol(ToSentType(array.ElementType));

            return UdonTypeSystem.IsUserEnum(type) ? ((INamedTypeSymbol)type).EnumUnderlyingType : type;
        }

        /// <summary>True when the behaviour can receive network events, or sends them to itself.</summary>
        private bool _usesNetworkEvents;

        /// <summary>
        /// Checks an event against the method that receives it, as far as both are known. VRChat refuses a wrong event
        /// while the world runs: it writes a line to the log, or stops the behaviour that sends it.
        /// </summary>
        /// <param name="sentBy">What the event is sent with: <c>door</c> in <c>door.SendCustomNetworkEvent</c>. Null for this behaviour.</param>
        /// <param name="arguments">The target, the name and the values.</param>
        private bool ValidateNetworkEvent(ExpressionSyntax sentBy, IReadOnlyList<ExpressionSyntax> arguments, SyntaxNode node)
        {
            bool toItself = sentBy == null || IsBehaviourReceiver(sentBy);
            ITypeSymbol receiver = toItself ? _remoteType ?? _behaviourType : GetType(sentBy);

            if (toItself && _remoteType == null)
                _usesNetworkEvents = true;

            // Code of a base class runs in every class that derives from it, and only one of them needs the method.
            INamedTypeSymbol writtenIn = toItself ? GetDeclaringBehaviour(node) ?? _behaviourType : receiver as INamedTypeSymbol;
            List<ExpressionSyntax> sent = arguments.Skip(2).ToList();
            List<string> names = new List<string>();
            CollectConstantTexts(arguments[1], names);

            foreach (string name in names)
            {
                if (!ValidateNetworkEvent(name, receiver as INamedTypeSymbol, writtenIn, sent, node))
                    return false;
            }

            foreach (ExpressionSyntax value in sent)
            {
                ITypeSymbol type = GetType(value);

                if (!IsKnownSentType(type) || CanBeSent(type))
                    continue;

                AddError($"A {type.ToDisplayString()} cannot be sent over the network.", value);
                return false;
            }

            return true;
        }

        private bool ValidateNetworkEvent(string name, INamedTypeSymbol receiver, INamedTypeSymbol root, List<ExpressionSyntax> sent, SyntaxNode node)
        {
            bool isOurs = DerivesFromBetterUdon(receiver) && receiver.ToDisplayString() != BetterUdonBaseTypeName;
            string firstError = null;
            SyntaxNode firstNode = null;

            if (receiver == null || !isOurs && !receiver.GetMembers(name).OfType<IMethodSymbol>().Any())
                return true;

            // The object can be of any class that derives from the type that is known here.
            IEnumerable<INamedTypeSymbol> types = GetDispatchBehaviourTypes()
                .Where(t => !SymbolEqualityComparer.Default.Equals(t.OriginalDefinition, receiver.OriginalDefinition) && DerivesFromDefinition(t, root))
                .Prepend(receiver);

            foreach (INamedTypeSymbol type in types)
            {
                SyntaxNode place = node;
                string error = isOurs && GetSyncMode(type) == 1
                    ? $"'{type.Name}' is [BetterUdonBehaviourSyncMode(None)], so it cannot receive the network event '{name}'. Use NoVariableSync."
                    : FindNetworkEventError(name, type, isOurs, sent, ref place);

                if (error == null)
                    return true;

                if (firstError != null)
                    continue;

                firstError = error;
                firstNode = place;
            }

            AddError(firstError, firstNode);
            return false;
        }

        private INamedTypeSymbol GetDeclaringBehaviour(SyntaxNode node)
        {
            TypeDeclarationSyntax declaration = node.Ancestors().OfType<TypeDeclarationSyntax>().FirstOrDefault();
            INamedTypeSymbol type = declaration == null ? null : ModelFor(declaration).GetDeclaredSymbol(declaration) as INamedTypeSymbol;
            return DerivesFromBetterUdon(type) ? type : null;
        }

        private string FindNetworkEventError(string name, INamedTypeSymbol type, bool isOurs, List<ExpressionSyntax> sent, ref SyntaxNode place)
        {
            if (isOurs && UdonRegistry.Instance.TryGetEvent(name, out _))
                return $"'{name}' is a built-in event, which cannot be called over the network. Send the event to a public method that does the same.";

            List<IMethodSymbol> methods = isOurs
                ? GetEntryPointCandidates(type).Where(m => m.Name == name).ToList()
                : type.GetMembers(name).OfType<IMethodSymbol>().ToList();
            IMethodSymbol callable = methods.FirstOrDefault(IsNetworkCallable);

            if (callable == null)
            {
                if (methods.Count == 0)
                    return $"'{type.Name}' has no method '{name}' that can receive this network event.";

                IMethodSymbol plain = methods.FirstOrDefault(m => m.Parameters.Length == 0);

                if (sent.Count > 0 || name.StartsWith("_") || plain == null)
                {
                    return $"'{name}' needs [NetworkCallable] to receive this event: without it, only methods without " +
                           "parameters whose names do not start with an underscore can be called over the network.";
                }

                return !isOurs || plain.DeclaredAccessibility == Accessibility.Public && plain.ReturnsVoid && !plain.IsGenericMethod
                    ? null
                    : $"'{name}' has to be a public void method to receive this network event.";
            }

            if (callable.Parameters.Length != sent.Count)
                return $"'{name}' takes {callable.Parameters.Length} argument(s), but the network event sends {sent.Count}.";

            for (int i = 0; i < sent.Count; i++)
            {
                IParameterSymbol parameter = callable.Parameters[i];
                ITypeSymbol expected = Substitute(parameter.Type);
                ITypeSymbol actual = GetType(sent[i]);

                if (!IsKnownSentType(expected))
                    continue;

                // 'default' is null here too, because the parameter of SendCustomNetworkEvent is an object.
                if (expected.IsValueType && GetConstantValue(sent[i]) is { HasValue: true, Value: null })
                {
                    place = sent[i];
                    return $"'{name}({parameter.Name})' takes a {expected.ToDisplayString()}, which cannot be null. Send default({expected.ToDisplayString()}).";
                }

                if (IsKnownSentType(actual) && !SymbolEqualityComparer.Default.Equals(ToSentType(actual), ToSentType(expected)))
                {
                    place = sent[i];
                    return $"'{name}({parameter.Name})' takes a {expected.ToDisplayString()}, but the network event sends a " +
                           $"{actual.ToDisplayString()}. Network events do not convert: add a cast.";
                }
            }

            return null;
        }

        /// <summary>The texts an expression can have, such as both names in <c>open ? nameof(Close) : nameof(Open)</c>.</summary>
        private void CollectConstantTexts(ExpressionSyntax expression, List<string> texts)
        {
            expression = Unwrap(expression);

            if (GetConstantValue(expression).Value is string text)
            {
                texts.Add(text);
            }
            else if (expression is ConditionalExpressionSyntax conditional)
            {
                CollectConstantTexts(conditional.WhenTrue, texts);
                CollectConstantTexts(conditional.WhenFalse, texts);
            }
        }

        /// <summary>False for an <c>object</c>, which can hold anything, and for a type parameter.</summary>
        private static bool IsKnownSentType(ITypeSymbol type) =>
            type != null && type.SpecialType != SpecialType.System_Object && type.TypeKind != TypeKind.Error &&
            type.TypeKind != TypeKind.TypeParameter && !(type is IArrayTypeSymbol { ElementType: ITypeParameterSymbol _ });

        private bool CanBeSent(ITypeSymbol type)
        {
            System.Type sent = UdonTypeSystem.ToSystemType(ToSentType(type));
            return sent != null && VRC.Udon.UdonNetworkTypes.CanSync(sent);
        }

        /// <summary>
        /// <c>NetworkCalling.SendCustomNetworkEvent(door, target, name, ...)</c> does the same as
        /// <c>door.SendCustomNetworkEvent</c>, so it gets the same checks.
        /// </summary>
        private bool ValidateStaticNetworkEvent(IMethodSymbol method, InvocationExpressionSyntax invocation)
        {
            if (method.Name != "SendCustomNetworkEvent" || GetFullName(method.ContainingType) != "VRC.SDK3.UdonNetworkCalling.NetworkCalling")
                return true;

            ExpressionSyntax[] arguments = OrderArguments(method, invocation);
            ExpressionSyntax receiver = Unwrap(arguments[0]);

            // '(IUdonEventReceiver)this', or 'door.udonBehaviour'.
            while (receiver is CastExpressionSyntax cast)
                receiver = Unwrap(cast.Expression);

            if (IsUdonBehaviourField(GetSymbolInfo(receiver).Symbol))
                receiver = receiver is MemberAccessExpressionSyntax access ? access.Expression : null;

            return ValidateNetworkEvent(receiver, arguments.Skip(1).ToList(), invocation);
        }

        /// <summary>A method that says it can be called over the network, but that is no entry point of the program.</summary>
        private void ReportHiddenNetworkCallables()
        {
            for (INamedTypeSymbol current = _behaviourType; current != null; current = current.BaseType)
            {
                foreach (IMethodSymbol method in current.GetMembers().OfType<IMethodSymbol>())
                {
                    if ((method.IsStatic || method.IsAbstract) && IsNetworkCallable(method))
                        ValidateNetworkCallable(method, method.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax());
                }
            }
        }

        /// <summary>
        /// Checks an event for a behaviour on this client whose name is known. Udon ignores an event that the program
        /// does not have, without a message.
        /// </summary>
        private bool ResolveEventName(InvocationExpressionSyntax invocation, List<Slot> arguments)
        {
            ArgumentSyntax argument = invocation.ArgumentList.Arguments[0];
            ITypeSymbol receiver = GetEventReceiver(invocation);

            // The program's own names of events, like _interact, start with an underscore.
            if (argument.NameColon != null || !(GetConstantValue(argument.Expression).Value is string name) || name.StartsWith("_") ||
                !DerivesFromBetterUdon(receiver) || receiver.ToDisplayString() == BetterUdonBaseTypeName)
                return true;

            List<IMethodSymbol> methods = FindMethods(receiver, name);

            // A derived class can have the method.
            if (methods.Count == 0)
                methods = GetDispatchBehaviourTypes().Where(type => DerivesFromDefinition(type, receiver)).SelectMany(type => FindMethods(type, name)).ToList();

            if (methods.Count == 0)
                return Fail($"'{receiver.Name}' has no method '{name}', and neither do classes that derive from it, so this event would do nothing.");

            IMethodSymbol called = methods.FirstOrDefault(m => m.Parameters.Length == 0);

            if (called == null)
                return Fail($"'{name}' has parameters, so an event cannot call it.");

            // 'SendCustomEvent(nameof(Interact))'
            if (UdonRegistry.Instance.TryGetEvent(name, out UdonEventDefinition definition))
            {
                arguments[0] = ConstantSlot(_stringType, definition.UdonName);
                return true;
            }

            if (called.DeclaredAccessibility != Accessibility.Public)
                return Fail($"'{name}' must be public to be called by an event.");

            if (!called.ReturnsVoid || called.IsStatic || called.IsGenericMethod)
                return Fail($"'{name}' must be a void method that is not static or generic to be called by an event.");

            return true;

            bool Fail(string message)
            {
                AddError(message, argument);
                return false;
            }
        }

        /// <summary>
        /// Checks <c>GetProgramVariable</c> and <c>SetProgramVariable</c> with a known name. Udon returns null for a
        /// variable that does not exist, and stores a value of another type, which stops the other behaviour later.
        /// </summary>
        private bool ResolveVariableName(InvocationExpressionSyntax invocation, List<Slot> arguments)
        {
            SeparatedSyntaxList<ArgumentSyntax> syntax = invocation.ArgumentList.Arguments;
            ITypeSymbol receiver = GetEventReceiver(invocation);

            // The names of the compiler's own variables start with an underscore, and so can those of private fields.
            if (syntax.Any(a => a.NameColon != null) || !(GetConstantValue(syntax[0].Expression).Value is string name) ||
                !DerivesFromBetterUdon(receiver) || receiver.ToDisplayString() == BetterUdonBaseTypeName)
                return true;

            ISymbol member = FindVariable(receiver, name) ??
                             GetDispatchBehaviourTypes().Where(type => DerivesFromDefinition(type, receiver))
                                 .Select(type => FindVariable(type, name)).FirstOrDefault(found => found != null);

            if (member == null)
            {
                if (name.StartsWith("_"))
                    return true;

                return Fail($"'{receiver.Name}' has no variable '{name}', and neither do classes that derive from it. " +
                            "Static members, constants and properties with their own code are not variables.", syntax[0]);
            }

            arguments[0] = ConstantSlot(_stringType, HeapName(member));

            if (syntax.Count < 2 || !(GetTypeInfo(syntax[1].Expression).Type is ITypeSymbol given) || given.SpecialType == SpecialType.System_Object)
                return true;

            ITypeSymbol type = Substitute(member is IFieldSymbol field ? field.Type : member is IEventSymbol e ? e.Type : ((IPropertySymbol)member).Type);
            given = Substitute(given);
            Conversion conversion = ((CSharpCompilation)_model.Compilation).ClassifyConversion(given, type);

            if (conversion.IsImplicit)
                arguments[1] = ConvertTo(arguments[1], type);
            else if (!conversion.IsReference && UdonTypeSystem.GetStorageTypeName(given) != UdonTypeSystem.GetStorageTypeName(type))
                return Fail($"'{name}' is a {type.ToDisplayString()} and cannot hold a {given.ToDisplayString()}. Add a cast.", syntax[1]);

            return true;

            bool Fail(string message, SyntaxNode node)
            {
                AddError(message, node);
                return false;
            }
        }

        private ISymbol FindVariable(ITypeSymbol type, string name)
        {
            for (ITypeSymbol current = type; current != null; current = current.BaseType)
            {
                if (current.GetMembers(name).FirstOrDefault(HasHeapVariable) is ISymbol found)
                    return found;
            }

            return null;
        }

        private ITypeSymbol GetEventReceiver(InvocationExpressionSyntax invocation)
        {
            if (invocation.Expression is MemberBindingExpressionSyntax)
                return _conditionalReceiver?.Type;

            return invocation.Expression is MemberAccessExpressionSyntax access && !IsBehaviourReceiver(access.Expression)
                ? GetType(access.Expression)
                : _remoteType ?? _behaviourType;
        }

        /// <summary>The methods with this name, those of the most derived type first.</summary>
        private static List<IMethodSymbol> FindMethods(ITypeSymbol type, string name)
        {
            List<IMethodSymbol> methods = new List<IMethodSymbol>();

            for (ITypeSymbol current = type; current != null; current = current.BaseType)
                methods.AddRange(current.GetMembers(name).OfType<IMethodSymbol>());

            return methods;
        }

        private bool ValidateNetworkCallable(IMethodSymbol method, SyntaxNode location)
        {
            if (UdonRegistry.Instance.TryGetEvent(method.Name, out _))
                return Fail($"'{method.Name}' is a built-in event and cannot be [NetworkCallable].");

            if (method.DeclaredAccessibility != Accessibility.Public)
                return Fail($"Network callable method '{method.Name}' must be public.");

            if (method.IsStatic || method.IsGenericMethod || method.ReturnsVoid == false)
                return Fail($"Network callable method '{method.Name}' must be a non-static, non-generic void method.");

            if (method.IsVirtual || method.IsAbstract || method.IsOverride)
                return Fail($"Network callable method '{method.Name}' cannot be virtual, abstract or an override.");

            if (method.Parameters.Length > 8)
                return Fail($"Network callable method '{method.Name}' cannot have more than 8 parameters.");

            foreach (IParameterSymbol parameter in method.Parameters)
            {
                if (parameter.RefKind != RefKind.None || parameter.IsParams || parameter.HasExplicitDefaultValue)
                    return Fail($"Network callable parameter '{parameter.Name}' cannot be ref/out, params or have a default value.");
            }

            return true;

            bool Fail(string message)
            {
                AddError(message, location);
                return false;
            }
        }
    }
}
