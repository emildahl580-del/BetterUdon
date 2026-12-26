using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace BetterUdon.Editor
{
    /// <summary>
    /// Records are classes for which C# writes the constructor, <c>Equals</c>, <c>ToString</c>,
    /// <c>Deconstruct</c> and a copy method. These members have no source, so they are generated here. Calls reach
    /// them like any other virtual member.
    /// </summary>
    internal sealed partial class BehaviourCodeGenerator
    {
        private const string CloneMethodName = "<Clone>$";

        /// <summary>True for a method that C# adds to a record.</summary>
        private static bool IsRecordMember(IMethodSymbol method)
        {
            return method != null && method.IsImplicitlyDeclared && method.ContainingType?.IsRecord == true &&
                   !UdonTypeSystem.IsExternAssembly(method.ContainingAssembly) &&
                   (method.MethodKind == MethodKind.Ordinary || method.MethodKind == MethodKind.UserDefinedOperator);
        }

        private Slot EmitRecordMember(IMethodSymbol method, Slot receiver, List<Slot> arguments, SyntaxNode node)
        {
            INamedTypeSymbol type = method.ContainingType;

            switch (method.Name)
            {
                case "ToString":
                    return EmitRecordToString(receiver, type, node);

                case "Equals":
                    return EmitRecordEquals(receiver, arguments[0], type, node);

                case CloneMethodName:
                    return EmitRecordClone(receiver, type, node);

                case "Deconstruct":
                {
                    for (int i = 0; i < arguments.Count; i++)
                    {
                        // 'record Ring(float Radius) : Circle(Radius)' uses the property of the base record.
                        IPropertySymbol property = null;

                        for (INamedTypeSymbol current = type; property == null; current = current.BaseType)
                            property = current.GetMembers(method.Parameters[i].Name).OfType<IPropertySymbol>().FirstOrDefault();

                        arguments[i] = ObjectPropertyLValue(receiver, property, node).Get(true);
                    }

                    return null;
                }

                default:
                    AddError($"'{method.Name}' is not supported on records.", node);
                    return method.ReturnsVoid ? null : NewSlot(method.ReturnType, "bad");
            }
        }

        #region Construction

        /// <summary>The constructor of <c>record Point(int X, int Y)</c>.</summary>
        private static bool IsPrimaryConstructor(IMethodSymbol constructor, out RecordDeclarationSyntax declaration)
        {
            declaration = constructor.ContainingType.IsRecord
                ? constructor.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax() as RecordDeclarationSyntax
                : null;
            return declaration?.ParameterList != null;
        }

        private void RunPrimaryConstructor(IMethodSymbol constructor, RecordDeclarationSyntax declaration, Slot instance,
            List<Slot> arguments)
        {
            Slot previousThis = _thisSlot;
            bool previousThisIsStruct = _thisIsStruct;
            INamedTypeSymbol type = constructor.ContainingType;

            RunStaticConstructor(type);
            PushTypeParameterMap(constructor);
            _thisSlot = instance;
            _thisIsStruct = true;

            try
            {
                using (PushScope())
                {
                    for (int i = 0; i < constructor.Parameters.Length; i++)
                    {
                        IParameterSymbol parameter = constructor.OriginalDefinition.Parameters[i];
                        Slot slot = DeclareLocal(parameter, Substitute(parameter.Type), parameter.Name);
                        Copy(ConvertTo(arguments[i], slot.Type), slot);
                        BoxIfCaptured(parameter);

                        IPropertySymbol property = type.GetMembers(parameter.Name).OfType<IPropertySymbol>().FirstOrDefault();

                        if (property?.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax() is ParameterSyntax &&
                            GetBackingField(property) is IFieldSymbol backing)
                            ObjectFieldLValue(instance, backing).Set(slot);
                    }

                    EmitFieldInitializers(type, declaration);

                    PrimaryConstructorBaseTypeSyntax baseCall = declaration.BaseList?.Types.OfType<PrimaryConstructorBaseTypeSyntax>().FirstOrDefault();

                    if (baseCall != null && GetSymbolInfo(baseCall).Symbol is IMethodSymbol baseConstructor)
                    {
                        baseConstructor = SubstituteMember(baseConstructor);
                        RunConstructor(baseConstructor, instance,
                            EmitConstructorArguments(baseConstructor, baseCall.ArgumentList, baseCall, out _), baseCall);
                    }
                    else
                    {
                        RunBaseConstructor(type, declaration);
                    }
                }
            }
            finally
            {
                _thisSlot = previousThis;
                _thisIsStruct = previousThisIsStruct;
                PopTypeParameterMap();
            }
        }

        /// <summary><c>record with { X = 1 }</c>: a copy with some properties set.</summary>
        private Slot EmitWith(WithExpressionSyntax with)
        {
            Slot value = EmitExpression(with.Expression);
            INamedTypeSymbol type = GetType(with.Expression) as INamedTypeSymbol;
            IMethodSymbol clone = null;

            for (INamedTypeSymbol current = type; current != null && clone == null; current = current.BaseType)
                clone = current.GetMembers(CloneMethodName).OfType<IMethodSymbol>().FirstOrDefault();

            if (value == null || clone == null)
            {
                AddError("'with' is only supported on records.", with);
                return NewSlot(type ?? _objectType, "bad");
            }

            Slot copy = Rebox(EmitObjectCall(clone, value, new List<Slot>(), with), type);
            ApplyInitializer(copy, type, with.Initializer);
            return copy;
        }

        private Slot EmitRecordClone(Slot receiver, INamedTypeSymbol type, SyntaxNode node)
        {
            for (INamedTypeSymbol current = type; current?.IsRecord == true; current = current.BaseType)
            {
                if (current.InstanceConstructors.Any(c => !c.IsImplicitlyDeclared && c.Parameters.Length == 1 &&
                        SymbolEqualityComparer.Default.Equals(c.Parameters[0].Type, current)))
                    AddError($"The record '{current.Name}' has its own copy constructor, which 'with' does not support.", node);
            }

            StructLayout layout = GetStructLayout(type);
            Slot result = NewObjectArraySlot(layout.Size, type);
            StoreStructField(result, 0, ConstantSlot(_stringType, ClassMarker(type)));
            Slot source = Rebox(receiver, type);

            foreach (IFieldSymbol field in layout.Fields)
                ObjectFieldLValue(result, field).Set(ObjectFieldLValue(source, field).Get(true));

            return result;
        }

        #endregion

        #region Equality and text

        /// <summary>Records are equal when they are of the same class and all their variables are equal.</summary>
        private Slot EmitRecordEquals(Slot left, Slot right, INamedTypeSymbol type, SyntaxNode node)
        {
            Slot result = NewSlot(_boolType, "recordsEqual");
            string endLabel = NewLabel("recordsEqualEnd");
            Copy(ConstantSlot(_boolType, false), result);

            // An 'object' can hold anything, a record only another record or null.
            _asm.JumpIfFalse(IsAlwaysObject(right.Type) ? EmitIsNotNull(right, node) : EmitHasClassName(right, node), endLabel);

            Slot leftClass = NewSlot(_stringType, "leftClass");
            Slot rightClass = NewSlot(_stringType, "rightClass");
            PushObjectArrayIndex(left, 0, leftClass);
            PushObjectArrayIndex(right, 0, rightClass);
            _asm.JumpIfFalse(EmitBinaryOperator(leftClass, rightClass, _stringType, "op_Equality", _boolType, node), endLabel);

            Slot typedLeft = Rebox(left, type);
            Slot typedRight = Rebox(right, type);

            IMethodSymbol own = type.GetMembers("Equals").OfType<IMethodSymbol>().FirstOrDefault(m => !m.IsImplicitlyDeclared &&
                m.Parameters.Length == 1 && SymbolEqualityComparer.Default.Equals(m.Parameters[0].Type, type));

            if (own != null)
            {
                Copy(EmitObjectCall(own, typedLeft, new List<Slot> { typedRight }, node), result);
            }
            else
            {
                foreach (IFieldSymbol field in GetStructLayout(type).Fields)
                {
                    Slot equal = EmitValueEquality(ObjectFieldLValue(typedLeft, field).Get(false),
                        ObjectFieldLValue(typedRight, field).Get(false), Substitute(field.Type), node);
                    _asm.JumpIfFalse(equal, endLabel);
                }

                Copy(ConstantSlot(_boolType, true), result);
            }

            _asm.MarkLabel(endLabel);
            return result;
        }

        /// <summary><c>Point { X = 1, Y = 2 }</c>, starting with the members of the base record.</summary>
        private Slot EmitRecordToString(Slot receiver, INamedTypeSymbol type, SyntaxNode node)
        {
            List<INamedTypeSymbol> records = new List<INamedTypeSymbol>();

            for (INamedTypeSymbol current = type; current?.IsRecord == true; current = current.BaseType)
                records.Insert(0, current);

            if (records.SelectMany(record => record.GetMembers("PrintMembers")).Any(member => !member.IsImplicitlyDeclared))
                AddError($"'{type.Name}' has its own PrintMembers, which is not supported. Override ToString.", node);

            Slot text = ConstantSlot(_stringType, type.Name + " { ");
            string separator = "";

            foreach (ISymbol member in records.SelectMany(record => record.GetMembers()))
            {
                if (member.IsStatic || member.DeclaredAccessibility != Accessibility.Public || member.IsOverride)
                    continue;

                Slot value;

                if (member is IFieldSymbol field)
                    value = ObjectFieldLValue(receiver, field).Get(false);
                else if (member is IPropertySymbol { IsIndexer: false, GetMethod: not null } property)
                    value = ObjectPropertyLValue(receiver, property, node).Get(false);
                else
                    continue;

                value = EmitPrintable(value, node);

                if (value.Type.SpecialType != SpecialType.System_String)
                    value = EmitToString(value, value.Type, _stringType);

                text = Concatenate(text, ConstantSlot(_stringType, separator + member.Name + " = "), node);
                text = Concatenate(text, value, node);
                separator = ", ";
            }

            return Concatenate(text, ConstantSlot(_stringType, separator == "" ? "}" : " }"), node);
        }

        private Slot Concatenate(Slot left, Slot right, SyntaxNode node) =>
            EmitBinaryOperator(left, right, _stringType, "op_Addition", _stringType, node);

        #endregion
    }
}
