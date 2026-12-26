using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace BetterUdon.Editor
{
    /// <summary>
    /// <c>foreach</c>, jumps between statements, and the code that has to run when a block is left:
    /// <c>using</c>, <c>finally</c> and <c>throw</c>.
    /// </summary>
    internal sealed partial class BehaviourCodeGenerator
    {
        private sealed class SwitchContext
        {
            public readonly List<(object value, string label)> Cases = new List<(object, string)>();
            public string DefaultLabel;
        }

        /// <summary>The <c>using</c> and <c>finally</c> blocks around the current statement, outermost first.</summary>
        private readonly List<Action> _cleanups = new List<Action>();

        private readonly List<AssemblyBuilder.Line> _throwHalts = new List<AssemblyBuilder.Line>();

        private void PushLoop(string breakLabel, string continueLabel)
        {
            _loops.Push(new LoopContext
            {
                BreakLabel = breakLabel,
                ContinueLabel = continueLabel,
                BreakCleanups = _cleanups.Count,
                ContinueCleanups = _cleanups.Count,
            });
        }

        /// <summary><c>continue</c> inside a switch belongs to the loop around it.</summary>
        private void PushSwitch(string breakLabel, SwitchContext context)
        {
            LoopContext outer = _loops.Count > 0 ? _loops.Peek() : null;

            _loops.Push(new LoopContext
            {
                BreakLabel = breakLabel,
                ContinueLabel = outer?.ContinueLabel ?? breakLabel,
                BreakCleanups = _cleanups.Count,
                ContinueCleanups = outer?.ContinueCleanups ?? _cleanups.Count,
                Switch = context,
            });
        }

        #region foreach

        private void EmitForEach(CommonForEachStatementSyntax node)
        {
            if (TryEmitForEachIterator(node) || TryEmitForEachDictionary(node))
                return;

            ITypeSymbol collectionType = GetType(node.Expression);

            // 'foreach (var key in dictionary.Keys)' does not need the collection object.
            if (node.Expression is MemberAccessExpressionSyntax memberAccess &&
                GetSymbolInfo(memberAccess).Symbol is IPropertySymbol { Name: "Keys" or "Values" } property &&
                TryGetDictionaryTypes(GetType(memberAccess.Expression), out ITypeSymbol keyType, out ITypeSymbol valueType))
            {
                EmitForEachEntry(node, EmitExpression(memberAccess.Expression), property.Name == "Keys", keyType, valueType);
            }
            else if (TryGetDictionaryCollectionTypes(collectionType, out keyType, out valueType, out bool keys))
            {
                EmitForEachEntry(node, DictionaryOfCollection(EmitExpression(node.Expression)), keys, keyType, valueType);
            }
            else if (TryGetListElementType(collectionType, out ITypeSymbol elementType))
            {
                Slot list = Hold(EmitExpression(node.Expression));
                EmitForEachLoop(node, ListCount(list), index => ListElementGet(list, elementType, index));
            }
            else if (collectionType?.SpecialType == SpecialType.System_String)
            {
                ITypeSymbol charType = Special(SpecialType.System_Char);
                EmitForEachElement(node, EmitToCharArray(EmitExpression(node.Expression)), charType);
            }
            else if (collectionType is IArrayTypeSymbol { Rank: 1 } arrayType)
            {
                // The loop keeps iterating the original array when its body reassigns the variable.
                EmitForEachElement(node, Hold(EmitExpression(node.Expression)), arrayType.ElementType);
            }
            else if (IsMultidimensional(collectionType))
            {
                EmitForEachElement(node, GridItems(EmitExpression(node.Expression)), ((IArrayTypeSymbol)collectionType).ElementType);
            }
            else
            {
                AddError("foreach is only supported over arrays, strings, List<T>, Dictionary<K, V> and iterator methods.", node);
            }
        }

        private void EmitForEachElement(CommonForEachStatementSyntax node, Slot array, ITypeSymbol elementType)
        {
            ITypeSymbol arrayType = MakeArrayType(elementType);
            EmitForEachLoop(node, ArrayLength(array),
                index => new ArrayElementLValue(this, array, index, arrayType, elementType).Get(true));
        }

        private void EmitForEachEntry(CommonForEachStatementSyntax node, Slot dictionary, bool keys, ITypeSymbol keyType, ITypeSymbol valueType)
        {
            Slot items = keys ? DictionaryKeys(dictionary) : DictionaryValues(dictionary);
            ITypeSymbol elementType = keys ? keyType : valueType;
            ITypeSymbol arrayType = MakeArrayType(elementType);

            // The arrays of a dictionary are longer than its count.
            EmitForEachLoop(node, DictionaryCount(dictionary),
                index => new ArrayElementLValue(this, items, index, arrayType, elementType).Get(true));
        }

        private bool TryEmitForEachDictionary(CommonForEachStatementSyntax node)
        {
            if (!TryGetDictionaryTypes(GetType(node.Expression), out ITypeSymbol keyType, out ITypeSymbol valueType))
                return false;

            Slot dictionary = EmitExpression(node.Expression);
            Slot keys = DictionaryKeys(dictionary);
            Slot values = DictionaryValues(dictionary);
            KeyValueSlots pair = new KeyValueSlots { Key = NewSlot(keyType, "dictKey"), Value = NewSlot(valueType, "dictValue") };
            ILocalSymbol local = node is ForEachStatementSyntax ? GetDeclaredSymbol(node) as ILocalSymbol : null;

            bool isWhole = local != null && IsUsedAsWhole(local, node.Statement);

            if (local != null && !isWhole)
                _dictionaryForeachValues[local] = pair;

            using (PushScope())
            {
                EmitCountedLoop(DictionaryCount(dictionary), node, index =>
                {
                    Copy(new ArrayElementLValue(this, keys, index, MakeArrayType(keyType), keyType).Get(true), pair.Key);
                    Copy(new ArrayElementLValue(this, values, index, MakeArrayType(valueType), valueType).Get(true), pair.Value);

                    if (isWhole)
                    {
                        Slot variable = DeclareLocal(local, MakePairType(keyType, valueType), local.Name);
                        Copy(CreatePair(pair.Key, pair.Value, (INamedTypeSymbol)variable.Type), variable);
                        BoxIfCaptured(local);
                    }

                    if (node is ForEachVariableStatementSyntax deconstruction)
                        AssignParts(CollectTargets(deconstruction.Variable), new List<Slot> { pair.Key, pair.Value },
                            ModelFor(node).GetDeconstructionInfo(deconstruction), node);

                    EmitStatement(node.Statement);
                });
            }

            if (local != null)
                _dictionaryForeachValues.Remove(local);

            return true;
        }

        private void EmitForEachLoop(CommonForEachStatementSyntax node, Slot count, Func<Slot, Slot> getElement)
        {
            using (PushScope())
            {
                Action<Slot> bindElement = DeclareLoopVariable(node);

                EmitCountedLoop(count, node, index =>
                {
                    bindElement(getElement(index));
                    EmitStatement(node.Statement);
                });
            }
        }

        /// <summary>Runs <paramref name="emitBody"/> with an index from 0 to <paramref name="count"/>.</summary>
        private void EmitCountedLoop(Slot count, SyntaxNode node, Action<Slot> emitBody)
        {
            Slot index = NewSlot(_intType, "index");
            Copy(IntConstant(0), index);

            string conditionLabel = NewLabel("eachCond");
            string incrementLabel = NewLabel("eachInc");
            string endLabel = NewLabel("eachEnd");

            _asm.MarkLabel(conditionLabel);
            _asm.JumpIfFalse(EmitBinaryOperator(index, count, _intType, "op_LessThan", _boolType, node), endLabel);

            PushLoop(endLabel, incrementLabel);
            emitBody(index);
            _loops.Pop();

            _asm.MarkLabel(incrementLabel);
            Copy(EmitBinaryOperator(index, IntConstant(1), _intType, "op_Addition", _intType, node), index);
            _asm.Jump(conditionLabel);
            _asm.MarkLabel(endLabel);
        }

        /// <summary>
        /// Declares the variable of <c>foreach (var x in ...)</c>, or the variables of
        /// <c>foreach (var (a, b) in ...)</c>. The result assigns an element to them.
        /// </summary>
        private Action<Slot> DeclareLoopVariable(CommonForEachStatementSyntax node)
        {
            if (node is ForEachVariableStatementSyntax deconstruction)
            {
                return element => AssignTargets(CollectTargets(deconstruction.Variable), element,
                    ModelFor(node).GetDeconstructionInfo(deconstruction), node);
            }

            ILocalSymbol local = (ILocalSymbol)GetDeclaredSymbol(node);
            Slot slot = DeclareLocal(local, Substitute(local.Type), local.Name);

            return element =>
            {
                Copy(ConvertTo(element, slot.Type, false), slot);
                BoxIfCaptured(local);
            };
        }

        #endregion

        #region Leaving blocks

        /// <summary>A <c>using</c> declaration lasts until the end of the statements around it.</summary>
        private void EmitStatements(SyntaxList<StatementSyntax> statements, int start)
        {
            for (int i = start; i < statements.Count; i++)
            {
                if (statements[i] is LocalDeclarationStatementSyntax declaration && !declaration.UsingKeyword.IsKind(SyntaxKind.None))
                {
                    int next = i + 1;
                    EmitLocalDeclaration(declaration);
                    EmitDisposing(declaration.Declaration, 0, () => EmitStatements(statements, next));
                    return;
                }

                EmitStatement(statements[i]);
            }
        }

        private void EmitUsing(UsingStatementSyntax node)
        {
            using (PushScope())
            {
                if (node.Declaration == null)
                {
                    Slot resource = Hold(EmitExpression(node.Expression));
                    EmitWithCleanup(() => EmitStatement(node.Statement), () => EmitDispose(resource, node));
                    return;
                }

                EmitVariables(node.Declaration);
                EmitDisposing(node.Declaration, 0, () => EmitStatement(node.Statement));
            }
        }

        /// <summary>The variables are disposed in reverse order.</summary>
        private void EmitDisposing(VariableDeclarationSyntax declaration, int index, Action emitBody)
        {
            if (index == declaration.Variables.Count)
            {
                emitBody();
                return;
            }

            VariableDeclaratorSyntax variable = declaration.Variables[index];
            ISymbol local = GetDeclaredSymbol(variable);

            EmitWithCleanup(() => EmitDisposing(declaration, index + 1, emitBody),
                () => EmitDispose(LocalLValue(FindLocal(local)).Get(false), variable));
        }

        private void EmitDispose(Slot resource, SyntaxNode node)
        {
            IMethodSymbol dispose = _model.Compilation.GetSpecialType(SpecialType.System_IDisposable)
                .GetMembers("Dispose").OfType<IMethodSymbol>().FirstOrDefault();

            if (dispose == null || !UdonTypeSystem.HasLayout(resource?.Type) ||
                !(resource.Type.FindImplementationForInterfaceMember(dispose) is IMethodSymbol implementation))
            {
                AddError("'using' is only supported for the project's own classes and structs that implement IDisposable.", node);
                return;
            }

            if (!UdonTypeSystem.IsUserClass(resource.Type))
            {
                InlineMethod(implementation, resource, new List<Slot>(), node);
                return;
            }

            string endLabel = NewLabel("disposeEnd");
            _asm.JumpIfFalse(EmitIsNotNull(resource, node), endLabel);
            EmitObjectCall(implementation, resource, new List<Slot>(), node);
            _asm.MarkLabel(endLabel);
        }

        /// <summary>
        /// Udon has no way to continue after an exception, so <c>finally</c> only runs when the block is
        /// left in another way.
        /// </summary>
        private void EmitTry(TryStatementSyntax node)
        {
            if (node.Catches.Count > 0)
            {
                AddError("'catch' is not supported: Udon stops the behaviour at an exception. Check for the problem before it happens.", node);
                return;
            }

            EmitWithCleanup(() => EmitBlock(node.Block), () => EmitBlock(node.Finally.Block));
        }

        private void EmitWithCleanup(Action emitBody, Action emitCleanup)
        {
            int depth = _cleanups.Count;
            _cleanups.Add(emitCleanup);
            emitBody();
            EmitCleanups(depth);
            _cleanups.RemoveAt(depth);
        }

        /// <summary>Emits the code that runs when a jump leaves all but <paramref name="depth"/> of the blocks.</summary>
        private void EmitCleanups(int depth)
        {
            if (_cleanups.Count <= depth)
                return;

            List<Action> open = _cleanups.ToList();

            // The code is emitted once for each way out, so it needs its own labels each time.
            Dictionary<ILabelSymbol, string> labels = _returns.Count > 0 ? _returns.Peek().Labels : null;

            for (int i = open.Count - 1; i >= depth; i--)
            {
                _cleanups.RemoveRange(i, _cleanups.Count - i);

                if (labels != null)
                    _returns.Peek().Labels = new Dictionary<ILabelSymbol, string>(SymbolEqualityComparer.Default);

                open[i]();
            }

            if (labels != null)
                _returns.Peek().Labels = labels;

            _cleanups.Clear();
            _cleanups.AddRange(open);
        }

        #endregion

        #region goto

        private void EmitGoto(GotoStatementSyntax node)
        {
            if (node.IsKind(SyntaxKind.GotoStatement))
            {
                if (!(GetSymbolInfo(node.Expression).Symbol is ILabelSymbol label))
                    return;

                if (LeavesCleanup(node, label))
                    AddError("'goto' out of a using or try block is not supported.", node);

                _asm.Jump(GetGotoLabel(label));
                return;
            }

            LoopContext target = _loops.FirstOrDefault(loop => loop.Switch != null);
            if (target == null)
                return;

            string caseLabel = target.Switch.DefaultLabel;

            if (node.IsKind(SyntaxKind.GotoCaseStatement))
            {
                object value = GetConstantValue(node.Expression).Value;
                caseLabel = target.Switch.Cases.FirstOrDefault(entry => IsSameConstant(entry.value, value)).label;

                if (caseLabel == null)
                {
                    AddError($"There is no 'case {node.Expression}:' to go to.", node);
                    return;
                }
            }

            EmitCleanups(target.BreakCleanups);
            _asm.Jump(caseLabel);
        }

        /// <summary><c>goto case 1</c> can reach the <c>case 1:</c> of a byte or a long.</summary>
        private static bool IsSameConstant(object left, object right)
        {
            if (Equals(left, right))
                return true;

            return left != null && right != null && !(left is string) && !(right is string) && !(left is bool) && !(right is bool) &&
                   Convert.ToDecimal(left is char l ? (int)l : left) == Convert.ToDecimal(right is char r ? (int)r : right);
        }

        private void EmitLabeled(LabeledStatementSyntax node)
        {
            _asm.MarkLabel(GetGotoLabel((ILabelSymbol)GetDeclaredSymbol(node)));
            EmitStatement(node.Statement);
        }

        private string GetGotoLabel(ILabelSymbol label)
        {
            Dictionary<ILabelSymbol, string> labels = _returns.Peek().Labels;

            if (!labels.TryGetValue(label, out string name))
                labels.Add(label, name = NewLabel("goto"));

            return name;
        }

        private static bool LeavesCleanup(GotoStatementSyntax node, ILabelSymbol label)
        {
            SyntaxNode target = label.DeclaringSyntaxReferences[0].GetSyntax();

            return node.Ancestors().Where(ancestor => ancestor is UsingStatementSyntax || ancestor is TryStatementSyntax ||
                    ancestor is BlockSyntax block && block.Statements.OfType<LocalDeclarationStatementSyntax>()
                        .Any(declaration => !declaration.UsingKeyword.IsKind(SyntaxKind.None)))
                .TakeWhile(ancestor => ancestor.SyntaxTree == target.SyntaxTree)
                .Any(ancestor => !ancestor.Span.Contains(target.Span));
        }

        #endregion

        #region throw

        /// <summary>
        /// Logs the exception like Unity does, and ends the event. The behaviour keeps working, but
        /// a behaviour that called this one continues after the call, because Udon cannot unwind it.
        /// </summary>
        private void EmitThrow(ExpressionSyntax exception, SyntaxNode node)
        {
            if (exception == null || !(Unwrap(exception) is BaseObjectCreationExpressionSyntax creation))
            {
                AddError("Only 'throw new ...' is supported, because Udon has no exception objects.", node);
                return;
            }

            IMethodSymbol constructor = GetSymbolInfo(creation).Symbol as IMethodSymbol;
            string name = GetType(creation)?.Name ?? "Exception";
            Slot text = ConstantSlot(_stringType, name);
            SeparatedSyntaxList<ArgumentSyntax> arguments = creation.ArgumentList?.Arguments ?? default;

            for (int i = 0; i < arguments.Count; i++)
            {
                string parameter = arguments[i].NameColon?.Name.Identifier.ValueText ?? constructor?.Parameters[i].Name;
                bool isOnlyText = arguments.Count == 1 && GetType(arguments[i].Expression)?.SpecialType == SpecialType.System_String;

                if (parameter != "message" && !isOnlyText)
                    continue;

                text = EmitBinaryOperator(ConstantSlot(_stringType, name + ": "), EmitExpression(arguments[i].Expression),
                    _stringType, "op_Addition", _stringType, node);
                break;
            }

            // The message can use what the blocks around it clean up.
            text = Hold(text);
            EmitCleanups(_returns.Count > 0 ? _returns.Peek().Cleanups : 0);

            _asm.Push(text);
            Extern("UnityEngineDebug.__LogError__SystemObject__SystemVoid", "throw");
            Halt();
            _throwHalts.Add(_asm.Lines[_asm.Lines.Count - 1]);
        }

        /// <summary>
        /// A <c>throw</c> skips the code that takes the frames of the callers off the stack of recursive
        /// calls, so it puts the stack back to where the event found it.
        /// </summary>
        private void RestoreStackOnThrow()
        {
            if (_recStack == null || _throwHalts.Count == 0)
                return;

            Slot atStart = NewSlot(_intType, "stackAtStart");

            foreach (AssemblyBuilder.Line entry in _asm.Lines.Where(line => line.EmitLabel).ToList())
                InsertCopy(_asm.Lines.IndexOf(entry) + 1, _recStackAddress, atStart);

            foreach (AssemblyBuilder.Line halt in _throwHalts.Where(_asm.Lines.Contains))
                InsertCopy(_asm.Lines.IndexOf(halt), atStart, _recStackAddress);
        }

        private void InsertCopy(int position, Slot source, Slot target)
        {
            int start = _asm.Lines.Count;
            _asm.Copy(source, target);
            _asm.Lines.InsertRange(position, TakeLines(start));
        }

        #endregion
    }
}
