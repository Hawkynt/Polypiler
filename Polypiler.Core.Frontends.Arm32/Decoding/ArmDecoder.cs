using System;
using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Linq;
using Polypiler.Core.MachineSemantics;
using Polypiler.Core.MachineSemantics.Ports;
using static Polypiler.Core.Frontends.Arm32.Decoding.ArmOperand;

namespace Polypiler.Core.Frontends.Arm32.Decoding;

/// <summary>
/// Decodes A32 words (ARMv7-A, ARM state, little-endian) into their canonical instruction, top-down as the Arm ARM
/// (DDI 0406C) chapter A5 lays the encodings out: condition, then the class of bits 27:25, then the class's own
/// table. The UNDEFINED encodings are <c>PLY3800</c>, the UNPREDICTABLE ones <c>PLY3803</c>; the encodings of the
/// opaque groups (VFP/NEON and coprocessor, exclusive access, system, DSP) are kept as opaque instructions with
/// <c>PLY3802</c>.
/// </summary>
public sealed partial class ArmDecoder : IDisassembler {

  /// <summary>The mode name of ARM state.</summary>
  public const string ArmModeName = "arm";

  /// <summary>The mode name of Thumb state.</summary>
  public const string ThumbModeName = "thumb";

  /// <inheritdoc/>
  public string Isa => "arm32";

  /// <summary>Decodes the instruction at the start of <paramref name="bytes"/>, little-endian.</summary>
  /// <param name="bytes">The bytes from the instruction on.</param>
  /// <param name="address">The address of the first byte.</param>
  /// <param name="mode">The instruction set; <see cref="ArmMode.Thumb"/> is <c>PLY3804</c> (Thumb is decoded elsewhere).</param>
  /// <param name="features">The optional CPU features enabled.</param>
  /// <returns>The instruction, or a diagnostic.</returns>
  public ArmDecodeResult Decode(ReadOnlySpan<byte> bytes, ulong address, ArmMode mode, ArmFeatures features = ArmFeatures.None)
    => this.Decode(bytes, address, mode, ByteOrder.Little, features);

  /// <summary>Decodes the instruction at the start of <paramref name="bytes"/> in a mode and byte order: only ARM state, little-endian, is decoded here.</summary>
  /// <param name="bytes">The bytes from the instruction on.</param>
  /// <param name="address">The address of the first byte.</param>
  /// <param name="mode">The instruction set; <see cref="ArmMode.Thumb"/> is <c>PLY3804</c>.</param>
  /// <param name="byteOrder">The byte order; big-endian is <c>PLY3804</c>.</param>
  /// <param name="features">The optional CPU features enabled.</param>
  /// <returns>The instruction, or a diagnostic.</returns>
  public ArmDecodeResult Decode(ReadOnlySpan<byte> bytes, ulong address, ArmMode mode, ByteOrder byteOrder, ArmFeatures features = ArmFeatures.None) {
    if (mode != ArmMode.Arm || byteOrder != ByteOrder.Little)
      return Failure(ArmDiagnostics.Mode, mode.ToString().ToLowerInvariant(), byteOrder.ToString().ToLowerInvariant());
    if (address % ArmInstruction.Size != 0)
      return Failure(ArmDiagnostics.Misaligned, Number(address), ArmInstruction.Size, ArmModeName);
    if (bytes.Length < ArmInstruction.Size)
      return Failure(ArmDiagnostics.Truncated, Number(address), bytes.Length, ArmInstruction.Size);
    return this.Decode(BinaryPrimitives.ReadUInt32LittleEndian(bytes), address, features);
  }

  /// <summary>Decodes one instruction word in ARM state.</summary>
  /// <param name="word">The word.</param>
  /// <param name="address">The address of the word, for branch targets; a multiple of 4.</param>
  /// <param name="features">The optional CPU features enabled.</param>
  /// <returns>The instruction, or a diagnostic.</returns>
  /// <exception cref="ArgumentException">The address is not a multiple of 4.</exception>
  public ArmDecodeResult Decode(uint word, ulong address, ArmFeatures features = ArmFeatures.None) {
    if (address % ArmInstruction.Size != 0)
      throw new ArgumentException($"address {Number(address)} is not aligned to 4", nameof(address));
    var decoded = Classify(word, address);
    if (decoded.Reason is { } reason)
      return Failure(ArmDiagnostics.Unpredictable, Number(word), Number(address), reason);
    if (decoded.Instruction is { } instruction) {
      if (instruction.Group == "divide" && !features.HasFlag(ArmFeatures.Idiv))
        return Failure(ArmDiagnostics.FeatureRequired, instruction.Name, Number(address), "idiv");
      return new(instruction, []);
    }
    if (decoded.OpaqueGroup is { } group) {
      var text = $".inst 0x{word:x8}";
      var opaque = new ArmInstruction(address, ArmInstruction.Size, ArmMnemonic.Opaque, ConditionOf(word), false, [], decoded.OpaqueFlow, null, group, word) {
        Text = text,
        Name = text
      };
      return new(opaque, [Diagnostic.Create(ArmDiagnostics.Opaque, null, opaque.Name, Number(address), group)]);
    }
    return Failure(ArmDiagnostics.Undefined, Number(word), Number(address), "A32");
  }

  /// <inheritdoc/>
  public DisassembledInstruction? Disassemble(IMachineCodeSource source, ulong address, string mode, IDiagnosticSink sink) {
    ArgumentNullException.ThrowIfNull(source);
    ArgumentNullException.ThrowIfNull(mode);
    ArgumentNullException.ThrowIfNull(sink);
    ArmDecodeResult result;
    if (mode != ArmModeName)
      result = Failure(ArmDiagnostics.Mode, mode, "little");
    else {
      Span<byte> bytes = stackalloc byte[ArmInstruction.Size];
      var length = 0;
      while (length < bytes.Length && (ulong)length <= ulong.MaxValue - address && source.ByteAt(address + (uint)length) is { } value)
        bytes[length++] = value;
      result = this.Decode(bytes[..length], address, ArmMode.Arm);
    }
    foreach (var diagnostic in result.Diagnostics)
      sink.Report(diagnostic);
    return result.Instruction is { } instruction
      ? new(instruction.Address, ArmInstruction.Size, instruction.Flow, instruction.Target is ulong target ? [target] : [],
        instruction.Flow is FlowKind.Call or FlowKind.IndirectCall, instruction.Text, instruction)
      : null;
  }

  /// <summary>What the decoder found for a word: an instruction, an opaque group, an UNPREDICTABLE reason, or none of them (UNDEFINED).</summary>
  private readonly record struct Decoded(ArmInstruction? Instruction, string? OpaqueGroup, FlowKind OpaqueFlow, string? Reason) {

    public static Decoded Undefined => default;

    public static Decoded In(string group, FlowKind flow = FlowKind.Sequential) => new(null, group, flow, null);

    public static Decoded Unpredictable(string reason) => new(null, null, FlowKind.Sequential, reason);

    public static implicit operator Decoded(ArmInstruction instruction) => new(instruction, null, FlowKind.Sequential, null);

  }

  // Arm ARM A5.1: the condition, then op1 = bits 27:25 and op = bit 4.
  private static Decoded Classify(uint word, ulong address) {
    if (Field(word, 31, 28) == 0b1111)
      return Unconditional(word, address);
    return Field(word, 27, 25) switch {
      0b000 or 0b001 => DataProcessingAndMiscellaneous(word, address),
      0b010 => LoadStoreWord(word, address),
      0b011 => Bit(word, 4) ? Media(word, address) : LoadStoreWord(word, address),
      0b100 => BlockTransfer(word, address),
      0b101 => Branch(word, address),
      _ => CoprocessorAndSupervisorCall(word, address)
    };
  }

  private static ArmInstruction Make(uint word, ulong address, ArmMnemonic mnemonic, bool setFlags, string text, ImmutableArray<ArmOperand> operands,
      FlowKind flow = FlowKind.Sequential, ulong? target = null) {
    var condition = ConditionOf(word);
    return new(address, ArmInstruction.Size, mnemonic, condition, setFlags, operands, flow, target, ArmGroups.Of(mnemonic)!, word) {
      Text = text,
      Name = text.Split(' ')[0]
    };
  }

  /// <summary>The flow of an instruction that writes the PC: a return, an indirect jump, and either conditional where it has a condition.</summary>
  private static FlowKind WritesPc(uint word, bool isReturn)
    => ConditionOf(word) != ArmCondition.Al ? FlowKind.ConditionalJump : isReturn ? FlowKind.Return : FlowKind.IndirectJump;

  private static ArmCondition ConditionOf(uint word) => Field(word, 31, 28) is var code && code >= 15 ? ArmCondition.Al : (ArmCondition)code;

  private static string Name(string mnemonic, uint word, bool setFlags = false) => A32Tables.Mnemonic(mnemonic, setFlags, ConditionOf(word));

  private static string R(uint number) => A32Tables.Register(number);

  private static Register Reg(uint number) => new(R(number));

  private static string Text(string mnemonic, params string[] operands) => mnemonic + " " + string.Join(", ", operands);

  /// <summary>The bits <paramref name="high"/> down to <paramref name="low"/> of a word.</summary>
  internal static uint Field(uint word, int high, int low) => (word >> low) & (uint)((1UL << (high - low + 1)) - 1);

  internal static bool Bit(uint word, int bit) => ((word >> bit) & 1) != 0;

  private static ArmDecodeResult Failure(DiagnosticDescriptor descriptor, params object[] values)
    => new(null, [Diagnostic.Create(descriptor, null, values)]);

  internal static string Number(ulong value) => $"0x{value:X}";

}
