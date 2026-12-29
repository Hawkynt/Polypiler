using System.Collections.Generic;
using NUnit.Framework;
using Polypiler.Core.Frontends.PowerBasic;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Frontends.PowerBasic;

/// <summary>
/// pb36's nullable types, <c>??</c> and <c>?.</c> (#4208), as PB-Compiler's docs/PB36-LANGUAGE.md ("Nullable
/// types", "Null-conditional access") specifies them: a record of <c>HasValue</c> and <c>Value</c>, read as a value
/// only when it holds one (error 5 otherwise), <c>x ?? d</c> as <c>IF(x.HasValue, x.Value, d)</c>. Every expected
/// value and message below, except where a case says otherwise, is what
/// <c>pbc --platform x64 --dialect pb36</c> (Hawkynt/PB-Compiler@5db87d643d1250588ca1315018218ce1c33f038e) prints
/// for the same program.
/// </summary>
[TestFixture]
public sealed class PowerBasicNullableTests {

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

  private static void AssertRefused(string program, string dialect, string message) {
    var result = Import(program, dialect);
    Assert.That((result.Module, result.Diagnostics.Count > 0 && result.Diagnostics[0].Message.Contains(message)), Is.EqualTo(((IrModule?)null, true)), () => string.Join("\n", result.Diagnostics));
  }

  [TestCase("DIM age AS INTEGER?\nDIM k AS INTEGER\nk = -1\nage = 30\nPRINT age ?? k\nage = NOTHING\nPRINT age ?? k\nIF age.HasValue THEN PRINT age.Value\nage = 7\nDIM n%\nn% = age + 5\nPRINT n%\n", " 30\n-1\n 12")]
  [TestCase("DIM a AS LONG?\nON ERROR GOTO h\nDIM n&\nn& = a * 2\nPRINT \"after\"; n&\nEND\nh:\nPRINT \"err\"; ERR\nRESUME NEXT\n", "err 5\nafter 0")]
  [TestCase("DIM d AS DOUBLE?\nd = 1.5\nPRINT d ?? 0; d.HasValue\nd = NOTHING\nPRINT d ?? 2.25; d.HasValue\nPRINT d.Value\n", " 1.5 -1\n 2.25  0\n 1.5")]
  [TestCase("TYPE Point\n  X AS LONG\n  Y AS LONG\nEND TYPE\nDIM p AS Point?\nDIM r AS LONG\nr = p?.Y ?? -1\nPRINT r\np.HasValue = -1\np.Value.Y = 7\nr = p?.Y ?? -1\nPRINT r; p?.X\n", "-1\n 7  0")]
  [TestCase("DIM a??\nDIM b AS WORD?\na?? = 4\nPRINT b ?? a??\nb = 9\nPRINT b ?? a??\n", " 4\n 9")]
  [TestCase("DIM a AS INTEGER?\nIF a ?? 0 = 0 THEN PRINT \"empty\"\na = 3\nIF a > 2 THEN PRINT \"big\"\nPRINT a = 3\n", "empty\nbig\n-1")]
  [TestCase("DIM a AS INTEGER?\na = 40000\nPRINT a ?? 0\n", "-25536")]
  [TestCase("FUNCTION Hit%(n%)\n  PRINT \"hit\"\n  Hit% = n%\nEND FUNCTION\nDIM a AS INTEGER?\na = 1\nPRINT a ?? Hit%(2)\na = NOTHING\nPRINT a ?? Hit%(2)\n", " 1\nhit\n 2")]
  public void ANullable_HoldsAValueOrNothing(string program, string expected)
    => Assert.That(Run(program), Is.EqualTo(expected));

  /// <summary>pbc does not build a STRING? for x64 (PB-Compiler#1028); these follow the specification.</summary>
  [TestCase("DIM s AS STRING?\nPRINT s ?? \"none\"\ns = \"hi\"\nPRINT s ?? \"none\"\n", "none\nhi")]
  [TestCase("DIM s AS STRING?\nPRINT \"[\" + (s ?? \"none\") + \"]\"\n", "[none]")]
  [TestCase("DIM s AS STRING?\ns = \"hi\"\nPRINT LEN(s)\n", " 2")]
  [TestCase("DIM s AS STRING?\ns = \"hi\"\nDIM t AS STRING?\nt = s\nPRINT t.HasValue; t.Value\n", "-1 hi")]
  [TestCase("TYPE N\n  S AS STRING * 3\nEND TYPE\nDIM p AS N?\nPRINT \"[\"; p?.S; \"]\"\n", "[]")]
  public void AStringNullable_FollowsTheSpecification(string program, string expected)
    => Assert.That(Run(program), Is.EqualTo(expected));

  [TestCase("DIM a AS INTEGER?\nPRINT a??15\n", "pb36", "a '??' glued to a value is the WORD suffix in pb36: put a space before '??' to coalesce, e.g. a ?? 15")]
  [TestCase("DIM n AS INTEGER\nPRINT n ?? 1\n", "pb36", "'??' needs a nullable")]
  [TestCase("DIM age AS INTEGER?\nDIM k AS INTEGER\nk = -1\nage = 30\nPRINT age ?? k\nage = NOTHING\nPRINT age ?? k\nIF age.HasValue THEN PRINT age.Value\nage = 7\nDIM n%\nn% = age + 5\nPRINT n%\n", "pb35", "need the pb36 dialect")]
  [TestCase("DIM a AS INTEGER\nPRINT a ?? 1\n", "pb35", "need the pb36 dialect")]
  public void AWrongNullable_IsRefused(string program, string dialect, string message)
    => AssertRefused(program, dialect, message);
}
