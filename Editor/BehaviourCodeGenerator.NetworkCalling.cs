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

            List<IMethodSymbol> methods = new List<IMethodSymbol>();
            for (ITypeSymbol current = receiver; current != null; current = current.BaseType)
                methods.AddRange(current.GetMembers(name).OfType<IMethodSymbol>());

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
