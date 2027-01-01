using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Core.IR.Interpreter;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>
/// Parts of texts that are only parsed (#4675) and the clamps of their bounds (#4676): the form of the C++, and its values
/// in every standard against the interpreter of the IR on the same source.
/// </summary>
[TestFixture]
public sealed class CppParsedTextTests {

  private const string Digits = "std::string_view(s).substr(static_cast<std::size_t>(i), 2)";
  private const string Clamped = "substr(static_cast<std::size_t>(std::min<std::int32_t>(";

  private static readonly IrLocal _s = L("s", IrType.String);
  private static readonly IrLocal _n = L("n", IrType.I32);
  private static readonly IrLocal _i = L("i", IrType.I32);
  private static readonly IrLocal _t = L("t", IrType.F64);
  private static readonly IrGlobal _g = new("g", IrType.I32, I(1));

  private static IrIntrinsic Part(params IrExpr[] arguments) => new(IrIntrinsicOp.StrSubstring, IrType.String, arguments);

  private static IrIntrinsic Parsed(IrExpr text, IrExpr? radix = null) => new(IrIntrinsicOp.ParseIntEcma, IrType.F64, [text, radix ?? I(10)]);

  private static IrIntrinsic Size(IrLocal text) => new(IrIntrinsicOp.StrLength, IrType.I32, [R(text)]);

  private static IrIntrinsic Min(IrExpr one, IrExpr other) => new(IrIntrinsicOp.Min, IrType.I32, [one, other]);

  private static IrBinary Rest(IrLocal text, IrExpr start) => Bin(IrBinaryOp.Subtract, Size(text), start);

  private static IrModule Module(IrExpr value) => new("Parts", [
    Function("f", IrType.F64, [_s, _n], new IrReturn(value)),
    Function("next", IrType.I32, [_n], new IrGlobalAssign(_g, Bin(IrBinaryOp.Add, R(_n), I(1))), new IrReturn(R(_n))),
    Function("same", IrType.String, [_s], new IrReturn(R(_s)))
  ]) { Globals = [_g] };

  private static IrModule Imported(string script) {
    var imported = JavaScriptFrontend.Import("parts.js", script);
    Assert.That(imported.Diagnostics, Is.Empty, () => string.Join("\n", imported.Diagnostics));
    return imported.Module!;
  }

  /// <summary>What <c>f</c> gives for a text and a number by the interpreter: a number, <c>nan</c>, or <c>trap</c>.</summary>
  private static string Ran(IrModule module, string text, int number) {
    try {
      // A number of ECMA-262 is a double.
      object given = module.Functions.Single(function => function.Name == "f").Parameters[1].Type.IsFloat ? (object)(double)number : number;
      return Eval(module, "f", text, given) is double value && !double.IsNaN(value) ? $"{(long)value}" : "nan";
    } catch (IrTrapException) {
      return "trap";
    }
  }

  /// <summary>The C++20 of a module, whose <c>f</c> gives what the interpreter gives.</summary>
  private static string Written(IrModule module, params (string Text, int Number)[] calls) => Written(module, [CppProfile.Cpp20], calls);

  /// <summary>The C++20 of a module, whose <c>f</c> gives in each of the profiles what the interpreter gives.</summary>
  private static string Written(IrModule module, CppProfile[] profiles, params (string Text, int Number)[] calls) {
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var expected = string.Concat(calls.Select(call => $"{Ran(module, call.Text, call.Number)}\n"));
    foreach (var profile in profiles) {
      var legalized = Legalize(module, profile);
      var isWide = CppEmitter.Emit(legalized, profile)[1].Content.Contains("std::u16string", StringComparison.Ordinal);
      var name = CppNaming.Namespace(module.Name, null);
      var shown = string.Concat(calls.Select(call => $"  show([] {{ return {name}::f({(isWide ? "u" : "")}\"{call.Text}\", {call.Number}); }});\n"));
      var output = CompileAndRun(legalized, profile, $$"""
        #include "{{CppNaming.FileStem(module.Name)}}.hpp"
        #include <cmath>
        #include <iostream>
        #include <stdexcept>

        template <typename F>
        static void show(F f) {
          try {
            const double value = f();
            if (std::isnan(value))
              std::cout << "nan\n";
            else
              std::cout << static_cast<long long>(value) << '\n';
          } catch (const std::out_of_range&) {
            std::cout << "trap\n";
          }
        }

        int main() {
        {{shown}}}
        """, flags: OperatingSystem.IsLinux() ? ["-fsanitize=address,undefined", "-fno-sanitize-recover=all"] : null);
      Assert.That(output, Is.EqualTo(expected), $"{profile.Standard}");
    }

    return CppEmitter.Emit(Legalize(module, CppProfile.Cpp20), CppProfile.Cpp20)[1].Content;
  }

  private static readonly (string, int)[] _bounds = [("12345", 0), ("12345", 1), ("12345", 4), ("12345", 5), ("12345", 6), ("12345", -1), ("", 0), ("", 1)];

  [Test]
  public void APartOfAParameter_IsParsedWhereItIs() {
    var written = Written(Module(Parsed(Part(R(_s), I(1), R(_n)))), AllProfiles, _bounds);
    Assert.That(written, Does.Contain("ply_parse_int_ecma(ply_str_view(s, 1, n), 10)").And.Not.Contain("ply_str_sub"));
  }

  [Test]
  public void AStartPastTheEndOrBelowZero_IsRefusedAsBefore()
    => Assert.That(Written(Module(Parsed(Part(R(_s), R(_n), I(1)))), _bounds), Does.Contain("ply_str_view(s, n, 1)"));

  [TestCase(IrIntrinsicOp.ParseNumberEcma, "ply_parse_number_ecma(ply_str_view(s, 1, n))")]
  [TestCase(IrIntrinsicOp.ParseFloatEcma, "ply_parse_float_ecma(ply_str_view(s, 1, n))")]
  [TestCase(IrIntrinsicOp.ParseDotNet, "ply_parse_real_net<double>(ply_str_view(s, 1, n))")]
  public void EveryParser_TakesTheView(IrIntrinsicOp parser, string expected)
    => Assert.That(Written(Module(new IrIntrinsic(parser, IrType.F64, [Part(R(_s), I(1), R(_n))])), ("12345", 1), ("12345", 4), ("-1.5", 3), ("12345", 5)), Does.Contain(expected).And.Not.Contain("ply_str_sub"));

  [Test]
  public void AWideText_IsAViewOfUnits() {
    var written = Written(Imported("""
      /** @param {string} s @param {number} n @returns {number} */
      export function f(s, n) { let t = s === '\u0119' ? 1 : 0; for (let i = 0; i < s.length; i += 2) t += parseInt(s.substr(i, 2), 16); return t + parseInt(s.substr(1, n), 10); }
      """), AllProfiles, ("1234", 2), ("123", 1), ("1", 0));
    Assert.That(written, Does.Contain("std::u16string_view(s).substr(static_cast<std::size_t>(i), 2)").And.Contain("std::u16string_view ply_str_view(std::u16string_view s").And.Not.Contain("ply_str_sub"));
  }

  private static IEnumerable<TestCaseData> Copied() {
    yield return new TestCaseData(Part(new IrCall("same", IrType.String, [R(_s)]), I(1), I(2))).SetArgDisplayNames("the text of a call");
    yield return new TestCaseData(Part(new IrIntrinsic(IrIntrinsicOp.StrConcat, IrType.String, [R(_s), new IrStrConst("7")]), I(1), I(2))).SetArgDisplayNames("a text that is put together");
    yield return new TestCaseData(Part(R(_s), new IrCall("next", IrType.I32, [R(_n)]), I(1))).SetArgDisplayNames("a start that writes");
    yield return new TestCaseData(Part(R(_s), R(_n))).SetArgDisplayNames("no length");
  }

  [TestCaseSource(nameof(Copied))]
  public void ATextWithoutAName_OrAPartThatWrites_IsCopied(IrExpr part)
    => Assert.That(Written(Module(Parsed(part)), ("12345", 1), ("12345", 2)), Does.Contain("ply_str_sub(").And.Not.Contain("string_view(").And.Not.Contain("ply_str_view"));

  [Test]
  public void ManyDigitsOfAnyRadix_KeepTheirValue() {
    var written = Written(Imported("""
      /** @param {string} s @param {number} n @returns {number} */
      export function f(s, n) { return n === 7 ? parseInt(s.substr(0, 30), 7) % 1000003 : parseInt(s.substr(0, 30), 10) % 1000003; }
      """), ("12345612345612345", 7), ("12345678901234567890", 10), ("-99999999999999999999", 10));
    Assert.That(written, Does.Contain(".substr(").And.Not.Contain("ply_str_sub"));
  }

  [TestCase("i < s.length", "", "s.substr(i, 2)", Digits)]
  [TestCase("s.length > i", "", "s.substr(i, 2)", Clamped)]
  [TestCase("i <= s.length", "", "s.substr(i, 2)", Clamped)]
  [TestCase("i < s.length", "i += 1;", "s.substr(i, 2)", Clamped)]
  [TestCase("i < s.length", "s = s.substr(1, 9);", "s.substr(i, 2)", Clamped)]
  [TestCase("i < s.length", "for (let j = 0; j < 1; j++) { }", "s.substr(i, 2)", Digits)]
  [TestCase("i < s.length", "const cut = () => { s = s.substr(1, 9); }; cut();", "s.substr(i, 2)", Clamped)]
  public void AStart_NeedsNoClampBelowTheLength(string condition, string before, string part, string expected) {
    var written = Written(Imported($$"""
      /** @param {string} s @param {number} n @returns {number} */
      export function f(s, n) { let t = 0; for (let i = 0; {{condition}}; i += 2) { {{before}} t += parseInt({{part}}, 16) | 0; } return t + n; }
      """), ("00ff7f", 0), ("abc", 0), ("f", 1), ("", 2));
    Assert.That(written, Does.Contain(expected));
  }

  [Test]
  public void ATextAClosureMadeAheadOfTheLoopWrites_KeepsTheClamp() {
    var cut = L("cut", IrType.Function(IrType.Void));
    var start = Min(R(_i), Size(_s));
    var module = new IrModule("Cuts", [Function("f", IrType.F64, [_s, _n],
      new IrDeclare(_t, F64(0)), new IrDeclare(_i, I(0)),
      new IrDeclare(cut, new IrLambda(cut.Type, [_s], [], [], Block(new IrAssign(_s, Part(R(_s), I(0), I(1)))))),
      new IrFor(Bin(IrBinaryOp.Less, R(_i), Size(_s)),
        new([new IrExprStmt(new IrInvoke(IrType.Void, R(cut), [])), new IrAssign(_t, Bin(IrBinaryOp.Add, R(_t), Parsed(Part(R(_s), start, Min(I(1), Rest(_s, start))))))]),
        new([new IrAssign(_i, Bin(IrBinaryOp.Add, R(_i), I(1)))])),
      new IrReturn(R(_t)))]);
    Assert.That(CppEmitter.Emit(module, CppProfile.Cpp20)[1].Content, Does.Contain(Clamped));
  }

  [Test]
  public void ALengthThatIsNotWhatIsLeft_KeepsItsBounds() {
    var other = L("o", IrType.String);
    var start = Min(R(_n), Size(_s));
    Assert.Multiple(() => {
      Assert.That(CppTextParts.MostOf(Part(R(_s), start, Min(I(2), Rest(_s, start)))), Is.EqualTo((Int128)2));
      Assert.That(CppTextParts.MostOf(Part(R(_s), start, Min(Rest(_s, start), I(0)))), Is.EqualTo((Int128)0), "the constant behind");
      Assert.That(CppTextParts.MostOf(Part(R(_s), start, Min(I(-1), Rest(_s, start)))), Is.Null, "below zero");
      Assert.That(CppTextParts.MostOf(Part(R(_s), start, Min(R(_i), Rest(_s, start)))), Is.Null, "no constant");
      Assert.That(CppTextParts.MostOf(Part(R(_s), start, Min(I(2), Rest(_s, I(1))))), Is.Null, "behind another start");
      Assert.That(CppTextParts.MostOf(Part(R(_s), start, Min(I(2), Rest(other, start)))), Is.Null, "of another text");
      Assert.That(CppTextParts.MostOf(Part(R(_s), start, Min(I(2), Size(_s)))), Is.Null, "the whole length");
      Assert.That(CppTextParts.MostOf(Part(R(_s), start, I(2))), Is.Null, "no clamp");
      Assert.That(CppTextParts.MostOf(Part(R(_s), start)), Is.Null, "no length");
    });
  }

  [Test]
  public void AStartBelowZero_IsPastTheEnd()
    => Assert.That(Written(Module(Parsed(Part(R(_s), R(_n), Min(I(2), Rest(_s, R(_n)))))), _bounds), Does.Contain("std::string_view(s).substr(static_cast<std::size_t>(n), 2)"));

  /// <summary>A part in a loop over the text whose counter starts at <paramref name="first"/>, with the clamp of its start.</summary>
  private static IrModule Loop(IrExpr first, IrExpr? clamp = null, IrLocal? compared = null, params IrStmt[] ahead) {
    var start = clamp ?? Min(R(_i), Size(_s));
    return new("Loops", [Function("f", IrType.F64, [_s, _n], [
      new IrDeclare(_t, F64(0)), new IrDeclare(_i, first), .. ahead,
      new IrFor(Bin(IrBinaryOp.Less, R(_i), Size(compared ?? _s)),
        new([new IrAssign(_t, Bin(IrBinaryOp.Add, R(_t), Parsed(Part(R(_s), start, Min(I(1), Rest(_s, start))))))]),
        new([new IrAssign(_i, Bin(IrBinaryOp.Add, R(_i), I(1)))])),
      new IrReturn(R(_t))
    ])]);
  }

  [Test]
  public void ACounter_IsTheStartInALoopUpToTheLength()
    => Assert.That(Written(Loop(I(0)), AllProfiles, ("123", 0), ("", 0)), Does.Contain("substr(static_cast<std::size_t>(i), 1)"));

  private static IEnumerable<TestCaseData> Loops() {
    var other = L("o", IrType.String);
    yield return new TestCaseData(Loop(I(0), Min(Size(_s), R(_i))), "substr(static_cast<std::size_t>(i), 1)").SetArgDisplayNames("the length first");
    yield return new TestCaseData(Loop(R(_n)), Clamped).SetArgDisplayNames("a counter that may be below zero");
    yield return new TestCaseData(Loop(I(0), Min(R(_n), Size(_s))), Clamped).SetArgDisplayNames("another variable");
    yield return new TestCaseData(Loop(I(0), Min(R(_i), I(2))), Clamped).SetArgDisplayNames("the smaller of two other numbers");
    yield return new TestCaseData(Loop(I(0), null, other, new IrDeclare(other, new IrStrConst("12345"))), Clamped).SetArgDisplayNames("the length of another text");
  }

  [TestCaseSource(nameof(Loops))]
  public void AStart_IsTheCounterOnlyWhereThatIsKnown(IrModule module, string expected)
    => Assert.That(Written(module, ("1234", 0), ("1234", 2), ("1234", -1)), Does.Contain(expected));

}
