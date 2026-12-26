using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace BetterUdon.Editor
{
    /// <summary>
    /// Checks the methods that Unity and VRChat are meant to call. Udon looks events up by name and writes their
    /// arguments into variables, and says nothing when either does not fit.
    /// </summary>
    internal sealed partial class BehaviourCodeGenerator
    {
        /// <summary>
        /// Methods that look like events but that no UdonBehaviour raises, and what to do instead. Editor messages such
        /// as OnValidate are not listed, because they run on the C# component.
        /// </summary>
        private static readonly Dictionary<string, string> _eventsThatNeverRun = new Dictionary<string, string>
        {
            ["Awake"] = "Use Start or OnEnable.",
            ["OnGUI"] = "Use a Canvas for user interfaces.",
            ["OnApplicationFocus"] = "VRChat does not tell when its window gets or loses focus.",
            ["OnApplicationPause"] = "Use OnPlayerSuspendChanged.",
            ["OnApplicationQuit"] = "Use OnPlayerLeft, which the other players receive.",
            ["OnParticleSystemStopped"] = "Check ParticleSystem.isPlaying in Update.",
            ["OnVideoPlay"] = "Use OnVideoStart.",
            ["OnVideoPause"] = "Check the video player's IsPlaying in Update.",
            ["OnVariableChange"] = "Use [BetterUdonSynced(OnChange = ...)] for synced variables.",
            ["OnAudioFilterRead"] = "It is called on the audio thread, while other events of the same program can be running.",
        };

        private void ReportEventsThatNeverRun()
        {
            HashSet<string> seen = new HashSet<string>();

            for (INamedTypeSymbol current = _behaviourType;
                 current != null && current.ToDisplayString() != BetterUdonBaseTypeName;
                 current = current.BaseType)
            {
                foreach (IMethodSymbol method in current.GetMembers().OfType<IMethodSymbol>())
                {
                    if (method.IsStatic || method.MethodKind != MethodKind.Ordinary || method.DeclaringSyntaxReferences.Length == 0 ||
                        !_eventsThatNeverRun.TryGetValue(method.Name, out string advice) || !seen.Add(method.Name) ||
                        UdonRegistry.Instance.TryGetEvent(method.Name, out _) && method.Name != "OnVariableChange" || IsMentioned(method.Name))
                        continue;

                    AddError($"'{method.Name}' never runs in Udon. {advice}",
                        method.DeclaringSyntaxReferences[0].GetSyntax());
                }
            }
        }

        /// <summary>
        /// Whether a script of the project uses the method for anything but calling its base version. The user's own code
        /// can call such a method, also through SendCustomEvent.
        /// </summary>
        private bool IsMentioned(string name)
        {
            foreach (SyntaxTree tree in _model.Compilation.SyntaxTrees)
            {
                foreach (SyntaxToken token in tree.GetRoot().DescendantTokens().Where(t => t.ValueText == name))
                {
                    if (token.IsKind(SyntaxKind.StringLiteralToken))
                        return true;

                    if (!(token.Parent is SimpleNameSyntax node) || node.Parent is MemberAccessExpressionSyntax { Expression: BaseExpressionSyntax _ })
                        continue;

                    // The argument of nameof only has candidates.
                    SymbolInfo info = _model.Compilation.GetSemanticModel(tree).GetSymbolInfo(node);
                    if (info.CandidateSymbols.Add(info.Symbol).OfType<IMethodSymbol>().Any(m =>
                            IsAssignableTo(_behaviourType, m.ContainingType) || IsAssignableTo(m.ContainingType, _behaviourType)))
                        return true;
                }
            }

            return false;
        }

        /// <summary>The method of the behaviour or its bases that takes as many arguments as the event has.</summary>
        private IMethodSymbol FindEventMethod(string name, UdonEventDefinition definition)
        {
            for (INamedTypeSymbol current = _behaviourType;
                 current != null && current.ToDisplayString() != BetterUdonBaseTypeName;
                 current = current.BaseType)
            {
                IMethodSymbol method = current.GetMembers(name).OfType<IMethodSymbol>().FirstOrDefault(m =>
                    !m.IsStatic && !m.IsAbstract && m.Parameters.Length == definition.ArgumentSymbols.Length);

                if (method != null)
                    return method;
            }

            return null;
        }

        private bool ValidateEventMethod(UdonEventDefinition definition, IMethodSymbol method)
        {
            SyntaxNode location = method.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax();

            if (method.Parameters.Length != definition.ArgumentSymbols.Length)
            {
                string types = string.Join(", ", definition.ArgumentTypes.Select(type => type?.Name ?? "?"));
                AddError($"{method.Name} must take {definition.ArgumentSymbols.Length} argument(s) to match the Udon event" +
                         (types.Length > 0 ? $": {method.Name}({types})." : "."), location);
                return false;
            }

            for (int i = 0; i < method.Parameters.Length; i++)
            {
                IParameterSymbol parameter = method.Parameters[i];
                Type expected = definition.ArgumentTypes[i];
                Type actual = UdonTypeSystem.ToSystemType(parameter.Type);

                if (parameter.RefKind == RefKind.None &&
                    (expected == null || actual == null && !UdonTypeSystem.IsUserEnum(parameter.Type) && !UdonTypeSystem.HasLayout(parameter.Type) ||
                     actual != null && actual.IsAssignableFrom(expected)))
                    continue;

                AddError($"The argument '{parameter.Name}' of {method.Name} has to be a {expected?.Name ?? "value"}, which is what the Udon event passes, " +
                         $"not a {(parameter.RefKind == RefKind.None ? parameter.Type.ToDisplayString() : "reference")}.", location);
                return false;
            }

            // The client reads the answer from a variable. Without one the request counts as unanswered.
            if (method.Name == "OnOwnershipRequest" && method.ReturnType.SpecialType != SpecialType.System_Boolean)
            {
                AddError("OnOwnershipRequest has to return a bool: whether the new owner is accepted.", location);
                return false;
            }

            return true;
        }
    }
}
