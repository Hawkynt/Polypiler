using System.Collections.Generic;
using NUnit.Framework;
using Polypiler.Core.Frontends.PowerBasic;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Frontends.PowerBasic;

/// <summary>
/// pb36's <c>TYPE</c> constructors and <c>USING</c> (#4180), as PB-Compiler's docs/PB36-LANGUAGE.md ("Constructors",
/// "USING") specifies them: <c>r = Type(args)</c> calls the member <c>SUB Type</c> with <c>r</c> as <c>THIS</c>;
/// <c>USING</c> declares the record and defers its <c>Dispose</c>.
/// Every expected value and message below is what <c>pbc --platform x64 --dialect pb36</c>
/// (Hawkynt/PB-Compiler@5db87d643d1250588ca1315018218ce1c33f038e) prints for the same program, except where a
/// case says otherwise.
/// </summary>
[TestFixture]
public sealed class PowerBasicTypeConstructorTests {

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

  [TestCase("TYPE Point\n  x AS LONG\n  y AS LONG\n  SUB Point(BYVAL px AS LONG, BYVAL py AS LONG)\n    THIS.x = px\n    THIS.y = py\n  END SUB\nEND TYPE\nDIM p AS Point\np = Point(3, 4)\nPRINT p.x\nPRINT p.y\n", " 3\n 4")]
  [TestCase("TYPE Point\n  x AS LONG\n  y AS LONG\n  SUB Point(BYVAL px AS LONG, BYVAL py AS LONG)\n    THIS.x = px\n    THIS.y = py\n  END SUB\n  FUNCTION Sum() AS LONG\n    Sum = THIS.x + THIS.y\n  END FUNCTION\nEND TYPE\nDIM p AS Point, q AS Point\np.x = 9\np = Point(3, 4)\nq = Point(p.y, 10)\nPRINT p.x; p.y; q.x; q.y; q.Sum\n", " 3  4  4  10  14")]
  [TestCase("TYPE Z\n  n AS INTEGER\n  SUB Z()\n    THIS.n = 5\n  END SUB\nEND TYPE\nDIM a AS Z\na.n = 1\na = Z()\nPRINT a.n\n", " 5")]
  [TestCase("TYPE Res\n  Handle AS LONG\n  SUB Res(BYVAL h AS LONG)\n    THIS.Handle = h\n  END SUB\n  SUB Dispose()\n    PRINT \"disposed\"; THIS.Handle\n  END SUB\nEND TYPE\nSUB Work()\n  DIM r AS Res, s AS Res\n  r = Res(42)\n  s = Res(43)\n  PRINT r.Handle; s.Handle\nEND SUB\nWork\n", " 42  43")]
  [TestCase("TYPE Point\n  x AS LONG\n  SUB Point(BYVAL px AS LONG)\n    THIS.x = px * 2\n  END SUB\nEND TYPE\nDIM ps(1 TO 2) AS Point\nps(2) = Point(4)\nPRINT ps(1).x; ps(2).x\n", " 0  8")]
  [TestCase("TYPE Point\n  x AS LONG\n  SUB Point(BYVAL px AS LONG)\n    THIS.x = THIS.x + px\n  END SUB\nEND TYPE\nDIM p AS Point\np.x = 10\np = Point(1)\nPRINT p.x\n", " 11")]
  [TestCase("' @title: USING (scope-guaranteed Dispose)\n' @desc:  USING v = Type(args) constructs and schedules v.Dispose() via DEFER - TRY/FINALLY guarantees it on the fault path too.\nTYPE Res\n  Handle AS LONG\n  SUB Res(BYVAL h AS LONG)\n    THIS.Handle = h\n  END SUB\n  SUB Dispose()\n    PRINT \"disposed\"; THIS.Handle\n  END SUB\nEND TYPE\nSUB Work()\n  USING r = Res(42)\n  PRINT \"using\"; r.Handle\nEND SUB\nWork\n", "using 42\ndisposed 42")]
  [TestCase("TYPE Res\n  Handle AS LONG\n  SUB Res(BYVAL h AS LONG)\n    THIS.Handle = h\n  END SUB\n  SUB Dispose()\n    PRINT \"disposed\"; THIS.Handle\n  END SUB\nEND TYPE\nSUB Work()\n  USING r AS Res\n  PRINT \"using\"; r.Handle\nEND SUB\nWork\n", "using 0\ndisposed 0")]
  [TestCase("TYPE Res\n  Handle AS LONG\n  SUB Res(BYVAL h AS LONG)\n    THIS.Handle = h\n  END SUB\n  SUB Dispose()\n    PRINT \"disposed\"; THIS.Handle\n  END SUB\nEND TYPE\nUSING r = Res(7)\nPRINT \"main\"; r.Handle\n", "main 7\ndisposed 7")]
  [TestCase("TYPE Res\n  Handle AS LONG\n  SUB Res(BYVAL h AS LONG)\n    THIS.Handle = h\n  END SUB\n  SUB Dispose()\n    PRINT \"disposed\"; THIS.Handle\n  END SUB\nEND TYPE\nSUB Work()\n  USING r = Res(5)\n  PRINT \"before\"\n  ERROR 9\nEND SUB\nON ERROR GOTO h\nWork\nPRINT \"back\"\nEND\nh:\nPRINT \"err\"; ERR\nRESUME NEXT\n", "before\ndisposed 5\nerr 9\nback")]
  [TestCase("TYPE Res\n  Handle AS LONG\n  SUB Res(BYVAL h AS LONG)\n    THIS.Handle = h\n  END SUB\n  SUB Dispose()\n    PRINT \"disposed\"; THIS.Handle\n  END SUB\nEND TYPE\nSUB Work()\n  PRINT \"start\"\n  USING r = Res(8)\nEND SUB\nWork\nPRINT \"main\"\n", "start\ndisposed 8\nmain")]
  [TestCase("TYPE Res\n  Handle AS LONG\n  SUB Res(BYVAL h AS LONG)\n    THIS.Handle = h\n  END SUB\nEND TYPE\nSUB Work()\n  DIM r = Res(42)\n  DIM s = Res(43)\n  PRINT r.Handle; s.Handle\nEND SUB\nWork\nDIM a = Res(1)\nDIM b = Res(2)\nPRINT a.Handle; b.Handle\n", " 42  43\n 1  2")]
  [TestCase("TYPE Res\n  Handle AS LONG\n  SUB Res(BYVAL h AS LONG)\n    THIS.Handle = h\n  END SUB\nEND TYPE\nDIM r AS Res = Res(5)\nPRINT r.Handle\n", " 5")]
  [TestCase("TYPE P\n  x AS LONG\n  SUB P(n AS LONG)\n    THIS.x = n\n    n = n + 1\n  END SUB\nEND TYPE\nSUB S(k AS LONG)\n  DIM q = P(k)\n  PRINT q.x;\nEND SUB\nDIM m AS LONG\nm = 7\nS m\nPRINT m\n", " 7  8")]
  [TestCase("TYPE Res\n  Handle AS LONG\n  SUB Res(BYVAL h AS LONG)\n    THIS.Handle = h\n  END SUB\nEND TYPE\nDIM a = Res(1), b = Res(2)\nPRINT a.Handle; b.Handle\n", " 1  2")]
  [TestCase("TYPE Z\n  n AS INTEGER\n  SUB Z()\n    THIS.n = 5\n  END SUB\nEND TYPE\nDIM a = Z()\nPRINT a.n\n", " 5")]
  [TestCase("TYPE P\n  x AS LONG\n  PROPERTY Size AS LONG\n  SUB P(BYVAL n AS LONG)\n    THIS.Size = n * 2\n  END SUB\n  SUB Dispose()\n    PRINT THIS.Size\n  END SUB\nEND TYPE\nSUB W()\n  USING q = P(4)\n  q.Size = q.Size + 1\nEND SUB\nW\n", " 9")]
  public void AConstructorOrUsing_Runs(string program, string expected)
    => Assert.That(Run(program), Is.EqualTo(expected));

  private const string Nullable = "TYPE C\n  V AS INTEGER\n  SUB C(BYVAL a AS INTEGER)\n    THIS.V = THIS.V + a\n  END SUB\n  FUNCTION G() AS INTEGER = THIS.V + 1\nEND TYPE\nDIM n AS INTEGER, k AS INTEGER?\nDIM m AS C?\n";

  /// <summary><c>m = Type(args)</c> of a nullable (#4208) runs the constructor in place on what it holds, as on a record, and it then holds one; the arguments may be ternaries and <c>??</c> (#4198).</summary>
  [TestCase(Nullable + "m = C(3)\nPRINT m.Value.V; m.HasValue\nm = C(4)\nPRINT m.Value.V\n", " 3 -1\n 7")]
  [TestCase(Nullable + "m = C(k ?? 3)\nPRINT m?.G ?? 9\nm = NOTHING\nPRINT m?.G ?? 9\n", " 4\n 9")]
  [TestCase(Nullable + "m = NOTHING\nm = C(3)\nm = C(m.Value.V * 2)\nPRINT m?.V\n", " 9")]
  [TestCase(Nullable + "U m\nPRINT m?.V ?? 7\nSUB U(z AS C?)\n  z = C(5)\nEND SUB\n", " 5")]
  [TestCase(Nullable + "DIM r = C(IF(n = 0, 4, 5))\nPRINT r.V\n", " 4")]
  [TestCase(Nullable + "DIM r = C(k ?? 6)\nPRINT r.V\n", " 6")]
  [TestCase(Nullable + "DIM r AS C\nr = C(3)\nm = r\nPRINT m?.G ?? 1\n", " 4")]
  [TestCase("TYPE C\n  V AS INTEGER\n  SUB C()\n    THIS.V = 5\n  END SUB\nEND TYPE\nDIM m AS C?\nm = C()\nPRINT m?.V ?? 1\n", " 5")]
  public void AConstructorOfANullable_Runs(string program, string expected)
    => Assert.That(Run(program), Is.EqualTo(expected));

  [TestCase(Nullable + "DIM q AS C? = C(3)\n", "C(...) constructs a C, but the AS clause of q names another type: write DIM q = C(...)")]
  [TestCase(Nullable + "m = C(1, 2)\n", "'C.C' takes 1 argument(s), not 2")]
  [TestCase(Nullable + "k = C(3)\n", "")]
  [TestCase("TYPE C\n  V AS INTEGER\nEND TYPE\nDIM m AS C?\nm = C(3)\n", "TYPE C has no constructor (a member SUB C)")]
  public void AWrongConstructorOfANullable_IsRefused(string program, string message)
    => AssertRefused(program, "pb36", message);

  /// <summary>pbc loses the second USING's constructor values (PB-Compiler#1025) and skips Dispose on EXIT SUB (PB-Compiler#1024); the specification, as here, does neither.</summary>
  [Test]
  public void TwoUsings_DisposeLastInFirstOut_AlsoOnExitSub()
    => Assert.That(Run("TYPE Res\n  Handle AS LONG\n  SUB Res(BYVAL h AS LONG)\n    THIS.Handle = h\n  END SUB\n  SUB Dispose()\n    PRINT \"disposed\"; THIS.Handle\n  END SUB\nEND TYPE\nSUB Work(BYVAL early AS INTEGER)\n  USING r = Res(42)\n  USING s = Res(43)\n  PRINT \"using\"; r.Handle; s.Handle\n  IF early THEN EXIT SUB\n  PRINT \"end\"\nEND SUB\nWork 0\nWork 1\nPRINT \"main\"\n"), Is.EqualTo("using 42  43\nend\ndisposed 43\ndisposed 42\nusing 42  43\ndisposed 43\ndisposed 42\nmain"));

  [TestCase("TYPE Res\n  Handle AS LONG\n  SUB Res(BYVAL h AS LONG)\n    THIS.Handle = h\n  END SUB\nEND TYPE\nSUB Work()\n  USING r = Res(42)\nEND SUB\n", "TYPE Res has no method Dispose")]
  [TestCase("TYPE Res\n  Handle AS LONG\nEND TYPE\nSUB Work()\n  USING r AS Res\nEND SUB\n", "TYPE Res has no method Dispose")]
  [TestCase("TYPE Res\n  Handle AS LONG\n  SUB Res(BYVAL h AS LONG)\n    THIS.Handle = h\n  END SUB\n  SUB Dispose()\n    PRINT \"disposed\"; THIS.Handle\n  END SUB\nEND TYPE\nSUB Work()\n  USING r AS Res(42)\nEND SUB\n", "USING r AS Res(...) was removed in pb36: write USING r = Res(...) to run the constructor, as DIM r = Res(...) does")]
  [TestCase("TYPE Point\n  x AS LONG\n  y AS LONG\nEND TYPE\nDIM p AS Point\np = Point(3, 4)\n", "TYPE Point has no constructor (a member SUB Point)")]
  [TestCase("TYPE Point\n  x AS LONG\n  SUB Point(BYVAL px AS LONG)\n    THIS.x = px\n  END SUB\nEND TYPE\nDIM p AS Point\np = Point(3, 4)\n", "Point.Point")]
  [TestCase("TYPE Point\n  x AS LONG\n  SUB Point(BYVAL px AS LONG)\n    THIS.x = px\n  END SUB\nEND TYPE\nDIM p AS Point\nDIM n AS LONG\nn = Point(3)\n", "")]
  [TestCase("TYPE P\n  x AS LONG\nEND TYPE\nDIM q = P(3)\n", "TYPE P has no constructor (a member SUB P): write DIM q AS P")]
  [TestCase("TYPE Res\n  Handle AS LONG\n  SUB Res(BYVAL h AS LONG)\n    THIS.Handle = h\n  END SUB\nEND TYPE\nDIM a = Res(1, 2)\n", "'Res.Res' takes 1 argument(s), not 2")]
  [TestCase("TYPE Res\n  Handle AS LONG\n  SUB Res(BYVAL h AS LONG)\n    THIS.Handle = h\n  END SUB\nEND TYPE\nDIM a = Res(3)\nDIM a = Res(4)\n", "the variable 'a' is already declared")]
  [TestCase("TYPE Res\n  Handle AS LONG\n  SUB Res(BYVAL h AS LONG)\n    THIS.Handle = h\n  END SUB\nEND TYPE\nDIM n AS LONG = Res(3)\n", "Res")]
  public void AWrongConstructorOrUsing_IsRefused(string program, string message)
    => AssertRefused(program, "pb36", message);

  [TestCase("' @title: USING (scope-guaranteed Dispose)\n' @desc:  USING v = Type(args) constructs and schedules v.Dispose() via DEFER - TRY/FINALLY guarantees it on the fault path too.\nTYPE Res\n  Handle AS LONG\n  SUB Res(BYVAL h AS LONG)\n    THIS.Handle = h\n  END SUB\n  SUB Dispose()\n    PRINT \"disposed\"; THIS.Handle\n  END SUB\nEND TYPE\nSUB Work()\n  USING r = Res(42)\n  PRINT \"using\"; r.Handle\nEND SUB\nWork\n")]
  [TestCase("TYPE Res\n  Handle AS LONG\nEND TYPE\nSUB Work()\n  USING r AS Res\nEND SUB\n")]
  [TestCase("TYPE Point\n  x AS LONG\n  y AS LONG\n  SUB Point(BYVAL px AS LONG, BYVAL py AS LONG)\n    THIS.x = px\n    THIS.y = py\n  END SUB\nEND TYPE\nDIM p AS Point\np = Point(3, 4)\nPRINT p.x\nPRINT p.y\n")]
  public void AConstructorOrUsing_IsPb36(string program)
    => AssertRefused(program, "pb35", "pb36");
}
