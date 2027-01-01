using System;
using System.Buffers.Binary;
using System.Collections.Immutable;
using Polypiler.Core.MachineSemantics;
using Polypiler.Core.MachineSemantics.Ports;
using static Polypiler.Core.Frontends.AArch64.Decoding.A64Operand;

namespace Polypiler.Core.Frontends.AArch64.Decoding;

/// <summary>
/// Decodes A64 words (ARMv8.0-A, little-endian) into their canonical instruction (Arm ARM chapter C4). The integer
/// classes are decoded here, register 31 resolved per operand position and every immediate expanded; the encodings of
/// the opaque groups (FP/SIMD, atomics, system) are kept as opaque instructions with <c>PLY3852</c>.
/// </summary>
public sealed partial class A64Decoder : IDisassembler {

  /// <summary>The one mode of the decoder.</summary>
  public const string Mode = "a64";

  /// <inheritdoc/>
  public string Isa => "aarch64";

  /// <summary>Decodes the instruction at the start of <paramref name="bytes"/>, in mode <c>a64</c>, little-endian.</summary>
  /// <param name="bytes">The bytes from the instruction on.</param>
  /// <param name="address">The address of the first byte.</param>
  /// <param name="features">The optional CPU features enabled.</param>
  /// <returns>The instruction, or a diagnostic.</returns>
  public A64DecodeResult Decode(ReadOnlySpan<byte> bytes, ulong address, A64Features features = A64Features.None)
    => this.Decode(bytes, address, Mode, ByteOrder.Little, features);

  /// <summary>Decodes the instruction at the start of <paramref name="bytes"/> in a mode and byte order: only <c>a64</c>, little-endian, exists.</summary>
  /// <param name="bytes">The bytes from the instruction on.</param>
  /// <param name="address">The address of the first byte.</param>
  /// <param name="mode">The mode; anything but <c>a64</c> is <c>PLY3854</c>.</param>
  /// <param name="byteOrder">The byte order; big-endian is <c>PLY3854</c>.</param>
  /// <param name="features">The optional CPU features enabled.</param>
  /// <returns>The instruction, or a diagnostic.</returns>
  public A64DecodeResult Decode(ReadOnlySpan<byte> bytes, ulong address, string mode, ByteOrder byteOrder, A64Features features = A64Features.None) {
    ArgumentNullException.ThrowIfNull(mode);
    if (mode != Mode || byteOrder != ByteOrder.Little)
      return Failure(A64Diagnostics.Mode, mode, byteOrder.ToString().ToLowerInvariant());
    if (address % A64Instruction.Length != 0)
      return Failure(A64Diagnostics.Misaligned, Number(address));
    if (bytes.Length < A64Instruction.Length)
      return Failure(A64Diagnostics.Truncated, Number(address), bytes.Length);
    return this.Decode(BinaryPrimitives.ReadUInt32LittleEndian(bytes), address, features);
  }

  /// <summary>Decodes one instruction word.</summary>
  /// <param name="word">The word.</param>
  /// <param name="address">The address of the word, for branch targets; a multiple of 4.</param>
  /// <param name="features">The optional CPU features enabled.</param>
  /// <returns>The instruction, or a diagnostic.</returns>
  /// <exception cref="ArgumentException">The address is not a multiple of 4.</exception>
  public A64DecodeResult Decode(uint word, ulong address, A64Features features = A64Features.None) {
    if (address % A64Instruction.Length != 0)
      throw new ArgumentException($"address {Number(address)} is not aligned to 4", nameof(address));
    var decoded = Classify(word, address);
    if (decoded.Instruction is { } instruction) {
      if (!A64Groups.IsOpaque(instruction.Group))
        return new(instruction, []);
      // CRC32 is the one opaque group the decoder reads itself, and the one that needs a feature.
      if (!features.HasFlag(A64Features.Crc))
        return Failure(A64Diagnostics.FeatureRequired, instruction.AliasMnemonic, Number(address), "crc");
      return new(instruction, [Diagnostic.Create(A64Diagnostics.Opaque, null, instruction.AliasMnemonic, Number(address), instruction.Group)]);
    }

    if (decoded.OpaqueGroup is { } group && (A64Groups.OpaqueText(word) ?? SystemRegisterText(word)) is { } text) {
      var opaque = new A64Instruction(address, A64Mnemonic.Opaque, false, [], null, FlowKind.Sequential, null, text, group, word);
      return new(opaque, [Diagnostic.Create(A64Diagnostics.Opaque, null, opaque.AliasMnemonic, Number(address), group)]);
    }

    return Failure(A64Diagnostics.Unallocated, Number(word), Number(address));
  }

  /// <inheritdoc/>
  public DisassembledInstruction? Disassemble(IMachineCodeSource source, ulong address, string mode, IDiagnosticSink sink) {
    ArgumentNullException.ThrowIfNull(source);
    ArgumentNullException.ThrowIfNull(sink);
    Span<byte> bytes = stackalloc byte[A64Instruction.Length];
    var length = 0;
    while (length < bytes.Length && (ulong)length <= ulong.MaxValue - address && source.ByteAt(address + (uint)length) is { } value)
      bytes[length++] = value;
    var result = this.Decode(bytes[..length], address, mode, ByteOrder.Little);
    foreach (var diagnostic in result.Diagnostics)
      sink.Report(diagnostic);
    return result.Instruction is { } instruction
      ? new(instruction.Address, A64Instruction.Length, instruction.Flow, instruction.Target is ulong target ? [target] : [],
        instruction.Flow is FlowKind.Call or FlowKind.IndirectCall, instruction.Alias, instruction)
      : null;
  }

  /// <summary>What the decoder found for a word: an instruction, an opaque group it belongs to, or neither (not allocated).</summary>
  private readonly record struct Decoded(A64Instruction? Instruction, string? OpaqueGroup) {

    public static Decoded Unallocated => default;

    public static Decoded In(string group) => new(null, group);

    public static implicit operator Decoded(A64Instruction instruction) => new(instruction, null);

  }

  // Arm ARM C4.1: the top-level encoding classes by op0 = bits 28:25.
  private static Decoded Classify(uint word, ulong address) => Field(word, 28, 25) switch {
    0b0000 => Reserved(word, address),
    0b0010 => Decoded.In("float-simd"), // SVE
    0b1000 or 0b1001 => DataProcessingImmediate(word, address),
    0b1010 or 0b1011 => BranchesAndSystem(word, address),
    0b0101 or 0b1101 => DataProcessingRegister(word, address),
    0b0111 or 0b1111 => Decoded.In("float-simd"),
    0b0100 or 0b0110 or 0b1100 or 0b1110 => LoadsAndStores(word, address),
    _ => Decoded.Unallocated
  };

  /// <summary>
  /// The text of a move to or from a system register that AsmArm64 has no instruction for: <c>mrs x1, S0_4_C8_C0_3</c>,
  /// and the 128-bit <c>mrrs</c> of a register pair, as <c>llvm-mc</c> prints every encoding of that space. AsmArm64
  /// reads every <c>msrr</c> word itself, as <c>msrr</c> or <c>sysp</c>.
  /// </summary>
  private static string? SystemRegisterText(uint word) {
    var space = Field(word, 31, 22);
    if (space is not (0b1101010100 or 0b1101010101) || space == 0b1101010101 && !Bit(word, 21))
      return null;
    var register = $"S{Field(word, 20, 19)}_{Field(word, 18, 16)}_C{Field(word, 15, 12)}_C{Field(word, 11, 8)}_{Field(word, 7, 5)}";
    var rt = Rd(word);
    if (space == 0b1101010101)
      return $"mrrs {Name(rt, true)}, {Name(rt + 1, true)}, {register}";
    return Bit(word, 21) ? $"mrs {Name(rt, true)}, {register}" : $"msr {register}, {Name(rt, true)}";
  }

  // UDF #imm16 with bits 31:16 clear; SME with bit 31 set.
  private static Decoded Reserved(uint word, ulong address) {
    if (Bit(word, 31))
      return Decoded.In("float-simd");
    if (Field(word, 30, 16) != 0)
      return Decoded.Unallocated;
    var value = Field(word, 15, 0);
    return Make(word, address, A64Mnemonic.Udf, false, $"udf #{value}", [new Immediate(value)]) with { Flow = FlowKind.Trap };
  }

  private static A64Instruction Make(uint word, ulong address, A64Mnemonic mnemonic, bool is64, string alias, ImmutableArray<A64Operand> operands)
    => new(address, mnemonic, is64, operands, null, FlowKind.Sequential, null, alias, A64Groups.Of(mnemonic)!, word);

  private static Register Reg(int number, bool is64, RegisterRole at31)
    => new(number, number == 31 ? at31 : RegisterRole.General) { Bits = is64 ? 64 : 32 };

  private static string Name(int number, bool is64, bool stackPointer = false) => A64Tables.Register(number, is64, stackPointer);

  /// <summary>The bits <paramref name="high"/> down to <paramref name="low"/> of a word.</summary>
  internal static uint Field(uint word, int high, int low) => (word >> low) & (uint)((1UL << (high - low + 1)) - 1);

  internal static bool Bit(uint word, int bit) => ((word >> bit) & 1) != 0;

  private static long SignExtend(ulong value, int bits) => (long)(value << (64 - bits)) >> (64 - bits);

  private static int Rd(uint word) => (int)Field(word, 4, 0);

  private static int Rn(uint word) => (int)Field(word, 9, 5);

  private static int Rm(uint word) => (int)Field(word, 20, 16);

  private static A64DecodeResult Failure(DiagnosticDescriptor descriptor, params object[] values)
    => new(null, [Diagnostic.Create(descriptor, null, values)]);

  internal static string Number(ulong value) => $"0x{value:X}";

}
