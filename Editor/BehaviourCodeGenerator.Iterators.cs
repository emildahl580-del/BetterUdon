using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace BetterUdon.Editor
{
    /// <summary>
    /// Methods with <c>yield</c>, for <c>foreach</c> and LINQ.
    ///
    /// The iterator body is compiled into the caller as a resumable block. A state slot records which
    /// <c>yield return</c> was reached, and the method's locals live on the heap, so a later
    /// MoveNext-like pass can jump straight back into the loop. This is deliberately a synchronous
    /// lowering. Methods that return an <c>IEnumerator</c> become objects instead, see
    /// <c>BehaviourCodeGenerator.Enumerators.cs</c>.
    /// </summary>
    internal sealed partial class BehaviourCodeGenerator
    {
        private sealed class IteratorContext
        {
            public Slot State;
            public Slot Current;
            public ITypeSymbol ElementType;
            public string ValueLabel;
            public string EndLabel;

            /// <summary>Set when the method makes enumerators instead of being placed inside a loop.</summary>
            public EnumeratorMethod Enumerator;
            public readonly Dictionary<YieldStatementSyntax, int> States = new Dictionary<YieldStatementSyntax, int>();
            public readonly Dictionary<YieldStatementSyntax, string> ResumeLabels = new Dictionary<YieldStatementSyntax, string>();
        }

        private readonly Stack<IteratorContext> _iteratorContexts = new Stack<IteratorContext>();

        private IteratorContext CurrentIterator =>
            _iteratorContexts.Count > 0 ? _iteratorContexts.Peek() : null;

        /// <summary>
        /// The values that a method with <c>yield</c> produces. Its parameters are in scope already.
        /// </summary>
        private Query BuildIterator(IMethodSymbol method, SyntaxNode node)
        {
            ITypeSymbol elementType = method.ReturnType is INamedTypeSymbol { IsGenericType: true } type
                ? Substitute(type.TypeArguments[0])
                : _objectType;

            return new Query { ElementType = elementType, Each = body => EmitIterator(method, elementType, body) };
        }

        private void EmitIterator(IMethodSymbol method, ITypeSymbol elementType, Action<Slot> emitBody)
        {
            List<YieldStatementSyntax> yields = FindYields(method)
                .Where(yield => yield.ReturnOrBreakKeyword.IsKind(SyntaxKind.ReturnKeyword))
                .ToList();

            IteratorContext context = new IteratorContext
            {
                State = NewSlot(_intType, "iterState"),
                Current = NewSlot(elementType, "iterCurrent"),
                ElementType = elementType,
                ValueLabel = NewLabel("iterValue"),
                EndLabel = NewLabel("iterEnd"),
            };

            for (int i = 0; i < yields.Count; i++)
            {
                context.States[yields[i]] = i + 1;
                context.ResumeLabels[yields[i]] = NewLabel("iterResume");
            }

            Copy(IntConstant(0), context.State);
            EmitDefaultValue(context.Current, elementType);

            string loopLabel = NewLabel("iterLoop");
            _asm.MarkLabel(loopLabel);

            foreach (YieldStatementSyntax yield in yields)
            {
                string next = NewLabel("iterNextState");
                _asm.JumpIfFalse(EmitBinaryOperator(context.State, IntConstant(context.States[yield]), _intType, "op_Equality",
                    _boolType, yield), next);
                _asm.Jump(context.ResumeLabels[yield]);
                _asm.MarkLabel(next);
            }

            _iteratorContexts.Push(context);
            EmitMethodBody(method, new ReturnContext { EndLabel = context.EndLabel });
            _iteratorContexts.Pop();
            _asm.Jump(context.EndLabel);

            // A 'yield' in here belongs to the method that contains the loop.
            _asm.MarkLabel(context.ValueLabel);
            emitBody(context.Current);
            _asm.Jump(loopLabel);
            _asm.MarkLabel(context.EndLabel);
        }

        private void EmitYield(YieldStatementSyntax yield)
        {
            IteratorContext context = CurrentIterator;

            if (context == null)
            {
                AddError("The values of a method with 'yield' can only be used by a 'foreach' or by LINQ, such as .ToList(). " +
                         "The method cannot be virtual or part of an interface.", yield);
                return;
            }

            if (context.Enumerator != null)
            {
                if (yield.ReturnOrBreakKeyword.IsKind(SyntaxKind.ReturnKeyword))
                {
                    EmitEnumeratorYield(yield, context);
                    return;
                }

                EmitCleanups(_returns.Peek().Cleanups);
                _asm.Jump(context.EndLabel);
                return;
            }

            if (_cleanups.Count > _returns.Peek().Cleanups)
            {
                AddError("'yield' inside try/finally or using is not supported; move the yield outside the " +
                         "block.", yield);
                return;
            }

            if (yield.ReturnOrBreakKeyword.IsKind(SyntaxKind.BreakKeyword))
            {
                Copy(IntConstant(-1), context.State);
                _asm.Jump(context.EndLabel);
                return;
            }

            if (!context.States.TryGetValue(yield, out int state))
            {
                AddError("Unable to resolve this yield return statement.", yield);
                return;
            }

            Slot value = EmitExpression(yield.Expression);
            if (value != null)
                Copy(ConvertTo(value, context.ElementType), context.Current);

            Copy(IntConstant(state), context.State);
            _asm.Jump(context.ValueLabel);

            // On the next pass the state dispatch jumps here, continuing after the yield.
            _asm.MarkLabel(context.ResumeLabels[yield]);
        }
    }
}
