using System.Collections.Generic;
using NUnit.Framework;
using Polypiler.Core.Frontends.PowerBasic;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Frontends.PowerBasic;

/// <summary>
/// pb36's <c>ENUM</c> blocks and type aliases (#4242), as PB-Compiler's docs/PB36-LANGUAGE.md ("ENUM blocks", "Type
/// aliases") specifies them. Every expected value and message below is what <c>pbc --platform x64 --dialect pb36</c>
/// (Hawkynt/PB-Compiler@5db87d643d1250588ca1315018218ce1c33f038e) prints for the same program; the keyword and the
/// TYPE taken again as an alias name follow the specification's "reusing an existing type name".
/// </summary>
[TestFixture]
public sealed class PowerBasicEnumTests {

  private static PowerBasicImportResult Import(string source, string dialect)
    => PowerBasicFrontend.Import("T.BAS", source, new() { Dialect = dialect });

  private static string Run(string source) {
    var result = Import(source, "pb36");
    Assert.That(result.Diagnostics, Is.Empty, () => string.Join("\n", result.Diagnostics));
    var host = new FixedHost([], new Dictionary<string, string>());
    try {
      IrInterpreter.InstantiateHosted(result.Module!, host).Call("Main", []);
    } catch (IrExitException) {
      // END ends the program.
    }

    return PowerBasicRun.Normalized(host.Output);
  }

  [TestCase("ENUM Color AS INTEGER\n  Red\n  Green = 5\n  Blue\nEND ENUM\nDIM c AS Color\nc = Blue\nPRINT c; Red; Green\nSELECT CASE c\n  CASE Blue: PRINT \"blue\"\nEND SELECT\nDIM a(Blue) AS INTEGER\nPRINT UBOUND(a)\n", " 6  0  5\nblue\n 6")]
  [TestCase("ENUM Big AS LONG\n  A = 70000\n  B\nEND ENUM\nDIM x AS Big\nx = B\nPRINT x\nENUM Small\n  P\n  Q\nEND ENUM\nDIM y AS Small\ny = Q : PRINT y; Q + 0.5\n", " 70001\n 1  1.5")]
  [TestCase("ENUM Color\n  Red\nEND ENUM\nRed = 9\nPRINT Red\n", " 9")]
  [TestCase("ENUM Color\n  Red\n  Red\nEND ENUM\nPRINT Red\n", " 1")]
  [TestCase("ENUM E\n  A = -2\n  B\n  C = &H7FFF\nEND ENUM\nPRINT A; B; C\nDIM e AS E\ne = 40000\nPRINT e\n", "-2 -1  32767\n-25536")]
  [TestCase("ENUM X\n  A = 3\n  B = A * 2\n  C\nEND ENUM\nPRINT A; B; C\nSUB S\n  PRINT C + 1\nEND SUB\nS\n", " 3  6  7\n 8")]
  [TestCase("TYPE Handle AS DWORD\nTYPE H2 AS Handle\nDIM h AS H2\nh = 7\nPRINT h; h - 8\nTYPE Name8 AS STRING * 8\nDIM n AS Name8\nn = \"ab\" : PRINT \"[\" + n + \"]\"\nTYPE Pt\n  x AS INTEGER\nEND TYPE\nTYPE P2 AS Pt\nDIM p AS P2\np.x = 4 : PRINT p.x\n", " 7 -1\n[ab      ]\n 4")]
  public void AnEnumOrAnAlias_RunsAsPbcRunsIt(string program, string expected)
    => Assert.That(Run(program), Is.EqualTo(expected));

  [TestCase("TYPE A AS B\nTYPE B AS A\nDIM x AS A\n", "type alias 'A' is circular")]
  [TestCase("TYPE LONG2 AS LONG\nTYPE LONG2 AS INTEGER\n", "duplicate type name 'LONG2'")]
  [TestCase("TYPE LONG AS INTEGER\n", "duplicate type name 'LONG'")]
  [TestCase("TYPE Pt\n  x AS INTEGER\nEND TYPE\nENUM Pt\n  A\nEND ENUM\n", "duplicate type name 'Pt'")]
  [TestCase("ENUM X\n  A\n", "END ENUM")]
  public void AWrongEnumOrAlias_IsRefused(string program, string message) {
    var result = Import(program, "pb36");
    Assert.That((result.Module, result.Diagnostics.Count > 0 && result.Diagnostics[0].Message.Contains(message)), Is.EqualTo(((IrModule?)null, true)), () => string.Join("\n", result.Diagnostics));
  }

  [TestCase("ENUM X\n  A\nEND ENUM\n")]
  [TestCase("TYPE H AS DWORD\n")]
  public void AnEnumOrAnAlias_IsPb36(string program) {
    var result = Import(program, "pb35");
    Assert.That((result.Module, result.Diagnostics.Count > 0 && result.Diagnostics[0].Message.Contains("pb36")), Is.EqualTo(((IrModule?)null, true)), () => string.Join("\n", result.Diagnostics));
  }
}
