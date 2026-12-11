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

  /// <summary>Decodes the first instruction in the provided mode, without optional CPU features.</summary>
  public X86DecodeResult Decode(ReadOnlySpan<byte> bytes, ulong address, X86Mode mode) => this.Decode(bytes, address, mode, X86Features.None);

  /// <summary>
  /// Decodes the first instruction in the provided mode under a CPU feature set (#933): an instruction that needs a
  /// feature outside the set is <c>PLY3705</c>, and <c>F3 0F BD</c>/<c>F3 0F BC</c> without <c>LZCNT</c>/<c>BMI1</c>
  /// are <c>BSR</c>/<c>BSF</c> with the prefix recorded as ignored (Intel SDM, LZCNT and TZCNT).
  /// </summary>
  public X86DecodeResult Decode(ReadOnlySpan<byte> bytes, ulong address, X86Mode mode, X86Features features) {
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

    if (IsVex(input, prefixLength) && VexLength(input, prefixLength) && FeatureOf(instruction) is X86Features.Bmi1 or X86Features.Bmi2)
      return Invalid(bounded[..instruction.Length], address);

    var ignored = 0;
    if (instruction.Mnemonic is Mnemonic.Lzcnt && !features.HasFlag(X86Features.Lzcnt)
        || instruction.Mnemonic is Mnemonic.Tzcnt && !features.HasFlag(X86Features.Bmi1)) {
      // Such a CPU ignores the F3 byte: the encoding is BSR/BSF with its operands.
      var length = instruction.Length;
      var stripped = input.AsSpan(0, prefixLength).ToArray().Where(value => value != 0xF3).Concat(input.Skip(prefixLength)).ToArray();
      ignored = input.Length - stripped.Length;
      Decoder.Create(32, stripped, (uint)address).Decode(out instruction);
      if (instruction.IsInvalid || instruction.Length + ignored != length)
        return Invalid(bounded[..length], address);
    } else if (FeatureOf(instruction) is var required and not X86Features.None && !features.HasFlag(required)) {
      return Failure(X86Diagnostics.FeatureRequired, instruction.Mnemonic.ToString().ToLowerInvariant(), Number(address), X86FeatureNames.NameOf(required)!);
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
      Repeat = instruction.HasRepnePrefix ? "repne" : instruction.HasRepPrefix ? "rep" : null,
      RepeatIgnored = ignored > 0
    };
    var total = instruction.Length + ignored;
    var decoded = new X86Instruction(address, total, mnemonic, operands, prefixes,
      IcedMapping.OperandBits(instruction, operands, prefixBytes.Contains((byte)0x66) ? 16 : 32), addressBits,
      IcedMapping.Flow(instruction, target, group.Name), target, group.Name, ImmutableArray.Create(bounded[..total].ToArray())) {
      Repeat = group.Name is "string" or "io-string" ? RepeatOf(instruction, mnemonic) : RepeatPrefix.None,
      RequiredFeature = FeatureOf(instruction)
    };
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

  private static RepeatPrefix RepeatOf(in Instruction instruction, X86Mnemonic mnemonic) {
    if (instruction.HasRepnePrefix)
      return RepeatPrefix.RepNE;
    if (!instruction.HasRepPrefix)
      return RepeatPrefix.None;
    return mnemonic.Name.StartsWith("cmps", StringComparison.Ordinal) || mnemonic.Name.StartsWith("scas", StringComparison.Ordinal)
      ? RepeatPrefix.RepE
      : RepeatPrefix.Rep;
  }

  // The feature an instruction needs, from the CPUID flags of its encoding.
  private static X86Features FeatureOf(in Instruction instruction) {
    var required = X86Features.None;
    foreach (var feature in instruction.CpuidFeatures)
      required |= feature switch {
        CpuidFeature.POPCNT => X86Features.Popcnt,
        CpuidFeature.LZCNT => X86Features.Lzcnt,
        CpuidFeature.BMI1 => X86Features.Bmi1,
        CpuidFeature.BMI2 => X86Features.Bmi2,
        CpuidFeature.MOVBE => X86Features.Movbe,
        _ => X86Features.None
      };
    return required;
  }

  // C4 and C5 are VEX in 32-bit mode only when the next byte's two high bits are 11 (otherwise LES/LDS).
  private static bool IsVex(byte[] input, int prefixLength)
    => input.Length > prefixLength + 1 && input[prefixLength] is 0xC4 or 0xC5 && (input[prefixLength + 1] & 0xC0) == 0xC0;

  // VEX.L: bit 2 of the last VEX payload byte.
  private static bool VexLength(byte[] input, int prefixLength) {
    var payload = prefixLength + (input[prefixLength] == 0xC4 ? 2 : 1);
    return payload < input.Length && (input[payload] & 0x04) != 0;
  }

  private static bool IsLegacyPrefix(byte value) => value is 0x66 or 0x67 or 0xF0 or 0xF2 or 0xF3
    or 0x2E or 0x36 or 0x3E or 0x26 or 0x64 or 0x65;

  private static X86DecodeResult Invalid(ReadOnlySpan<byte> bytes, ulong address)
    => Failure(X86Diagnostics.Invalid, Convert.ToHexString(bytes), Number(address), "protected32");

  private static X86DecodeResult Failure(DiagnosticDescriptor descriptor, params object[] values)
    => new(null, [Diagnostic.Create(descriptor, null, values)]);

  internal static string Number(ulong value) => $"0x{value:X}";

}
