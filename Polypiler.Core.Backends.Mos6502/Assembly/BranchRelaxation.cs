using System;
using System.Collections.Generic;
using Polypiler.Core.MachineSemantics.Mos6502;

namespace Polypiler.Core.Backends.Mos6502.Assembly;

/// <summary>
/// The sizing of a 6502 program (#1019), shared by the assembler and the text writer so both make the same decisions.
/// Each instruction's mode is chosen once (zero-page or absolute form, see <see cref="Instruction"/>); then all branches
/// start short and the layout is repeated, turning every branch whose offset falls outside −128…+127 into the long form
/// (the inverse branch over a <c>JMP</c>, 5 bytes), until no branch changes. A branch never returns to the short form,
/// so the iteration ends. A branch to a label of another segment, or one whose distance is unknown, is long.
/// </summary>
/// <remarks>
/// The relaxation loop converts the one of <c>Mos6502Assembler.Assemble</c> in Hawkynt's PB-Compiler
/// (commit <c>0d73acbea185a2597357d53f7ce9acb44758ba76</c>, LGPL-3.0-or-later; see <c>THIRD_PARTY_NOTICES.md</c>).
/// </remarks>
public sealed class BranchRelaxation {

  /// <summary>The segment a program starts in.</summary>
  public const string DefaultSegment = "CODE";

  /// <summary>The segment whose labels are page-zero addresses.</summary>
  public const string ZeroPageSegment = "ZEROPAGE";

  private readonly IReadOnlyList<AsmItem> _items;
  private readonly string[] _segments;
  private readonly int[] _offsets;
  private readonly AddressingMode?[] _modes;
  private readonly bool[] _long;
  private readonly Dictionary<string, (string Segment, int Item)> _labels = new(StringComparer.Ordinal);
  private readonly Dictionary<string, List<(int Offset, int Address)>> _anchors = new(StringComparer.Ordinal);

  private BranchRelaxation(IReadOnlyList<AsmItem> items) {
    this._items = items;
    this._segments = new string[items.Count];
    this._offsets = new int[items.Count];
    this._modes = new AddressingMode?[items.Count];
    this._long = new bool[items.Count];
  }

  /// <summary>Sizes a program: chooses the modes and relaxes the branches.</summary>
  /// <param name="items">The items.</param>
  /// <param name="sink">Receives <c>PLY3430</c> for an instruction the chip does not have and <c>PLY3433</c> for a label defined twice.</param>
  /// <returns>The layout.</returns>
  /// <exception cref="ArgumentNullException">An argument is null, or an item is.</exception>
  public static BranchRelaxation Relax(IReadOnlyList<AsmItem> items, IDiagnosticSink sink) {
    ArgumentNullException.ThrowIfNull(items);
    ArgumentNullException.ThrowIfNull(sink);
    var plan = new BranchRelaxation(items);
    var segment = DefaultSegment;
    for (var index = 0; index < items.Count; ++index) {
      switch (items[index] ?? throw new ArgumentNullException(nameof(items), $"item {index} is null")) {
        case Segment switched:
          segment = switched.Name;
          break;
        case LabelDef label when !plan._labels.TryAdd(label.Name, (segment, index)):
          sink.Report(Diagnostic.Create(Mos6502AssemblerDiagnostics.Duplicate, null, label.Name));
          break;
      }

      plan._segments[index] = segment;
    }

    for (var index = 0; index < items.Count; ++index)
      if (items[index] is Instruction instruction)
        plan._modes[index] = plan.Choose(instruction, sink);

    while (plan.Layout())
      ;
    return plan;
  }

  /// <summary>The segment of an item.</summary>
  /// <param name="index">The item's index.</param>
  /// <returns>The segment's name.</returns>
  public string SegmentOf(int index) => this._segments[index];

  /// <summary>The offset of an item in its segment.</summary>
  /// <param name="index">The item's index.</param>
  /// <returns>The offset.</returns>
  public int OffsetOf(int index) => this._offsets[index];

  /// <summary>The mode an instruction is encoded in, or <see langword="null"/> when it has none (<c>PLY3430</c>) or the item is no instruction.</summary>
  /// <param name="index">The item's index.</param>
  /// <returns>The mode.</returns>
  public AddressingMode? ModeOf(int index) => this._modes[index];

  /// <summary>Whether a branch takes the long form.</summary>
  /// <param name="index">The item's index.</param>
  /// <returns>Whether it is long.</returns>
  public bool IsLong(int index) => this._long[index];

  /// <summary>The segment of a label, or <see langword="null"/> when it is not defined.</summary>
  /// <param name="label">The label.</param>
  /// <returns>The segment.</returns>
  public string? SegmentOfLabel(string label) => this._labels.TryGetValue(label, out var at) ? at.Segment : null;

  /// <summary>Where a label is, or <see langword="null"/> when it is not defined.</summary>
  /// <param name="label">The label.</param>
  /// <returns>Its segment, offset and, when an origin precedes it in its segment, address.</returns>
  public LabelRef? Label(string label)
    => this._labels.TryGetValue(label, out var at) ? new(at.Segment, this._offsets[at.Item], this.Address(at.Segment, this._offsets[at.Item])) : null;

  /// <summary>The labels in definition order.</summary>
  public IEnumerable<string> Labels => this._labels.Keys;

  /// <summary>The address of an offset of a segment, when an origin precedes it.</summary>
  /// <param name="segment">The segment.</param>
  /// <param name="offset">The offset.</param>
  /// <returns>The address, or <see langword="null"/>.</returns>
  public ushort? Address(string segment, int offset) {
    if (!this._anchors.TryGetValue(segment, out var anchors))
      return null;
    for (var index = anchors.Count - 1; index >= 0; --index)
      if (anchors[index].Offset <= offset)
        return unchecked((ushort)(anchors[index].Address + offset - anchors[index].Offset));
    return null;
  }

  /// <summary>The origin of a segment's first byte, when an origin stands before it.</summary>
  /// <param name="segment">The segment.</param>
  /// <returns>The address, or <see langword="null"/>.</returns>
  public ushort? OriginOf(string segment) => this.Address(segment, 0);

  /// <summary>The size of an item as laid out.</summary>
  /// <param name="index">The item's index.</param>
  /// <returns>Its bytes.</returns>
  public int SizeOf(int index) => this._items[index] switch {
    Instruction { Mode: AddressingMode.Relative } => this._modes[index] is null ? 0 : this._long[index] ? 5 : 2,
    Instruction => this._modes[index] is { } mode ? 1 + OpcodeTable.OperandBytes(mode) : 0,
    Bytes bytes => bytes.Data.Length,
    Words words => 2 * words.Values.Length,
    Reserve reserve => Math.Max(0, reserve.Count),
    _ => 0
  };

  /// <summary>The inverse condition of a branch: <c>BEQ</c>↔<c>BNE</c>, <c>BCC</c>↔<c>BCS</c>, <c>BMI</c>↔<c>BPL</c>, <c>BVC</c>↔<c>BVS</c>.</summary>
  /// <param name="branch">The branch.</param>
  /// <returns>Its inverse.</returns>
  /// <exception cref="ArgumentOutOfRangeException"><paramref name="branch"/> is no conditional branch.</exception>
  public static Mnemonic Inverse(Mnemonic branch) => branch switch {
    Mnemonic.BEQ => Mnemonic.BNE,
    Mnemonic.BNE => Mnemonic.BEQ,
    Mnemonic.BCC => Mnemonic.BCS,
    Mnemonic.BCS => Mnemonic.BCC,
    Mnemonic.BMI => Mnemonic.BPL,
    Mnemonic.BPL => Mnemonic.BMI,
    Mnemonic.BVC => Mnemonic.BVS,
    Mnemonic.BVS => Mnemonic.BVC,
    _ => throw new ArgumentOutOfRangeException(nameof(branch), branch, "no conditional branch")
  };

  /// <summary>The zero-page form of an absolute mode.</summary>
  private static AddressingMode? ZeroPageForm(AddressingMode mode) => mode switch {
    AddressingMode.Absolute => AddressingMode.ZeroPage,
    AddressingMode.AbsoluteX => AddressingMode.ZeroPageX,
    AddressingMode.AbsoluteY => AddressingMode.ZeroPageY,
    _ => null
  };

  /// <summary>Whether an operand is known to lie in page zero when the item is sized.</summary>
  private bool InPageZero(Operand operand) => operand.Label is null
    ? operand.Part != OperandPart.Whole || operand.Offset is >= 0 and <= 0xFF
    : this.SegmentOfLabel(operand.Label) == ZeroPageSegment;

  private AddressingMode? Choose(Instruction instruction, IDiagnosticSink sink) {
    var mode = instruction.Mode;
    if (!instruction.ForceAbsolute && ZeroPageForm(mode) is { } zeroPage && this.InPageZero(instruction.Operand) && OpcodeTable.Find(instruction.Mnemonic, zeroPage) is not null)
      mode = zeroPage;
    if (OpcodeTable.Find(instruction.Mnemonic, mode) is not null)
      return mode;

    sink.Report(Diagnostic.Create(Mos6502AssemblerDiagnostics.NoSuchMode, null, instruction.Mnemonic, instruction.Mode));
    return null;
  }

  /// <summary>Lays the items out once; returns whether a branch had to become long.</summary>
  private bool Layout() {
    var positions = new Dictionary<string, int>(StringComparer.Ordinal);
    this._anchors.Clear();
    for (var index = 0; index < this._items.Count; ++index) {
      var segment = this._segments[index];
      var at = positions.GetValueOrDefault(segment);
      this._offsets[index] = at;
      if (this._items[index] is Origin origin) {
        if (!this._anchors.TryGetValue(segment, out var anchors))
          this._anchors[segment] = anchors = [];
        anchors.Add((at, origin.Address));
      }

      positions[segment] = at + this.SizeOf(index);
    }

    var changed = false;
    for (var index = 0; index < this._items.Count; ++index) {
      if (this._items[index] is not Instruction { Mode: AddressingMode.Relative } branch || this._modes[index] is null || this._long[index])
        continue;
      if (this.Displacement(index, branch.Operand) is not (>= -128 and <= 127)) {
        this._long[index] = true;
        changed = true;
      }
    }

    return changed;
  }

  /// <summary>The offset of a short branch to its target, or <see langword="null"/> when it is unknown before linking.</summary>
  /// <param name="index">The branch's index.</param>
  /// <param name="target">Its target.</param>
  /// <returns>The offset from the address after the two-byte branch.</returns>
  public int? Displacement(int index, Operand target) {
    if (target.Label is null || target.Part != OperandPart.Whole || this.Label(target.Label) is not { } label)
      return null;
    var segment = this._segments[index];
    var from = this._offsets[index] + 2;
    if (label.Address is { } to && this.Address(segment, this._offsets[index]) is { } here)
      return to + target.Offset - (here + 2);
    return label.Segment == segment && label.Address is null && this.Address(segment, this._offsets[index]) is null ? label.Offset + target.Offset - from : null;
  }

}
