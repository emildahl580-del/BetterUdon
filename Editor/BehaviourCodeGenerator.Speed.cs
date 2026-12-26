using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace BetterUdon.Editor
{
    /// <summary>
    /// Ways to do the same work with fewer instructions: one call of a .NET function instead of a loop, and
    /// structs that change their owner instead of being copied.
    /// </summary>
    internal sealed partial class BehaviourCodeGenerator
    {
        #region Searching and copying arrays

        private const string IndexOfSignature =
            "SystemArray.__IndexOf__SystemArray_SystemObject_SystemInt32_SystemInt32__SystemInt32";

        /// <summary>Types whose <c>Equals</c> means the same as <c>==</c>, by the name that Udon uses.</summary>
        private static readonly HashSet<string> _nativelyComparable = new HashSet<string>
        {
            "SystemByte", "SystemSByte", "SystemInt16", "SystemUInt16", "SystemInt32", "SystemUInt32", "SystemInt64", "SystemUInt64",
            "SystemSingle", "SystemDouble", "SystemBoolean", "SystemChar", "SystemString",
        };

        /// <summary>Off to test the code for SDKs that do not have the functions used here.</summary>
        internal static bool UseNativeFunctions = true;

        private static bool HasFunction(string signature) => UseNativeFunctions && UdonRegistry.Instance.IsAvailable && UdonRegistry.Instance.HasExtern(signature);

        /// <summary>
        /// True when <c>Array.IndexOf</c> finds the same item as comparing one by one. It compares boxed values, so
        /// the array has to store exactly the type of the value.
        /// </summary>
        private bool HasNativeSearch(ITypeSymbol elementType)
        {
            string stored = UdonExternSignatures.GetArrayElementTypeName(MakeArrayType(elementType));

            return _nativelyComparable.Contains(stored) && HasFunction(IndexOfSignature) &&
                   (elementType.SpecialType == SpecialType.System_String || stored == UdonTypeSystem.GetStorageTypeName(elementType));
        }

        /// <summary>The index of the first equal item, or -1.</summary>
        private Slot EmitNativeSearch(Slot items, Slot count, ITypeSymbol elementType, Slot value)
        {
            Slot wanted = ConvertTo(value, elementType);
            Slot result = NewSlot(_intType, "indexOf");
            _asm.Push(items);
            _asm.Push(wanted);
            _asm.Push(IntConstant(0));
            _asm.Push(count);
            _asm.Push(result);
            Extern(IndexOfSignature, "search");
            return result;
        }

        /// <summary>Copies the first items of an array to another one that is used at the same time.</summary>
        private void CopyItems(Slot source, Slot target, Slot count, ITypeSymbol elementType, SyntaxNode node)
        {
            EmitCopyItems(new Sequence { Items = source, ElementType = elementType }, IntConstant(0),
                new Sequence { Items = target, ElementType = elementType }, IntConstant(0), count, node);
        }

        #endregion

        #region Structs

        private readonly string _cloneSignature =
            new[] { "SystemArray.__Clone__SystemObject", "SystemObjectArray.__Clone__SystemObject" }.FirstOrDefault(HasFunction);

        /// <summary>Slots with a struct that no variable, field or array refers to yet.</summary>
        private readonly HashSet<Slot> _unsharedStructs = new HashSet<Slot>();

        /// <summary>The struct that the next copy may take as it is.</summary>
        private Slot _movedStruct;

        /// <summary>
        /// Stores a value that is not used afterwards. A struct that was made for this value is not copied again.
        /// </summary>
        private void Move(Slot value, Action<Slot> store)
        {
            Slot previous = _movedStruct;
            _movedStruct = value != null && _unsharedStructs.Remove(value) ? value : null;
            store(value);
            _movedStruct = previous;
        }

        /// <summary>A struct that can be changed without changing anything else.</summary>
        private Slot Unshare(Slot value) => value != null && _unsharedStructs.Contains(value) ? value : MaybeCloneStruct(value);

        /// <summary>
        /// True when an initializer gives a struct variable a new struct, so that it needs no default value. Something
        /// like <c>Item item = Make(item.Count = 1)</c> does need it.
        /// </summary>
        private bool ReplacesWholeStruct(ILocalSymbol local, ITypeSymbol type, EqualsValueClauseSyntax initializer)
        {
            return initializer != null && UdonTypeSystem.IsUserStruct(type) && !IsCaptured(local) &&
                   !initializer.DescendantNodes().OfType<IdentifierNameSyntax>().Any(name => name.Identifier.ValueText == local.Name);
        }

        /// <summary>
        /// C# makes the constructor of a struct assign every field before it can read one, unless it calls another
        /// constructor first.
        /// </summary>
        private static bool AssignsAllFields(IMethodSymbol constructor)
        {
            return constructor?.Parameters.Length > 0 && constructor.DeclaringSyntaxReferences.Length > 0 &&
                   constructor.DeclaringSyntaxReferences[0].GetSyntax() is ConstructorDeclarationSyntax { Initializer: null };
        }

        /// <summary>The object that a getter runs on. A getter that only reads does not need a copy of a struct.</summary>
        private Slot EmitGetterReceiver(IPropertySymbol property, ExpressionSyntax receiver)
        {
            return UdonTypeSystem.IsUserStruct(Substitute(property.ContainingType)) && OnlyReads(property, 0)
                ? EmitStructContainer(receiver, property.ContainingType)
                : EmitExpression(receiver);
        }

        private bool OnlyReads(IPropertySymbol property, int depth)
        {
            IMethodSymbol getter = property.GetMethod?.OriginalDefinition;

            if (depth > 4 || getter == null || getter.DeclaringSyntaxReferences.Length == 0)
                return false;

            foreach (SyntaxNode node in getter.DeclaringSyntaxReferences[0].GetSyntax().DescendantNodes())
            {
                switch (node)
                {
                    case AssignmentExpressionSyntax _:
                    case InvocationExpressionSyntax _:
                    case BaseObjectCreationExpressionSyntax _:
                    case PostfixUnaryExpressionSyntax _:
                    case AnonymousFunctionExpressionSyntax _:
                    case RefExpressionSyntax _:
                    case PrefixUnaryExpressionSyntax prefix when prefix.IsKind(SyntaxKind.PreIncrementExpression) ||
                                                                 prefix.IsKind(SyntaxKind.PreDecrementExpression):
                    case ElementAccessExpressionSyntax _:
                        return false;

                    case IdentifierNameSyntax name when GetSymbolInfo(name).Symbol is IPropertySymbol other &&
                                                        other.DeclaringSyntaxReferences.Length > 0 && GetBackingField(other) == null &&
                                                        !OnlyReads(other, depth + 1):
                        return false;
                }
            }

            return true;
        }

        #endregion
    }
}
