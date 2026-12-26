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

            // The client finds the method by its name alone.
            if (!_networkCallableNames.Add(method.Name) || GetEntryPointCandidates().Count(m => m.Name == method.Name) > 1)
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
                parameters.Add(new NetworkCallingParameterMetadata(
                    method.Name + "_" + parameter.Name + "__param", parameterType));
            }

            _networkMetadata.Add(new NetworkCallingEntrypointMetadata(
                method.Name, new NetworkCallableAttribute(rate), parameters.ToArray()));

            _asm.MarkEntryPoint(method.Name);
            _exportedEntryPoints.Add(method.Name);

            ReturnContext returnContext = new ReturnContext { EndLabel = NewLabel("networkEnd") };

            using (PushScope())
            {
                List<Slot> arguments = new List<Slot>();

                foreach (IParameterSymbol parameter in method.Parameters)
                {
                    Slot slot = GetParameterSlot(method.Name + "_" + parameter.Name + "__param", parameter.Type);
                    arguments.Add(slot);

                    // An event that this one sends to the local player runs at once and writes its own
                    // arguments into the same variables, so the method works on copies.
                    slot.IsParameter = false;
                    slot.IsField = true;
                    Slot local = NewSlot(parameter.Type, parameter.Name);
                    _asm.Copy(slot, local);
                    _scopes[_scopes.Count - 1][parameter] = local;
                }

                if (IsRecursiveMethod(method))
                {
                    EmitRecursiveEntryPoint(method, arguments, null);
                }
                else
                {
                    foreach (IParameterSymbol parameter in method.Parameters)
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

        /// <summary>
        /// Checks an event whose name is known against the method that receives it. The client refuses a wrong
        /// number or type of arguments while the program runs, and the exception stops the behaviour.
        /// </summary>
        private bool ValidateNetworkEvent(InvocationExpressionSyntax invocation)
        {
            SeparatedSyntaxList<ArgumentSyntax> arguments = invocation.ArgumentList.Arguments;

            if (arguments.Any(a => a.NameColon != null) || !(GetConstantValue(arguments[1].Expression).Value is string name))
                return true;

            ITypeSymbol receiver = invocation.Expression is MemberAccessExpressionSyntax access && !(access.Expression is ThisExpressionSyntax)
                ? GetType(access.Expression)
                : _remoteType ?? _behaviourType;

            if (receiver == null || receiver.ToDisplayString() == "VRC.Udon.UdonBehaviour")
                return true;

            List<IMethodSymbol> methods = FindMethods(receiver, name);

            // A derived class can have the method.
            if (methods.Count == 0)
                return true;

            int sent = arguments.Count - 2;
            IMethodSymbol callable = methods.FirstOrDefault(IsNetworkCallable);

            if (callable == null)
            {
                if (sent == 0 && !name.StartsWith("_") && methods.Any(m => m.Parameters.Length == 0))
                    return true;

                AddError($"'{name}' needs [NetworkCallable] to receive this event: without it, only methods without " +
                         "parameters whose names do not start with an underscore can be called over the network.", invocation);
                return false;
            }

            if (callable.Parameters.Length != sent)
            {
                AddError($"'{name}' takes {callable.Parameters.Length} argument(s), but the network event sends {sent}.", invocation);
                return false;
            }

            for (int i = 0; i < sent; i++)
            {
                ITypeSymbol type = GetType(arguments[i + 2].Expression);

                if (type == null || type.SpecialType == SpecialType.System_Object || type.TypeKind == TypeKind.Error)
                    continue;

                if (!SymbolEqualityComparer.Default.Equals(ToSentType(type), ToSentType(callable.Parameters[i].Type)))
                {
                    AddError($"'{name}({callable.Parameters[i].Name})' takes a {callable.Parameters[i].Type.ToDisplayString()}, but the " +
                             $"network event sends a {type.ToDisplayString()}. Network events do not convert: add a cast.", arguments[i + 2]);
                    return false;
                }
            }

            return true;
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
