using System.Collections.Generic;
using NUnit.Framework;
using Polypiler.Core.Frontends.PowerBasic;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Frontends.PowerBasic;

/// <summary>
/// pb36's <c>FOR EACH v IN array ... NEXT</c> (#4134) over a one-dimensional array, as PB-Compiler's
/// docs/PB36-LANGUAGE.md specifies it; a range is no longer a source in pb36 and is refused. Every expected value
/// below is what <c>pbc --platform x64 --dialect pb36</c>
/// (Hawkynt/PB-Compiler@5db87d643d1250588ca1315018218ce1c33f038e) prints for the same program.
/// </summary>
[TestFixture]
public sealed class PowerBasicForEachTests {

  private static PowerBasicImportResult Import(string source, string dialect)
    => PowerBasicFrontend.Import("T.BAS", source, new() { Dialect = dialect });

  private static string Run(string source, string dialect = "pb36") {
    var result = Import(source, dialect);
    Assert.That(result.Diagnostics, Is.Empty, () => string.Join("\n", result.Diagnostics));
    var host = new FixedHost([], new Dictionary<string, string>());
    try {
      IrInterpreter.InstantiateHosted(result.Module!, host).Call("Main", []);
    } catch (IrExitException) {
      // END ends the program.
    }

    return PowerBasicRun.Normalized(host.Output);
  }

  private const string Squares = "DIM A(4) AS INTEGER, B(1 TO 2) AS INTEGER\nDIM V AS INTEGER, W AS INTEGER, K AS INTEGER\nFOR K = 0 TO 4 : A(K) = K * K : NEXT\nB(1) = 7 : B(2) = 8\n";

  [TestCase("DIM A(1 TO 3) AS INTEGER\nA(1) = 10 : A(2) = 20 : A(3) = 30\nDIM V AS INTEGER\nFOR EACH V IN A\n  PRINT V\nNEXT\n", " 10\n 20\n 30")]
  [TestCase("DIM A(1 TO 3) AS INTEGER\nA(1) = 10 : A(2) = 20 : A(3) = 30\nDIM V AS INTEGER\nFOR EACH V IN A()\n  PRINT V;\n  V = 99\nNEXT V\nPRINT A(1); V\n", " 10  20  30  10  99")]
  [TestCase("DIM S$(2), X!(1)\nS$(0) = \"a\" : S$(1) = \"bc\" : S$(2) = \"d\"\nX!(0) = 1.5 : X!(1) = 2.5\nDIM T$, I%\nFOR EACH T$ IN S$\n  PRINT T$;\nNEXT\nFOR EACH I% IN X!\n  PRINT I%;\nNEXT\nPRINT\n", "abcd 2  2")]
  [TestCase(Squares + "FOR EACH V IN A\n  IF V > 9 THEN EXIT FOR\n  FOR EACH W IN B\n    PRINT V * W;\n  NEXT\nNEXT\nPRINT \"/\"; V; W\n", " 0  0  7  8  28  32  63  72 / 16  8")]
  [TestCase("SUB Show(Q() AS INTEGER)\n  DIM E AS INTEGER\n  FOR EACH E IN Q()\n    PRINT E;\n  NEXT\nEND SUB\nDIM D() AS INTEGER\nREDIM D(-1 TO 1)\nD(-1) = 5 : D(0) = 6 : D(1) = 7\nCALL Show(D())\nPRINT\n", " 5  6  7")]
  [TestCase("DIM A(1 TO 4) AS INTEGER, V AS INTEGER\nA(1) = 1 : A(2) = 2 : A(3) = 3 : A(4) = 4\nFOR EACH V IN A\n  IF V < 4 THEN A(V + 1) = A(V + 1) * 10\n  PRINT V;\nNEXT\nPRINT\n", " 1  20  3  40")]
  [TestCase("FOR EACH = 1 TO 3\n  PRINT EACH;\nNEXT\nPRINT\n", " 1  2  3")]
  public void ForEach_RunsOverItsSource(string program, string expected)
    => Assert.That(Run(program), Is.EqualTo(expected));

  [Test]
  public void ALoopVariableNamedEach_IsPb35Too()
    => Assert.That(Run("FOR EACH = 1 TO 3\n  PRINT EACH;\nNEXT\nPRINT\n", "pb35"), Is.EqualTo(" 1  2  3"));

  [TestCase("DIM v AS INTEGER\nFOR EACH v IN [1, 5, 9]\n  PRINT v;\nNEXT\n")]
  [TestCase("DIM v AS INTEGER\nFOR EACH v IN [10 TO 13]\n  PRINT v;\nNEXT\n")]
  [TestCase("DIM v AS INTEGER\nFOR EACH v IN {1, 5, 9}\n  PRINT v;\nNEXT\n")]
  [TestCase("DIM M(1, 1) AS INTEGER, V AS INTEGER\nFOR EACH V IN M\n  PRINT V;\nNEXT\n")]
  public void AnUnsupportedSource_IsRefused(string program)
    => Assert.That(Import(program, "pb36").Module, Is.Null);

  [TestCase("pb36", "DIM v AS INTEGER\nFOR EACH v IN [1, 5, 9]\nNEXT\n", "'[ ]' collection literals were removed in pb36")]
  [TestCase("pb36", "DIM v AS INTEGER\nFOR EACH v IN {1, 5, 9}\nNEXT\n", "FOR EACH expects an array, a slice or a generator")]
  [TestCase("pb36", "DIM v AS INTEGER\nFOR EACH v IN 1 TO 9\nNEXT\n", "FOR EACH no longer counts over a range in pb36")]
  [TestCase("pb35", "DIM v AS INTEGER\nFOR EACH v IN {1, 5, 9}\nNEXT\n", "FOR EACH ... IN needs the pb36 dialect")]
  [TestCase("pb35", "DIM v AS INTEGER\nFOR EACH v IN {1 TO 9}\nNEXT\n", "FOR EACH ... IN needs the pb36 dialect")]
  [TestCase("pb35", "DIM v AS INTEGER\nFOR EACH v IN 1 TO 9\nNEXT\n", "FOR EACH ... IN needs the pb36 dialect")]
  public void ARefusal_SaysWhy(string dialect, string program, string message)
    => Assert.That(Import(program, dialect).Diagnostics[0].Message, Does.Contain(message));

  [TestCase("DIM v AS INTEGER\nFOR EACH v IN {10 TO 13}\n  PRINT v;\nNEXT\n")]
  [TestCase("DIM v AS INTEGER\nFOR EACH v IN 10 TO 13\n  PRINT v;\nNEXT\n")]
  [TestCase("DIM v AS INTEGER\nFOR EACH v IN 2 TO 8 STEP 3\n  PRINT v;\nNEXT\n")]
  public void ARange_IsRefused(string program) {
    var result = Import(program, "pb36");
    Assert.That((result.Module, result.Diagnostics.Count > 0 && result.Diagnostics[0].Message.Contains("FOR EACH no longer counts over a range in pb36")), Is.EqualTo(((IrModule?)null, true)));
  }

  [TestCase("DIM A(1 TO 3) AS INTEGER, V AS INTEGER\nFOR EACH V IN A\nNEXT\n")]
  public void ForEach_IsPb36(string program) {
    var result = Import(program, "pb35");
    Assert.That((result.Module, result.Diagnostics.Count > 0 && result.Diagnostics[0].Message.Contains("pb36")), Is.EqualTo(((IrModule?)null, true)));
  }
}
