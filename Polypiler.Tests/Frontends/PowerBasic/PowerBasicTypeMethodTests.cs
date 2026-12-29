using System.Collections.Generic;
using NUnit.Framework;
using Polypiler.Core.Frontends.PowerBasic;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Frontends.PowerBasic;

/// <summary>
/// pb36's <c>SUB</c> and <c>FUNCTION</c> members of a <c>TYPE</c> (#4177), as PB-Compiler's docs/PB36-LANGUAGE.md
/// ("TYPE methods") specifies them: each a procedure whose first parameter <c>THIS</c> is the record, passed by
/// reference. Every expected value below is what <c>pbc --platform x64 --dialect pb36</c>
/// (Hawkynt/PB-Compiler@5db87d643d1250588ca1315018218ce1c33f038e) prints for the same program.
/// </summary>
[TestFixture]
public sealed class PowerBasicTypeMethodTests {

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

  [TestCase("TYPE Counter\n  Value AS LONG\n  SUB Bump(BYVAL by AS LONG)\n    THIS.Value = THIS.Value + by\n  END SUB\nEND TYPE\nDIM c AS Counter\nc.Value = 10\nc.Bump(5)\nPRINT c.Value\n", " 15")]
  [TestCase("TYPE Stack\n  Count AS INTEGER\n  Items(1 TO 100) AS LONG\n  SUB Push(BYVAL v AS LONG)\n    INCR THIS.Count\n    THIS.Items(THIS.Count) = v\n  END SUB\n  FUNCTION Pop() AS LONG\n    Pop = THIS.Items(THIS.Count)\n    DECR THIS.Count\n  END FUNCTION\nEND TYPE\nDIM s AS Stack\ns.Push 10\ns.Push 20\nPRINT s.Pop(); s.Pop(); s.Count\n", " 20  10  0")]
  [TestCase("TYPE Counter\n  Value AS LONG\n  SUB Bump(BYVAL by AS LONG)\n    THIS.Value = THIS.Value + by\n  END SUB\n  SUB Twice()\n    THIS.Bump THIS.Value\n  END SUB\n  FUNCTION Get AS LONG\n    Get = THIS.Value\n  END FUNCTION\nEND TYPE\nDIM c AS Counter, d AS Counter\nc.Value = 10\nc.Bump(5)\nc.Bump(1)\nc.Twice\nd.Bump 3\nPRINT c.Value; d.Value; c.Get; c.Get() + d.Get\n", " 32  3  32  35")]
  [TestCase("TYPE Acc\n  Total AS DOUBLE\n  N AS INTEGER\n  SUB Add(x AS DOUBLE)\n    THIS.Total = THIS.Total + x\n    INCR THIS.N\n    x = 0\n  END SUB\n  FUNCTION Mean() AS DOUBLE\n    IF THIS.N = 0 THEN EXIT FUNCTION\n    Mean = THIS.Total / THIS.N\n  END FUNCTION\nEND TYPE\nDIM a AS Acc, v AS DOUBLE\nPRINT a.Mean\nv = 1.5 : a.Add v : PRINT v\na.Add 2.5\nPRINT a.Mean; a.N\n", " 0\n 0\n 2  2")]
  [TestCase("TYPE P\n  X AS INTEGER\n  SUB Show()\n    PRINT \"x\"; THIS.X\n  END SUB\nEND TYPE\nSUB Use(q AS P)\n  q.X = q.X + 1\n  q.Show\nEND SUB\nDIM ps(1 TO 2) AS P\nps(1).X = 5 : ps(2).X = 7\nUse ps(1)\nUse ps(2)\nPRINT ps(1).X; ps(2).X\n", "x 6\nx 8\n 6  8")]
  [TestCase("TYPE C\n  V AS INTEGER\n  FUNCTION Twice(BYVAL n AS INTEGER) AS INTEGER\n    Twice = 2 * n + THIS.V\n  END FUNCTION\n  FUNCTION Fact(BYVAL n AS LONG) AS LONG\n    IF n <= 1 THEN Fact = 1 ELSE Fact = n * THIS.Fact(n - 1)\n  END FUNCTION\nEND TYPE\nDIM c AS C\nc.V = 1\nPRINT c.Twice(3); c.Twice(c.Twice(1)); c.Fact(10)\nIF c.Twice(2) > 4 THEN PRINT \"big\"\n", " 7  7  3628800\nbig")]
  [TestCase("TYPE A\n  N AS INTEGER\n  SUB Add(x AS DOUBLE)\n    x = 0\n  END SUB\n  SUB Two(x AS DOUBLE, y AS DOUBLE)\n    x = 1 : y = 2\n  END SUB\n  FUNCTION F(x AS DOUBLE) AS INTEGER\n    x = 9 : F = 5\n  END FUNCTION\nEND TYPE\nDIM a AS A, v AS DOUBLE, w AS DOUBLE\nv = 1.5 : a.Add(v) : PRINT v\nv = 1.5 : a.Add (v) : PRINT v\nv = 1.5 : w = 1.5 : a.Two v, w : PRINT v; w\nv = 1.5 : PRINT a.F(v); v\nv = 1.5 : PRINT a.F((v)); v\n", " 0\n 0\n 1  2\n 5  9\n 5  1.5")]
  [TestCase("TYPE A\n  N AS INTEGER\n  SUB Bump()\n    INCR THIS.N\n  END SUB\nEND TYPE\nTYPE O\n  Inner AS A\n  K AS INTEGER\nEND TYPE\nDIM o AS O\no.Inner.Bump\no.Inner.Bump\nPRINT o.Inner.N\n", " 2")]
  [TestCase("TYPE A\n  N AS INTEGER\n  SUB Bump()\n    INCR THIS.N\n  END SUB\nEND TYPE\nSUB Bump()\n  PRINT \"global\"\nEND SUB\nDIM a AS A\na.Bump\nBump\nPRINT a.N\n", "global\n 1")]
  [TestCase("TYPE Pt\n  x AS LONG\n  y AS LONG\n  FUNCTION Sum() AS LONG = THIS.x + THIS.y\n  FUNCTION Scaled(BYVAL k AS LONG) AS LONG = THIS.Sum * k\nEND TYPE\nDIM p AS Pt\np.x = 3 : p.y = 4\nPRINT p.Sum; p.Scaled(10)\n", " 7  70")]
  public void AMember_RunsOnItsRecord(string program, string expected)
    => Assert.That(Run(program), Is.EqualTo(expected));

  private const string Counter = "TYPE C\n  V AS INTEGER\n  SUB S()\n    PRINT THIS.V\n  END SUB\nEND TYPE\nDIM c AS C\n";

  [TestCase(Counter + "c.Nope 3\n", "TYPE C has no method Nope")]
  [TestCase("DIM n AS INTEGER\nn.Bump 3\n", "member call on a non-TYPE value")]
  [TestCase("TYPE C\n  V AS INTEGER\n  SUB S()\n    PRINT THIS.W\n  END SUB\nEND TYPE\nDIM c AS C\nc.S\n", "W")]
  [TestCase(Counter + "CALL c.S\n", "")]
  [TestCase("TYPE Pt\n  x AS LONG\n  FUNCTION Sum() AS LONG => THIS.x\nEND TYPE\n", "")]
  public void AWrongMemberCall_IsRefused(string program, string message) {
    var result = Import(program, "pb36");
    Assert.That((result.Module, result.Diagnostics.Count > 0 && result.Diagnostics[0].Message.Contains(message)), Is.EqualTo(((IrModule?)null, true)));
  }

  [TestCase(Counter + "c.S\n")]
  [TestCase("TYPE C\n  V AS INTEGER\n  FUNCTION F() AS INTEGER\n    F = 1\n  END FUNCTION\nEND TYPE\n")]
  public void AMember_IsPb36(string program) {
    var result = Import(program, "pb35");
    Assert.That((result.Module, result.Diagnostics.Count > 0 && result.Diagnostics[0].Message.Contains("pb36")), Is.EqualTo(((IrModule?)null, true)));
  }

  /// <summary>pbc refuses a member call on an array element ("unexpected '.'"); this frontend calls it as on any other record.</summary>
  [Test]
  public void AMemberOfAnArrayElement_IsCalled()
    => Assert.That(Run("TYPE P\n  X AS INTEGER\n  SUB Show()\n    PRINT \"x\"; THIS.X\n  END SUB\nEND TYPE\nDIM ps(1 TO 2) AS P\nps(2).X = 7\nps(2).Show\n"), Is.EqualTo("x 7"));
}
