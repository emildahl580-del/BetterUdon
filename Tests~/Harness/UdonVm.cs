using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BetterUdon.Testing;
using UnityEngine;
using VRC.Udon;

namespace BetterUdon.Tests
{
    /// <summary>
    /// Interprets a program with the rules in section 2 of Documentation~/index.md. Stricter than a normal
    /// interpreter on purpose: a value of the wrong type, a jump into the middle of an instruction or
    /// something left on the stack is an error.
    /// </summary>
    internal sealed class UdonVm : IBehaviourBackend
    {
        private const int StepLimit = 5_000_000;

        private readonly UdonProgram _program;
        private readonly object[] _heap;
        private readonly Stack<int> _stack = new Stack<int>();
        private int _steps, _depth;

        /// <summary>Instructions and extern calls by all programs since the counts were last cleared.</summary>
        public static long Instructions, ExternCalls;

        /// <summary>How often each instruction ran. Only kept while it is not null.</summary>
        public static Dictionary<(UdonProgram, int), long> Profile;

        public UdonVm(UdonProgram program, IReadOnlyDictionary<string, object> initialValues, UdonBehaviour owner)
        {
            _program = program;
            _heap = new object[program.Symbols.Count];

            for (int i = 0; i < _heap.Length; i++)
            {
                UdonProgram.Symbol symbol = program.Symbols[i];

                if (symbol.IsThis)
                    _heap[i] = symbol.Type == typeof(GameObject) ? owner.gameObject : symbol.Type == typeof(Transform) ? (object)owner.transform : owner;
                else if (symbol.Type.IsValueType)
                    _heap[i] = Activator.CreateInstance(symbol.Type);
            }

            foreach (KeyValuePair<string, object> pair in initialValues)
            {
                if (pair.Value == null || !program.Addresses.TryGetValue(pair.Key, out int address))
                    continue;

                Type declared = program.Symbols[address].Type;
                if (!declared.IsInstanceOfType(pair.Value))
                    throw new UdonException($"initial value of '{pair.Key}' is {pair.Value.GetType().Name} but the variable is {declared.Name}");

                _heap[address] = CopyInitialValue(pair.Value);
            }
        }

        /// <summary>Each behaviour loads its own copy of the program, so arrays are never shared.</summary>
        private static object CopyInitialValue(object value)
        {
            if (!(value is Array source))
                return value;

            Array copy = (Array)source.Clone();
            for (int i = 0; i < copy.Length; i++)
                copy.SetValue(CopyInitialValue(source.GetValue(i)), i);
            return copy;
        }

        public UdonProgram Program => _program;
        public bool HasEvent(string eventName) => _program.EntryPoints.ContainsKey(eventName);
        public bool HasVariable(string symbolName) => _program.Addresses.ContainsKey(symbolName);
        public object GetVariable(string symbolName) => _heap[_program.Addresses[symbolName]];

        /// <summary>Sets a variable before the program runs, as the inspector does.</summary>
        public void InitializeVariable(string symbolName, object value) => _heap[_program.Addresses[symbolName]] = value;

        /// <summary>Like UdonBehaviour, this raises <c>_onVarChange_</c> if the program has it and the value is another one.</summary>
        public void SetVariable(string symbolName, object value)
        {
            int address = _program.Addresses[symbolName];
            object old = _heap[address];
            _heap[address] = value;

            if (Equals(old, value) || !HasEvent("_onVarChange_" + symbolName))
                return;

            if (HasVariable("_old_" + symbolName))
                InitializeVariable("_old_" + symbolName, old);
            RunEvent("_onVarChange_" + symbolName);
        }

        /// <summary>Runs an event to completion. Events can nest: a program can raise its own events.</summary>
        public void RunEvent(string eventName)
        {
            if (_depth == 0)
                _steps = 0;

            int stackBefore = _stack.Count;
            _depth++;

            try
            {
                Interpret(_program.EntryPoints[eventName]);
            }
            finally
            {
                _depth--;
            }

            // Logged and not thrown, so that a comparison also shows what the program computed.
            if (_stack.Count != stackBefore)
                TestLog.Write($"[Udon] '{eventName}' left {_stack.Count - stackBefore} value(s) on the stack");
        }

        private void Interpret(uint address)
        {
            int next = IndexOf(address);

            while (next < _program.Code.Count)
            {
                if (++_steps > StepLimit)
                    throw new UdonException("the program does not stop");

                Instructions++;
                if (Profile != null)
                    Profile[(_program, next)] = Profile.GetValueOrDefault((_program, next)) + 1;

                UdonProgram.Instruction instruction = _program.Code[next++];

                switch (instruction.Op)
                {
                    case "NOP":
                        break;

                    case "PUSH":
                        _stack.Push(instruction.Heap);
                        break;

                    case "POP":
                        Pop();
                        break;

                    case "COPY":
                        int target = Pop();
                        _heap[target] = ExternRegistry.Unshare(_heap[Pop()]);
                        break;

                    case "JUMP":
                        if (instruction.Target == UdonProgram.HaltAddress)
                            return;
                        next = IndexOf(instruction.Target);
                        break;

                    case "JUMP_IF_FALSE":
                        if (!(_heap[Pop()] is bool condition))
                            throw new UdonException("JUMP_IF_FALSE on a value that is not a bool");
                        if (!condition)
                            next = IndexOf(instruction.Target);
                        break;

                    case "JUMP_INDIRECT":
                        if (!(_heap[instruction.Heap] is uint destination))
                            throw new UdonException("JUMP_INDIRECT through a value that is not a uint");
                        next = IndexOf(destination);
                        break;

                    case "EXTERN":
                        ExternCalls++;
                        Call(instruction.Extern);
                        break;
                }
            }
        }

        private int Pop() => _stack.Count > 0 ? _stack.Pop() : throw new UdonException("the stack is empty");

        private int IndexOf(uint address) => _program.IndexOfAddress.TryGetValue(address, out int index)
            ? index
            : throw new UdonException($"jump to 0x{address:X8}, which is not an instruction");

        private void Call(Extern function)
        {
            int output = function.HasOutput ? Pop() : -1;
            int[] operands = new int[function.InputCount];
            for (int i = operands.Length - 1; i >= 0; i--)
                operands[i] = Pop();

            object[] values = new object[operands.Length];

            for (int i = 0; i < values.Length; i++)
            {
                values[i] = ExternRegistry.Unshare(_heap[operands[i]]);
                Type expected = function.Inputs[i];

                // Udon unboxes to the exact type. It has no implicit conversions.
                bool accepted = function.IsOut[i] || (values[i] == null ? !expected.IsValueType : expected.IsInstanceOfType(values[i]));
                if (!accepted)
                    throw new UdonException($"operand {i} ('{_program.Symbols[operands[i]].Name}') is {values[i]?.GetType().Name ?? "null"}, expected {expected.Name}, in {function.Signature}");
            }

            object result;

            try
            {
                result = function.Body(values);
            }
            catch (Exception e)
            {
                Exception cause = e is TargetInvocationException ? e.InnerException : e;
                if (cause is UdonException)
                    throw cause;
                throw new UdonException($"{cause.GetType().Name}: {cause.Message} in {function.Signature}");
            }

            for (int i = 0; i < values.Length; i++)
            {
                if (function.WritesBack[i])
                    _heap[operands[i]] = values[i];
            }

            if (function.HasOutput)
                _heap[output] = result;
        }
    }
}
