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
            if (type.IsRecord || type.BaseType?.SpecialType != SpecialType.System_Object)
            {
                AddError(type.IsRecord
                    ? $"'{type.Name}' is a record, which is not supported. Use a class or a struct."
                    : $"'{type.Name}' inherits from '{type.BaseType?.Name}'. Inheritance between your own classes is not supported yet.", node);
                return NewSlot(type, "bad");
            }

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

            List<IFieldSymbol> initialized = layout.Fields.Where(field => GetFieldInitializer(field) != null).ToList();
            bool hold = initialized.Any(field => MayHaveSideEffects(GetFieldInitializer(field)));
            arguments = arguments.Select(argument => Hold(argument, hold)).ToList();

            EmitFieldInitializers(type, constructor, result, layout, initialized, node);

            if (constructor != null && !constructor.IsImplicitlyDeclared)
                InlineMethod(constructor, result, arguments, node);

            if (initializer != null)
                ApplyInitializer(result, type, initializer);

            return result;
        }

        private void EmitFieldInitializers(INamedTypeSymbol type, IMethodSymbol constructor, Slot instance,
            StructLayout layout, List<IFieldSymbol> fields, SyntaxNode node)
        {
            if (fields.Count == 0 || constructor == null)
                return;

            if (!_typesBeingInitialized.Add(type))
            {
                AddError($"A variable of '{type.Name}' is initialized with another '{type.Name}', which would never end.", node);
                return;
            }

            Slot previousThis = _thisSlot;
            bool previousThisIsStruct = _thisIsStruct;

            PushTypeParameterMap(constructor);
            _thisSlot = instance;
            _thisIsStruct = true;

            try
            {
                using (PushScope())
                {
                    foreach (IFieldSymbol field in fields)
                    {
                        ExpressionSyntax value = GetFieldInitializer(field);
                        LValue target = new StructFieldLValue(this, instance, layout.GetIndex(field), Substitute(field.Type));

                        if (!TryEmitDelegateAssignment(target, value, value))
                            SetIfPresent(target, EmitInitializerValue(value, target.Type));
                    }
                }
            }
            finally
            {
                _thisSlot = previousThis;
                _thisIsStruct = previousThisIsStruct;
                PopTypeParameterMap();
                _typesBeingInitialized.Remove(type);
            }
        }

        /// <summary>
        /// Stored in every object. The prefix keeps it apart from text in other arrays, such as a tuple.
        /// </summary>
        private static string ClassMarker(ITypeSymbol type) => "class " + type.ToDisplayString();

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

        /// <summary>Reads or writes a property of a struct or an object that is already in a slot.</summary>
        private LValue ObjectPropertyLValue(Slot receiver, IPropertySymbol property, SyntaxNode node)
        {
            if (GetBackingField(property) is IFieldSymbol backing)
                return new StructFieldLValue(this, receiver, GetStructLayout(receiver.Type).GetIndex(backing), Substitute(property.Type));

            return new CallbackLValue(property.Type,
                clone => InlineMethod(property.GetMethod, receiver, new List<Slot>(), node),
                value => InlineMethod(property.SetMethod, receiver, new List<Slot> { value }, node));
        }

        /// <summary>
        /// The member that implements an interface member when the receiver is known to be a struct or an
        /// object, which is the case for a constrained type parameter.
        /// </summary>
        private bool TryFindImplementation<T>(T member, Slot receiver, out T implementation) where T : class, ISymbol
        {
            implementation = null;

            if (receiver?.Type == null || !UdonTypeSystem.HasLayout(receiver.Type))
                return false;

            if (member.ContainingType.TypeKind != TypeKind.Interface)
                implementation = member;
            else
                implementation = receiver.Type.FindImplementationForInterfaceMember(member) as T;

            return implementation != null && implementation.ContainingType.TypeKind != TypeKind.Interface;
        }

        #region Members of object

        private static IMethodSymbol FindOverride(ITypeSymbol type, string name)
        {
            return type.GetMembers(name).OfType<IMethodSymbol>().FirstOrDefault(method => method.IsOverride);
        }

        /// <summary>Members that a class inherits from <c>object</c>, which would see the array behind it.</summary>
        private bool TryEmitObjectMember(IMethodSymbol method, InvocationExpressionSyntax invocation, Slot forcedReceiver, out Slot result)
        {
            result = null;
            ExpressionSyntax receiver = (invocation.Expression as MemberAccessExpressionSyntax)?.Expression;
            bool isThis = forcedReceiver == null && (receiver == null || IsBehaviourReceiver(receiver));
            ITypeSymbol type = isThis ? _thisSlot.Type : forcedReceiver?.Type ?? GetType(receiver);

            if (!UdonTypeSystem.IsUserClass(type))
                return false;

            switch (method.Name)
            {
                case "ToString" when isThis:
                    result = ConstantSlot(_stringType, GetRuntimeName(type));
                    return true;

                case "ToString":
                    result = EmitObjectToString(forcedReceiver ?? EmitExpression(receiver), invocation);
                    return true;

                case "GetType":
                    AddError($"'GetType' is not supported on '{type.Name}'. Use 'is' to test for a class.", invocation);
                    result = NewSlot(method.ReturnType, "bad");
                    return true;

                default:
                    return false;
            }
        }

        /// <summary>What C# makes of an object in text: its own ToString, its class name, or nothing for null.</summary>
        private Slot EmitObjectToString(Slot value, SyntaxNode node)
        {
            Slot result = NewSlot(_stringType, "text");
            string endLabel = NewLabel("textEnd");
            ITypeSymbol type = value.Type;

            Copy(ConstantSlot(_stringType, null), result);
            _asm.JumpIfFalse(EmitIsNotNull(value, node), endLabel);

            IMethodSymbol toString = FindOverride(type, "ToString");
            Copy(toString != null
                ? InlineMethod(toString, value, new List<Slot>(), node)
                : ConstantSlot(_stringType, GetRuntimeName(type)), result);

            _asm.MarkLabel(endLabel);
            return result;
        }

        /// <summary>The name that <c>Type.ToString</c> gives: <c>Space.Outer+Box`1[System.Int32]</c>.</summary>
        private static string GetRuntimeName(ITypeSymbol type)
        {
            if (type is IArrayTypeSymbol array)
                return GetRuntimeName(array.ElementType) + "[]";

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
        private Slot EmitObjectEquality(Slot left, Slot right, INamedTypeSymbol type, SyntaxNode node)
        {
            Slot same = EmitBinaryOperator(left, right, _objectType, "op_Equality", _boolType, node);

            IMethodSymbol equals = type.AllInterfaces
                .Where(i => i.ConstructedFrom.ToDisplayString() == "System.IEquatable<T>" &&
                            SymbolEqualityComparer.Default.Equals(i.TypeArguments[0], type))
                .Select(i => type.FindImplementationForInterfaceMember(i.GetMembers("Equals")[0]) as IMethodSymbol)
                .FirstOrDefault() ?? FindOverride(type, "Equals");

            if (equals == null)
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
            Copy(InlineMethod(equals, left, new List<Slot> { right }, node), result);

            _asm.MarkLabel(endLabel);
            return result;
        }

        #endregion

        /// <summary>Tests whether a value is an object of <paramref name="targetType"/>.</summary>
        private Slot EmitClassTest(Slot value, ITypeSymbol sourceType, ITypeSymbol targetType, SyntaxNode node)
        {
            if (SymbolEqualityComparer.Default.Equals(sourceType, targetType))
                return EmitIsNotNull(value, node);

            if (sourceType?.SpecialType != SpecialType.System_Object)
                return ConstantSlot(_boolType, false);

            Slot result = NewSlot(_boolType, "isClass");
            string endLabel = NewLabel("isClassEnd");
            Copy(ConstantSlot(_boolType, false), result);
            _asm.JumpIfFalse(EmitIsNotNull(value, node), endLabel);

            Slot runtimeType = NewSlot(_systemTypeSymbol, "runtimeType");
            _asm.Push(value);
            _asm.Push(runtimeType);
            Extern("SystemObject.__GetType__SystemType", "type test");
            _asm.JumpIfFalse(EmitBoxedEquals(runtimeType, ConstantSlot(_systemTypeSymbol, typeof(object[]), "SystemType")), endLabel);

            Slot hasElements = EmitBinaryOperator(ArrayLength(value), IntConstant(0), _intType, "op_GreaterThan", _boolType, node);
            _asm.JumpIfFalse(hasElements, endLabel);

            Slot marker = NewSlot(_objectType, "marker");
            PushObjectArrayIndex(value, 0, marker);
            Copy(EmitBoxedEquals(marker, ConstantSlot(_stringType, ClassMarker(targetType))), result);

            _asm.MarkLabel(endLabel);
            return result;
        }

        private Slot EmitBoxedEquals(Slot left, Slot right)
        {
            Slot result = NewSlot(_boolType, "boxedEquals");
            _asm.Push(left);
            _asm.Push(right);
            _asm.Push(result);
            Extern("SystemObject.__Equals__SystemObject_SystemObject__SystemBoolean", "comparison");
            return result;
        }

        /// <summary>True for a class of the project, and for arrays and collections of one.</summary>
        private static bool HoldsObjects(ITypeSymbol type)
        {
            if (type is IArrayTypeSymbol array)
                return HoldsObjects(array.ElementType);

            return UdonTypeSystem.IsUserClass(type) ||
                   type is INamedTypeSymbol { TypeKind: TypeKind.Class } named && named.TypeArguments.Any(HoldsObjects);
        }
    }
}
