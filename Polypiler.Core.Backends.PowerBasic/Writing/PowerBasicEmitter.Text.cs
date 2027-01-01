using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Polypiler.Core.Backends.PowerBasic.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.PowerBasic;

public static partial class PowerBasicEmitter {

  /// <summary>The most units of a class a test writes out as its set.</summary>
  public const int LargestUnitSet = 200;

  /// <summary>The most arguments PB-Compiler takes in one <c>CHR$</c>.</summary>
  private const int LargestChrList = 64;

  private sealed partial class Writer {

    private const byte StartOp = 1;
    private const byte EndOp = 2;
    private const byte UnitOp = 3;
    private const byte JumpOp = 4;
    private const byte SplitOp = 5;
    private const byte MatchOp = 0;

    /// <summary>
    /// The test of a regular expression whose program is one class (#3742): anywhere in the text
    /// (<c>c</c>, <c>c+</c>) through <see cref="PowerBasicHelpers.AnyIn"/>, or the whole text, at least so
    /// many units (<c>^c*$</c>, <c>^c+$</c>, <c>^c{n,}$</c>), through <see cref="PowerBasicHelpers.AllIn"/>.
    /// A PowerBASIC string holds bytes, so the class is the set of its units up to 255.
    /// </summary>
    private PbExpression RegexTest(IrIntrinsic intrinsic, PbExpression subject) {
      var (pattern, flags) = RegexOperations.Of(intrinsic);
      if (RegexOperations.ToProgram(pattern, flags) is not { } program || ClassRun(program) is not { } run || UnitSet(run.Units) is not { } set)
        return this.Inexpressible($"RegexTest of /{pattern}/{flags}");

      return run.Least is { } least
        ? this.CallHelper(PowerBasicHelpers.AllIn, subject, set, new PbInteger(least))
        : this.CallHelper(PowerBasicHelpers.AnyIn, subject, set);
    }

    /// <summary>
    /// The units of a program that asks for one unit of a class anywhere (no least length), or for nothing
    /// but the class in the whole text, at least so many; <see langword="null"/> for any other program.
    /// It reads the program as the C++ backend does (#3207).
    /// </summary>
    internal static (IReadOnlyList<int> Units, int? Least)? ClassRun(RegexOperations.RegexProgram program) {
      var ops = program.Instructions;
      var at = ops[0].Op == StartOp ? 1 : 0;
      var anchored = at == 1;
      List<int>? units = null;

      bool TakesClass() {
        if (ops[at].Op != UnitOp)
          return false;

        var taken = UnitsOf(program, ops[at]);
        if (units is not null && !units.SequenceEqual(taken))
          return false;

        units = taken;
        ++at;
        return true;
      }

      var least = 0;
      while (TakesClass())
        ++least;

      var repeats = ops[at].Op == SplitOp;
      if (repeats) {
        var loop = at++;
        if (!TakesClass() || ops[at] != (JumpOp, loop, 0))
          return null;

        ++at;
      }

      if (anchored)
        return repeats && ops[at].Op == EndOp && ops[at + 1].Op == MatchOp ? (units!, least) : null;

      return least == 1 && ops[at].Op == MatchOp ? (units!, null) : null;
    }

    /// <summary>The units of a class up to 255, in order.</summary>
    private static List<int> UnitsOf(RegexOperations.RegexProgram program, (byte Op, int First, int Second) unit)
      => [.. program.Ranges.Skip(unit.First).Take(unit.Second - unit.First).Where(range => range.Low <= 0xFF)
        .SelectMany(range => Enumerable.Range(range.Low, Math.Min((int)range.High, 0xFF) - range.Low + 1))];

    /// <summary>
    /// A set of units as a string: the printable ones but the quote in a literal, the others in
    /// <c>CHR$</c>, <see cref="LargestChrList"/> to a call; <see langword="null"/> for more than <see cref="LargestUnitSet"/> units. An empty set
    /// is the empty string, in which no unit is.
    /// </summary>
    internal static PbExpression? UnitSet(IReadOnlyList<int> units) {
      if (units.Count > LargestUnitSet)
        return null;

      var printable = new StringBuilder();
      var others = new List<PbExpression>();
      foreach (var unit in units)
        if (unit is >= 32 and <= 126 and not '"')
          printable.Append((char)unit);
        else
          others.Add(new PbInteger(unit));

      var parts = others.Chunk(LargestChrList).Select(PbExpression (chunk) => new PbCall(new PbName("CHR$"), chunk));
      if (printable.Length > 0 || others.Count == 0)
        parts = parts.Prepend(new PbString(printable.ToString()));
      return parts.Aggregate((left, right) => new PbBinary(left, "+", right));
    }

  }

}
