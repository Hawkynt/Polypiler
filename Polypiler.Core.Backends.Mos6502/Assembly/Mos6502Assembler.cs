using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;
using Polypiler.Core.MachineSemantics.Mos6502;
using Polypiler.Core.MachineSemantics.Ports;

namespace Polypiler.Core.Backends.Mos6502.Assembly;

/// <summary>
/// The 6502 assembler of the backend (#1019): assembly items to bytes per segment, label addresses and the fixups
/// left to the linker (<see cref="Assemble"/>), and the same program as ca65 text (<see cref="Write"/> of the lines of
/// <see cref="AsmTextWriter.ToLines"/>), which ca65 and ld65 assemble to the same bytes. Opcodes come from
/// <c>spec/binary/mos6502/instructions.yaml</c> through <see cref="OpcodeTable"/>; sizing and branch relaxation are
/// <see cref="BranchRelaxation"/>. The encoder substitutes no instruction except the long form of a branch.
/// </summary>
/// <remarks>
/// Label resolution, fixups and the encoding loop convert <c>Mos6502Assembler</c> of Hawkynt's PB-Compiler
/// (commit <c>0d73acbea185a2597357d53f7ce9acb44758ba76</c>, LGPL-3.0-or-later; see <c>THIRD_PARTY_NOTICES.md</c>).
/// </remarks>
public sealed class Mos6502Assembler : IAssemblerEmitter {

  /// <inheritdoc/>
  public string Isa => "mos6502";

  /// <inheritdoc/>
  public string Dialect => "ca65";

  /// <summary>Writes the lines as one ca65 source file, <c>&lt;unitName&gt;.s</c>: labels at column 1 with <c>:</c>, everything else indented by 8 blanks.</summary>
  /// <param name="unitName">The unit's name.</param>
  /// <param name="lines">The lines, for example of <see cref="AsmTextWriter.ToLines"/>.</param>
  /// <returns>The file.</returns>
  /// <exception cref="ArgumentNullException">An argument is null.</exception>
  public GeneratedFile Write(string unitName, IReadOnlyList<AssemblyLine> lines) {
    ArgumentNullException.ThrowIfNull(unitName);
    ArgumentNullException.ThrowIfNull(lines);
    var text = new StringBuilder();
    foreach (var line in lines)
      text.Append(AsmTextWriter.Render(line)).Append('\n');
    return new(unitName + ".s", text.ToString());
  }

  /// <summary>Assembles items into bytes.</summary>
  /// <param name="items">The items.</param>
  /// <param name="sink">Receives <c>PLY3430</c>–<c>PLY3433</c>; the bytes of an item in error are left out.</param>
  /// <returns>The segments, the fixups and the labels.</returns>
  /// <exception cref="ArgumentNullException">An argument is null.</exception>
  public AssembledObject Assemble(IReadOnlyList<AsmItem> items, IDiagnosticSink sink) {
    var plan = BranchRelaxation.Relax(items, sink);
    var encoder = new Encoder(plan, sink);
    for (var index = 0; index < items.Count; ++index)
      encoder.Encode(index, items[index]);

    var segments = encoder.Segments.ToImmutableDictionary(pair => pair.Key, pair => new SegmentBytes(pair.Key, [.. pair.Value], plan.OriginOf(pair.Key)), StringComparer.Ordinal);
    var labels = plan.Labels.ToImmutableDictionary(name => name, name => plan.Label(name)!, StringComparer.Ordinal);
    return new(segments, [.. encoder.Fixups], labels);
  }

  private sealed class Encoder(BranchRelaxation plan, IDiagnosticSink sink) {

    public Dictionary<string, List<byte>> Segments { get; } = new(StringComparer.Ordinal);

    public List<Fixup> Fixups { get; } = [];

    private readonly HashSet<string> _undefined = new(StringComparer.Ordinal);

    private string _segment = BranchRelaxation.DefaultSegment;

    private List<byte> Bytes => this.Segments.TryGetValue(this._segment, out var bytes) ? bytes : this.Segments[this._segment] = [];

    public void Encode(int index, AsmItem item) {
      this._segment = plan.SegmentOf(index);
      switch (item) {
        case Instruction { Mode: AddressingMode.Relative } branch:
          this.Branch(index, branch);
          break;
        case Instruction instruction:
          this.Instruction(index, instruction);
          break;
        case Bytes data:
          this.Bytes.AddRange(data.Data.Span);
          break;
        case Words words:
          foreach (var value in words.Values)
            this.Word(value, "Word");
          break;
        case Reserve reserve:
          this.Bytes.AddRange(new byte[Math.Max(0, reserve.Count)]);
          break;
        default:
          _ = this.Bytes;
          break;
      }
    }

    private void Instruction(int index, Instruction instruction) {
      if (plan.ModeOf(index) is not { } mode)
        return;
      this.Bytes.Add(OpcodeTable.Find(instruction.Mnemonic, mode)!.Value);
      switch (OpcodeTable.OperandBytes(mode)) {
        case 1:
          this.Byte(instruction.Operand, mode);
          break;
        case 2:
          this.Word(instruction.Operand, mode.ToString());
          break;
      }
    }

    private void Branch(int index, Instruction branch) {
      if (plan.ModeOf(index) is null)
        return;
      if (!plan.IsLong(index)) {
        this.Bytes.Add(OpcodeTable.Find(branch.Mnemonic, AddressingMode.Relative)!.Value);
        this.Bytes.Add(unchecked((byte)(sbyte)plan.Displacement(index, branch.Operand)!.Value));
        return;
      }

      if (branch.Operand.Label is { } label && plan.Label(label) is null)
        this.ReportUndefined(label);
      else if (branch.Operand.Label is null || branch.Operand.Part != OperandPart.Whole) {
        sink.Report(Diagnostic.Create(Mos6502AssemblerDiagnostics.OutOfRange, null, branch.Operand, AddressingMode.Relative));
        return;
      }

      this.Bytes.Add(OpcodeTable.Find(BranchRelaxation.Inverse(branch.Mnemonic), AddressingMode.Relative)!.Value);
      this.Bytes.Add(3);
      this.Bytes.Add(OpcodeTable.Find(Mnemonic.JMP, AddressingMode.Absolute)!.Value);
      this.Word(branch.Operand, "Absolute");
    }

    /// <summary>The address of a label operand, or null after recording a fixup (or reporting an undefined label).</summary>
    private int? Resolve(Operand operand, FixupKind kind) {
      if (operand.Label is not { } name)
        return operand.Offset;
      if (plan.Label(name) is not { } label) {
        this.ReportUndefined(name);
        return null;
      }

      if (label.Address is { } address)
        return address + operand.Offset;
      this.Fixups.Add(new(this._segment, this.Bytes.Count, kind, name, operand.Offset));
      return null;
    }

    private void ReportUndefined(string name) {
      if (this._undefined.Add(name))
        sink.Report(Diagnostic.Create(Mos6502AssemblerDiagnostics.Undefined, null, name));
    }

    private void Byte(Operand operand, AddressingMode mode) {
      var kind = operand.Part switch { OperandPart.Low => FixupKind.Low, OperandPart.High => FixupKind.High, _ => FixupKind.ZeroPage };
      if (this.Resolve(operand, kind) is not { } value) {
        this.Bytes.Add(0);
        return;
      }

      var selected = operand.Part switch { OperandPart.Low => value & 0xFF, OperandPart.High => (value >> 8) & 0xFF, _ => value };
      if (selected is < 0 or > 0xFF) {
        sink.Report(Diagnostic.Create(Mos6502AssemblerDiagnostics.OutOfRange, null, operand, mode));
        selected = 0;
      }

      this.Bytes.Add((byte)selected);
    }

    private void Word(Operand operand, string field) {
      var kind = operand.Part switch { OperandPart.Low => FixupKind.Low, OperandPart.High => FixupKind.High, _ => FixupKind.Word };
      var value = this.Resolve(operand, kind) is { } resolved
        ? operand.Part switch { OperandPart.Low => resolved & 0xFF, OperandPart.High => (resolved >> 8) & 0xFF, _ => resolved }
        : 0;
      if (value is < 0 or > 0xFFFF) {
        sink.Report(Diagnostic.Create(Mos6502AssemblerDiagnostics.OutOfRange, null, operand, field));
        value = 0;
      }

      this.Bytes.Add((byte)value);
      this.Bytes.Add((byte)(value >> 8));
    }

  }

}
