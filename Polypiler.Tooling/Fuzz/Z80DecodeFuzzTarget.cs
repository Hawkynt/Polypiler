using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core;
using Polypiler.Core.MachineSemantics.Ports;
using Polypiler.Core.MachineSemantics.Z80;
using Polypiler.Core.Verification.Fuzzing;

namespace Polypiler.Tooling.Fuzz;

/// <summary>
/// The Z80 decoder on any bytes (#1052), placed at <c>$8000</c> and swept to their end: it gives instructions and
/// at most one diagnostic, <c>PLY3501</c>, <c>PLY3502</c> or <c>PLY3503</c>, never an exception, and every
/// instruction lies within the bytes and formats.
/// </summary>
public sealed class Z80DecodeFuzzTarget : IFuzzTarget {

  private const ushort Start = 0x8000;

  /// <inheritdoc/>
  public string Id => "z80-decode";

  /// <inheritdoc/>
  public void Execute(ReadOnlySpan<byte> input) {
    if (input.IsEmpty)
      return;

    var bytes = input[..Math.Min(input.Length, 0x4000)].ToArray();
    var sink = new DiagnosticBag();
    var end = (ushort)(Start + bytes.Length - 1);
    var instructions = new Z80Decoder().Sweep(new Bytes(bytes), Start, end, sink);
    Check(instructions, sink.Items, end);
    _ = instructions.Select(Z80Formatter.Format).ToList();
  }

  /// <summary>Fails a sweep that reported more than one diagnostic, one other than <c>PLY3501</c> to <c>PLY3503</c>, or an instruction beyond the last byte.</summary>
  /// <param name="instructions">The instructions of the sweep.</param>
  /// <param name="diagnostics">Its diagnostics.</param>
  /// <param name="end">The address of the last byte.</param>
  /// <exception cref="InvalidOperationException">The result breaks the decoder's contract.</exception>
  public static void Check(IReadOnlyList<Z80Instruction> instructions, IReadOnlyList<Diagnostic> diagnostics, ushort end) {
    ArgumentNullException.ThrowIfNull(instructions);
    ArgumentNullException.ThrowIfNull(diagnostics);
    if (diagnostics.Count > 1 || diagnostics.Any(item => item.Code is not ("PLY3501" or "PLY3502" or "PLY3503")))
      throw new InvalidOperationException($"the sweep reported {string.Join(", ", diagnostics.Select(item => item.Code))}");
    if (instructions.Any(instruction => instruction.Address + instruction.Length - 1 > end))
      throw new InvalidOperationException("an instruction reaches beyond the bytes");
  }

  private sealed class Bytes(byte[] content) : IMachineCodeSource {

    public byte? ByteAt(ulong address) => address >= Start && address - Start < (ulong)content.Length ? content[address - Start] : null;

  }

}
