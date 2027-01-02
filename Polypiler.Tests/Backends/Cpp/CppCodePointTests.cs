using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.Frontends.Python;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>The code points of a text (#5011): a pair of surrogates in a <c>std::u16string</c>, a unit in a <c>std::string</c>.</summary>
[TestFixture]
public sealed class CppCodePointTests {

  private static readonly IrLocal _text = L("text", IrType.String);
  private static readonly IrLocal _at = L("at", IrType.I32);
  private static readonly IrLocal _width = L("width", IrType.I32);
  private static readonly IrLocal _sum = L("sum", IrType.I32);
  private static readonly IrLocal _part = L("part", IrType.String);

  private static IrIntrinsic Op(IrIntrinsicOp op, IrType type, params IrExpr[] arguments) => new(op, type, arguments);

  private static IrExpr Length(IrExpr text) => Op(IrIntrinsicOp.StrLength, IrType.I32, text);

  private static IrExpr Units(IrExpr text, IrExpr at) => Op(IrIntrinsicOp.StrNextCodePoint, IrType.I32, text, at);

  private static IrBinary Inside => Bin(IrBinaryOp.Less, R(_at), Length(R(_text)));

  private static IrAssign Add(IrLocal local, IrExpr value) => new(local, Bin(IrBinaryOp.Add, R(local), value));

  private static IrDeclare Part => new(_part, Op(IrIntrinsicOp.StrSubstring, IrType.String, R(_text), R(_at), R(_width)));

  /// <summary>Adds the first unit of the part, after seven times the sum.</summary>
  private static IrAssign Hash => new(_sum, Bin(IrBinaryOp.Add, Bin(IrBinaryOp.Multiply, R(_sum), I(7)), new IrConvert(IrType.I32, Op(IrIntrinsicOp.StrCodeUnitAt, IrType.U16, R(_part), I(0)))));

  private static IrFunction Over(string name, params IrStmt[] body)
    => Function(name, IrType.I32, [_text], [new IrDeclare(_sum, I(0)), new IrDeclare(_at, I(0)), .. body, new IrReturn(R(_sum))]);

  private static IrDeclare Width => new(_width, Units(R(_text), R(_at)));

  private static IrStmt When(IrExpr condition, params IrStmt[] then) => new IrIf(condition, Block(then), null);

  private static IrExpr IsB => Op(IrIntrinsicOp.StrEquals, IrType.Bool, R(_part), new IrStrConst("b"));

  /// <summary>The loops a width of one turns into counted ones, and those that keep their form.</summary>
  private static IEnumerable<(IrFunction Function, bool IsCounted, bool IsMeasured)> Loops() {
    yield return (Over("walked", new IrWhile(Inside, Block(Width, Part, Add(_at, R(_width)), When(IsB, new IrContinue()), Hash))), true, false);
    yield return (Over("left", new IrWhile(Inside, Block(Width, Part, Add(_at, R(_width)), When(IsB, new IrBreak()), Hash))), true, false);
    yield return (Over("counted", new IrWhile(Inside, Block(Add(_at, Units(R(_text), R(_at))), Add(_sum, I(1))))), true, false);
    yield return (Over("stepped", new IrDeclare(_width, I(0)),
      new IrFor(Inside, Block(new IrAssign(_width, Units(R(_text), R(_at))), Part, When(IsB, new IrContinue()), Hash), Block(Add(_at, R(_width))))), true, false);
    // The value the width has ahead of the loop is never read, but the way to it can throw.
    yield return (Over("declared", new IrDeclare(_width, new IrConvert(IrType.I32, Op(IrIntrinsicOp.StrCodeUnitAt, IrType.U16, R(_text), I(0)))),
      new IrWhile(Inside, Block(new IrAssign(_width, Units(R(_text), R(_at))), Add(_at, R(_width)), Add(_sum, I(1))))), true, false);
    // The rest of the pass names the position, or a pass can end ahead of the step.
    yield return (Over("named", new IrWhile(Inside, Block(Width, Part, Add(_at, R(_width)), Hash, Add(_sum, R(_at))))), false, false);
    yield return (Over("afterwards", new IrWhile(Inside, Block(Width, Part, Add(_at, R(_width)), When(IsB, new IrBreak()), Hash)), Add(_sum, R(_at))), false, false);
    yield return (Over("skipping", new IrWhile(Inside, Block(Width, Part, When(Bin(IrBinaryOp.Greater, R(_sum), I(5000)), new IrBreak()), When(IsB, Add(_sum, I(900)), Add(_at, I(1)), new IrContinue()), Add(_at, R(_width)), Hash))), false, false);
    // The width is read behind the loop.
    yield return (Over("measured", new IrDeclare(_width, I(0)), new IrWhile(Inside, Block(new IrAssign(_width, Units(R(_text), R(_at))), Add(_at, R(_width)))), Add(_sum, R(_width))), false, false);
    // Nothing has tested the position the width is asked for.
    yield return (Over("other", new IrWhile(Inside, Block(Add(_at, Units(new IrStrConst("abcdefgh"), R(_at))), Add(_sum, I(3))))), false, true);
    yield return (Over("inner", new IrWhile(Inside, Block(When(Bin(IrBinaryOp.GreaterOrEqual, R(_at), I(0)), Add(_at, Units(R(_text), R(_at)))), Add(_sum, I(3))))), false, true);
    yield return (Over("moved", new IrWhile(Inside, Block(
      Add(_sum, Bin(IrBinaryOp.Add, new IrStep(R(_at), true, false, false), Units(new IrStrConst("abcdefgh"), R(_at))))))), false, true);
    yield return (Over("free", Add(_sum, new IrConditional(Bin(IrBinaryOp.Equal, Length(R(_text)), I(0)), I(5), Units(R(_text), I(0)))), new IrWhile(Inside, Block(Add(_at, I(1)), Add(_sum, I(1))))), false, true);
    var add = L("add", IrType.Function(IrType.Void, IrType.I32));
    var by = L("by", IrType.I32);
    yield return (Over("shared", new IrDeclare(add, new IrLambda(add.Type, [_at], [by], [], Block(Add(_at, R(by))))),
      new IrWhile(Inside, Block(Width, new IrExprStmt(new IrInvoke(IrType.Void, R(add), [R(_width)])), Add(_sum, R(_at))))), false, true);
  }

  private static string Emitted(IrModule module) => string.Concat(CppEmitter.Emit(Legalize(module, CppProfile.Cpp20), CppProfile.Cpp20).Select(file => file.Content));

  private static IEnumerable<TestCaseData> Forms() => Loops().Select(loop => new TestCaseData(loop.Function, loop.IsCounted, loop.IsMeasured).SetArgDisplayNames(loop.Function.Name));

  [TestCaseSource(nameof(Forms))]
  public void ALoopOverBytes_CountsThemWhereNothingElseKnowsThePosition(IrFunction function, bool isCounted, bool isMeasured) {
    var source = Emitted(new("CodePoints", [function]));
    Assert.Multiple(() => {
      Assert.That(source, isCounted ? Does.Contain("; ++at)") : Does.Not.Contain("; ++at)"));
      Assert.That(source, isMeasured ? Does.Contain("ply_code_point_units(") : Does.Not.Contain("ply_code_point_units("));
      Assert.That(source, Does.Not.Contain("u16string"));
    });
  }

  [Test, Category("Slow")]
  public void EveryLoopOverBytes_GivesTheValuesOfTheInterpreter([Values(CppStandard.Cpp17, CppStandard.Cpp23)] CppStandard standard) {
    var profile = AllProfiles.Single(candidate => candidate.Standard == standard);
    var module = Legalize(new("CodePoints", [.. Loops().Select(loop => loop.Function)]), profile);
    string[] texts = ["", "b", "a", "abcab", "ccbcc"];
    var (calls, expected) = (new StringBuilder(), new StringBuilder());
    foreach (var (function, _, _) in Loops())
      foreach (var text in texts) {
        calls.Append($"  show(code_points::{CppNaming.Snake(function.Name)}, \"{text}\");\n");
        expected.Append(Value(module, function.Name, text)).Append('\n');
      }

    var output = CompileAndRun(module, profile, $"#include \"code_points.hpp\"\n#include <iostream>\n#include <stdexcept>\n\n{Show}\nint main() {{\n{calls}}}\n", flags: Sanitizers);
    Assert.That(output, Is.EqualTo(expected.ToString()));
  }

  private const string Show = """
    void show(std::int32_t (*call)(const std::string&), const char* text) {
      try {
        std::cout << call(text) << '\n';
      } catch (const std::out_of_range&) {
        std::cout << "!\n";
      }
    }

    """;

  private static string Value(IrModule module, string function, string text) {
    try {
      return $"{Eval(module, function, text)}";
    } catch (Exception exception) when (exception is not AssertionException) {
      return "!";
    }
  }

  private static string[] Sanitizers => OperatingSystem.IsLinux() ? ["-fsanitize=address,undefined", "-fno-sanitize-recover=all"] : [];

  private const string Pairs = """
    const T = ['', 'a', '\u{1F600}', '\uD83D', '\uDE00', '\uD83Dx', '\uD800\uD800\uDC00', '\uDC00\uD800', '\uFFFF\u{10000}\u{10FFFF}', 'a\u00E9\u20AC'];
    /** @param {int32} n @returns {number} */
    export function walk(n) { let r = 1; for (const c of T[n]) r = (r * 31 + c.length * 7 + c.codePointAt(0)) % 1000003; return r; }
    """;

  /// <summary>The values are those of node.</summary>
  [Test, Category("Slow")]
  public void ALoopOverPairs_GivesTheValuesOfNode([Values(CppStandard.Cpp17, CppStandard.Cpp20)] CppStandard standard) {
    var profile = AllProfiles.Single(candidate => candidate.Standard == standard);
    var output = CompileAndRun(Legalize(JavaScript(Pairs), profile), profile,
      "#include \"pairs.hpp\"\n#include <iostream>\n\nint main() {\n  for (std::int32_t n = 0; n < 10; ++n)\n    std::cout << pairs::walk(n) << ' ';\n}\n", flags: Sanitizers);
    Assert.That(output, Is.EqualTo("1 135 128557 55395 56870 717369 780901 802398 161630 145546 "));
  }

  [Test]
  public void AWideText_HasTheHelpersOfPairs()
    => Assert.That(Emitted(JavaScript(Pairs)), Does.Contain("ply_code_point_at(const std::u16string& s").And.Contain("ply_code_point_units(const std::u16string& s").And.Contain("> 0xFFFF ? 2 : 1"));

  [Test, Category("Slow")]
  public void AnIndexOutsideOfTheText_Throws([Values] bool isWide) {
    var code = Function("code", IrType.I32, [_text, _at], new IrReturn(Op(IrIntrinsicOp.StrCodePointAt, IrType.I32, isWide ? new IrStrConst("a\U0001F600") : R(_text), R(_at))));
    var units = Function("units", IrType.I32, [_text, _at], new IrReturn(Units(isWide ? new IrStrConst("a\U0001F600") : R(_text), R(_at))));
    var output = CompileAndRun(Legalize(new("Outside", [code, units]), CppProfile.Cpp20), CppProfile.Cpp20, $$"""
      #include "outside.hpp"
      #include <iostream>
      #include <stdexcept>

      int main() {
        for (auto* call : {&outside::code, &outside::units})
          for (std::int32_t at : {-1, 0, 1, 2, 3}) {
            try {
              std::cout << call({{(isWide ? "u" : "")}}"abc", at) << ' ';
            } catch (const std::out_of_range&) {
              std::cout << "! ";
            }
          }
      }
      """, flags: Sanitizers);
    Assert.That(output, Is.EqualTo(isWide ? "! 97 128512 56832 ! ! 1 2 1 ! " : "! 97 98 99 ! ! 1 1 1 ! "));
  }

  /// <summary>The characters, the length and the number of a character of Python are code points as well; the values are those of CPython.</summary>
  [Test, Category("Slow")]
  public void TheTextsOfPython_AreCountedByCodePoints() {
    var imported = PythonFrontend.Import("source.py", """
      def walk(text: str) -> float:
          r = 0.0
          for c in text:
              if c == "b":
                  continue
              r = r * 7.0 + float(ord(c))
          return r + float(len(text)) / 8.0
      """, new PythonImportOptions { Modules = _ => null });
    Assert.That(imported.Diagnostics, Is.Empty);
    var module = Legalize(imported.Module!, CppProfile.Cpp20);
    Assert.That(Emitted(imported.Module!), Does.Not.Contain("ply_code_point_units"));
    var output = CompileAndRun(module, CppProfile.Cpp20, "#include \"source.hpp\"\n#include <iostream>\n\nint main() { std::cout << source::walk(\"\") << ' ' << source::walk(\"abcd\"); }\n", flags: Sanitizers);
    Assert.That(output, Is.EqualTo("0 5546.5"));
  }

  private static IrModule JavaScript(string source) {
    var imported = JavaScriptFrontend.Import("pairs.js", source);
    Assert.That(imported.Diagnostics.Where(problem => problem.Severity == Polypiler.Core.DiagnosticSeverity.Error), Is.Empty);
    return imported.Module!;
  }

}
