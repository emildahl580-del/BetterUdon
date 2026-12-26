using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace BetterUdon.Editor
{
    /// <summary>
    /// Pattern matching, shared by <c>is</c>, <c>switch</c> statements and switch expressions.
    ///
    /// The matched value is evaluated once by the caller. A pattern is lowered to a boolean slot, and
    /// the variables it declares are assigned on the way, exactly when their part of the pattern matched.
    /// </summary>
    internal sealed partial class BehaviourCodeGenerator
    {
        private Slot EmitIsPattern(IsPatternExpressionSyntax isPattern)
        {
            Slot value = EmitExpression(isPattern.Expression);
            return EmitPattern(value, GetType(isPattern.Expression) ?? _objectType, isPattern.Pattern);
        }

        private Slot EmitPattern(Slot value, ITypeSymbol valueType, PatternSyntax pattern)
        {
            switch (pattern)
            {
                case ParenthesizedPatternSyntax parenthesized:
                    return EmitPattern(value, valueType, parenthesized.Pattern);

                case DiscardPatternSyntax _:
                    return ConstantSlot(_boolType, true);

                case ConstantPatternSyntax constant:
                    // 'case Foo:' parses as a constant pattern even when Foo is a type.
                    if (GetSymbolInfo(constant.Expression).Symbol is ITypeSymbol namedType)
                        return EmitPatternTypeTest(value, valueType, Substitute(namedType), pattern);

                    return EmitConstantPattern(value, valueType, constant.Expression, pattern);

                case RelationalPatternSyntax relational:
                    return EmitGuardedComparison(value, valueType, relational.Expression,
                        RelationalOperator(relational.OperatorToken.Kind()), pattern);

                case UnaryPatternSyntax unary when unary.IsKind(SyntaxKind.NotPattern):
                    return EmitLogicalNot(EmitPattern(value, valueType, unary.Pattern));

                case BinaryPatternSyntax binary:
                    return EmitBinaryPattern(value, valueType, binary);

                case TypePatternSyntax typePattern:
                    return EmitPatternTypeTest(value, valueType, Substitute(GetTypeInfo(typePattern.Type).Type), pattern);

                case DeclarationPatternSyntax declaration:
                {
                    ITypeSymbol targetType = Substitute(GetTypeInfo(declaration.Type).Type);
                    Slot matches = EmitPatternTypeTest(value, valueType, targetType, pattern);
                    return BindDesignation(matches, value, targetType, declaration.Designation);
                }

                case VarPatternSyntax varPattern:
                    return EmitVarPattern(value, valueType, varPattern.Designation);

                case RecursivePatternSyntax recursive:
                    return EmitRecursivePattern(value, valueType, recursive);
            }

            AddError($"The pattern '{pattern}' is not supported by the BetterUdon compiler.", pattern);
            return NewSlot(_boolType, "bad");
        }

        private Slot EmitBinaryPattern(Slot value, ITypeSymbol valueType, BinaryPatternSyntax binary)
        {
            bool isAnd = binary.IsKind(SyntaxKind.AndPattern);
            Slot result = NewSlot(_boolType, "patternLogic");
            string endLabel = NewLabel("patternLogicEnd");

            Copy(EmitPattern(value, valueType, binary.Left), result);
            _asm.JumpIfFalse(isAnd ? result : EmitLogicalNot(result), endLabel);

            // After 'long and', the right side is about a long.
            if (isAnd && ModelFor(binary).GetOperation(binary.Right) is IPatternOperation { InputType: ITypeSymbol inputType } &&
                !SymbolEqualityComparer.Default.Equals(Substitute(inputType), valueType))
            {
                valueType = Substitute(inputType);
                value = ConvertTo(value, valueType, false);

                if (!SymbolEqualityComparer.Default.Equals(value.Type, valueType))
                    value = Rebox(value, valueType);
            }

            Copy(EmitPattern(value, valueType, binary.Right), result);

            _asm.MarkLabel(endLabel);
            return result;
        }

        private Slot EmitConstantPattern(Slot value, ITypeSymbol valueType, ExpressionSyntax expression, SyntaxNode node)
        {
            if (IsNullExpression(expression))
                return EmitIsNull(value, node);

            // The static type says nothing about the boxed value, so compare the boxes by value.
            if (valueType.SpecialType == SpecialType.System_Object)
            {
                Slot result = NewSlot(_boolType, "patternEquals");
                _asm.Push(value);
                _asm.Push(EmitExpression(expression));
                _asm.Push(result);
                Extern("SystemObject.__Equals__SystemObject_SystemObject__SystemBoolean", "constant pattern");
                return result;
            }

            return EmitGuardedComparison(value, valueType, expression, "op_Equality", node);
        }

        /// <summary>
        /// Compares in the type of the matched value. A nullable value only matches when it holds one.
        /// </summary>
        private Slot EmitGuardedComparison(Slot value, ITypeSymbol valueType, ExpressionSyntax expression,
            string operatorName, SyntaxNode node)
        {
            // 'o is > 3' is true for an int only.
            if (IsReferenceType(valueType) && GetType(expression) is ITypeSymbol { IsReferenceType: false } constantType)
            {
                Slot matches = CopyToTemporary(EmitPatternTypeTest(value, valueType, constantType, node));
                string otherTypeLabel = NewLabel("patternOtherType");
                _asm.JumpIfFalse(matches, otherTypeLabel);
                Copy(EmitBinaryOperator(Rebox(value, constantType), EmitExpression(expression), ComparisonType(constantType),
                    operatorName, _boolType, node), matches);
                _asm.MarkLabel(otherTypeLabel);
                return matches;
            }

            if (!UdonTypeSystem.IsNullable(valueType, out ITypeSymbol underlying))
            {
                return EmitBinaryOperator(value, EmitExpression(expression), ComparisonType(valueType),
                    operatorName, _boolType, node);
            }

            Slot result = NewSlot(_boolType, "patternNullable");
            string endLabel = NewLabel("patternNullableEnd");

            Copy(EmitIsNotNull(value, node), result);
            _asm.JumpIfFalse(result, endLabel);
            Copy(EmitBinaryOperator(ConvertTo(value, underlying), EmitExpression(expression), ComparisonType(underlying),
                operatorName, _boolType, node), result);

            _asm.MarkLabel(endLabel);
            return result;
        }

        /// <summary>C# has no operators on the types below int. It compares them as int.</summary>
        private ITypeSymbol ComparisonType(ITypeSymbol type)
        {
            switch (type.SpecialType)
            {
                case SpecialType.System_Char:
                case SpecialType.System_Byte:
                case SpecialType.System_SByte:
                case SpecialType.System_Int16:
                case SpecialType.System_UInt16:
                    return _intType;

                default:
                    return type;
            }
        }

        private Slot EmitPatternTypeTest(Slot value, ITypeSymbol valueType, ITypeSymbol targetType, SyntaxNode node)
        {
            Slot assignable = EmitTypeTest(value, valueType, targetType, node);

            // A null reference never matches a type, even its own static type.
            if (assignable.IsConstant && true.Equals(assignable.InitialValue) && IsReferenceType(valueType))
                return EmitIsNotNull(value, node);

            return assignable;
        }

        private Slot EmitVarPattern(Slot value, ITypeSymbol valueType, VariableDesignationSyntax designation)
        {
            if (!(designation is ParenthesizedVariableDesignationSyntax parenthesized))
                return BindDesignation(ConstantSlot(_boolType, true), value, valueType, designation);

            if (!TryGetTupleElements(valueType, parenthesized.Variables.Count, out List<IFieldSymbol> elements))
            {
                AddError("'var (...)' patterns are only supported on tuples.", designation);
                return NewSlot(_boolType, "bad");
            }

            for (int i = 0; i < elements.Count; i++)
                EmitVarPattern(ReadStructField(value, valueType, elements[i]), Substitute(elements[i].Type), parenthesized.Variables[i]);

            return ConstantSlot(_boolType, true);
        }

        /// <summary>Assigns the variable of a pattern when <paramref name="matches"/> is true.</summary>
        private Slot BindDesignation(Slot matches, Slot value, ITypeSymbol type, VariableDesignationSyntax designation)
        {
            if (!(designation is SingleVariableDesignationSyntax single) ||
                !(GetDeclaredSymbol(single) is ILocalSymbol local))
                return matches;

            Slot localSlot = DeclareLocal(local, type, local.Name);
            EmitDefaultValue(localSlot, type);

            string skipLabel = NewLabel("patternSkip");
            _asm.JumpIfFalse(matches, skipLabel);
            Copy(ConvertTo(value, type), localSlot);
            _asm.MarkLabel(skipLabel);

            BoxIfCaptured(local);
            return matches;
        }

        /// <summary><c>Type (positional) { Name: pattern } variable</c>, every part being optional.</summary>
        private Slot EmitRecursivePattern(Slot value, ITypeSymbol valueType, RecursivePatternSyntax pattern)
        {
            Slot result = NewSlot(_boolType, "recursivePattern");
            string endLabel = NewLabel("recursivePatternEnd");
            Copy(ConstantSlot(_boolType, false), result);

            ITypeSymbol type = valueType;

            if (pattern.Type != null)
            {
                type = Substitute(GetTypeInfo(pattern.Type).Type);
                _asm.JumpIfFalse(EmitPatternTypeTest(value, valueType, type, pattern), endLabel);
            }
            else if (UdonTypeSystem.IsNullable(valueType, out ITypeSymbol underlying))
            {
                type = underlying;
                _asm.JumpIfFalse(EmitIsNotNull(value, pattern), endLabel);
            }
            else if (IsReferenceType(valueType))
            {
                _asm.JumpIfFalse(EmitIsNotNull(value, pattern), endLabel);
            }

            Slot typed = ConvertTo(value, type, false);

            // ConvertTo leaves reference conversions alone, but member lookup needs the narrowed type.
            if (!SymbolEqualityComparer.Default.Equals(typed.Type, type))
                typed = Rebox(typed, type);

            if (pattern.PositionalPatternClause != null)
            {
                SeparatedSyntaxList<SubpatternSyntax> positional = pattern.PositionalPatternClause.Subpatterns;

                if (TryGetTupleElements(type, positional.Count, out List<IFieldSymbol> elements))
                {
                    for (int i = 0; i < elements.Count; i++)
                    {
                        Slot element = ReadStructField(typed, type, elements[i]);
                        _asm.JumpIfFalse(EmitPattern(element, Substitute(elements[i].Type), positional[i].Pattern), endLabel);
                    }
                }
                else if (ModelFor(pattern).GetOperation(pattern) is IRecursivePatternOperation { DeconstructSymbol: IMethodSymbol deconstruct } &&
                         CanDeconstruct(type, deconstruct))
                {
                    List<Slot> parts = EmitDeconstruct(typed, deconstruct, pattern);

                    for (int i = 0; i < parts.Count && i < positional.Count; i++)
                        _asm.JumpIfFalse(EmitPattern(parts[i], parts[i].Type, positional[i].Pattern), endLabel);
                }
                else
                {
                    AddError($"'{type}' has no Deconstruct method that a positional pattern can use.", pattern.PositionalPatternClause);
                }
            }

            if (pattern.PropertyPatternClause != null)
            {
                foreach (SubpatternSyntax subpattern in pattern.PropertyPatternClause.Subpatterns)
                {
                    if (subpattern.NameColon == null)
                    {
                        AddError("Only named property patterns are supported.", subpattern);
                        continue;
                    }

                    Slot member = EmitPatternMember(typed, type, subpattern);

                    if (member != null)
                        _asm.JumpIfFalse(EmitPattern(member, member.Type, subpattern.Pattern), endLabel);
                }
            }

            BindDesignation(ConstantSlot(_boolType, true), typed, type, pattern.Designation);
            Copy(ConstantSlot(_boolType, true), result);
            _asm.MarkLabel(endLabel);
            return result;
        }

        private Slot EmitPatternMember(Slot receiver, ITypeSymbol type, SubpatternSyntax subpattern)
        {
            string name = subpattern.NameColon.Name.Identifier.ValueText;

            if (GetSymbolInfo(subpattern.NameColon.Name).Symbol is IFieldSymbol field)
            {
                if (UdonTypeSystem.HasLayout(type))
                    return ReadStructField(receiver, type, field);

                if (DerivesFromBetterUdon(field.ContainingType))
                    return EmitReadBehaviourField(receiver, field, subpattern);

                return ReadExternMember(receiver, UdonExternSignatures.FieldGet(field), field.Type, subpattern);
            }

            IPropertySymbol property = FindPatternProperty(type, name) ?? GetSymbolInfo(subpattern.NameColon.Name).Symbol as IPropertySymbol;

            if (property != null)
                return EmitPropertyFromSlot(receiver, property, subpattern);

            AddError($"Unable to resolve '{name}' in a property pattern.", subpattern);
            return null;
        }

        /// <summary>Jumps to <paramref name="target"/> when the pattern and its guard both match.</summary>
        private void EmitCaseTest(Slot subject, ITypeSymbol subjectType, PatternSyntax pattern,
            WhenClauseSyntax whenClause, string target)
        {
            string nextLabel = NewLabel("caseNext");
            _asm.JumpIfFalse(EmitPattern(subject, subjectType, pattern), nextLabel);

            if (whenClause != null)
                _asm.JumpIfFalse(EmitCondition(whenClause.Condition), nextLabel);

            _asm.Jump(target);
            _asm.MarkLabel(nextLabel);
        }

        private void EmitSwitch(SwitchStatementSyntax switchStatement)
        {
            ITypeSymbol subjectType = GetType(switchStatement.Expression) ?? _objectType;
            string endLabel = NewLabel("switchEnd");

            // Pattern variables are assigned by the tests and read by the sections, so both share a scope.
            using (PushScope())
            {
                Slot subject = SnapshotSubject(EmitExpression(switchStatement.Expression), subjectType);
                string defaultLabel = null;
                SwitchContext context = new SwitchContext();
                List<(string label, SwitchSectionSyntax section)> entries = new List<(string, SwitchSectionSyntax)>();

                foreach (SwitchSectionSyntax section in switchStatement.Sections)
                {
                    string sectionLabel = NewLabel("case");

                    foreach (SwitchLabelSyntax label in section.Labels)
                    {
                        switch (label)
                        {
                            case CaseSwitchLabelSyntax caseLabel:
                                EmitCaseLabel(subject, subjectType, caseLabel, sectionLabel);
                                context.Cases.Add((GetConstantValue(caseLabel.Value).Value, sectionLabel));
                                break;

                            case CasePatternSwitchLabelSyntax patternLabel:
                                EmitCaseTest(subject, subjectType, patternLabel.Pattern, patternLabel.WhenClause, sectionLabel);
                                break;

                            default:
                                defaultLabel = sectionLabel;
                                break;
                        }
                    }

                    entries.Add((sectionLabel, section));
                }

                _asm.Jump(defaultLabel ?? endLabel);
                context.DefaultLabel = defaultLabel ?? endLabel;
                PushSwitch(endLabel, context);

                // All sections of a switch are one declaration space.
                foreach ((string label, SwitchSectionSyntax section) in entries)
                {
                    _asm.MarkLabel(label);

                    EmitStatements(section.Statements, 0);
                }

                _loops.Pop();
            }

            _asm.MarkLabel(endLabel);
        }

        private void EmitCaseLabel(Slot subject, ITypeSymbol subjectType, CaseSwitchLabelSyntax label, string target)
        {
            string nextLabel = NewLabel("caseNext");

            Slot matches = GetSymbolInfo(label.Value).Symbol is ITypeSymbol namedType
                ? EmitPatternTypeTest(subject, subjectType, Substitute(namedType), label)
                : EmitConstantPattern(subject, subjectType, label.Value, label);

            _asm.JumpIfFalse(matches, nextLabel);
            _asm.Jump(target);
            _asm.MarkLabel(nextLabel);
        }

        private Slot EmitSwitchExpression(SwitchExpressionSyntax switchExpression)
        {
            ITypeSymbol resultType = GetType(switchExpression) ?? _objectType;
            Slot result = NewSlot(resultType, "switchExpr");
            EmitDefaultValue(result, resultType);

            ITypeSymbol subjectType = GetType(switchExpression.GoverningExpression) ?? _objectType;
            string endLabel = NewLabel("switchExprEnd");

            using (PushScope())
            {
                Slot subject = SnapshotSubject(EmitExpression(switchExpression.GoverningExpression), subjectType);

                foreach (SwitchExpressionArmSyntax arm in switchExpression.Arms)
                {
                    string nextLabel = NewLabel("switchExprNext");
                    _asm.JumpIfFalse(EmitPattern(subject, subjectType, arm.Pattern), nextLabel);

                    if (arm.WhenClause != null)
                        _asm.JumpIfFalse(EmitCondition(arm.WhenClause.Condition), nextLabel);

                    if (!TryEmitDelegateValue(arm.Expression, resultType, arm, out Slot value))
                        value = EmitExpression(arm.Expression);

                    if (value != null)
                        Copy(ConvertTo(value, resultType), result);

                    _asm.Jump(endLabel);
                    _asm.MarkLabel(nextLabel);
                }
            }

            _asm.MarkLabel(endLabel);
            return result;
        }

        /// <summary>
        /// Reading a variable yields its own slot, and a <c>when</c> guard may assign that variable.
        /// </summary>
        private Slot SnapshotSubject(Slot subject, ITypeSymbol type)
        {
            if (subject == null || subject.IsConstant)
                return subject ?? NewSlot(type, "bad");

            Slot snapshot = NewSlot(type, "switchSubject");
            Copy(subject, snapshot);
            return snapshot;
        }

        private static string RelationalOperator(SyntaxKind kind)
        {
            switch (kind)
            {
                case SyntaxKind.LessThanToken: return "op_LessThan";
                case SyntaxKind.LessThanEqualsToken: return "op_LessThanOrEqual";
                case SyntaxKind.GreaterThanToken: return "op_GreaterThan";
                case SyntaxKind.GreaterThanEqualsToken: return "op_GreaterThanOrEqual";
                default: return "op_Equality";
            }
        }

        private Slot EmitIsNull(Slot value, SyntaxNode node) =>
            EmitBinaryOperator(value, ConstantSlot(_objectType, null), _objectType, "op_Equality", _boolType, node);

        private Slot EmitIsNotNull(Slot value, SyntaxNode node) =>
            EmitBinaryOperator(value, ConstantSlot(_objectType, null), _objectType, "op_Inequality", _boolType, node);
    }
}
