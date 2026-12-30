using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using Polypiler.Core.MachineSemantics.Mos6502;
using Polypiler.Core.MachineSemantics.Ports;

namespace Polypiler.Core.Backends.Mos6502.Assembly;

/// <summary>
/// The ca65 text of a 6502 program (#1019), in the size decisions of <see cref="BranchRelaxation"/>: the file starts
/// with <c>.setcpu "6502"</c>; an absolute operand of an instruction that also has a zero-page form carries <c>a:</c>
/// and a label operand in zero-page form <c>z:</c>, so that ca65 sizes every instruction as the assembler did; a long
/// branch is written as the inverse branch to <c>*+5</c> and a <c>JMP</c>.
/// </summary>
public static class AsmTextWriter {

  /// <summary>The lines of a program.</summary>
  /// <param name="items">The items.</param>
  /// <returns>The lines, which <see cref="Mos6502Assembler.Write"/> writes.</returns>
  /// <exception cref="ArgumentNullException"><paramref name="items"/> or one of them is null.</exception>
  public static IReadOnlyList<AssemblyLine> ToLines(IReadOnlyList<AsmItem> items) {
    var plan = BranchRelaxation.Relax(items, new DiagnosticBag());
    var lines = new List<AssemblyLine> { Line(".setcpu", "\"6502\"") };
    for (var index = 0; index < items.Count; ++index) {
      switch (items[index]) {
        case Segment segment:
          lines.Add(Line(".segment", $"\"{segment.Name}\""));
          break;
        case Origin origin:
          lines.Add(Line(".org", Hex(origin.Address, 4)));
          break;
        case LabelDef label:
          lines.Add(new(label.Name, null, [], null));
          break;
        case Bytes data:
          for (var start = 0; start < data.Data.Length; start += 16)
            lines.Add(new(null, ".byte", [.. data.Data.Span[start..Math.Min(data.Data.Length, start + 16)].ToArray().Select(value => Hex(value, 2))], null));
          break;
        case Words words:
          lines.Add(new(null, ".word", [.. words.Values.Select(value => value.Text(4))], null));
          break;
        case Reserve reserve:
          lines.Add(Line(".res", Math.Max(0, reserve.Count).ToString(CultureInfo.InvariantCulture)));
          break;
        case Instruction { Mode: AddressingMode.Relative } branch when plan.IsLong(index):
          lines.Add(Line(BranchRelaxation.Inverse(branch.Mnemonic).ToString(), "*+5"));
          lines.Add(Line(nameof(Mnemonic.JMP), branch.Operand.Text(4)));
          break;
        case Instruction instruction:
          var operand = Operand(instruction, plan.ModeOf(index) ?? instruction.Mode);
          lines.Add(operand.Length == 0 ? new(null, instruction.Mnemonic.ToString(), [], null) : Line(instruction.Mnemonic.ToString(), operand));
          break;
      }
    }

    return lines;
  }

  /// <summary>One line as ca65 text: <c>label:</c> at column 1, a mnemonic or directive indented by 8 blanks and padded to 7 columns and a blank, operands separated by <c>,</c>.</summary>
  /// <param name="line">The line.</param>
  /// <returns>The text without the line end.</returns>
  /// <exception cref="ArgumentNullException"><paramref name="line"/> is null.</exception>
  public static string Render(AssemblyLine line) {
    ArgumentNullException.ThrowIfNull(line);
    var label = line.Label is null ? "" : line.Label + ":";
    var code = line.Mnemonic is null ? "" : (line.Operands.IsEmpty ? line.Mnemonic : $"{line.Mnemonic,-7} {string.Join(',', line.Operands)}");
    var text = code.Length == 0 ? label : $"{label.PadRight(8)}{(label.Length >= 8 ? " " : "")}{code}";
    return line.Comment is null ? text : (text.Length == 0 ? "; " + line.Comment : $"{text} ; {line.Comment}");
  }

  private static AssemblyLine Line(string mnemonic, string operand) => new(null, mnemonic, [operand], null);

  private static string Hex(int value, int digits) => "$" + value.ToString(digits == 2 ? "X2" : "X4", CultureInfo.InvariantCulture);

  /// <summary>The operand text of an instruction in the mode it is encoded in.</summary>
  private static string Operand(Instruction instruction, AddressingMode mode) {
    var operand = instruction.Operand;
    var zeroPage = (operand.Label is not null && operand.Part == OperandPart.Whole ? "z:" : "") + operand.Text(2);
    var absolute = (HasZeroPageForm(instruction.Mnemonic, mode) ? "a:" : "") + operand.Text(4);
    return mode switch {
      AddressingMode.Implied => "",
      AddressingMode.Accumulator => "A",
      AddressingMode.Immediate => "#" + operand.Text(2),
      AddressingMode.ZeroPage => zeroPage,
      AddressingMode.ZeroPageX => zeroPage + ",X",
      AddressingMode.ZeroPageY => zeroPage + ",Y",
      AddressingMode.Absolute => absolute,
      AddressingMode.AbsoluteX => absolute + ",X",
      AddressingMode.AbsoluteY => absolute + ",Y",
      AddressingMode.Indirect => $"({operand.Text(4)})",
      AddressingMode.IndexedIndirectX => $"({operand.Text(2)},X)",
      AddressingMode.IndirectIndexedY => $"({operand.Text(2)}),Y",
      _ => operand.Text(4)
    };
  }

  private static bool HasZeroPageForm(Mnemonic mnemonic, AddressingMode mode) => mode switch {
    AddressingMode.Absolute => OpcodeTable.Find(mnemonic, AddressingMode.ZeroPage) is not null,
    AddressingMode.AbsoluteX => OpcodeTable.Find(mnemonic, AddressingMode.ZeroPageX) is not null,
    AddressingMode.AbsoluteY => OpcodeTable.Find(mnemonic, AddressingMode.ZeroPageY) is not null,
    _ => false
  };

}
