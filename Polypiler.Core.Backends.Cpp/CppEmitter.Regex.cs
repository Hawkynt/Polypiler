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
  /// class is the set of its bytes.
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

      if (ClassRun(program) is not { } run)
        return this.EmitRegexWalk(program, subject);

      var predicate = this.UnitPredicate(run.Bytes);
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
    private static (IReadOnlyList<(int Low, int High)> Bytes, int? Least)? ClassRun(RegexOperations.RegexProgram program) {
      var ops = program.Instructions;
      var at = ops[0].Op == StartOp ? 1 : 0;
      var anchored = at == 1;
      IReadOnlyList<(int Low, int High)>? bytes = null;

      bool TakesClass() {
        if (ops[at].Op != UnitOp)
          return false;

        var taken = BytesOf(program, ops[at]);
        if (bytes is not null && !bytes.SequenceEqual(taken))
          return false;

        bytes = taken;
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
        return repeats && ops[at].Op == EndOp && ops[at + 1].Op == MatchOp ? (bytes!, least) : null;

      return least == 1 && ops[at].Op == MatchOp ? (bytes!, null) : null;
    }

    /// <summary>The bytes of a class: its sorted ranges as far as a byte goes.</summary>
    private static List<(int Low, int High)> BytesOf(RegexOperations.RegexProgram program, (byte Op, int First, int Second) unit)
      => [.. program.Ranges.Skip(unit.First).Take(unit.Second - unit.First).Where(range => range.Low <= 0xFF).Select(range => ((int)range.Low, Math.Min((int)range.High, 0xFF)))];

    /// <summary>The name of the predicate of a class, which is declared at its first use.</summary>
    private string UnitPredicate(IReadOnlyList<(int Low, int High)> bytes) {
      static string Unit(int unit) => char.IsAsciiLetterOrDigit((char)unit) ? $"'{(char)unit}'" : $"0x{unit:X2}";

      // A comparison that is true of every unsigned char would be a warning.
      var condition = bytes switch {
        [] => "false",
        [(0, 0xFF)] => "true",
        _ => string.Join(" || ", bytes.Select(range => range switch {
          var (low, high) when low == high => $"unit == {Unit(low)}",
          (0, var high) => $"unit <= {Unit(high)}",
          (var low, 0xFF) => $"unit >= {Unit(low)}",
          var (low, high) when bytes.Count == 1 => $"unit >= {Unit(low)} && unit <= {Unit(high)}",
          var (low, high) => $"(unit >= {Unit(low)} && unit <= {Unit(high)})"
        }))
      };
      if (this._unitPredicates.TryGetValue(condition, out var name))
        return name;

      name = "ply_units" + (this._unitPredicates.Count + 1).ToString(CultureInfo.InvariantCulture);
      this._unitPredicates.Add(condition, name);
      this._regexDeclarations.Append("constexpr auto ").Append(name).Append(condition is "true" or "false"
        ? $" = [](char) {{ return {condition}; }};\n"
        : $" = [](char c) {{ const auto unit = static_cast<unsigned char>(c); return {condition}; }};\n");
      return name;
    }

    /// <summary>The walk of a program, whose tables are declared at its first use: the instructions, and one set of 256 bits per distinct class.</summary>
    private string EmitRegexWalk(RegexOperations.RegexProgram program, string subject) {
      var sets = new List<string>();
      int SetOf((byte Op, int First, int Second) unit) {
        var words = new ulong[4];
        foreach (var (low, high) in BytesOf(program, unit))
          for (var value = low; value <= high; ++value)
            words[value >> 6] |= 1UL << (value & 63);

        var set = $"{{{{{string.Join(", ", words.Select(word => $"0x{word:X}ULL"))}}}}}";
        var known = sets.IndexOf(set);
        if (known >= 0)
          return known;

        sets.Add(set);
        return sets.Count - 1;
      }

      var ops = string.Join(", ", program.Instructions.Select(op => {
        var (first, second) = op.Op == UnitOp ? (SetOf(op), 0) : (op.First, op.Second);
        return string.Create(CultureInfo.InvariantCulture, $"{{PlyRegexOp::{_regexOps[op.Op]}, {first}, {second}}}");
      }));
      var units = string.Join(", ", sets);
      this.UseHelper(CppHelpers.RegexTest);
      if (!this._regexPrograms.TryGetValue((ops, units), out var name)) {
        name = "ply_regex" + (this._regexPrograms.Count + 1).ToString(CultureInfo.InvariantCulture);
        this._regexPrograms.Add((ops, units), name);
        this._regexDeclarations
          .Append(CultureInfo.InvariantCulture, $"constexpr std::array<PlyRegexOp, {program.Instructions.Count}> {name} = {{{{{ops}}}}};\n")
          .Append(CultureInfo.InvariantCulture, $"constexpr std::array<PlyUnitSet, {sets.Count}> {name}_units = ")
          .Append(sets.Count == 0 ? "{};\n" : $"{{{{{units}}}}};\n");
      }

      return $"{CppHelpers.RegexTest}({subject}, {name}, {name}_units)";
    }

  }

}
