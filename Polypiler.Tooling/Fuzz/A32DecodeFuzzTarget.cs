using System;
using System.Linq;
using Polypiler.Core.Frontends.Arm32.Decoding;
using Polypiler.Core.Verification.Fuzzing;

namespace Polypiler.Tooling.Fuzz;

/// <summary>Checks the A32 decoder's instruction and diagnostic contracts for arbitrary input with and without the <c>idiv</c> feature.</summary>
public sealed class A32DecodeFuzzTarget : IFuzzTarget {

  private readonly ArmDecoder _decoder = new();

  /// <inheritdoc/>
  public string Id => "a32-decode";

  /// <inheritdoc/>
  public void Execute(ReadOnlySpan<byte> input) {
    const ulong Address = 0xFFFF_FFFC;
    foreach (var features in (ArmFeatures[])[ArmFeatures.None, ArmFeatures.Idiv])
      Check(input, Address, this._decoder.Decode(input, Address, ArmMode.Arm, features));
  }

  /// <summary>Verifies that a decode result upholds the A32 decoder contract for the input bytes.</summary>
  /// <param name="input">The raw bytes passed to the decoder.</param>
  /// <param name="address">The address passed to the decoder.</param>
  /// <param name="result">The decode result to verify.</param>
  /// <exception cref="InvalidOperationException">The result violates the decoder contract.</exception>
  public static void Check(ReadOnlySpan<byte> input, ulong address, ArmDecodeResult result) {
    ArgumentNullException.ThrowIfNull(result);
    if (result.Instruction is { } instruction) {
      if (input.Length < ArmInstruction.Size || instruction.Address != address || instruction.Length != ArmInstruction.Size
          || instruction.Encoding != (uint)(input[0] | input[1] << 8 | input[2] << 16 | input[3] << 24))
        throw new InvalidOperationException("Decoded address, length or encoding disagree with the input.");
      if (string.IsNullOrEmpty(instruction.Text) || instruction.Text != instruction.Text.Trim() || instruction.Target is > uint.MaxValue)
        throw new InvalidOperationException("The decoded instruction has no text or a target outside the address space.");
      var opaque = ArmGroups.IsOpaque(instruction.Group);
      if (opaque != (instruction.Mnemonic == ArmMnemonic.Opaque))
        throw new InvalidOperationException("The instruction's group and mnemonic disagree.");
      if (result.Diagnostics.Any(diagnostic => diagnostic.Code != "PLY3802") || opaque == result.Diagnostics.IsEmpty)
        throw new InvalidOperationException("The decoder returned an instruction with an unexpected diagnostic.");
    } else if (result.Diagnostics.Length != 1 || result.Diagnostics[0].Code is not ("PLY3800" or "PLY3801" or "PLY3803" or "PLY3805")
               || (result.Diagnostics[0].Code == "PLY3801") != input.Length < ArmInstruction.Size)
      throw new InvalidOperationException("The decoder refused bytes without an instruction diagnostic.");
  }

}
