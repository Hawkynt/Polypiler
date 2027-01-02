using System.Collections.Generic;
using NUnit.Framework;
using Polypiler.Core.Frontends.PowerBasic;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Frontends.PowerBasic;

/// <summary>
/// pb36's <c>PROPERTY</c> members of a <c>TYPE</c> (#4178), as PB-Compiler's docs/PB36-LANGUAGE.md ("TYPE
/// properties") specifies them: a <c>GET</c> is a <c>FUNCTION</c> and a <c>SET</c> a <c>SUB</c> taking
/// <c>BYVAL VALUE</c>, each as a block, a one-liner or bodiless over the hidden field <c>FIELD</c>. Every expected
/// value and message below is what <c>pbc --platform x64 --dialect pb36</c>
/// (Hawkynt/PB-Compiler@5db87d643d1250588ca1315018218ce1c33f038e) prints for the same program.
/// </summary>
[TestFixture]
public sealed class PowerBasicTypePropertyTests {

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

  [TestCase("TYPE T\n  K AS INTEGER\n  PROPERTY GET Twice AS INTEGER = THIS.K * 2\nEND TYPE\nDIM t AS T\nt.K = 4\nPRINT t.Twice\n", " 8")]
  [TestCase("TYPE T\n  K AS INTEGER\n  PROPERTY SET Half AS INTEGER\n    THIS.K = VALUE \\ 2\n  END PROPERTY\nEND TYPE\nDIM t AS T\nt.Half = 9\nPRINT t.K\n", " 4")]
  [TestCase("TYPE T\n  PROPERTY SET Limit AS LONG\n    FIELD = VALUE\n    IF VALUE > 100 THEN FIELD = 100\n  END PROPERTY\n  PROPERTY GET Limit AS LONG\nEND TYPE\nDIM t AS T\nt.Limit = 99 : PRINT t.Limit;\nt.Limit = 100 : PRINT t.Limit;\nt.Limit = 101 : PRINT t.Limit\n", " 99  100  100")]
  [TestCase("TYPE T\n  K AS INTEGER\n  PROPERTY Size AS INTEGER\n  SUB Grow()\n    THIS.Size = THIS.Size + THIS.K\n  END SUB\nEND TYPE\nDIM t AS T\nt.K = 3 : t.Size = 10\nt.Grow\nt.Grow\nPRINT t.Size; t.K\n", " 16  3")]
  [TestCase("TYPE Box\n  Count AS INTEGER\n  PROPERTY GET Size AS INTEGER\n    Size = THIS.Count\n  END PROPERTY\n  PROPERTY SET Size AS INTEGER\n    THIS.Count = VALUE\n  END PROPERTY\nEND TYPE\nDIM x AS Box\nx.Size = 7\nPRINT x.Size; x.Count\n", " 7  7")]
  [TestCase("TYPE Rect\n  PROPERTY Width AS LONG\n  PROPERTY Height AS LONG\n  PROPERTY GET Area AS LONG = THIS.Width * THIS.Height\n  PROPERTY GET Size AS LONG\n  PROPERTY SET Size AS LONG = 2 * VALUE\n  PROPERTY SET Limit AS LONG\n    IF VALUE > 100 THEN FIELD = 100 ELSE FIELD = VALUE\n  END PROPERTY\n  PROPERTY GET Limit AS LONG\nEND TYPE\nDIM r AS Rect\nr.Width = 3 : r.Height = 4 : r.Size = 5 : r.Limit = 250\nPRINT r.Area; r.Size; r.Limit\nr.Limit = 50 : PRINT r.Limit\n", " 12  10  100\n 50")]
  [TestCase("TYPE T\n  PROPERTY Size AS INTEGER\nEND TYPE\nDIM t AS T\nPRINT LEN(t); t.Size\nt.Size = 32767\nPRINT t.Size\n", " 2  0\n 32767")]
  [TestCase("TYPE T\n  K AS INTEGER\n  PROPERTY GET P AS INTEGER\n    P = THIS.K + 1\n  END PROPERTY\nEND TYPE\nDIM t AS T\nt.K = 41\nPRINT LEN(t); t.P\n", " 2  42")]
  [TestCase("TYPE T\n  K AS INTEGER\n  PROPERTY Size AS INTEGER\n  PROPERTY GET Nxt AS INTEGER\n    THIS.K = THIS.K + 1\n    Nxt = THIS.K\n  END PROPERTY\nEND TYPE\nSUB Show(q AS T)\n  PRINT q.Nxt;\nEND SUB\nDIM t AS T\nt.K = 4\nShow t\nPRINT t.K\n", " 5  5")]
  [TestCase("TYPE T\n  K AS INTEGER\n  PROPERTY Size AS INTEGER\n  PROPERTY GET Nxt AS INTEGER\n    THIS.K = THIS.K + 1\n    Nxt = THIS.K\n  END PROPERTY\nEND TYPE\nSUB Fill(q AS T)\n  q.Size = 12\nEND SUB\nDIM t AS T\nFill t\nPRINT t.Size\n", " 12")]
  [TestCase("TYPE T\n  K AS INTEGER\n  PROPERTY Size AS INTEGER\n  PROPERTY GET Nxt AS INTEGER\n    THIS.K = THIS.K + 1\n    Nxt = THIS.K\n  END PROPERTY\nEND TYPE\nDIM t AS T\nIF 1 = 2 AND t.Nxt = 1 THEN PRINT 9\nPRINT t.K\n", " 1")]
  [TestCase("TYPE T\n  K AS INTEGER\n  PROPERTY Size AS INTEGER\n  PROPERTY GET Nxt AS INTEGER\n    THIS.K = THIS.K + 1\n    Nxt = THIS.K\n  END PROPERTY\nEND TYPE\nDIM t AS T\nt.K = 6\nDIM v = t.Nxt\nPRINT v; t.K\n", " 7  7")]
  [TestCase("TYPE T\n  K AS INTEGER\n  PROPERTY Size AS INTEGER\n  PROPERTY GET Nxt AS INTEGER\n    THIS.K = THIS.K + 1\n    Nxt = THIS.K\n  END PROPERTY\nEND TYPE\nDIM t AS T\nt.Size = 5\nIF t.Size = 5 AND t.Size < 6 THEN PRINT 1 ELSE PRINT 0\n", " 1")]
  [TestCase("TYPE T\n  K AS INTEGER\n  PROPERTY Size AS INTEGER\n  PROPERTY GET Nxt AS INTEGER\n    THIS.K = THIS.K + 1\n    Nxt = THIS.K\n  END PROPERTY\nEND TYPE\nDIM t AS T\nt.K = 2\nt.Size = t.Nxt + t.Nxt\nPRINT t.Size; t.K\n", " 7  4")]
  [TestCase("TYPE T\n  K AS INTEGER\n  PROPERTY Size AS INTEGER\n  PROPERTY GET Nxt AS INTEGER\n    THIS.K = THIS.K + 1\n    Nxt = THIS.K\n  END PROPERTY\nEND TYPE\nFUNCTION F() AS INTEGER\n  PRINT 8;\n  F = 1\nEND FUNCTION\nDIM a(1) AS T\na(F()).Size = 3\nPRINT a(1).Size\n", " 8  3")]
  [TestCase("TYPE T\n  K AS INTEGER\n  PROPERTY Size AS INTEGER\n  PROPERTY GET Nxt AS INTEGER\n    THIS.K = THIS.K + 1\n    Nxt = THIS.K\n  END PROPERTY\nEND TYPE\nFUNCTION Twice(q AS T) AS INTEGER = q.Size * 2\nDIM t AS T\nt.Size = 21\nPRINT Twice(t)\n", " 42")]
  [TestCase("TYPE T\n  K AS INTEGER\n  PROPERTY Size AS INTEGER\n  PROPERTY GET Nxt AS INTEGER\n    THIS.K = THIS.K + 1\n    Nxt = THIS.K\n  END PROPERTY\nEND TYPE\nTYPE O\n  I AS T\nEND TYPE\nDIM o AS O\no.I.Size = 7\nPRINT o.I.Size; o.I.Nxt\n", " 7  1")]
  [TestCase("TYPE T\n  K AS INTEGER\n  PROPERTY SET P AS INTEGER\n    THIS.K = VALUE\n  END PROPERTY\nEND TYPE\nSUB S(q AS T)\n  q.P = 9\nEND SUB\nDIM t AS T\nS t\nPRINT t.K\n", " 9")]
  public void AProperty_ReadsAndWritesItsRecord(string program, string expected)
    => Assert.That(Run(program), Is.EqualTo(expected));

  [TestCase("TYPE T\n  PROPERTY GET P() AS INTEGER\n    P = 1\n  END PROPERTY\nEND TYPE\n", "a parameterless PROPERTY GET takes no parentheses: write PROPERTY GET P AS <type> (parentheses are reserved for indexed properties)")]
  [TestCase("TYPE T\n  K AS INTEGER\n  PROPERTY SET P() AS INTEGER\n    THIS.K = VALUE\n  END PROPERTY\nEND TYPE\n", "a parameterless PROPERTY SET takes no parentheses: write PROPERTY SET P AS <type> (parentheses are reserved for indexed properties)")]
  [TestCase("TYPE T\n  K AS INTEGER\n  PROPERTY SET P(BYVAL v AS INTEGER)\n    THIS.K = v\n  END PROPERTY\nEND TYPE\n", "the explicit setter parameter was removed in pb36: write PROPERTY SET P AS <type> and read the incoming value as VALUE")]
  [TestCase("TYPE T\n  K AS INTEGER\n  PROPERTY GET P(i AS INTEGER) AS INTEGER\n    P = i\n  END PROPERTY\nEND TYPE\n", "indexed properties are not supported: write PROPERTY GET P AS <type>")]
  [TestCase("TYPE T\n  K AS INTEGER\n  PROPERTY SET P\n    THIS.K = VALUE\n  END PROPERTY\nEND TYPE\n", "PROPERTY SET P has no type: write PROPERTY SET P AS <type> (or give its PROPERTY GET an AS type)")]
  [TestCase("TYPE T\n  K AS INTEGER\n  PROPERTY GET P AS INTEGER => THIS.K\nEND TYPE\n", "'=>' was removed from PROPERTY one-liners in pb36: write PROPERTY GET P AS <type> = <expression>")]
  [TestCase("TYPE T\n  PROPERTY SET P AS INTEGER => VALUE\nEND TYPE\n", "'=>' was removed from PROPERTY one-liners in pb36: write PROPERTY SET P AS <type> = <expression> (the expression, in terms of VALUE, is what gets stored)")]
  [TestCase("TYPE T\n  K AS INTEGER\n  PROPERTY GET P AS INTEGER = THIS.K\nEND TYPE\nDIM t AS T\nt.P = 3\n", "P")]
  [TestCase("TYPE T\n  K AS INTEGER\n  PROPERTY Size AS INTEGER\n  PROPERTY GET Nxt AS INTEGER\n    THIS.K = THIS.K + 1\n    Nxt = THIS.K\n  END PROPERTY\nEND TYPE\nDIM t AS T\nt.Size = 5\nINCR t.Size\nPRINT t.Size\n", "the target is no variable, array element or field")]
  [TestCase("TYPE T\n  K AS INTEGER\n  PROPERTY SET P AS INTEGER\n    THIS.K = VALUE\n  END PROPERTY\nEND TYPE\nDIM t AS T\nt.P = 9\nPRINT t.P\n", "P")]
  [TestCase("TYPE T\n  K AS INTEGER\n  PROPERTY Size AS INTEGER\n  PROPERTY GET Nxt AS INTEGER\n    THIS.K = THIS.K + 1\n    Nxt = THIS.K\n  END PROPERTY\nEND TYPE\nDIM t AS T\nt.Size = 1\nSWAP t.Size, t.K\nPRINT t.K\n", "the target is no variable, array element or field")]
  public void AWrongProperty_IsRefused(string program, string message) {
    var result = Import(program, "pb36");
    Assert.That((result.Module, result.Diagnostics.Count > 0 && result.Diagnostics[0].Message.Contains(message)), Is.EqualTo(((IrModule?)null, true)));
  }

  [TestCase("TYPE T\n  K AS INTEGER\n  PROPERTY GET Twice AS INTEGER = THIS.K * 2\nEND TYPE\nDIM t AS T\nt.K = 4\nPRINT t.Twice\n")]
  [TestCase("TYPE T\n  K AS INTEGER\n  PROPERTY SET Half AS INTEGER\n    THIS.K = VALUE \\ 2\n  END PROPERTY\nEND TYPE\nDIM t AS T\nt.Half = 9\nPRINT t.K\n")]
  [TestCase("TYPE T\n  K AS INTEGER\n  PROPERTY Size AS INTEGER\n  SUB Grow()\n    THIS.Size = THIS.Size + THIS.K\n  END SUB\nEND TYPE\nDIM t AS T\nt.K = 3 : t.Size = 10\nt.Grow\nt.Grow\nPRINT t.Size; t.K\n")]
  public void AProperty_IsPb36(string program) {
    var result = Import(program, "pb35");
    Assert.That((result.Module, result.Diagnostics.Count > 0 && result.Diagnostics[0].Message.Contains("pb36")), Is.EqualTo(((IrModule?)null, true)));
  }

  private const string Traced = "TYPE C\n V AS INTEGER\n PROPERTY GET P AS INTEGER\n  PRINT \"G\"; THIS.V\n  P = THIS.V + 1\n END PROPERTY\n PROPERTY SET P\n  PRINT \"S\"; VALUE\n  THIS.V = VALUE\n END PROPERTY\n PROPERTY A AS INTEGER\nEND TYPE\nDIM o AS C, n AS INTEGER\nDIM m AS C?\n";

  /// <summary>
  /// <c>x?.P</c> of a nullable (#4208) runs the <c>PROPERTY GET</c> on the value it holds and not at all when it holds
  /// none, and an accessor in an arm of <c>IF(c, a, b)</c>, <c>ANDALSO</c> and <c>ORELSE</c> (#4198) runs only where its side does.
  /// </summary>
  [TestCase(Traced + "PRINT m?.P ?? 5\nm = o\nPRINT m?.P ?? 5\n", " 5\nG 0\n 1")]
  [TestCase(Traced + "m = o\nPRINT m?.P\nPRINT m?.A ?? 3\n", "G 0\n 1\n 0")]
  [TestCase(Traced + "m = o\nm.Value.P = 7\nPRINT m.Value.V; m.Value.P\n", "S 7\n 7 G 7\n 8")]
  [TestCase(Traced + "PRINT IF(n = 0, o.P, 9); IF(n = 1, o.P, 9)\n", "G 0\n 1  9")]
  [TestCase(Traced + "IF n = 1 ANDALSO o.P = 1 THEN PRINT \"y\" ELSE PRINT \"n\"\nIF n = 0 ORELSE o.P = 1 THEN PRINT \"y\" ELSE PRINT \"n\"\n", "n\ny")]
  [TestCase(Traced + "o.P = IF(n = 0, 4, 5)\nPRINT o.P\n", "S 4\nG 4\n 5")]
  [TestCase(Traced + "DIM k AS INTEGER?\no.P = k ?? 6\nk = 3\no.A = k ?? 6\nPRINT o.V; o.A\n", "S 6\n 6  3")]
  [TestCase(Traced + "DIM x = m?.P\nx = 2.6\nPRINT x\n", " 3")]
  [TestCase(Traced + "DIM k AS INTEGER?\nk = o.P\nPRINT k ?? 8\n", "G 0\n 1")]
  [TestCase("TYPE C\n V AS INTEGER\n PROPERTY GET S AS STRING = IF(THIS.V > 2, \"big\", \"small\")\nEND TYPE\nDIM o AS C, m AS C?\nPRINT o.S; m?.S ?? \"none\"; \"[\"; m?.S; \"]\"\no.V = 3\nm = o\nPRINT o.S; m?.S ?? \"none\"\n", "smallnone[]\nbigbig")]
  public void AProperty_StandsBesideTernariesAndNullables(string program, string expected)
    => Assert.That(Run(program), Is.EqualTo(expected));

  [TestCase(Traced + "m?.P = 3\n", "")]
  [TestCase(Traced + "m.P = 3\n", "P")]
  public void APropertyOfANullable_IsNoTarget(string program, string message) {
    var result = PowerBasicFrontend.Import("T.BAS", program, new() { Dialect = "pb36" });
    Assert.That((result.Module, result.Diagnostics.Count > 0 && result.Diagnostics[0].Message.Contains(message)), Is.EqualTo(((IrModule?)null, true)), () => string.Join("\n", result.Diagnostics));
  }

}
