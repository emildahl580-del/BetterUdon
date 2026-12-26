using System;
using System.Collections.Generic;
using System.Linq;

namespace BetterUdon.Editor
{
    /// <summary>
    /// Rewrites that need to know which values are still read later. They remove instructions that run, where the
    /// other passes mostly remove slots.
    /// </summary>
    internal static partial class UdonAssemblyOptimizer
    {
        /// <summary>One rewrite can make another possible. Later rounds find little, and cost compile time.</summary>
        private const int MaxDataFlowRounds = 3;

        /// <summary>
        /// Reads the source of a copy instead of the copy, writes a result directly to where it is copied to, and
        /// drops copies that nothing reads before the next write.
        /// </summary>
        private static void ShortenDataFlow(AssemblyBuilder assembly)
        {
            Dictionary<string, Slot> slots = assembly.MutableSlots.ToDictionary(slot => slot.Name, StringComparer.Ordinal);

            for (int round = 0; round < MaxDataFlowRounds; round++)
            {
                ParseResult parsed = ParseOperations(assembly.Lines);

                if (!parsed.Success)
                    return;

                List<Block> blocks = BuildBlocks(assembly.Lines, parsed.Operations);

                foreach (Block block in blocks)
                    ReadCopySources(block, assembly.Lines, slots);

                SlotNumbers numbers = new SlotNumbers(parsed.Operations);
                ComputeLiveness(blocks, numbers);
                bool changed = false;

                foreach (Block block in blocks)
                    changed |= RemoveCopies(block, assembly.Lines, slots, numbers);

                if (!changed)
                    return;

                assembly.Lines.RemoveAll(line => line.Removed);
            }
        }

        /// <summary>Within a block, replaces reads of a copy by reads of its source while both hold the same value.</summary>
        private static void ReadCopySources(Block block, List<AssemblyBuilder.Line> lines, Dictionary<string, Slot> slots)
        {
            Dictionary<string, string> sources = new Dictionary<string, string>(StringComparer.Ordinal);

            foreach (Operation operation in block.Operations)
            {
                // The operand of an indirect jump is not pushed, and is always the return address of its block.
                for (int i = 0; sources.Count > 0 && i < operation.Operands.Count && i < operation.PushLines.Length; i++)
                {
                    string operand = operation.Operands[i];

                    // The call writes to a ref operand, which has to stay the variable itself.
                    if (operation.ByRefDefs.Contains(operand) || !sources.TryGetValue(operand, out string source))
                        continue;

                    operation.Operands[i] = source;
                    operation.Uses[i] = source;
                    lines[operation.PushLines[i]].Operand = source;
                }

                Forget(operation.Def);

                foreach (string written in operation.ByRefDefs)
                    Forget(written);

                // Another event can change fields. What only the compiler knows is saved while such an event runs.
                if (operation.Opcode == "EXTERN" && CanStartEvent(lines[operation.InstructionLine].Operand))
                {
                    foreach (string copy in sources.Where(pair => !IsPrivate(slots[pair.Value])).Select(pair => pair.Key).ToList())
                        sources.Remove(copy);
                }

                if (operation.Opcode == "COPY" && operation.Def != operation.Operands[0] &&
                    slots.TryGetValue(operation.Def, out Slot target) && IsCandidate(target) &&
                    slots.TryGetValue(operation.Operands[0], out Slot original) && HaveSameType(original, target))
                {
                    sources[operation.Def] = operation.Operands[0];
                }
            }

            void Forget(string written)
            {
                if (written == null || sources.Count == 0)
                    return;

                sources.Remove(written);

                foreach (string copy in sources.Where(pair => pair.Value == written).Select(pair => pair.Key).ToList())
                    sources.Remove(copy);
            }
        }

        private static bool RemoveCopies(Block block, List<AssemblyBuilder.Line> lines, Dictionary<string, Slot> slots, SlotNumbers numbers)
        {
            SlotSet live = block.LiveOut.Clone();
            bool changed = false;

            for (int i = block.Operations.Count - 1; i >= 0; i--)
            {
                Operation operation = block.Operations[i];

                if (operation.Opcode == "COPY" && slots.TryGetValue(operation.Def, out Slot target))
                {
                    if (operation.Operands[0] == operation.Def || (IsCandidate(target) && !live.Contains(numbers.Of(operation.Def))))
                    {
                        // What stays on the stack below the copy is still read later.
                        RemoveOperation(operation, lines);
                        changed = true;
                        continue;
                    }

                    if (i > 0 && WriteDirectly(block.Operations[i - 1], operation, target, lines, slots, live, numbers))
                        changed = true;
                }

                if (operation.Removed)
                    continue;

                RemoveDefinitions(operation, numbers, live);

                foreach (string use in operation.Uses)
                    live.Add(numbers.Of(use));
            }

            return changed;
        }

        /// <summary>Turns <c>temporary = call(); target = temporary;</c> into <c>target = call();</c>.</summary>
        private static bool WriteDirectly(
            Operation call,
            Operation copy,
            Slot target,
            List<AssemblyBuilder.Line> lines,
            Dictionary<string, Slot> slots,
            SlotSet liveAfterCopy,
            SlotNumbers numbers)
        {
            string temporary = copy.Operands[0];

            if (call.Opcode != "EXTERN" || call.Def != temporary || call.ByRefDefs.Count > 0 ||
                !slots.TryGetValue(temporary, out Slot source) || !IsCandidate(source) || !HaveSameType(source, target) ||
                liveAfterCopy.Contains(numbers.Of(temporary)) || copy.Uses.Count > 1 || call.Uses.Count > call.Operands.Count)
            {
                return false;
            }

            string signature = lines[call.InstructionLine].Operand;

            // A variable that is visible outside the program keeps a value of exactly its type, and an event that
            // the call starts may read it.
            if (!IsCandidate(target) && (!signature.EndsWith("__" + target.UdonType, StringComparison.Ordinal) || CanStartEvent(signature)))
                return false;

            call.Def = target.Name;
            lines[call.PushLines[call.PushLines.Length - 1]].Operand = target.Name;
            RemoveOperation(copy, lines);
            return true;
        }

        /// <summary>True when only this program's own instructions can change the slot.</summary>
        private static bool IsPrivate(Slot slot) => slot.IsConstant || slot.InitialIsThis || IsCandidate(slot);

        private static bool HaveSameType(Slot a, Slot b) => string.Equals(a.UdonType, b.UdonType, StringComparison.Ordinal);

        /// <summary>
        /// The slots whose value is still read after each of the given lines, in the program without the ignored
        /// lines. Null when the program cannot be analysed.
        /// </summary>
        public static Dictionary<AssemblyBuilder.Line, HashSet<string>> FindLiveSlotsAfter(
            AssemblyBuilder assembly, HashSet<AssemblyBuilder.Line> points, HashSet<AssemblyBuilder.Line> ignored)
        {
            Dictionary<AssemblyBuilder.Line, HashSet<string>> result = new Dictionary<AssemblyBuilder.Line, HashSet<string>>();
            List<AssemblyBuilder.Line> lines = assembly.Lines.Where(line => !ignored.Contains(line)).ToList();
            ParseResult parsed = ParseOperations(lines);

            if (!parsed.Success)
                return null;

            // What is read after a line is what is read from the next operation on.
            Dictionary<Operation, List<AssemblyBuilder.Line>> pointsBefore = new Dictionary<Operation, List<AssemblyBuilder.Line>>();
            int next = 0, position = 0;

            foreach (AssemblyBuilder.Line line in assembly.Lines)
            {
                if (!ignored.Contains(line))
                    position++;

                if (!points.Contains(line))
                    continue;

                while (next < parsed.Operations.Count && parsed.Operations[next].InstructionLine < position)
                    next++;

                if (next == parsed.Operations.Count)
                    continue;

                if (!pointsBefore.TryGetValue(parsed.Operations[next], out List<AssemblyBuilder.Line> found))
                    pointsBefore.Add(parsed.Operations[next], found = new List<AssemblyBuilder.Line>());

                found.Add(line);
            }

            List<Block> blocks = BuildBlocks(lines, parsed.Operations);
            SlotNumbers numbers = new SlotNumbers(parsed.Operations);
            ComputeLiveness(blocks, numbers);

            foreach (Block block in blocks)
            {
                SlotSet live = block.LiveOut.Clone();

                for (int i = block.Operations.Count - 1; i >= 0; i--)
                {
                    RemoveDefinitions(block.Operations[i], numbers, live);

                    foreach (string use in block.Operations[i].Uses)
                        live.Add(numbers.Of(use));

                    if (!pointsBefore.TryGetValue(block.Operations[i], out List<AssemblyBuilder.Line> found))
                        continue;

                    HashSet<string> names = new HashSet<string>(StringComparer.Ordinal);

                    foreach (int slot in live)
                        names.Add(numbers.Names[slot]);

                    found.ForEach(point => result[point] = names);
                }
            }

            return result;
        }

        /// <summary>
        /// Skips a second test of the same condition, and jumps on the opposite of a comparison where that saves the
        /// jump over another jump.
        /// </summary>
        private static void ShortenBranches(AssemblyBuilder assembly)
        {
            List<AssemblyBuilder.Line> lines = assembly.Lines;
            ParseResult parsed = ParseOperations(lines);

            if (!parsed.Success)
                return;

            Dictionary<string, Slot> slots = assembly.MutableSlots.ToDictionary(slot => slot.Name, StringComparer.Ordinal);
            List<Block> blocks = BuildBlocks(lines, parsed.Operations);
            Dictionary<string, Block> blockOfLabel = FindLabels(lines, blocks);

            foreach (Block block in blocks)
            {
                Operation test = block.Operations.LastOrDefault();

                if (test == null || test.Opcode != "JUMP_IF_FALSE")
                    continue;

                HashSet<string> visited = new HashSet<string>(StringComparer.Ordinal);

                // The condition is false at the target, so a test of it there always jumps.
                while (visited.Add(test.JumpTarget) && blockOfLabel.TryGetValue(test.JumpTarget, out Block next) &&
                       next.Operations.Count == 1 && next.Operations[0].Opcode == "JUMP_IF_FALSE" &&
                       next.Operations[0].Operands[0] == test.Operands[0])
                {
                    test.JumpTarget = lines[test.InstructionLine].JumpTarget = next.Operations[0].JumpTarget;
                }
            }

            SlotNumbers numbers = new SlotNumbers(parsed.Operations);
            blocks = BuildBlocks(lines, parsed.Operations);
            ComputeLiveness(blocks, numbers);

            for (int i = 0; i + 1 < blocks.Count; i++)
            {
                List<Operation> operations = blocks[i].Operations;
                Operation test = operations.LastOrDefault();

                // if (!condition) goto end; goto other; end:
                if (operations.Count < 2 || test.Opcode != "JUMP_IF_FALSE" || blocks[i + 1].Operations.Count != 1)
                    continue;

                Operation comparison = operations[operations.Count - 2];
                Operation jump = blocks[i + 1].Operations[0];

                if (jump.Opcode != "JUMP" || jump.Halt || jump.JumpTarget == null || comparison.Opcode != "EXTERN" ||
                    comparison.Def != test.Operands[0] || !IsCandidate(slots[comparison.Def]) ||
                    blocks[i].LiveOut.Contains(numbers.Of(comparison.Def)) ||
                    !IsNextLabel(lines, jump.InstructionLine, test.JumpTarget) ||
                    HasLabelBetween(lines, test.InstructionLine, jump.InstructionLine) ||
                    !TryNegate(lines[comparison.InstructionLine].Operand, out string opposite))
                {
                    continue;
                }

                lines[comparison.InstructionLine].Operand = opposite;
                test.JumpTarget = lines[test.InstructionLine].JumpTarget = jump.JumpTarget;
                RemoveOperation(jump, lines);
            }

            lines.RemoveAll(line => line.Removed);
        }

        private static Dictionary<string, Block> FindLabels(List<AssemblyBuilder.Line> lines, List<Block> blocks)
        {
            Dictionary<string, Block> result = new Dictionary<string, Block>(StringComparer.Ordinal);
            List<string> open = new List<string>();
            Dictionary<int, Block> firstLines = blocks.Where(block => block.Operations.Count > 0).ToDictionary(
                block => block.Operations[0].InstructionLine);

            for (int i = 0; i < lines.Count; i++)
            {
                if (lines[i].Kind == AssemblyBuilder.LineKind.Label)
                {
                    open.Add(lines[i].Label);
                }
                else if (firstLines.TryGetValue(i, out Block block))
                {
                    open.ForEach(label => result[label] = block);
                    open.Clear();
                }
            }

            return result;
        }

        private static bool IsNextLabel(List<AssemblyBuilder.Line> lines, int instruction, string label)
        {
            for (int i = instruction + 1; i < lines.Count && lines[i].Kind != AssemblyBuilder.LineKind.Instruction; i++)
            {
                if (lines[i].Kind == AssemblyBuilder.LineKind.Label && lines[i].Label == label)
                    return true;
            }

            return false;
        }

        private static bool HasLabelBetween(List<AssemblyBuilder.Line> lines, int start, int end) =>
            lines.Skip(start + 1).Take(end - start - 1).Any(line => line.Kind == AssemblyBuilder.LineKind.Label);

        private static readonly string[,] _opposites =
        {
            { "op_Equality", "op_Inequality" }, { "op_LessThan", "op_GreaterThanOrEqual" }, { "op_GreaterThan", "op_LessThanOrEqual" },
        };

        /// <summary>
        /// Finds the function that returns the opposite. Only for whole numbers: with NaN, both <c>a &lt; b</c> and
        /// <c>a &gt;= b</c> are false.
        /// </summary>
        private static bool TryNegate(string signature, out string opposite)
        {
            opposite = null;

            if (!signature.StartsWith("SystemInt32.__op_", StringComparison.Ordinal))
                return false;

            for (int i = 0; i < _opposites.GetLength(0) && opposite == null; i++)
            {
                string a = "__" + _opposites[i, 0] + "__", b = "__" + _opposites[i, 1] + "__";

                if (signature.Contains(a))
                    opposite = signature.Replace(a, b);
                else if (signature.Contains(b))
                    opposite = signature.Replace(b, a);
            }

            return opposite != null && UdonRegistry.Instance.TryGetArity(opposite, out _);
        }
    }
}
