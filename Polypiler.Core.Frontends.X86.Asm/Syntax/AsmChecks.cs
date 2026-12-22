using System;
using System.Collections.Generic;

namespace Polypiler.Core.Frontends.X86.Asm.Syntax;

/// <summary>
/// The checks of a parsed file that no line shows alone, as NASM makes them: a register only
/// <c>bits 64</c> has (NASM: "instruction not supported in 32-bit mode"), a 16-bit address under
/// <c>bits 64</c>, a symbol defined twice, a symbol used and never defined. The mode starts at 16
/// bits, NASM's default for flat binaries; a local label (<c>.name</c>) belongs to the last label
/// before it that is not local (NASM manual 3.9).
/// </summary>
public static class AsmChecks {

  /// <summary>Checks a parsed file.</summary>
  /// <param name="listing">The file.</param>
  /// <exception cref="X86AsmException">The first line that fails a check.</exception>
  public static void Check(AsmListing listing) {
    ArgumentNullException.ThrowIfNull(listing);
    var defined = new Dictionary<string, int>(StringComparer.Ordinal);
    var scope = "";
    foreach (var line in listing.Lines) {
      if (line.Label is { } label) {
        var name = Scoped(label, ref scope);
        if (!defined.TryAdd(name, line.At.Line))
          throw new X86AsmException(AsmDiagnostics.Symbol, line.At, line.At.Line, $"symbol '{name}' is defined twice (first at line {defined[name]})");
      }

      if (line.Statement is AsmSymbols { Directive: "extern" } externs)
        foreach (var name in externs.Names)
          defined.TryAdd(name, line.At.Line);
    }

    var bits = 16;
    scope = "";
    foreach (var line in listing.Lines) {
      if (line.Label is { } label)
        Scoped(label, ref scope);

      var check = new LineCheck(line, defined, scope, bits);
      if (line.Statement is { } statement)
        bits = check.Statement(statement);
    }
  }

  /// <summary>The full name of a label a line defines; a label that is not local opens the scope of the local ones after it.</summary>
  private static string Scoped(string name, ref string scope) {
    if (name.StartsWith('.') && !name.StartsWith("..", StringComparison.Ordinal))
      return scope + name;

    if (!name.StartsWith("..", StringComparison.Ordinal))
      scope = name;

    return name;
  }

  private readonly struct LineCheck(AsmLine line, Dictionary<string, int> defined, string scope, int bits) {

    /// <summary>Checks a statement; the mode after it.</summary>
    public int Statement(AsmStatement statement) {
      switch (statement) {
        case AsmBits mode:
          return mode.Bits;
        case AsmInstruction instruction:
          foreach (var operand in instruction.Operands)
            this.Operand(operand);
          break;
        case AsmData data:
          foreach (var item in data.Items)
            this.Expression(item);
          break;
        case AsmReserve reserve:
          this.Expression(reserve.Count);
          break;
        case AsmEqu equ:
          this.Expression(equ.Value);
          break;
        case AsmTimes times:
          this.Expression(times.Count);
          this.Statement(times.Body);
          break;
        case AsmOrg org:
          this.Expression(org.Origin);
          break;
        case AsmAlign align:
          this.Expression(align.Boundary);
          if (align.Fill is { } fill)
            this.Statement(fill);
          break;
      }

      return bits;
    }

    private void Operand(AsmOperand operand) {
      switch (operand) {
        case AsmRegisterOperand register:
          this.Available(register.Name, register.At);
          break;
        case AsmImmediate immediate:
          this.Expression(immediate.Value);
          break;
        case AsmMemory memory:
          foreach (var register in new[] { memory.Base, memory.Index })
            if (register is not null) {
              this.Available(register, memory.At);
              if (bits == 64 && AsmTables.Registers[register].Width == 16)
                throw this.Error(memory.At, "16-bit addresses are not available in bits 64");
            }

          if (memory.Displacement is { } displacement)
            this.Expression(displacement);
          break;
      }
    }

    private void Available(string register, AsmPosition at) {
      if (bits != 64 && AsmTables.Registers[register].LongModeOnly)
        throw this.Error(at, $"register '{register}' is not available in bits {bits}");
    }

    private void Expression(AsmExpression expression) {
      switch (expression) {
        case AsmSymbolReference reference:
          var name = reference.Name.StartsWith('.') && !reference.Name.StartsWith("..", StringComparison.Ordinal) ? scope + reference.Name : reference.Name;
          if (!defined.ContainsKey(name))
            throw new X86AsmException(AsmDiagnostics.Symbol, reference.At, line.At.Line, $"symbol '{name}' is not defined");
          break;
        case AsmUnary unary:
          this.Expression(unary.Operand);
          break;
        case AsmBinary binary:
          this.Expression(binary.Left);
          this.Expression(binary.Right);
          break;
      }
    }

    private X86AsmException Error(AsmPosition at, string message) => new(AsmDiagnostics.Syntax, at, line.At.Line, message);

  }

}
