using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace BetterUdon.Editor
{
    /// <summary>
    /// Objects of the project's own classes.
    ///
    /// An object is an <c>object[]</c> like a struct, but it is never copied: variables, collections and
    /// other behaviours all hold a reference to the same array. Methods are inlined with that reference as
    /// <c>this</c>. The first element is the name of the class.
    /// </summary>
    internal sealed partial class BehaviourCodeGenerator
    {
        private readonly HashSet<ITypeSymbol> _typesBeingInitialized =
            new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default);

        private Slot EmitClassCreation(INamedTypeSymbol type, IMethodSymbol constructor, List<Slot> arguments,
            InitializerExpressionSyntax initializer, SyntaxNode node)
        {
            StructLayout layout = GetStructLayout(type);
            Slot result = NewObjectArraySlot(layout.Size, type);
            StoreStructField(result, 0, ConstantSlot(_stringType, ClassMarker(type)));

            foreach (IFieldSymbol field in layout.Fields)
            {
                // The elements of a new array are null already.
                if (!field.Type.IsValueType || UdonTypeSystem.IsNullable(field.Type, out _))
                    continue;

                Slot defaultValue = NewSlot(field.Type);
                EmitDefaultValue(defaultValue, field.Type);
                StoreStructField(result, layout.GetIndex(field), defaultValue);
            }

            RunConstructor(constructor, result, arguments, node);

            if (initializer != null)
                ApplyInitializer(result, type, initializer);

            return result;
        }

        /// <summary>
        /// Runs what C# runs for a constructor of a class: the initializers of its variables, the constructor
        /// of the base class and then the body. A written constructor does the first two itself.
        /// </summary>
        private void RunConstructor(IMethodSymbol constructor, Slot instance, List<Slot> arguments, SyntaxNode node)
        {
            if (constructor == null)
                return;

            if (IsPrimaryConstructor(constructor, out RecordDeclarationSyntax record))
            {
                RunPrimaryConstructor(constructor, record, instance, arguments);
                return;
            }

            if (!constructor.IsImplicitlyDeclared)
            {
                InlineMethod(constructor, instance, arguments, node);
                return;
            }

            Slot previousThis = _thisSlot;
            bool previousThisIsStruct = _thisIsStruct;

            RunStaticConstructor(constructor.ContainingType);
            PushTypeParameterMap(constructor);
            _thisSlot = instance;
            _thisIsStruct = true;

            try
            {
                EmitFieldInitializers(constructor.ContainingType, node);
                RunBaseConstructor(constructor.ContainingType, node);
            }
            finally
            {
                _thisSlot = previousThis;
                _thisIsStruct = previousThisIsStruct;
                PopTypeParameterMap();
            }
        }

        /// <summary>Runs the base constructor that C# calls when none is named.</summary>
        private void RunBaseConstructor(INamedTypeSymbol type, SyntaxNode node)
        {
            INamedTypeSymbol baseType = ((INamedTypeSymbol)Substitute(type)).BaseType;

            if (baseType == null || baseType.SpecialType == SpecialType.System_Object)
                return;

            IMethodSymbol constructor = baseType.InstanceConstructors
                .Where(candidate => candidate.Parameters.All(p => p.HasExplicitDefaultValue || p.IsParams))
                .OrderBy(candidate => candidate.Parameters.Length)
                .FirstOrDefault();

            RunConstructor(constructor, _thisSlot, EmitConstructorArguments(constructor, null, node, out _), node);
        }

        /// <summary>Runs the initializers that <paramref name="type"/> itself declares, on <c>this</c>.</summary>
        private void EmitFieldInitializers(INamedTypeSymbol type, SyntaxNode node)
        {
            type = (INamedTypeSymbol)Substitute(type);

            List<IFieldSymbol> fields = type.GetMembers().OfType<IFieldSymbol>()
                .Where(field => !field.IsStatic && !field.IsConst && GetFieldInitializer(field) != null)
                .ToList();

            if (fields.Count == 0)
                return;

            if (!_typesBeingInitialized.Add(type))
            {
                AddError($"A variable of '{type.Name}' is initialized with another '{type.Name}', which would never end.", node);
                return;
            }

            try
            {
                using (PushScope())
                {
                    foreach (IFieldSymbol field in fields)
                    {
                        ExpressionSyntax value = GetFieldInitializer(field);
                        LValue target = ObjectFieldLValue(_thisSlot, field);

                        if (!TryEmitDelegateAssignment(target, value, value))
                            SetIfPresent(target, EmitInitializerValue(value, target.Type));
                    }
                }
            }
            finally
            {
                _typesBeingInitialized.Remove(type);
            }
        }

        private const string ClassMarkerPrefix = "class ";

        /// <summary>
        /// Stored in every object. The prefix keeps it apart from text in other arrays, such as a tuple.
        /// </summary>
        private static string ClassMarker(ITypeSymbol type) => ClassMarkerPrefix + GetRuntimeName(type);

        /// <summary>The variable behind an event of <paramref name="container"/>, or of <c>this</c>.</summary>
        private bool TryGetObjectEvent(IEventSymbol eventSymbol, Slot container, bool hold, out LValue lvalue)
        {
            lvalue = null;
            ITypeSymbol type = Substitute(eventSymbol.ContainingType);
            int index = UdonTypeSystem.IsUserClass(type) ? GetStructLayout(type).GetIndex(eventSymbol) : -1;

            if (index >= 0)
                lvalue = new StructFieldLValue(this, Hold(container, hold), index, Substitute(eventSymbol.Type));

            return lvalue != null;
        }

        /// <summary>
        /// Reads or writes a property or indexer of a struct or an object that is already in a slot.
        /// </summary>
        private LValue ObjectPropertyLValue(Slot receiver, IPropertySymbol property, SyntaxNode node, IReadOnlyList<Slot> index = null)
        {
            if (GetBackingField(property) is IFieldSymbol backing && !IsVirtualObjectProperty(property))
                return ObjectFieldLValue(receiver, backing);

            List<Slot> arguments = index?.ToList() ?? new List<Slot>();

            return new CallbackLValue(property.Type,
                clone =>
                {
                    Slot value = EmitAccessorCall(property, p => p.GetMethod, "getter", receiver, arguments, node);
                    return clone ? MaybeCloneStruct(value) : value;
                },
                value => EmitAccessorCall(property, p => p.SetMethod, "setter", receiver, arguments.Append(value).ToList(), node));
        }

        private Slot EmitAccessorCall(IPropertySymbol property, Func<IPropertySymbol, IMethodSymbol> getAccessor, string kind,
            Slot receiver, List<Slot> arguments, SyntaxNode node)
        {
            IMethodSymbol accessor = null;

            // An override can declare only one of the two accessors.
            for (IPropertySymbol current = property; current != null && accessor == null; current = current.OverriddenProperty)
                accessor = getAccessor(current);

            if (accessor == null)
            {
                AddError($"'{property.Name}' has no {kind}.", node);
                return NewSlot(property.Type, "bad");
            }

            return UdonTypeSystem.IsUserStruct(receiver?.Type)
                ? InlineMethod(accessor, receiver, arguments, node)
                : EmitObjectCall(accessor, receiver, arguments, node);
        }

        /// <summary>
        /// The member that implements an interface member when the receiver is known to be a struct,
        /// which is the case for a constrained type parameter.
        /// </summary>
        private bool TryFindImplementation<T>(T member, Slot receiver, out T implementation) where T : class, ISymbol
        {
            implementation = null;

            if (receiver?.Type == null || !UdonTypeSystem.IsUserStruct(receiver.Type))
                return false;

            if (member.ContainingType.TypeKind != TypeKind.Interface)
                implementation = member;
            else if (member is IMethodSymbol method)
                implementation = ConstructLike(receiver.Type.FindImplementationForInterfaceMember(method.ConstructedFrom) as IMethodSymbol, method) as T;
            else
                implementation = receiver.Type.FindImplementationForInterfaceMember(member) as T;

            return implementation != null && implementation.ContainingType.TypeKind != TypeKind.Interface;
        }

        #region Members of object

        private IMethodSymbol GetObjectMethod(string name)
        {
            return _objectType.GetMembers(name).OfType<IMethodSymbol>().First(method => !method.IsStatic);
        }

        /// <summary>What C# makes of an object in text: its own ToString, its class name, or nothing for null.</summary>
        private Slot EmitObjectToString(Slot value, SyntaxNode node)
        {
            Slot result = NewSlot(_stringType, "text");
            string endLabel = NewLabel("textEnd");

            Copy(ConstantSlot(_stringType, null), result);
            _asm.JumpIfFalse(EmitIsNotNull(value, node), endLabel);

            Func<Slot> onObject = () => EmitObjectCall(GetObjectMethod("ToString"), value, new List<Slot>(), node);
            Copy(IsAlwaysObject(value.Type)
                ? onObject()
                : EmitForReceiver(value.Type, value, _stringType, onObject, () => EmitToString(value, value.Type, _stringType), node), result);

            _asm.MarkLabel(endLabel);
            return result;
        }

        /// <summary>The name that <c>Type.ToString</c> gives: <c>Space.Outer+Box`1[System.Int32]</c>.</summary>
        private static string GetRuntimeName(ITypeSymbol type)
        {
            if (type is IArrayTypeSymbol array)
                return GetRuntimeName(array.ElementType) + "[" + new string(',', array.Rank - 1) + "]";

            if (!(type is INamedTypeSymbol named))
                return type.ToDisplayString();

            List<ITypeSymbol> arguments = new List<ITypeSymbol>();

            for (INamedTypeSymbol current = named; current != null; current = current.ContainingType)
                arguments.InsertRange(0, current.TypeArguments);

            string name = UdonTypeSystem.GetMetadataFullName(named);
            return arguments.Count == 0 ? name : name + "[" + string.Join(",", arguments.Select(GetRuntimeName)) + "]";
        }

        /// <summary>
        /// How collections compare objects: with the class's own Equals when it has one, otherwise by reference.
        /// </summary>
        private Slot EmitObjectEquality(Slot left, Slot right, ITypeSymbol type, SyntaxNode node)
        {
            Slot same = EmitBinaryOperator(left, right, _objectType, "op_Equality", _boolType, node);

            IMethodSymbol objectEquals = GetObjectMethod("Equals");
            IMethodSymbol equals = type.AllInterfaces
                .Where(i => i.ConstructedFrom.ToDisplayString() == "System.IEquatable<T>" &&
                            SymbolEqualityComparer.Default.Equals(i.TypeArguments[0], type))
                .Select(i => i.GetMembers("Equals")[0] as IMethodSymbol)
                .FirstOrDefault() ?? objectEquals;

            // Without an Equals of its own a class is compared by reference.
            if (equals == objectEquals && !GetProjectClasses().Any(candidate => DerivesFromDefinition(candidate, type) &&
                    FindImplementation(candidate, objectEquals).ContainingType.SpecialType != SpecialType.System_Object))
                return same;

            Slot result = NewSlot(_boolType, "objectsEqual");
            string endLabel = NewLabel("objectsEqualEnd");
            string differentLabel = NewLabel("objectsDifferent");

            Copy(same, result);
            _asm.JumpIfFalse(same, differentLabel);
            _asm.Jump(endLabel);

            _asm.MarkLabel(differentLabel);
            _asm.JumpIfFalse(EmitIsNotNull(left, node), endLabel);
            _asm.JumpIfFalse(EmitIsNotNull(right, node), endLabel);
            Copy(EmitObjectCall(equals, left, new List<Slot> { right }, node), result);

            _asm.MarkLabel(endLabel);
            return result;
        }

        #endregion

        private Slot EmitBoxedEquals(Slot left, Slot right)
        {
            Slot result = NewSlot(_boolType, "boxedEquals");
            _asm.Push(left);
            _asm.Push(right);
            _asm.Push(result);
            Extern("SystemObject.__Equals__SystemObject_SystemObject__SystemBoolean", "comparison");
            return result;
        }

        /// <summary>True for a class or interface of the project, and for arrays and collections of one.</summary>
        private static bool HoldsObjects(ITypeSymbol type)
        {
            if (type is IArrayTypeSymbol array)
                return HoldsObjects(array.ElementType);

            return UdonTypeSystem.IsUserClass(type) || UdonTypeSystem.IsUserInterface(type) || IsEnumerator(type) || IsCoroutineType(type) ||
                   type is INamedTypeSymbol { TypeKind: TypeKind.Class } named && named.TypeArguments.Any(HoldsObjects);
        }
    }
}
