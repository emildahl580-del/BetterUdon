using System;
using System.Collections.Generic;
using System.Linq;

namespace BetterUdon.Editor
{
    /// <summary>
    /// Behaviour preserving output optimizations over the structured assembly.
    ///
    /// The optimizer works on complete push/instruction operations so that it can reason about which
    /// heap slots are read and written by an Udon extern. It never removes field, constant, parameter,
    /// exported or synced slots, and it never shares two slots that are live at the same time.
    /// </summary>
    internal static class UdonAssemblyOptimizer
    {
        private sealed class Operation
        {
            public int InstructionLine;
            public int[] PushLines = Array.Empty<int>();
            public readonly List<string> Operands = new List<string>();
            public readonly List<string> Uses = new List<string>();
            public readonly List<string> ByRefDefs = new List<string>();
            public string Def;
            public string Opcode;
            public string JumpTarget;
            public List<string> IndirectTargets;
            public bool Halt;
            public bool Removed;
        }

        private sealed class ParseResult
        {
            public readonly List<Operation> Operations = new List<Operation>();
            public bool Success = true;
        }

        private sealed class PushEntry
        {
            public int Line;
            public string Slot;

            public PushEntry(int line, string slot)
            {
                Line = line;
                Slot = slot;
            }
        }

        private sealed class Block
        {
            public int Index;
            public readonly List<Operation> Operations = new List<Operation>();
            public readonly List<int> Successors = new List<int>();
            public readonly SlotSet LiveIn = new SlotSet();
            public readonly SlotSet LiveOut = new SlotSet();
            public bool DynamicExit;
        }

        /// <summary>Slots with a number each, so that sets of them are bits instead of strings.</summary>
        private sealed class SlotNumbers
        {
            private readonly Dictionary<string, int> _numbers = new Dictionary<string, int>(StringComparer.Ordinal);

            public readonly List<string> Names = new List<string>();

            /// <summary>
            /// Numbers the slots in the order in which the program uses them. Temporaries that are used together
            /// then share a page of a <see cref="SlotSet"/>.
            /// </summary>
            public SlotNumbers(List<Operation> operations, HashSet<string> only = null)
            {
                foreach (Operation operation in operations)
                {
                    foreach (string use in operation.Uses)
                        Add(use, only);

                    if (operation.Def != null)
                        Add(operation.Def, only);

                    foreach (string byRefDef in operation.ByRefDefs)
                        Add(byRefDef, only);
                }

                if (only == null)
                    return;

                foreach (string name in only)
                    Add(name, null);
            }

            /// <summary>The number of a slot, or -1 when it does not take part.</summary>
            public int Of(string name) => name != null && _numbers.TryGetValue(name, out int number) ? number : -1;

            private void Add(string name, HashSet<string> only)
            {
                if (_numbers.ContainsKey(name) || (only != null && !only.Contains(name)))
                    return;

                _numbers.Add(name, Names.Count);
                Names.Add(name);
            }
        }

        public static void Optimize(AssemblyBuilder assembly, UdonOptimizationFlags flags)
        {
            List<AssemblyBuilder.Line> lines = assembly.Lines;

            if ((flags & UdonOptimizationFlags.Peephole) != 0)
            {
                RemoveTrivialInstructions(lines);
                RemoveUnreachableCode(lines);
                ThreadJumps(lines);
                RemoveTrivialInstructions(lines);
            }
            else if ((flags & UdonOptimizationFlags.DeadCode) != 0)
            {
                RemoveUnreachableCode(lines);
            }

            if ((flags & UdonOptimizationFlags.CopyPropagation) != 0)
            {
                PropagateReadOnlyCopies(assembly);
                RemoveDeadCopies(assembly);
            }

            if ((flags & UdonOptimizationFlags.Peephole) != 0)
                RemoveTrivialInstructions(lines);

            if ((flags & (UdonOptimizationFlags.DeadCode | UdonOptimizationFlags.CopyPropagation)) != 0)
                RemoveUnusedSlots(assembly);

            if ((flags & UdonOptimizationFlags.SlotReuse) != 0)
            {
                ReuseSlots(assembly);
                RemoveUnusedSlots(assembly);
            }
        }

        #region Parsing

        private static ParseResult ParseOperations(List<AssemblyBuilder.Line> lines)
        {
            ParseResult result = new ParseResult();
            List<PushEntry> pending = new List<PushEntry>();

            for (int i = 0; i < lines.Count; i++)
            {
                AssemblyBuilder.Line line = lines[i];

                if (line.Removed)
                    continue;

                if (line.Kind == AssemblyBuilder.LineKind.Label)
                {
                    // The generated code never carries the evaluation stack across a basic block
                    // boundary.
                    if (pending.Count > 0)
                        result.Success = false;

                    pending.Clear();
                    continue;
                }

                if (line.Kind != AssemblyBuilder.LineKind.Instruction)
                    continue;

                if (line.Op == "PUSH")
                {
                    pending.Add(new PushEntry(i, line.Operand));
                    continue;
                }

                Operation operation = CreateOperation(i, line);

                switch (line.Op)
                {
                    case "NOP":
                        break;

                    case "COPY":
                        if (pending.Count < 2)
                        {
                            result.Success = false;
                            break;
                        }

                        List<PushEntry> copy = Take(pending, 2);
                        operation.PushLines = PendingLines(copy);
                        operation.Operands.Add(copy[0].Slot);
                        operation.Def = copy[1].Slot;
                        break;

                    case "POP":
                        if (pending.Count < 1)
                        {
                            result.Success = false;
                            break;
                        }

                        List<PushEntry> pop = Take(pending, 1);
                        operation.PushLines = PendingLines(pop);
                        operation.Operands.Add(pop[0].Slot);
                        break;

                    case "EXTERN":
                        if (!UdonRegistry.Instance.TryGetArity(line.Operand, out UdonRegistry.UdonNodeArity arity) ||
                            arity.Outputs > 1)
                        {
                            // Without the real arity the operand stack cannot be reconstructed.
                            result.Success = false;
                            break;
                        }

                        int operandCount = arity.Inputs + arity.Outputs;

                        if (pending.Count < operandCount)
                        {
                            result.Success = false;
                            break;
                        }

                        List<PushEntry> externOperands = Take(pending, operandCount);
                        operation.PushLines = PendingLines(externOperands);

                        for (int p = 0; p < arity.Inputs; p++)
                            operation.Operands.Add(externOperands[p].Slot);

                        if (arity.Outputs == 1)
                            operation.Def = externOperands[operandCount - 1].Slot;

                        if (line.ByRefInputs != null)
                        {
                            foreach (int byRef in line.ByRefInputs)
                            {
                                if (byRef < 0 || byRef >= arity.Inputs)
                                {
                                    result.Success = false;
                                    continue;
                                }

                                operation.ByRefDefs.Add(externOperands[byRef].Slot);
                            }
                        }

                        break;

                    case "JUMP_IF_FALSE":
                        if (pending.Count < 1)
                        {
                            result.Success = false;
                            break;
                        }

                        List<PushEntry> condition = Take(pending, 1);
                        operation.PushLines = PendingLines(condition);
                        operation.Operands.Add(condition[0].Slot);
                        break;

                    case "JUMP":
                        // Static lifetime analysis cannot model values that stay on the evaluation stack.
                        if (pending.Count > 0)
                            result.Success = false;
                        break;

                    case "JUMP_INDIRECT":
                        if (pending.Count > 0)
                            result.Success = false;

                        if (!string.IsNullOrEmpty(line.Operand))
                            operation.Operands.Add(line.Operand);
                        break;
                }

                // Values below the consumed operands stay on the evaluation stack and are therefore
                // live through this instruction.
                operation.Uses.AddRange(operation.Operands);

                foreach (PushEntry carried in pending)
                    operation.Uses.Add(carried.Slot);

                result.Operations.Add(operation);
            }

            if (pending.Count > 0)
                result.Success = false;

            return result;
        }

        private static List<PushEntry> Take(List<PushEntry> pending, int count)
        {
            int start = pending.Count - count;
            List<PushEntry> taken = pending.GetRange(start, count);
            pending.RemoveRange(start, count);
            return taken;
        }

        private static Operation CreateOperation(int lineIndex, AssemblyBuilder.Line line)
        {
            return new Operation
            {
                InstructionLine = lineIndex,
                Opcode = line.Op,
                JumpTarget = line.JumpTarget,
                IndirectTargets = line.IndirectTargets,
                Halt = line.Halt,
            };
        }

        private static int[] PendingLines(List<PushEntry> pending)
        {
            int[] result = new int[pending.Count];

            for (int i = 0; i < pending.Count; i++)
                result[i] = pending[i].Line;

            return result;
        }

        private static void RemoveOperation(Operation operation, List<AssemblyBuilder.Line> lines)
        {
            operation.Removed = true;

            foreach (int lineIndex in operation.PushLines)
                lines[lineIndex].Removed = true;

            lines[operation.InstructionLine].Removed = true;
        }

        #endregion

        #region Peephole

        private static void RemoveTrivialInstructions(List<AssemblyBuilder.Line> lines)
        {
            ParseResult parsed = ParseOperations(lines);

            if (!parsed.Success)
                return;

            List<Operation> operations = parsed.Operations;
            Dictionary<string, uint> labels = ComputeLabelAddresses(lines);
            uint[] lineAddresses = ComputeLineAddresses(lines);

            foreach (Operation operation in operations)
            {
                switch (operation.Opcode)
                {
                    case "NOP":
                        RemoveOperation(operation, lines);
                        break;

                    case "COPY":
                        if (operation.Def != null &&
                            operation.Operands.Count == 1 &&
                            string.Equals(operation.Operands[0], operation.Def, StringComparison.Ordinal))
                        {
                            RemoveOperation(operation, lines);
                        }
                        break;

                    case "POP":
                        if (operation.Operands.Count == 0)
                            RemoveOperation(operation, lines);
                        break;

                    case "JUMP":
                        if (operation.Halt || operation.Uses.Count > 0 || operation.PushLines.Length > 0 ||
                            operation.JumpTarget == null)
                        {
                            break;
                        }

                        if (IsNextAddress(lines, operation.InstructionLine, operation.JumpTarget, labels, lineAddresses))
                            RemoveOperation(operation, lines);

                        break;

                    case "JUMP_IF_FALSE":
                        if (IsNextAddress(lines, operation.InstructionLine, operation.JumpTarget, labels, lineAddresses))
                            RemoveOperation(operation, lines);

                        break;
                }
            }

            lines.RemoveAll(line => line.Removed);
        }

        private static bool IsNextAddress(
            List<AssemblyBuilder.Line> lines,
            int instructionLine,
            string target,
            Dictionary<string, uint> labels,
            uint[] lineAddresses)
        {
            if (string.IsNullOrEmpty(target) || !labels.TryGetValue(target, out uint targetAddress))
                return false;

            AssemblyBuilder.Line instruction = lines[instructionLine];
            uint fallthrough = lineAddresses[instructionLine] + (uint)instruction.Size;

            return fallthrough == targetAddress;
        }

        private static uint[] ComputeLineAddresses(List<AssemblyBuilder.Line> lines)
        {
            uint[] addresses = new uint[lines.Count];
            uint address = 0;

            for (int i = 0; i < lines.Count; i++)
            {
                addresses[i] = address;

                AssemblyBuilder.Line line = lines[i];

                if (!line.Removed && line.Kind == AssemblyBuilder.LineKind.Instruction)
                    address += (uint)line.Size;
            }

            return addresses;
        }

        private static Dictionary<string, uint> ComputeLabelAddresses(List<AssemblyBuilder.Line> lines)
        {
            Dictionary<string, uint> labels = new Dictionary<string, uint>(StringComparer.Ordinal);
            uint address = 0;

            foreach (AssemblyBuilder.Line line in lines)
            {
                if (line.Removed)
                    continue;

                if (line.Kind == AssemblyBuilder.LineKind.Label)
                    labels[line.Label] = address;
                else if (line.Kind == AssemblyBuilder.LineKind.Instruction)
                    address += (uint)line.Size;
            }

            return labels;
        }

        private static void RemoveUnreachableCode(List<AssemblyBuilder.Line> lines)
        {
            bool reachable = true;

            foreach (AssemblyBuilder.Line line in lines)
            {
                if (line.Removed)
                    continue;

                if (line.Kind == AssemblyBuilder.LineKind.Label)
                {
                    // Every label is treated as an entry, so code reachable by an indirect or
                    // computed jump is never removed.
                    reachable = true;
                    continue;
                }

                if (line.Kind != AssemblyBuilder.LineKind.Instruction)
                    continue;

                if (!reachable)
                {
                    line.Removed = true;
                    continue;
                }

                if (line.Op == "JUMP" || line.Op == "JUMP_INDIRECT")
                    reachable = false;
            }

            lines.RemoveAll(line => line.Removed);
        }

        private static void ThreadJumps(List<AssemblyBuilder.Line> lines)
        {
            Dictionary<string, int> labelLine = new Dictionary<string, int>(StringComparer.Ordinal);

            for (int i = 0; i < lines.Count; i++)
            {
                AssemblyBuilder.Line line = lines[i];

                if (line.Removed)
                    continue;

                if (line.Kind == AssemblyBuilder.LineKind.Label)
                    labelLine[line.Label] = i;
            }

            string Resolve(string label)
            {
                HashSet<string> visited = new HashSet<string>(StringComparer.Ordinal);
                string current = label;

                while (current != null && visited.Add(current))
                {
                    if (!labelLine.TryGetValue(current, out int index))
                        break;

                    int next = NextInstructionLine(lines, index + 1);

                    if (next < 0 || lines[next].Op != "JUMP" || lines[next].Halt ||
                        string.IsNullOrEmpty(lines[next].JumpTarget))
                    {
                        break;
                    }

                    // A bare jump has no operand pushes. If a push immediately precedes it, the
                    // trampoline carries a value and is not interchangeable with its target.
                    int previous = PreviousInstructionLine(lines, next - 1);

                    if (previous >= 0 && lines[previous].Op == "PUSH")
                        break;

                    current = lines[next].JumpTarget;
                }

                return current;
            }

            ParseResult parsed = ParseOperations(lines);

            if (!parsed.Success)
                return;

            foreach (Operation operation in parsed.Operations)
            {
                if ((operation.Opcode != "JUMP" && operation.Opcode != "JUMP_IF_FALSE") ||
                    operation.Halt || operation.JumpTarget == null)
                {
                    continue;
                }

                string resolved = Resolve(operation.JumpTarget);

                if (resolved != null && !string.Equals(resolved, operation.JumpTarget, StringComparison.Ordinal))
                {
                    operation.JumpTarget = resolved;
                    lines[operation.InstructionLine].JumpTarget = resolved;
                }
            }
        }

        private static int NextInstructionLine(List<AssemblyBuilder.Line> lines, int start)
        {
            for (int i = start; i < lines.Count; i++)
            {
                AssemblyBuilder.Line line = lines[i];

                if (line.Removed || line.Kind == AssemblyBuilder.LineKind.Comment || line.Kind == AssemblyBuilder.LineKind.Export)
                    continue;

                if (line.Kind == AssemblyBuilder.LineKind.Label)
                    continue;

                return i;
            }

            return -1;
        }

        private static int PreviousInstructionLine(List<AssemblyBuilder.Line> lines, int start)
        {
            for (int i = start; i >= 0; i--)
            {
                AssemblyBuilder.Line line = lines[i];

                if (line.Removed || line.Kind == AssemblyBuilder.LineKind.Comment || line.Kind == AssemblyBuilder.LineKind.Export)
                    continue;

                if (line.Kind == AssemblyBuilder.LineKind.Label)
                    continue;

                return i;
            }

            return -1;
        }

        #endregion

        #region Copies

        /// <summary>
        /// Replaces chains of copies that end at a value which is never written (a constant, a field
        /// that this program only reads, a parameter or <c>this</c>).
        /// </summary>
        private static void PropagateReadOnlyCopies(AssemblyBuilder assembly)
        {
            List<AssemblyBuilder.Line> lines = assembly.Lines;
            ParseResult parsed = ParseOperations(lines);

            if (!parsed.Success)
                return;

            Dictionary<string, Slot> slots = new Dictionary<string, Slot>(StringComparer.Ordinal);

            foreach (Slot slot in assembly.MutableSlots)
                slots[slot.Name] = slot;

            List<Operation> operations = parsed.Operations;
            Dictionary<string, int> defCount = CountDefinitions(operations);
            Dictionary<string, string> copySource = new Dictionary<string, string>(StringComparer.Ordinal);
            Dictionary<string, Operation> copyOperation = new Dictionary<string, Operation>(StringComparer.Ordinal);

            foreach (Operation operation in operations)
            {
                if (operation.Removed || operation.Opcode != "COPY" || operation.Def == null || operation.Operands.Count != 1)
                    continue;

                string destination = operation.Def;

                // Only compiler generated locals and temporaries may be bypassed. Rewriting a public
                // variable, field, parameter or constant would change observable state.
                if (!slots.TryGetValue(destination, out Slot destinationSlot) || !IsCandidate(destinationSlot))
                    continue;

                string source = operation.Operands[0];

                // The copy must be the only definition of the destination.
                if (defCount.TryGetValue(destination, out int count) && count == 1)
                {
                    copySource[destination] = source;
                    copyOperation[destination] = operation;
                }
            }

            Dictionary<string, string> replacement = new Dictionary<string, string>(StringComparer.Ordinal);

            foreach (string destination in copySource.Keys)
            {
                if (replacement.ContainsKey(destination))
                    continue;

                List<string> chain = new List<string>();
                HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
                string current = destination;
                bool resolved = false;

                while (current != null && seen.Add(current))
                {
                    if (!copySource.TryGetValue(current, out string next))
                    {
                        // The chain ended at a slot that this program never assigns. Fields are
                        // excluded because another behaviour can change them through the public
                        // variable table, so copying one into a temporary is observable.
                        bool stable = slots.TryGetValue(current, out Slot sourceSlot) &&
                                      (sourceSlot.IsConstant || sourceSlot.IsParameter || sourceSlot.InitialIsThis);

                        resolved = stable && (!defCount.ContainsKey(current) || defCount[current] == 0);
                        break;
                    }

                    chain.Add(current);
                    current = next;
                }

                if (!resolved || current == null || chain.Count == 0)
                    continue;

                foreach (string slot in chain)
                    replacement[slot] = current;
            }

            if (replacement.Count == 0)
                return;

            foreach (Operation operation in operations)
            {
                if (operation.Removed)
                    continue;

                for (int i = 0; i < operation.Operands.Count; i++)
                    operation.Operands[i] = Replace(operation.Operands[i], replacement);

                for (int i = 0; i < operation.Uses.Count; i++)
                    operation.Uses[i] = Replace(operation.Uses[i], replacement);

                if (operation.Def != null)
                    operation.Def = Replace(operation.Def, replacement);

                for (int i = 0; i < operation.ByRefDefs.Count; i++)
                    operation.ByRefDefs[i] = Replace(operation.ByRefDefs[i], replacement);
            }

            foreach (KeyValuePair<string, Operation> pair in copyOperation)
            {
                if (replacement.ContainsKey(pair.Key))
                    RemoveOperation(pair.Value, lines);
            }

            // Rewrite the actual operands from the replacement table.
            for (int i = 0; i < lines.Count; i++)
            {
                AssemblyBuilder.Line line = lines[i];

                if (line.Removed || line.Kind != AssemblyBuilder.LineKind.Instruction)
                    continue;

                if ((line.Op == "PUSH" || line.Op == "JUMP_INDIRECT") &&
                    line.Operand != null &&
                    replacement.TryGetValue(line.Operand, out string mapped))
                {
                    line.Operand = mapped;
                }
            }

            lines.RemoveAll(line => line.Removed);
        }

        private static string Replace(string slot, Dictionary<string, string> replacement)
        {
            HashSet<string> visited = new HashSet<string>(StringComparer.Ordinal);

            while (slot != null && replacement.TryGetValue(slot, out string next) && visited.Add(slot))
                slot = next;

            return slot;
        }

        private static Dictionary<string, int> CountDefinitions(List<Operation> operations)
        {
            Dictionary<string, int> counts = new Dictionary<string, int>(StringComparer.Ordinal);

            foreach (Operation operation in operations)
            {
                if (operation.Removed)
                    continue;

                if (operation.Def != null)
                {
                    counts.TryGetValue(operation.Def, out int count);
                    counts[operation.Def] = count + 1;
                }

                foreach (string byRefDef in operation.ByRefDefs)
                {
                    counts.TryGetValue(byRefDef, out int count);
                    counts[byRefDef] = count + 1;
                }
            }

            return counts;
        }

        /// <summary>
        /// Drops copies whose destination is never read. Only compiler generated temporaries are
        /// removed, so field and public variable writes are never lost.
        /// </summary>
        private static void RemoveDeadCopies(AssemblyBuilder assembly)
        {
            List<AssemblyBuilder.Line> lines = assembly.Lines;
            ParseResult parsed = ParseOperations(lines);

            if (!parsed.Success)
                return;

            List<Operation> operations = parsed.Operations;
            Dictionary<string, int> useCount = CountUses(operations);
            Dictionary<string, Slot> slots = new Dictionary<string, Slot>(StringComparer.Ordinal);

            foreach (Slot slot in assembly.MutableSlots)
                slots[slot.Name] = slot;

            foreach (Operation operation in operations)
            {
                if (operation.Removed || operation.Opcode != "COPY" || operation.Def == null)
                    continue;

                // A COPY into a slot that nothing reads is a dead store. Slots that are not compiler
                // temporaries are kept because they can be observed through the inspector.
                if (useCount.TryGetValue(operation.Def, out int count) && count > 0)
                    continue;

                if (!slots.TryGetValue(operation.Def, out Slot destination) || !IsCandidate(destination))
                    continue;

                RemoveOperation(operation, lines);
            }

            lines.RemoveAll(line => line.Removed);
        }

        private static Dictionary<string, int> CountUses(List<Operation> operations)
        {
            Dictionary<string, int> counts = new Dictionary<string, int>(StringComparer.Ordinal);

            foreach (Operation operation in operations)
            {
                if (operation.Removed)
                    continue;

                foreach (string use in operation.Uses)
                {
                    counts.TryGetValue(use, out int count);
                    counts[use] = count + 1;
                }
            }

            return counts;
        }

        #endregion

        #region Slot reuse

        private static void ReuseSlots(AssemblyBuilder assembly)
        {
            List<AssemblyBuilder.Line> lines = assembly.Lines;
            ParseResult parsed = ParseOperations(lines);

            if (!parsed.Success)
                return;

            List<Operation> operations = parsed.Operations;

            if (operations.Count == 0)
                return;

            Dictionary<string, Slot> slots = new Dictionary<string, Slot>(StringComparer.Ordinal);

            foreach (Slot slot in assembly.MutableSlots)
                slots[slot.Name] = slot;

            HashSet<string> candidates = new HashSet<string>(StringComparer.Ordinal);

            foreach (Slot slot in assembly.MutableSlots)
            {
                if (IsCandidate(slot))
                    candidates.Add(slot.Name);
            }

            SlotNumbers numbers = new SlotNumbers(operations, candidates);
            SlotSet[] conflicts = BuildInterference(lines, operations, numbers);

            if (conflicts == null || numbers.Names.Count == 0)
                return;

            int[] groups = CoalesceCopies(operations, numbers, conflicts, slots);
            Dictionary<string, string> repName = ColorGroups(assembly, numbers, groups, conflicts);

            for (int i = 0; i < lines.Count; i++)
            {
                AssemblyBuilder.Line line = lines[i];

                if (line.Removed || line.Kind != AssemblyBuilder.LineKind.Instruction)
                    continue;

                if ((line.Op == "PUSH" || line.Op == "JUMP_INDIRECT") &&
                    line.Operand != null &&
                    repName.TryGetValue(line.Operand, out string mapped))
                {
                    line.Operand = mapped;
                }
            }

            // Removing coalesced copies may expose new self copies.
            ParseResult rewritten = ParseOperations(lines);

            if (!rewritten.Success)
                return;

            foreach (Operation operation in rewritten.Operations)
            {
                if (operation.Opcode == "COPY" &&
                    operation.Def != null &&
                    operation.Operands.Count == 1 &&
                    string.Equals(operation.Operands[0], operation.Def, StringComparison.Ordinal))
                {
                    RemoveOperation(operation, lines);
                }
            }

            lines.RemoveAll(line => line.Removed);

            HashSet<string> referenced = CollectReferencedSlots(lines);

            assembly.MutableSlots.RemoveAll(slot =>
                IsCandidate(slot) && !referenced.Contains(slot.Name));
        }

        private static bool IsCandidate(Slot slot)
        {
            return slot != null &&
                   slot.Reusable &&
                   !slot.Exported &&
                   slot.SyncMode == null &&
                   slot.InitialValue == null &&
                   !slot.InitialIsThis &&
                   string.IsNullOrEmpty(slot.AddressLabel);
        }

        /// <summary>
        /// For every numbered slot, the slots that hold a value at the same time. Null when there are too many.
        /// </summary>
        private static SlotSet[] BuildInterference(
            List<AssemblyBuilder.Line> lines,
            List<Operation> operations,
            SlotNumbers numbers)
        {
            List<Block> blocks = BuildBlocks(lines, operations);
            ComputeLiveness(blocks, numbers);

            // Interference is quadratic in the number of simultaneously live values. A pathological
            // program should lose the optional slot reuse, not lock up the editor.
            const long MaxEdges = 1000000;
            long ends = 0;

            SlotSet[] conflicts = new SlotSet[numbers.Names.Count];

            for (int i = 0; i < conflicts.Length; i++)
                conflicts[i] = new SlotSet();

            void AddEdge(int a, int b)
            {
                if (conflicts[a].Add(b))
                    ends++;

                if (conflicts[b].Add(a))
                    ends++;
            }

            // Connects a slot to all others in the set. The set contains the slot itself.
            void AddEdges(int slot, SlotSet others)
            {
                ends += conflicts[slot].UnionWith(others);

                if (conflicts[slot].Remove(slot))
                    ends--;
            }

            List<int> added = new List<int>();

            foreach (Block block in blocks)
            {
                SlotSet live = block.LiveOut.Clone();
                int skippedSource = -1, skippedTarget = -1;

                for (int i = block.Operations.Count - 1; i >= 0; i--)
                {
                    Operation operation = block.Operations[i];
                    int def = numbers.Of(operation.Def);

                    // A copy source and destination may share a slot: after the copy they hold the same
                    // value, and later definitions still create an edge.
                    int source = operation.Opcode == "COPY" && operation.Operands.Count == 1 && def >= 0
                        ? numbers.Of(operation.Operands[0])
                        : -1;
                    bool isFreeCopy = source >= 0 && source != def && !conflicts[source].Contains(def);

                    if (skippedSource >= 0 && live.Contains(skippedSource) && live.Contains(skippedTarget))
                        AddEdge(skippedSource, skippedTarget);

                    // Everything the operation touches is live at the same time as what is live after it.
                    added.Clear();

                    foreach (string use in operation.Uses)
                        AddLive(use);

                    AddLive(operation.Def);

                    foreach (string byRefDef in operation.ByRefDefs)
                        AddLive(byRefDef);

                    if (i == block.Operations.Count - 1)
                    {
                        foreach (int slot in live)
                            AddEdges(slot, live);
                    }
                    else
                    {
                        // The other pairs were live together at the next operation, and have their edge.
                        foreach (int slot in added)
                        {
                            AddEdges(slot, live);

                            foreach (int other in live)
                            {
                                if (other != slot && conflicts[other].Add(slot))
                                    ends++;
                            }
                        }
                    }

                    if (isFreeCopy && conflicts[source].Remove(def))
                    {
                        conflicts[def].Remove(source);
                        ends -= 2;
                    }

                    skippedSource = isFreeCopy ? source : -1;
                    skippedTarget = def;

                    if (ends / 2 > MaxEdges)
                        return null;

                    RemoveDefinitions(operation, numbers, live);

                    foreach (string use in operation.Uses)
                        AddLive(use);
                }

                void AddLive(string name)
                {
                    int number = numbers.Of(name);

                    if (number >= 0 && live.Add(number))
                        added.Add(number);
                }
            }

            return conflicts;
        }

        private static void RemoveDefinitions(Operation operation, SlotNumbers numbers, SlotSet live)
        {
            int def = numbers.Of(operation.Def);

            if (def >= 0)
                live.Remove(def);

            foreach (string byRefDef in operation.ByRefDefs)
            {
                int number = numbers.Of(byRefDef);

                if (number >= 0)
                    live.Remove(number);
            }
        }

        /// <summary>
        /// The slots that hold a value that is needed after a call that can start another event of the same
        /// program. When the program cannot be analysed, every slot is returned if it has such a call.
        /// </summary>
        public static HashSet<string> FindSlotsLiveAcrossEvents(AssemblyBuilder assembly)
        {
            HashSet<string> result = new HashSet<string>(StringComparer.Ordinal);
            List<AssemblyBuilder.Line> lines = assembly.Lines;

            if (!lines.Any(line => !line.Removed && line.Op == "EXTERN" && CanStartEvent(line.Operand)))
                return result;

            ParseResult parsed = ParseOperations(lines);

            if (!parsed.Success)
            {
                result.UnionWith(assembly.Slots.Select(slot => slot.Name));
                return result;
            }

            List<Block> blocks = BuildBlocks(lines, parsed.Operations);
            SlotNumbers numbers = new SlotNumbers(parsed.Operations);
            SlotSet liveAcrossEvents = new SlotSet();
            ComputeLiveness(blocks, numbers);

            foreach (Block block in blocks)
            {
                SlotSet live = block.LiveOut.Clone();

                for (int i = block.Operations.Count - 1; i >= 0; i--)
                {
                    Operation operation = block.Operations[i];
                    RemoveDefinitions(operation, numbers, live);

                    if (operation.Opcode == "EXTERN" && CanStartEvent(lines[operation.InstructionLine].Operand))
                        liveAcrossEvents.UnionWith(live);

                    foreach (string use in operation.Uses)
                        live.Add(numbers.Of(use));
                }
            }

            foreach (int slot in liveAcrossEvents)
                result.Add(numbers.Names[slot]);

            return result;
        }

        /// <summary>The slots whose values are still needed at each label, or null when that is not known.</summary>
        public static Dictionary<string, HashSet<string>> FindSlotsLiveAt(AssemblyBuilder assembly, IEnumerable<string> labels)
        {
            ParseResult parsed = ParseOperations(assembly.Lines);

            if (!parsed.Success)
                return null;

            List<Block> blocks = BuildBlocks(assembly.Lines, parsed.Operations, out Dictionary<string, int> labelBlock);
            SlotNumbers numbers = new SlotNumbers(parsed.Operations);
            ComputeLiveness(blocks, numbers);
            Dictionary<string, HashSet<string>> result = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);

            foreach (string label in labels)
            {
                Block block = blocks[labelBlock[label]];
                SlotSet live = block.LiveOut.Clone();

                for (int i = block.Operations.Count - 1; i >= 0; i--)
                {
                    RemoveDefinitions(block.Operations[i], numbers, live);

                    foreach (string use in block.Operations[i].Uses)
                        live.Add(numbers.Of(use));
                }

                HashSet<string> names = new HashSet<string>(StringComparer.Ordinal);

                foreach (int slot in live)
                    names.Add(numbers.Names[slot]);

                result[label] = names;
            }

            return result;
        }

        private static readonly string[] _typesWithoutEvents =
        {
            "UnityEngineVector", "UnityEngineQuaternion", "UnityEngineMathf", "UnityEngineColor", "UnityEngineDebug",
            "UnityEngineTime", "UnityEngineRandom", "UnityEngineMatrix4x4", "UnityEngineBounds", "UnityEngineRect.",
            "UnityEngineRay", "UnityEngineLayerMask", "UnityEngineInput", "UnityEngineMaterial",
        };

        /// <summary>
        /// Which externs run events is not documented, so everything counts except getters and types that
        /// only compute.
        /// </summary>
        private static bool CanStartEvent(string signature)
        {
            int separator = signature.IndexOf(".__", StringComparison.Ordinal);

            if (separator < 0)
                return true;

            string type = signature.Substring(0, separator);
            string member = signature.Substring(separator + 3);

            return !type.StartsWith("System", StringComparison.Ordinal) &&
                   !type.EndsWith("Array", StringComparison.Ordinal) &&
                   !member.StartsWith("get_", StringComparison.Ordinal) &&
                   !member.StartsWith("Get", StringComparison.Ordinal) &&
                   !member.StartsWith("op_", StringComparison.Ordinal) &&
                   !_typesWithoutEvents.Any(name => (type + ".").StartsWith(name, StringComparison.Ordinal));
        }

        private static List<Block> BuildBlocks(List<AssemblyBuilder.Line> lines, List<Operation> operations) =>
            BuildBlocks(lines, operations, out _);

        private static List<Block> BuildBlocks(List<AssemblyBuilder.Line> lines, List<Operation> operations,
            out Dictionary<string, int> blockOfLabel)
        {
            List<Block> blocks = new List<Block>();
            Dictionary<int, Operation> byLine = new Dictionary<int, Operation>();
            Dictionary<string, int> labelBlock = blockOfLabel = new Dictionary<string, int>(StringComparer.Ordinal);

            foreach (Operation operation in operations)
                byLine[operation.InstructionLine] = operation;

            Block current = null;
            bool forceNew = true;

            for (int i = 0; i < lines.Count; i++)
            {
                AssemblyBuilder.Line line = lines[i];

                if (line.Removed)
                    continue;

                if (line.Kind == AssemblyBuilder.LineKind.Label)
                {
                    if (current == null || current.Operations.Count > 0)
                    {
                        current = new Block { Index = blocks.Count };
                        blocks.Add(current);
                    }

                    labelBlock[line.Label] = current.Index;
                    forceNew = false;
                    continue;
                }

                if (line.Kind != AssemblyBuilder.LineKind.Instruction)
                    continue;

                if (current == null || (forceNew && current.Operations.Count > 0))
                {
                    current = new Block { Index = blocks.Count };
                    blocks.Add(current);
                }

                forceNew = false;

                if (byLine.TryGetValue(i, out Operation operation))
                    current.Operations.Add(operation);

                if (line.Op == "JUMP" || line.Op == "JUMP_IF_FALSE" || line.Op == "JUMP_INDIRECT")
                    forceNew = true;
            }

            foreach (Block block in blocks)
            {
                if (block.Operations.Count == 0)
                {
                    // A label without instructions falls through to the next block.
                    if (block.Index + 1 < blocks.Count)
                        block.Successors.Add(block.Index + 1);

                    continue;
                }

                Operation last = block.Operations[block.Operations.Count - 1];

                if (last.Opcode == "JUMP")
                {
                    if (!last.Halt && last.JumpTarget != null && labelBlock.TryGetValue(last.JumpTarget, out int target))
                        block.Successors.Add(target);
                }
                else if (last.Opcode == "JUMP_IF_FALSE")
                {
                    if (last.JumpTarget != null && labelBlock.TryGetValue(last.JumpTarget, out int target) && !block.Successors.Contains(target))
                        block.Successors.Add(target);

                    if (block.Index + 1 < blocks.Count && !block.Successors.Contains(block.Index + 1))
                        block.Successors.Add(block.Index + 1);
                }
                else if (last.Opcode == "JUMP_INDIRECT")
                {
                    // A callable block returns to one of its call sites. Without that list every heap
                    // value has to be treated as live across the jump.
                    if (last.IndirectTargets == null)
                        block.DynamicExit = true;
                    else
                        block.Successors.AddRange(last.IndirectTargets.Where(labelBlock.ContainsKey)
                            .Select(label => labelBlock[label]).Distinct());
                }
                else if (block.Index + 1 < blocks.Count)
                {
                    block.Successors.Add(block.Index + 1);
                }
            }

            return blocks;
        }

        private static void ComputeLiveness(List<Block> blocks, SlotNumbers numbers)
        {
            SlotSet[] uses = new SlotSet[blocks.Count];
            SlotSet[] definitions = new SlotSet[blocks.Count];
            List<int>[] predecessors = new List<int>[blocks.Count];

            for (int i = 0; i < blocks.Count; i++)
            {
                uses[i] = new SlotSet();
                definitions[i] = new SlotSet();
                predecessors[i] = new List<int>();
            }

            foreach (Block block in blocks)
            {
                foreach (int successor in block.Successors)
                    predecessors[successor].Add(block.Index);

                foreach (Operation operation in block.Operations)
                {
                    foreach (string use in operation.Uses)
                    {
                        int number = numbers.Of(use);

                        if (number >= 0 && !definitions[block.Index].Contains(number))
                            uses[block.Index].Add(number);
                    }

                    Define(operation.Def);

                    foreach (string byRefDef in operation.ByRefDefs)
                        Define(byRefDef);
                }

                void Define(string name)
                {
                    int number = numbers.Of(name);

                    if (number >= 0)
                        definitions[block.Index].Add(number);
                }

                if (block.DynamicExit)
                {
                    for (int number = 0; number < numbers.Names.Count; number++)
                        block.LiveOut.Add(number);
                }
            }

            // Values flow backwards, so the last block goes first. A block is looked at again when more
            // is live at the start of one that follows it.
            Stack<int> pending = new Stack<int>(Enumerable.Range(0, blocks.Count));
            bool[] isPending = Enumerable.Repeat(true, blocks.Count).ToArray();

            while (pending.Count > 0)
            {
                Block block = blocks[pending.Pop()];
                isPending[block.Index] = false;

                foreach (int successor in block.Successors)
                    block.LiveOut.UnionWith(blocks[successor].LiveIn);

                int added = block.LiveIn.UnionWith(uses[block.Index]) +
                            block.LiveIn.UnionWith(block.LiveOut, definitions[block.Index]);

                if (added == 0)
                    continue;

                foreach (int predecessor in predecessors[block.Index])
                {
                    if (!isPending[predecessor])
                    {
                        isPending[predecessor] = true;
                        pending.Push(predecessor);
                    }
                }
            }
        }

        /// <summary>
        /// Lets the source and destination of a copy share a slot where nothing speaks against it. Returns the group
        /// of every slot. Only the conflicts of groups are valid afterwards.
        /// </summary>
        private static int[] CoalesceCopies(
            List<Operation> operations,
            SlotNumbers numbers,
            SlotSet[] conflicts,
            Dictionary<string, Slot> slots)
        {
            int[] parent = Enumerable.Range(0, numbers.Names.Count).ToArray();

            foreach (Operation operation in operations)
            {
                if (operation.Opcode != "COPY" || operation.Def == null || operation.Operands.Count != 1)
                    continue;

                int source = numbers.Of(operation.Operands[0]);
                int destination = numbers.Of(operation.Def);

                if (source < 0 || destination < 0 ||
                    !string.Equals(slots[numbers.Names[source]].UdonType, slots[numbers.Names[destination]].UdonType, StringComparison.Ordinal))
                {
                    continue;
                }

                int a = FindGroup(source, parent);
                int b = FindGroup(destination, parent);

                if (a == b || conflicts[a].Contains(b))
                    continue;

                if (string.CompareOrdinal(numbers.Names[a], numbers.Names[b]) > 0)
                {
                    int swap = a;
                    a = b;
                    b = swap;
                }

                parent[b] = a;

                foreach (int other in conflicts[b])
                {
                    conflicts[other].Remove(b);
                    conflicts[other].Add(a);
                }

                conflicts[a].UnionWith(conflicts[b]);
                conflicts[b] = null;
            }

            for (int i = 0; i < parent.Length; i++)
                parent[i] = FindGroup(i, parent);

            return parent;
        }

        private static int FindGroup(int slot, int[] parent)
        {
            while (parent[slot] != slot)
            {
                parent[slot] = parent[parent[slot]];
                slot = parent[slot];
            }

            return slot;
        }

        /// <summary>Returns the slot that every slot is replaced with.</summary>
        private static Dictionary<string, string> ColorGroups(
            AssemblyBuilder assembly,
            SlotNumbers numbers,
            int[] groups,
            SlotSet[] conflicts)
        {
            // A group is stored in the first of its slots.
            Slot[] firstMembers = new Slot[groups.Length];

            foreach (Slot slot in assembly.MutableSlots)
            {
                int number = numbers.Of(slot.Name);

                if (number >= 0 && firstMembers[groups[number]] == null)
                    firstMembers[groups[number]] = slot;
            }

            List<int> ordered = Enumerable.Range(0, groups.Length)
                .Where(slot => groups[slot] == slot)
                .OrderByDescending(root => conflicts[root].Count)
                .ThenBy(root => numbers.Names[root], StringComparer.Ordinal)
                .ToList();

            Slot[] colors = new Slot[groups.Length];
            Dictionary<string, List<Slot>> byType = new Dictionary<string, List<Slot>>(StringComparer.Ordinal);
            HashSet<Slot> taken = new HashSet<Slot>();

            foreach (int root in ordered)
            {
                string type = firstMembers[root].UdonType;
                taken.Clear();

                foreach (int neighbor in conflicts[root])
                {
                    if (colors[neighbor] != null)
                        taken.Add(colors[neighbor]);
                }

                if (!byType.TryGetValue(type, out List<Slot> existing))
                {
                    existing = new List<Slot>();
                    byType[type] = existing;
                }

                Slot chosen = existing.Find(slot => !taken.Contains(slot));

                if (chosen == null)
                {
                    chosen = firstMembers[root];
                    existing.Add(chosen);
                }

                colors[root] = chosen;
            }

            Dictionary<string, string> replacements = new Dictionary<string, string>(StringComparer.Ordinal);

            for (int i = 0; i < groups.Length; i++)
                replacements.Add(numbers.Names[i], colors[groups[i]].Name);

            return replacements;
        }

        #endregion

        #region Dead slots

        private static HashSet<string> CollectReferencedSlots(List<AssemblyBuilder.Line> lines)
        {
            HashSet<string> referenced = new HashSet<string>(StringComparer.Ordinal);

            foreach (AssemblyBuilder.Line line in lines)
            {
                if (line.Removed || line.Kind != AssemblyBuilder.LineKind.Instruction)
                    continue;

                if ((line.Op == "PUSH" || line.Op == "JUMP_INDIRECT") && line.Operand != null)
                    referenced.Add(line.Operand);
            }

            return referenced;
        }

        private static void RemoveUnusedSlots(AssemblyBuilder assembly)
        {
            HashSet<string> referenced = CollectReferencedSlots(assembly.Lines);

            assembly.MutableSlots.RemoveAll(slot =>
                slot.Reusable &&
                !slot.Exported &&
                slot.SyncMode == null &&
                !referenced.Contains(slot.Name) &&
                string.IsNullOrEmpty(slot.AddressLabel) &&
                slot.InitialValue == null &&
                !slot.InitialIsThis);
        }

        #endregion
    }
}
