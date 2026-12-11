using System;
using System.Linq;
using Polypiler.Core.Frontends.X86;
using Polypiler.Core.Verification.Fuzzing;

namespace Polypiler.Tooling.Fuzz;

/// <summary>Checks the protected32 decoder's instruction and diagnostic contracts for arbitrary input under each of the 32 CPU feature sets.</summary>
public sealed class X86DecodeFuzzTarget : IFuzzTarget {

  private readonly X86Decoder _decoder = new();

  /// <inheritdoc/>
  public string Id => "x86-decode";

  /// <inheritdoc/>
  public void Execute(ReadOnlySpan<byte> input) {
    const ulong Address = 0xFFFFFFF8;
    for (var features = X86Features.None; features <= (X86Features)31; ++features)
      Check(input, Address, this._decoder.Decode(input, Address, X86Mode.Protected32, features));
  }

  /// <summary>Verifies that a decode result upholds the protected32 decoder contract for the input bytes.</summary>
  /// <param name="input">The raw bytes passed to the decoder.</param>
  /// <param name="address">The address passed to the decoder.</param>
  /// <param name="result">The decode result to verify.</param>
  /// <exception cref="InvalidOperationException">The result violates the decoder contract.</exception>
  public static void Check(ReadOnlySpan<byte> input, ulong address, X86DecodeResult result) {
    ArgumentNullException.ThrowIfNull(result);
    if (result.Instruction is { } instruction) {
      if (instruction.Address != address || instruction.Length is < 1 or > 15 || instruction.Length > input.Length
          || !input[..instruction.Length].SequenceEqual(instruction.Bytes.AsSpan()))
        throw new InvalidOperationException("Decoded length or bytes disagree with the input.");
      if (result.Diagnostics.Any(diagnostic => diagnostic.Code != "PLY3703"))
        throw new InvalidOperationException("The decoder returned an instruction and an unexpected diagnostic.");
      _ = instruction.ToString();
    } else if (result.Diagnostics.Length != 1 || result.Diagnostics[0].Code is not ("PLY3700" or "PLY3701" or "PLY3702" or "PLY3704" or "PLY3705"))
      throw new InvalidOperationException("The decoder refused bytes without an instruction diagnostic.");
  }

}
