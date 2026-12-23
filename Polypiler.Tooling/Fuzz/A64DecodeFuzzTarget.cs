using System;
using System.Linq;
using Polypiler.Core.Frontends.AArch64.Decoding;
using Polypiler.Core.Verification.Fuzzing;

namespace Polypiler.Tooling.Fuzz;

/// <summary>Checks the A64 decoder's instruction and diagnostic contracts for arbitrary input with and without the CRC feature.</summary>
public sealed class A64DecodeFuzzTarget : IFuzzTarget {

  private readonly A64Decoder _decoder = new();

  /// <inheritdoc/>
  public string Id => "a64-decode";

  /// <inheritdoc/>
  public void Execute(ReadOnlySpan<byte> input) {
    const ulong Address = 0xFFFF_FFFF_FFFF_FFFC;
    foreach (var features in (A64Features[])[A64Features.None, A64Features.Crc])
      Check(input, Address, this._decoder.Decode(input, Address, features));
  }

  /// <summary>Verifies that a decode result upholds the A64 decoder contract for the input bytes.</summary>
  /// <param name="input">The raw bytes passed to the decoder.</param>
  /// <param name="address">The address passed to the decoder.</param>
  /// <param name="result">The decode result to verify.</param>
  /// <exception cref="InvalidOperationException">The result violates the decoder contract.</exception>
  public static void Check(ReadOnlySpan<byte> input, ulong address, A64DecodeResult result) {
    ArgumentNullException.ThrowIfNull(result);
    if (result.Instruction is { } instruction) {
      if (input.Length < A64Instruction.Length || instruction.Address != address
          || instruction.Encoding != (uint)(input[0] | input[1] << 8 | input[2] << 16 | input[3] << 24))
        throw new InvalidOperationException("Decoded address or encoding disagree with the input.");
      if (string.IsNullOrEmpty(instruction.Alias) || instruction.Alias != instruction.Alias.Trim())
        throw new InvalidOperationException("The decoded instruction has no text.");
      var opaque = A64Groups.IsOpaque(instruction.Group);
      if (opaque != (instruction.Mnemonic == A64Mnemonic.Opaque || instruction.Group == "crc"))
        throw new InvalidOperationException("The instruction's group and mnemonic disagree.");
      if (result.Diagnostics.Any(diagnostic => diagnostic.Code != "PLY3852") || opaque != !result.Diagnostics.IsEmpty)
        throw new InvalidOperationException("The decoder returned an instruction with an unexpected diagnostic.");
    } else if (result.Diagnostics.Length != 1 || result.Diagnostics[0].Code is not ("PLY3850" or "PLY3851" or "PLY3853")
               || (result.Diagnostics[0].Code == "PLY3851") != input.Length < A64Instruction.Length)
      throw new InvalidOperationException("The decoder refused bytes without an instruction diagnostic.");
  }

}
