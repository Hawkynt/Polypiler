using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

public static partial class CppEmitter {

  /// <summary>
  /// The test of a regular expression (#3207). A pattern that is a run of one class is a loop over the text
  /// with a predicate of the class; any other pattern is the program of <see cref="RegexOperations.ToProgram"/>
  /// in constant tables, whose states one helper walks all at once. <c>std::regex</c> would compile the pattern
  /// when the program runs, by the rules of a locale. A <c>std::string</c> holds one code unit per byte, so a
  /// class is the set of its bytes; for a <c>std::u16string</c> it is the ranges of its units (#4078).
  /// </summary>
  private sealed partial class Writer {

    private const byte MatchOp = 0;
    private const byte StartOp = 1;
    private const byte EndOp = 2;
    private const byte UnitOp = 3;
    private const byte JumpOp = 4;
    private const byte SplitOp = 5;

    private static readonly string[] _regexOps = ["Match", "Start", "End", "Unit", "Jump", "Split"];

    /// <summary>The names of the predicates of classes, by their condition.</summary>
    private readonly Dictionary<string, string> _unitPredicates = new(StringComparer.Ordinal);

    /// <summary>The names of the programs, by their tables.</summary>
    private readonly Dictionary<(string Program, string Units), string> _regexPrograms = [];

    /// <summary>The declarations of both, in the order of their first use.</summary>
    private readonly StringBuilder _regexDeclarations = new();

    private string EmitRegexTest(IrIntrinsic intrinsic, string subject) {
      var (pattern, flags) = RegexOperations.Of(intrinsic);
      if (RegexOperations.ToProgram(pattern, flags) is not { } program)
        return this.ReportUnsupportedIntrinsic(intrinsic.Op);

      if (this.ClassRun(program) is not { } run)
        return this.EmitRegexWalk(program, subject);

      var predicate = this.UnitPredicate(run.Units);
      // A text of one unit is in the class as its unit is.
      if (run.Least is null or 0 or 1 && intrinsic.Arguments[0] is IrIntrinsic { Op: IrIntrinsicOp.StrFromCodeUnit } text)
        return $"{predicate}(static_cast<{(this._isWide ? "char16_t" : "char")}>({this.EmitAlone(text.Arguments[0])}))";

      if (run.Least is not { } least) {
        this.UseHelper(CppHelpers.AnyUnit);
        return $"{CppHelpers.AnyUnit}({subject}, {predicate})";
      }

      this.UseHelper(CppHelpers.AllUnits);
      return $"{CppHelpers.AllUnits}({subject}, {least.ToString(CultureInfo.InvariantCulture)}, {predicate})";
    }

    /// <summary>
    /// The class of a program that asks for one unit of it anywhere (<c>c</c>, <c>c+</c>: no least length), or for
    /// nothing else in the whole text, at least so many (<c>^c*$</c>, <c>^c+$</c>, <c>^c{n,}$</c>);
    /// <see langword="null"/> for any other program.
    /// </summary>
    private (IReadOnlyList<(int Low, int High)> Units, int? Least)? ClassRun(RegexOperations.RegexProgram program) {
      var ops = program.Instructions;
      var at = ops[0].Op == StartOp ? 1 : 0;
      var anchored = at == 1;
      IReadOnlyList<(int Low, int High)>? units = null;

      bool TakesClass() {
        if (ops[at].Op != UnitOp)
          return false;

        var taken = this.UnitsOf(program, ops[at]);
        if (units is not null && !units.SequenceEqual(taken))
          return false;

        units = taken;
        ++at;
        return true;
      }

      var least = 0;
      while (TakesClass())
        ++least;

      // Behind a split stands at least one more instruction and the match.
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

    /// <summary>The largest unit a string of the module can hold.</summary>
    private int LargestUnit => this._isWide ? char.MaxValue : CppTextUnits.Largest;

    /// <summary>The units of a class: its sorted ranges as far as a unit of the module's strings goes.</summary>
    private List<(int Low, int High)> UnitsOf(RegexOperations.RegexProgram program, (byte Op, int First, int Second) unit)
      => [.. program.Ranges.Skip(unit.First).Take(unit.Second - unit.First).Where(range => range.Low <= this.LargestUnit).Select(range => ((int)range.Low, Math.Min((int)range.High, this.LargestUnit)))];

    /// <summary>The name of the predicate of a class, which is declared at its first use.</summary>
    private string UnitPredicate(IReadOnlyList<(int Low, int High)> units) {
      static string Unit(int unit) => char.IsAsciiLetterOrDigit((char)unit) ? $"'{(char)unit}'" : $"0x{unit:X2}";

      // A comparison that is true of every unit would be a warning.
      var condition = units switch {
        [] => "false",
        [(0, var all)] when all == this.LargestUnit => "true",
        _ => string.Join(" || ", units.Select(range => range switch {
          var (low, high) when low == high => $"unit == {Unit(low)}",
          (0, var high) => $"unit <= {Unit(high)}",
          var (low, high) when high == this.LargestUnit => $"unit >= {Unit(low)}",
          var (low, high) when units.Count == 1 => $"unit >= {Unit(low)} && unit <= {Unit(high)}",
          var (low, high) => $"(unit >= {Unit(low)} && unit <= {Unit(high)})"
        }))
      };
      if (this._unitPredicates.TryGetValue(condition, out var name))
        return name;

      name = "ply_units" + (this._unitPredicates.Count + 1).ToString(CultureInfo.InvariantCulture);
      this._unitPredicates.Add(condition, name);
      this._regexDeclarations.Append("constexpr auto ").Append(name).Append(condition is "true" or "false"
        ? $" = []({(this._isWide ? "char16_t" : "char")}) {{ return {condition}; }};\n"
        : this._isWide ? $" = [](char16_t unit) {{ return {condition}; }};\n"
        : $" = [](char c) {{ const auto unit = static_cast<unsigned char>(c); return {condition}; }};\n");
      return name;
    }

    /// <summary>The walk of a program, whose tables are declared at its first use: the instructions, and one set of 256 bits per distinct class.</summary>
    private string EmitRegexWalk(RegexOperations.RegexProgram program, string subject) {
      if (this._isWide)
        return this.EmitWideRegexWalk(program, subject);

      var sets = new List<string>();
      int SetOf((byte Op, int First, int Second) unit) {
        var words = new ulong[4];
        foreach (var (low, high) in this.UnitsOf(program, unit))
          for (var value = low; value <= high; ++value)
            words[value >> 6] |= 1UL << (value & 63);

        var set = $"{{{{{string.Join(", ", words.Select(word => $"0x{word:X}ULL"))}}}}}";
        var known = sets.IndexOf(set);
        if (known >= 0)
          return known;

        sets.Add(set);
        return sets.Count - 1;
      }

      var ops = RegexOps(program, op => op.Op == UnitOp ? (SetOf(op), 0) : (op.First, op.Second));
      return this.WalkRegex(ops, program.Instructions.Count, "PlyUnitSet", sets, subject);
    }

    /// <summary>The walk over units of 16 bits: the instruction of a class names its ranges in the second table.</summary>
    private string EmitWideRegexWalk(RegexOperations.RegexProgram program, string subject)
      => this.WalkRegex(RegexOps(program, op => (op.First, op.Second)), program.Instructions.Count, "PlyUnitRange",
        [.. program.Ranges.Select(range => string.Create(CultureInfo.InvariantCulture, $"{{0x{(int)range.Low:X}, 0x{(int)range.High:X}}}"))], subject);

    private static string RegexOps(RegexOperations.RegexProgram program, Func<(byte Op, int First, int Second), (int First, int Second)> operands)
      => string.Join(", ", program.Instructions.Select(op => {
        var (first, second) = operands(op);
        return string.Create(CultureInfo.InvariantCulture, $"{{PlyRegexOp::{_regexOps[op.Op]}, {first}, {second}}}");
      }));

    /// <summary>The call of the helper that walks a program, with its two tables.</summary>
    private string WalkRegex(string ops, int count, string entry, IReadOnlyList<string> entries, string subject) {
      var units = string.Join(", ", entries);
      this.UseHelper(CppHelpers.RegexTest);
      if (!this._regexPrograms.TryGetValue((ops, units), out var name)) {
        name = "ply_regex" + (this._regexPrograms.Count + 1).ToString(CultureInfo.InvariantCulture);
        this._regexPrograms.Add((ops, units), name);
        this._regexDeclarations
          .Append(CultureInfo.InvariantCulture, $"constexpr std::array<PlyRegexOp, {count}> {name} = {{{{{ops}}}}};\n")
          .Append(CultureInfo.InvariantCulture, $"constexpr std::array<{entry}, {entries.Count}> {name}_units = ")
          .Append(entries.Count == 0 ? "{};\n" : $"{{{{{units}}}}};\n");
      }

      return $"{CppHelpers.RegexTest}({subject}, {name}, {name}_units)";
    }

  }

}
