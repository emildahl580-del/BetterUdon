using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace BetterUdon.Tests
{
    internal sealed class UdonException : Exception
    {
        public UdonException(string message) : base(message) { }
    }

    /// <summary>A program read back from the assembly text that would be handed to VRChat's assembler.</summary>
    internal sealed class UdonProgram
    {
        public sealed class Symbol { public string Name, TypeName; public Type Type; public bool IsThis; }
        public struct Instruction { public string Op, Operand; public uint Target; public int Heap; public Extern Extern; }

        public readonly List<Symbol> Symbols = new List<Symbol>();
        public readonly Dictionary<string, int> Addresses = new Dictionary<string, int>();
        public readonly HashSet<string> ExportedVariables = new HashSet<string>();
        public readonly Dictionary<string, string> SyncModes = new Dictionary<string, string>();
        public readonly Dictionary<string, uint> EntryPoints = new Dictionary<string, uint>();
        public readonly List<Instruction> Code = new List<Instruction>();
        public readonly Dictionary<uint, int> IndexOfAddress = new Dictionary<uint, int>();

        public const uint HaltAddress = 0xFFFFFFFC;

        public UdonProgram(string assembly, uint heapSize)
        {
            string section = null;
            uint address = 0;
            HashSet<string> exportedCode = new HashSet<string>();
            HashSet<string> externs = new HashSet<string>();

            foreach (string line in assembly.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0 && l[0] != '#'))
            {
                if (line == ".data_start" || line == ".code_start") { section = line; continue; }
                if (line == ".data_end" || line == ".code_end") { section = null; continue; }

                if (line.StartsWith(".export "))
                {
                    if (!(section == ".data_start" ? ExportedVariables : exportedCode).Add(line.Substring(8)))
                        throw new UdonException("exported twice: " + line);
                }
                else if (line.StartsWith(".sync "))
                {
                    string[] parts = line.Substring(6).Split(new[] { ", " }, StringSplitOptions.None);
                    SyncModes.Add(parts[0], parts[1]);
                }
                else if (section == ".data_start")
                {
                    ReadSymbol(line);
                }
                else if (section == ".code_start" && line.EndsWith(":"))
                {
                    string label = line.TrimEnd(':');
                    if (exportedCode.Contains(label))
                        EntryPoints.Add(label, address);
                }
                else if (section == ".code_start")
                {
                    IndexOfAddress.Add(address, Code.Count);
                    Code.Add(ReadInstruction(line, externs, ref address));
                }
                else
                {
                    throw new UdonException("cannot assemble '" + line + "'");
                }
            }

            foreach (string name in ExportedVariables.Concat(SyncModes.Keys).Where(n => !Addresses.ContainsKey(n)))
                throw new UdonException("exported or synced variable is not declared: " + name);

            if (exportedCode.Count != EntryPoints.Count)
                throw new UdonException("an exported entry point has no label");

            if (Symbols.Count + externs.Count > heapSize)
                throw new UdonException($"heap overflow: {Symbols.Count + externs.Count} values in a heap of {heapSize}");
        }

        private void ReadSymbol(string line)
        {
            // name: %Type, null|this
            int colon = line.IndexOf(": %", StringComparison.Ordinal), comma = line.LastIndexOf(", ", StringComparison.Ordinal);
            Symbol symbol = new Symbol
            {
                Name = line.Substring(0, colon),
                TypeName = line.Substring(colon + 3, comma - colon - 3),
                IsThis = line.Substring(comma + 2) == "this",
            };

            if (!ExternRegistry.TryGetType(symbol.TypeName, out symbol.Type))
                throw new UdonException($"unknown Udon type '{symbol.TypeName}' for '{symbol.Name}' (or missing from the stand-in ExternRegistry)");

            if (!Addresses.TryAdd(symbol.Name, Symbols.Count))
                throw new UdonException("declared twice: " + symbol.Name);

            Symbols.Add(symbol);
        }

        private Instruction ReadInstruction(string line, HashSet<string> externs, ref uint address)
        {
            string[] parts = line.Split(new[] { ", " }, 2, StringSplitOptions.None);
            Instruction result = new Instruction { Op = parts[0], Operand = parts.Length > 1 ? parts[1].Trim('"') : null };

            switch (result.Op)
            {
                case "NOP":
                case "POP":
                case "COPY":
                    address += 4;
                    return result;

                case "PUSH":
                case "JUMP_INDIRECT":
                    if (!Addresses.TryGetValue(result.Operand, out result.Heap))
                        throw new UdonException("undeclared variable in '" + line + "'");
                    break;

                case "JUMP":
                case "JUMP_IF_FALSE":
                    result.Target = uint.Parse(result.Operand.Substring(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                    break;

                case "EXTERN":
                    externs.Add(result.Operand);
                    if (!ExternRegistry.TryGet(result.Operand, out result.Extern))
                        throw new UdonException("unknown extern " + result.Operand);
                    break;

                default:
                    throw new UdonException("unknown instruction '" + line + "'");
            }

            address += 8;
            return result;
        }
    }
}
