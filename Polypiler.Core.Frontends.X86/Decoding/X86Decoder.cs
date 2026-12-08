using System;
using System.Collections.Immutable;
using System.Linq;
using Iced.Intel;
using Polypiler.Core.MachineSemantics.Ports;

namespace Polypiler.Core.Frontends.X86;

/// <summary>Decodes one protected-mode x86 instruction at a time.</summary>
public sealed class X86Decoder : IDisassembler {

  private const int MaxLength = 15;

  /// <inheritdoc/>
  public string Isa => "x86";

  /// <summary>Decodes the first instruction in the provided mode.</summary>
  public X86DecodeResult Decode(ReadOnlySpan<byte> bytes, ulong address, X86Mode mode) {
    if (mode != X86Mode.Protected32)
      return Failure(X86Diagnostics.Mode, mode.ToString().ToLowerInvariant());

    var prefixLength = 0;
    while (prefixLength < bytes.Length && prefixLength < MaxLength && IsLegacyPrefix(bytes[prefixLength]))
      ++prefixLength;
    if (prefixLength == MaxLength)
      return Failure(X86Diagnostics.Length, Number(address));

    var bounded = bytes[..Math.Min(bytes.Length, MaxLength)];
    var input = bounded.ToArray();
    var decoder = Decoder.Create(32, input, (uint)address);
    decoder.Decode(out var instruction);
    if (instruction.IsInvalid) {
      if (instruction.Length == MaxLength && ExceedsLimit(bytes, prefixLength))
        return Failure(X86Diagnostics.Length, Number(address));
      if (IsLongModeOnly(input, address, out var name))
        return Failure(X86Diagnostics.WrongMode, name, "protected32");
      if (decoder.LastError == DecoderError.NoMoreBytes)
        return Failure(X86Diagnostics.Truncated, Number(address), bounded.Length);
      return Invalid(bounded[..instruction.Length], address);
    }

    var prefixBytes = input.AsSpan(0, prefixLength);
    var addressBits = prefixBytes.Contains((byte)0x67) ? 16 : 32;
    var mnemonic = new X86Mnemonic(instruction.Mnemonic.ToString().ToLowerInvariant());
    var operands = IcedMapping.Operands(instruction, addressBits);
    if (X86Groups.Classify(instruction, mnemonic, operands, prefixBytes) is not { } group)
      return Invalid(bounded[..instruction.Length], address);
    var target = operands.OfType<X86Operand.Relative>().FirstOrDefault()?.Target;
    var prefixes = new X86Prefixes(ImmutableArray.Create(prefixBytes.ToArray())) {
      Locked = instruction.HasLockPrefix,
      Repeat = instruction.HasRepnePrefix ? "repne" : instruction.HasRepPrefix ? "rep" : null
    };
    var decoded = new X86Instruction(address, instruction.Length, mnemonic, operands, prefixes,
      IcedMapping.OperandBits(instruction, operands, prefixBytes.Contains((byte)0x66) ? 16 : 32), addressBits,
      IcedMapping.Flow(instruction, target, group.Name), target, group.Name, ImmutableArray.Create(bounded[..instruction.Length].ToArray()));
    return new(decoded, group.Opaque
      ? [Diagnostic.Create(X86Diagnostics.Opaque, null, mnemonic, Number(address), group.Name)]
      : []);
  }

  /// <inheritdoc/>
  public DisassembledInstruction? Disassemble(IMachineCodeSource source, ulong address, string mode, IDiagnosticSink sink) {
    ArgumentNullException.ThrowIfNull(source);
    ArgumentNullException.ThrowIfNull(sink);
    if (mode != "protected32") {
      sink.Report(Diagnostic.Create(X86Diagnostics.Mode, null, mode));
      return null;
    }

    Span<byte> bytes = stackalloc byte[MaxLength + 1];
    var length = 0;
    while (length < bytes.Length && (ulong)length <= ulong.MaxValue - address && source.ByteAt(address + (uint)length) is { } value)
      bytes[length++] = value;
    var result = this.Decode(bytes[..length], address, X86Mode.Protected32);
    foreach (var diagnostic in result.Diagnostics)
      sink.Report(diagnostic);
    return result.Instruction is { } instruction
      ? new(instruction.Address, instruction.Length, instruction.Flow, instruction.Target is ulong target ? [target] : [],
        instruction.Flow is FlowKind.Call or FlowKind.IndirectCall, instruction.ToString(), instruction)
      : null;
  }

  private static bool ExceedsLimit(ReadOnlySpan<byte> bytes, int prefixLength) {
    // Iced caps reads at 15. With identical redundant prefixes removed, a defined instruction
    // may fit and reveal how many encoded bytes the original instruction needs.
    Span<byte> shortened = stackalloc byte[MaxLength];
    var normalizedPrefixes = 0;
    for (var index = 0; index < prefixLength; ++index)
      if (!bytes.Slice(index + 1, prefixLength - index - 1).Contains(bytes[index]))
        shortened[normalizedPrefixes++] = bytes[index];

    var removed = prefixLength - normalizedPrefixes;
    if (removed == 0)
      return false;
    var remaining = Math.Min(MaxLength - normalizedPrefixes, bytes.Length - prefixLength);
    bytes.Slice(prefixLength, remaining).CopyTo(shortened[normalizedPrefixes..]);
    var decoder = Decoder.Create(32, shortened[..(normalizedPrefixes + remaining)].ToArray());
    decoder.Decode(out var instruction);
    return !instruction.IsInvalid && instruction.Length + removed > MaxLength;
  }

  private static bool IsLongModeOnly(byte[] input, ulong address, out string name) {
    var decoder = Decoder.Create(64, input, address);
    decoder.Decode(out var instruction);
    name = instruction.Mnemonic.ToString().ToLowerInvariant();
    return !instruction.IsInvalid && !instruction.OpCode.Mode32;
  }

  private static bool IsLegacyPrefix(byte value) => value is 0x66 or 0x67 or 0xF0 or 0xF2 or 0xF3
    or 0x2E or 0x36 or 0x3E or 0x26 or 0x64 or 0x65;

  private static X86DecodeResult Invalid(ReadOnlySpan<byte> bytes, ulong address)
    => Failure(X86Diagnostics.Invalid, Convert.ToHexString(bytes), Number(address), "protected32");

  private static X86DecodeResult Failure(DiagnosticDescriptor descriptor, params object[] values)
    => new(null, [Diagnostic.Create(descriptor, null, values)]);

  internal static string Number(ulong value) => $"0x{value:X}";

}
