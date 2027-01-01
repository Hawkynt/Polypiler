using System;
using Polypiler.Core.BinaryFormats.Pe;
using Polypiler.Core.Verification.Fuzzing;

namespace Polypiler.Tooling.Fuzz;

/// <summary>Exercises the PE/COFF reader and reports escaping exceptions as findings.</summary>
public sealed class PeCodecFuzzTarget : IFuzzTarget {

  /// <inheritdoc/>
  public string Id => "pe-codec";

  /// <inheritdoc/>
  public void Execute(ReadOnlySpan<byte> input) => _ = new PeCodec().Read(input.ToArray(), null);

}
