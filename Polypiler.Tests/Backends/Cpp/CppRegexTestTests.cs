using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.IR;
using Polypiler.Tests.String;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>
/// The test of a regular expression in C++ (#3207): the forms, and node's answers from g++ in C++17,
/// C++20 and C++23.
/// </summary>
[TestFixture]
public sealed class CppRegexTestTests {

  private static readonly IrLocal _s = L("s", IrType.String);

  /// <summary>The subjects of <see cref="_boundaries"/>: the lengths around a count, the ends of the ranges and their neighbours, the ends of the bytes.</summary>
  private static readonly string[] _subjects = [
    "", "a", "ab", "abc", "abcg", "b", "aab", "xax", "\0", "\u007F", "\u0080", "\u00FF", "\u007F\u0080",
    "/", "0", "9", ":", "@", "F", "G", "`", "f", "g", "a\0", "12", "a1b22"
  ];

  /// <summary>Each pattern and, per subject of <see cref="_subjects"/>, what node v22.24.0 printed for <c>new RegExp(pattern).test(subject)</c>, 1 for true.</summary>
  private static readonly (string Pattern, string Flags, string Matches)[] _boundaries = [
    (@"^[a-f]{3,}$", "", "00010010000000000000000000"),
    (@"^[a-f]{0,}$", "", "11110110000000000000010000"),
    (@"^[a-f]{2}$", "", "00100000000000000000000000"),
    (@"[^a]", "", "00111111111111111111111111"),
    (@"^[\x80-\xff]*$", "", "10000000001100000000000000"),
    (@"^[^\x80-\xff]+$", "", "01111111110001111111111111"),
    (@"^[\0-\x7f]*$", "", "11111111110001111111111111"),
    (@"^[0-9A-Fa-f]*$", "", "11110110000000110010010011"),
    (@"^[^]*$", "", "11111111111111111111111111"),
    (@"^[]*$", "", "10000000000000000000000000"),
    (@"^[]+$", "", "00000000000000000000000000"),
    (@"^[\u20ac]*$", "", "10000000000000000000000000"),
    (@"\u20ac", "", "00000000000000000000000000"),
    (@"[\xff\u20ac]+", "", "00000000000100000000000000"),
    ("", "", "11111111111111111111111111"),
    ("^(?:a|)*$", "", "11000000000000000000000000"),
    ("^(a*)*$", "", "11000000000000000000000000"),
    ("^a|b$", "", "01111110000000000000000101"),
    ("(?:^|x)a(?:$|x)", "", "01000001000000000000000000"),
    ("(?:[0-9]+)", "", "00000000000000110000000011"),
    ("^(?:[a-f])+$", "", "01110110000000000000010000"),
    ("x*^a", "", "01111010000000000000000101"),
    (@"\d{2}", "", "00000000000000000000000011")
  ];

  private static IrModule Module(params (string Pattern, string Flags)[] patterns)
    => new("Patterns", [.. patterns.Select((row, index) => Function($"t{index}", IrType.Bool, [_s], new IrReturn(RegexOperations.Test(R(_s), row.Pattern, row.Flags))))]);

  private static string Source(params string[] patterns) => CppEmitter.Emit(Module([.. patterns.Select(pattern => (pattern, ""))]))[1].Content;

  /// <summary>A C++ string of a text of units up to U+00FF, each a byte.</summary>
  private static string Literal(string text) => "std::string(\"" + string.Concat(text.Select(unit => "\\" + Convert.ToString(unit, 8).PadLeft(3, '0'))) + $"\", {text.Length})";

  /// <summary>The program of every pattern on every subject, in every standard, against the recorded answers.</summary>
  private static void AssertMatches(IReadOnlyList<(string Pattern, string Flags, string Matches)> table, IReadOnlyList<string> subjects) {
    // A std::string of the backend holds one code unit per byte.
    var held = Enumerable.Range(0, subjects.Count).Where(index => subjects[index].All(unit => unit <= 0xFF)).ToList();
    var driver = new StringBuilder("#include \"patterns.hpp\"\n#include <cstdio>\nint main() {\n  const std::string subjects[] = {")
      .AppendJoin(", ", held.Select(index => Literal(subjects[index]))).Append("};\n");
    for (var row = 0; row < table.Count; ++row)
      driver.Append($"  for (const auto& subject : subjects)\n    std::putchar(patterns::t{row}(subject) ? '1' : '0');\n  std::putchar('\\n');\n");

    driver.Append("}\n");
    CompileAndRunAllStandards(Module([.. table.Select(row => (row.Pattern, row.Flags))]), driver.ToString(), output => Assert.That(
      table.Zip(output.ReplaceLineEndings("\n").Split('\n'), (row, line) => (row.Pattern, row.Flags, line)),
      Is.EqualTo(table.Select(row => (row.Pattern, row.Flags, string.Concat(held.Select(index => row.Matches[index])))))));
  }

  /// <summary>Test design 1: the table node answered for #1399, the patterns of the Cipher corpus first.</summary>
  [Test, Category("Slow")]
  public void Program_MatchesWhatNodeMatches_InEveryStandard() => AssertMatches(RegularExpressionTestTests.NodeTable, RegularExpressionTestTests.NodeSubjects);

  /// <summary>Test design 4 to 7: the lengths, the units and the sets at their ends, and repetitions of nothing.</summary>
  [Test, Category("Slow")]
  public void Boundaries_MatchWhatNodeMatches_InEveryStandard() => AssertMatches(_boundaries, _subjects);

  [TestCase("^[0-9A-Fa-f]*$", "return ply_all_units(s, 0, ply_units1);")]
  [TestCase("^[0-9A-Fa-f]+$", "return ply_all_units(s, 1, ply_units1);")]
  [TestCase("^(?:[0-9A-Fa-f]){3,}?$", "return ply_all_units(s, 3, ply_units1);")]
  [TestCase("[A-Za-z]", "return ply_any_unit(s, ply_units1);")]
  [TestCase("([A-Za-z])+", "return ply_any_unit(s, ply_units1);")]
  [TestCase("^a", "return ply_regex_test(s, ply_regex1, ply_regex1_units);")]
  [TestCase("a$", "return ply_regex_test(s, ply_regex1, ply_regex1_units);")]
  [TestCase("^a{2}$", "return ply_regex_test(s, ply_regex1, ply_regex1_units);")]
  [TestCase("^a+b*$", "return ply_regex_test(s, ply_regex1, ply_regex1_units);")]
  [TestCase("^ab+$", "return ply_regex_test(s, ply_regex1, ply_regex1_units);")]
  [TestCase("ab+", "return ply_regex_test(s, ply_regex1, ply_regex1_units);")]
  [TestCase("a*", "return ply_regex_test(s, ply_regex1, ply_regex1_units);")]
  public void Form_IsALoopOverOneClass_OrTheWalkOfAProgram(string pattern, string form) {
    var source = Source(pattern);
    Assert.That(source, Does.Contain(form));
    Assert.That(source, Does.Not.Contain("std::regex"));
  }

  [TestCase("[0-9A-Fa-f]", "constexpr auto ply_units1 = [](char c) { const auto unit = static_cast<unsigned char>(c); return (unit >= '0' && unit <= '9') || (unit >= 'A' && unit <= 'F') || (unit >= 'a' && unit <= 'f'); };")]
  [TestCase("a", "constexpr auto ply_units1 = [](char c) { const auto unit = static_cast<unsigned char>(c); return unit == 'a'; };")]
  [TestCase("[^a]", "constexpr auto ply_units1 = [](char c) { const auto unit = static_cast<unsigned char>(c); return unit <= 0x60 || unit >= 'b'; };")]
  [TestCase("[^]", "constexpr auto ply_units1 = [](char) { return true; };")]
  [TestCase("[]", "constexpr auto ply_units1 = [](char) { return false; };")]
  [TestCase("\u20AC", "constexpr auto ply_units1 = [](char) { return false; };")]
  public void Class_IsAPredicateOfTheBytesItHolds(string pattern, string predicate) => Assert.That(Source(pattern), Does.Contain(predicate + "\n"));

  /// <summary>Test design 8: one declaration per class and per program, whatever tests them.</summary>
  [Test]
  public void Declarations_AreWrittenOnce() {
    var source = Source("^[a-f]*$", "^[a-f]+$", "[a-f]", "^ab$", "^(?:ab)$", "[0-9]");
    Assert.That(source.Split("constexpr auto ply_units"), Has.Length.EqualTo(3));
    Assert.That(source.Split("> ply_regex1 = "), Has.Length.EqualTo(2));
    Assert.That(source, Does.Not.Contain("ply_regex2"));
  }

  [Test]
  public void Program_IsAConstantTable() {
    var source = Source("^(?:aa|b)$");
    Assert.That(source, Does.Contain("constexpr std::array<PlyRegexOp, 8> ply_regex1 = {{{PlyRegexOp::Start, 0, 0}, {PlyRegexOp::Split, 2, 5}, {PlyRegexOp::Unit, 0, 0}, {PlyRegexOp::Unit, 0, 0}, {PlyRegexOp::Jump, 6, 0}, {PlyRegexOp::Unit, 1, 0}, {PlyRegexOp::End, 0, 0}, {PlyRegexOp::Match, 0, 0}}};\n"));
    Assert.That(source, Does.Contain("constexpr std::array<PlyUnitSet, 2> ply_regex1_units = {{{{0x0ULL, 0x200000000ULL, 0x0ULL, 0x0ULL}}, {{0x0ULL, 0x400000000ULL, 0x0ULL, 0x0ULL}}}};\n"));
    Assert.That(Source("^$"), Does.Contain("constexpr std::array<PlyUnitSet, 0> ply_regex1_units = {};\n"));
  }

  /// <summary>Test design 8: a global's initializer runs a test, so its tables stand before it.</summary>
  [Test, Category("Slow")]
  public void InitializerOfAGlobal_TestsAPattern() {
    var one = new IrGlobal("one", IrType.Bool, RegexOperations.Test(new IrStrConst("0f"), "^[0-9a-f]+$", ""));
    var two = new IrGlobal("two", IrType.Bool, RegexOperations.Test(new IrStrConst("ba"), "ab", ""));
    var module = new IrModule("Patterns", [Function("both", IrType.Bool, [], new IrReturn(new IrConditional(new IrGlobalRef(one), new IrUnary(IrUnaryOp.LogicalNot, new IrGlobalRef(two)), B(false))))]) { Globals = [one, two] };
    CompileAndRunAllStandards(module, "#include \"patterns.hpp\"\n#include <cstdio>\nint main() { std::puts(patterns::both() ? \"yes\" : \"no\"); }\n", output => Assert.That(output.Trim(), Is.EqualTo("yes")));
  }

  /// <summary>Test design 2 and 3: the last program that fits, and the first that does not.</summary>
  [Test, Category("Slow")]
  public void TooManyStates_AreRefused() {
    CompileAndRunAllStandards(Module(("a{4095}", "")), """
      #include "patterns.hpp"
      #include <cstdio>
      int main() { std::printf("%d%d", patterns::t0(std::string(4094, 'a')), patterns::t0("b" + std::string(4095, 'a'))); }
      """, output => Assert.That(output, Is.EqualTo("01")));
    foreach (var pattern in new[] { "a{4096}", "^(?:ab){3000}$" }) {
      var module = Module((pattern, ""));
      Assert.That(CppEmitter.Check(module).Select(problem => (problem.Code, problem.Message)), Is.EqualTo(new[] { (CppEmitter.UnsupportedIntrinsicCode, "intrinsic 'RegexTest' cannot be emitted as C++") }));
      Assert.That(() => CppEmitter.Emit(module), Throws.ArgumentException);
    }
  }

}
