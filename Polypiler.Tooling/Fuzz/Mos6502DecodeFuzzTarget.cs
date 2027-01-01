using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core;
using Polypiler.Core.MachineSemantics.Mos6502;
using Polypiler.Core.MachineSemantics.Ports;
using Polypiler.Core.Verification.Fuzzing;

namespace Polypiler.Tooling.Fuzz;

/// <summary>
/// The 6502 decoder on any bytes (#1018), placed at <c>$C000</c> and swept to their end: it gives instructions
/// and at most one diagnostic, <c>PLY3410</c> or <c>PLY3411</c>, never an exception, and every instruction lies
/// within the bytes.
/// </summary>
public sealed class Mos6502DecodeFuzzTarget : IFuzzTarget {

  private const ushort Start = 0xC000;

  /// <inheritdoc/>
  public string Id => "mos6502-decode";

  /// <inheritdoc/>
  public void Execute(ReadOnlySpan<byte> input) {
    if (input.IsEmpty)
      return;

    var bytes = input[..Math.Min(input.Length, 0x4000)].ToArray();
    var source = new Bytes(bytes);
    var sink = new DiagnosticBag();
    var end = (ushort)(Start + bytes.Length - 1);
    var instructions = new Mos6502Decoder().Sweep(source, Start, end, sink);
    Check(instructions, sink.Items, end);
    _ = instructions.Select(instruction => DisassemblyFormatter.Format(instruction, source)).ToList();
  }

  /// <summary>Fails a sweep that reported more than one diagnostic, one other than <c>PLY3410</c> or <c>PLY3411</c>, or an instruction beyond the last byte.</summary>
  /// <param name="instructions">The instructions of the sweep.</param>
  /// <param name="diagnostics">Its diagnostics.</param>
  /// <param name="end">The address of the last byte.</param>
  /// <exception cref="InvalidOperationException">The result breaks the decoder's contract.</exception>
  public static void Check(IReadOnlyList<Mos6502Instruction> instructions, IReadOnlyList<Diagnostic> diagnostics, ushort end) {
    ArgumentNullException.ThrowIfNull(instructions);
    ArgumentNullException.ThrowIfNull(diagnostics);
    if (diagnostics.Count > 1 || diagnostics.Any(item => item.Code is not ("PLY3410" or "PLY3411")))
      throw new InvalidOperationException($"the sweep reported {string.Join(", ", diagnostics.Select(item => item.Code))}");
    if (instructions.Any(instruction => instruction.Address + instruction.Length - 1 > end))
      throw new InvalidOperationException("an instruction reaches beyond the bytes");
  }

  private sealed class Bytes(byte[] content) : IMachineCodeSource {

    public byte? ByteAt(ulong address) => address >= Start && address - Start < (ulong)content.Length ? content[address - Start] : null;

  }

}
