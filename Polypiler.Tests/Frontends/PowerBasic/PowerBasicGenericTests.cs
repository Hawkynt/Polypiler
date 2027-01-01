using System.Collections.Generic;
using NUnit.Framework;
using Polypiler.Core.Frontends.PowerBasic;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Frontends.PowerBasic;

/// <summary>
/// pb36's compile-time generics (#4220), as PB-Compiler's docs/PB36-LANGUAGE.md ("Generics") specifies them:
/// <c>TYPE Name OF T</c> and <c>SUB</c> or <c>FUNCTION Name OF T</c>, monomorphized per type argument list, the
/// type arguments of a procedure given or inferred from its arguments. Every expected value and message below is
/// what <c>pbc --platform x64 --dialect pb36</c> (Hawkynt/PB-Compiler@5db87d643d1250588ca1315018218ce1c33f038e)
/// prints for the same program.
/// </summary>
[TestFixture]
public sealed class PowerBasicGenericTests {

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

  private const string Max = "FUNCTION Max OF T (BYVAL a AS T, BYVAL b AS T) AS T\n  Max = a\n  IF b > a THEN Max = b\nEND FUNCTION\n";

  private const string Box = "TYPE Box OF T\n  Item AS T\nEND TYPE\n";

  [TestCase("TYPE Stack OF T\n  Count AS INTEGER\n  Items(1 TO 10) AS T\n  SUB Push(BYVAL v AS T)\n    INCR THIS.Count\n    THIS.Items(THIS.Count) = v\n  END SUB\n  FUNCTION Pop() AS T\n    Pop = THIS.Items(THIS.Count)\n    DECR THIS.Count\n  END FUNCTION\nEND TYPE\n" + Max + "DIM s AS Stack OF LONG\ns.Push 10\ns.Push 70000\nPRINT s.Pop(); s.Pop(); Max(3, 4); Max OF LONG (5, 2)\n", " 70000  10  4  5")]
  [TestCase("TYPE Box OF T\n  Item AS T\n  SUB Put(BYVAL v AS T)\n    THIS.Item = v\n  END SUB\nEND TYPE\nDIM b AS Box OF LONG\nb.Put(42)\nPRINT b.Item\n", " 42")]
  [TestCase("FUNCTION Max OF T (BYVAL a AS T, BYVAL b AS T) AS T\n  Max = a\n  IF b > a THEN\n    Max = b\n  END IF\nEND FUNCTION\nDIM r&\nr& = Max(3&, 9&)\nPRINT r&\n", " 9")]
  [TestCase("TYPE Pair OF (K, V)\n  Key AS K\n  Value AS V\nEND TYPE\nDIM p AS Pair OF (INTEGER, STRING * 5)\np.Key = 3 : p.Value = \"abc\"\nPRINT p.Key; \"[\" + p.Value + \"]\"; LEN(p)\n", " 3 [abc  ] 7")]
  [TestCase(Box + "DIM a AS Box OF LONG, b AS Box OF STRING * 4\na.Item = 100000 : b.Item = \"xy\"\nPRINT a.Item; \"[\" + b.Item + \"]\"; LEN(a); LEN(b)\n", " 100000 [xy  ] 4  4")]
  [TestCase(Max + "DIM x%, y%\nx% = 7 : y% = -2\nPRINT Max(x%, y%); Max(\"b\", \"a\")\n", " 7 b")]
  [TestCase("SUB Show OF T (BYVAL v AS T)\n  PRINT \"v=\"; v\nEND SUB\nShow 5\nShow \"s\"\nShow OF DOUBLE (1)\n", "v= 5\nv=s\nv= 1")]
  [TestCase("FUNCTION Twice OF T AS NUMERIC (BYVAL a AS T) AS T\n  Twice = a * 2\nEND FUNCTION\nPRINT Twice(21); Twice(1.25)\n", " 42  2.5")]
  [TestCase("FUNCTION Zero OF T () AS T\n  Zero = 0\nEND FUNCTION\nPRINT Zero OF INTEGER (); Zero OF DOUBLE ()\n", " 0  0")]
  [TestCase(Box + "DIM b AS Box OF (Box OF LONG)\nb.Item.Item = 70000\nPRINT b.Item.Item; LEN(b)\n", " 70000  4")]
  [TestCase(Max + "SUB Go\n  LOCAL d AS DOUBLE\n  d = 1.5\n  PRINT Max(d, 2.25#); Max(-d, -2.5#)\nEND SUB\nGo\n", " 2.25 -1.5")]
  [TestCase("DEFLNG A-Z\n" + Max + "x = 70000\nPRINT Max(x, 3&)\n", " 70000")]
  [TestCase(Max + "FUNCTION Two AS INTEGER\n  Two = 2\nEND FUNCTION\nPRINT Max(LEFT$(\"ab\", 1), \"b\"); Max(Two, 1); Max(Two(), 5)\n", "b 2  5")]
  [TestCase("TYPE Pair OF (K, V)\n  Key AS K\n  Value AS V\nEND TYPE\nSUB Show OF T (BYVAL v AS T)\n  PRINT \"v=\"; v\nEND SUB\nDIM p AS Pair OF (LONG, DOUBLE)\np.Key = 70000 : p.Value = 0.5\nShow p.Key\nShow p.Value\nShow p.Key + 1&\n", "v= 70000\nv= .5\nv= 70001")]
  [TestCase("FUNCTION Fact OF T (BYVAL n AS T) AS T\n  IF n <= 1 THEN Fact = 1 ELSE Fact = n * Fact(n - 1)\nEND FUNCTION\nPRINT Fact(10&); Fact(5)\n", " 3628800  120")]
  [TestCase("SUB Show OF T (BYVAL v AS T)\n  PRINT \"v=\"; v\nEND SUB\nTYPE Pt\n  x AS INTEGER\n  s AS STRING * 3\n  FUNCTION Twice() AS LONG\n    Twice = 2 * THIS.x\n  END FUNCTION\nEND TYPE\n%TEN = 10\nDIM a%, b&, p AS Pt\na% = 3 : b& = 70000 : p.x = 20000 : p.s = \"ab\"\nShow a% + b&\nShow 1 + 2.5\nShow a% * 2\nShow \"x\" + \"y\"\nShow -a%\nShow &HFFFF\nShow 3000000000\nShow 1.234567891\nShow p.Twice()\nShow p.x\nShow 40000 * 2\n", "v= 70003\nv= 3.5\nv= 6\nv=xy\nv=-3\nv=-1\nv= 3000000000\nv= 1.234567891\nv= 40000\nv= 20000\nv= 80000")]
  [TestCase("SUB Show OF T (BYVAL v AS T)\n  PRINT v\nEND SUB\n%TEN = 10\nShow %TEN\nDIM a%\nShow (a%)\n", " 10\n 0")]
  [TestCase("FUNCTION F (BYVAL a AS LONG) AS LONG\n  F = a\nEND FUNCTION\nPRINT F OF LONG (1)\n", " 1")]
  [TestCase("TYPE Pt\n  x AS INTEGER\nEND TYPE\nSUB S (a AS Pt OF LONG)\nEND SUB\nPRINT \"ok\"\n", "ok")]
  [TestCase("TYPE Pt\n  x AS INTEGER\nEND TYPE\nTYPE Box OF T\n  Item AS T\nEND TYPE\nDIM b AS Box OF Pt\nb.Item.x = 9\nPRINT b.Item.x; LEN(b)\n", " 9  2")]
  [TestCase("FUNCTION Max OF T (BYVAL a AS T, BYVAL b AS T) AS T\n  Max = a\n  IF b > a THEN Max = b\nEND FUNCTION\nDIM v = 5\nPRINT Max(v, 3)\n", " 5")]
  [TestCase("FUNCTION Twice OF T (BYVAL a AS T) AS T = a * 2\nPRINT Twice(21); Twice(1.25)\n", " 42  2.5")]
  [TestCase("FUNCTION Twice OF T (BYVAL a AS T) AS T\n  FUNCTION = a * 2\nEND FUNCTION\nPRINT Twice(21); Twice(1.25)\n", " 42  2.5")]
  [TestCase("SUB Grow OF T (a() AS T, BYVAL n AS INTEGER)\n  REDIM a(1 TO n)\n  a(n) = 7\nEND SUB\nDIM x(1 TO 2) AS LONG\nREDIM x(1 TO 3) AS LONG\nGrow OF LONG (x(), 5)\nPRINT UBOUND(x); x(5)\n", " 5  7")]
  [TestCase("FUNCTION Sum OF T (a() AS T) AS T\n  DIM v AS T, s AS T\n  FOR EACH v IN a()\n    s = s + v\n  NEXT\n  Sum = s\nEND FUNCTION\nDIM x(1 TO 3) AS LONG\nx(1) = 1 : x(2) = 2 : x(3) = 70000\nPRINT Sum OF LONG (x())\n", " 70003")]
  [TestCase("FUNCTION Max OF T (BYVAL a AS T, BYVAL b AS T) AS T\n  Max = a\n  IF b > a THEN Max = b\nEND FUNCTION\nDIM r = Max(2, 3)\nDIM s = Max(\"a\", \"b\")\nPRINT r; s\n", " 3 b")]
  [TestCase("FUNCTION Max OF T (BYVAL a AS T, BYVAL b AS T) AS T\n  Max = a\n  IF b > a THEN Max = b\nEND FUNCTION\nTYPE Q\n  k AS INTEGER\n  FUNCTION Max() AS INTEGER\n    Max = THIS.k\n  END FUNCTION\nEND TYPE\nDIM o AS Q\no.k = 4\nPRINT o.Max; Max(1, 2)\n", " 4  2")]
  [TestCase("FUNCTION Nxt OF T (BYVAL a AS T) AS T\n  a = a + 1\n  Nxt = a\nEND FUNCTION\nDIM n AS LONG\nn = 5\nPRINT Nxt(n); n\n", " 6  5")]
  [TestCase("TYPE Box OF T\n  Item AS T\n  FUNCTION Nxt() AS T\n    INCR THIS.Item\n    Nxt = THIS.Item\n  END FUNCTION\nEND TYPE\nSUB Show(b AS Box OF LONG)\n  PRINT b.Nxt;\nEND SUB\nDIM b AS Box OF LONG\nb.Item = 70000\nShow b\nPRINT b.Item\n", " 70001  70001")]
  [TestCase("SUB Size OF T (BYVAL v AS T)\n  PRINT LEN(v);\nEND SUB\nSUB G()\n  DIM k = \"abc\"\n  Size k\n  DIM m = k\n  Size m\nEND SUB\nG\n", " 3  3")]
  [TestCase(Max + "DIM a%\na% = 32767\nDIM v = a% + 1\nPRINT Max OF LONG (v, 3)\n", " 32768")]
  public void AGeneric_RunsPerTypeArgument(string program, string expected)
    => Assert.That(Run(program), Is.EqualTo(expected));

  [TestCase("FUNCTION Twice OF T AS NUMERIC (BYVAL a AS T) AS T\n  Twice = a * 2\nEND FUNCTION\nPRINT Twice(21); Twice(1.25)\nPRINT Twice(\"x\")\n", "generic Twice: type argument for 'T' violates constraint NUMERIC")]
  [TestCase(Max + "PRINT Max(3, 4.5)\n", "conflicting inference for generic FUNCTION Max")]
  [TestCase("FUNCTION Zero OF T () AS T\n  Zero = 0\nEND FUNCTION\nPRINT Zero()\n", "cannot infer type parameter 'T' of generic FUNCTION Zero from the arguments (give explicit type arguments: Zero OF <type>)")]
  [TestCase("TYPE Node OF T\n  v AS T\n  n AS Node OF T\nEND TYPE\nDIM x AS Node OF LONG\n", "recursive TYPE Node@Long: field n contains itself by value")]
  [TestCase("TYPE Box OF (T, T)\n  a AS T\nEND TYPE\n", "duplicate type parameter 'T'")]
  [TestCase(Box + "DIM a AS Box\n", "unknown type for variable a")]
  [TestCase(Box + "DIM a AS Box OF (LONG, LONG)\n", "generic TYPE Box takes 1 type argument(s), got 2")]
  [TestCase(Max + "PRINT Max OF (LONG, LONG) (1, 2)\n", "generic FUNCTION Max takes 1 type argument(s), got 2")]
  [TestCase("TYPE N OF T AS NUMERIC\n  v AS T\nEND TYPE\nDIM a AS N OF STRING\n", "generic N: type argument for 'T' violates constraint NUMERIC")]
  [TestCase("TYPE Pt\n  x AS INTEGER\nEND TYPE\nDIM a AS Pt OF LONG\n", "unknown type for variable a")]
  [TestCase("SUB Show OF T (BYVAL v AS T)\n  PRINT v\nEND SUB\nShow %NOPE\n", "%NOPE")]
  [TestCase("FUNCTION Max OF T (BYVAL a AS T, BYVAL b AS T) AS T\n  Max = a\n  IF b > a THEN Max = b\nEND FUNCTION\nPRINT Max OF LONG (1)\n", "'Max@Long' takes 2 argument(s), not 1")]
  [TestCase("FUNCTION Max OF T (BYVAL a AS T, BYVAL b AS T) AS T\n  Max = a\n  IF b > a THEN Max = b\nEND FUNCTION\nDIM v = v\nPRINT Max(v, 3)\n", "conflicting inference for generic FUNCTION Max")]
  [TestCase(Max + "DIM a%\nDIM v = a% + 1\nPRINT Max(v, 3)\n", "cannot infer type parameter 'T' of generic FUNCTION Max")]
  public void AWrongGeneric_IsRefused(string program, string message) {
    var result = Import(program, "pb36");
    Assert.That((result.Module, result.Diagnostics.Count > 0 && result.Diagnostics[0].Message.Contains(message)), Is.EqualTo(((IrModule?)null, true)), () => string.Join("\n", result.Diagnostics));
  }

  [TestCase("FUNCTION Twice OF T AS NUMERIC (BYVAL a AS T) AS T\n  Twice = a * 2\nEND FUNCTION\nPRINT Twice(21); Twice(1.25)\n")]
  [TestCase(Box + "DIM a AS Box OF LONG\n")]
  public void AGeneric_IsPb36(string program) {
    var result = Import(program, "pb35");
    Assert.That((result.Module, result.Diagnostics.Count > 0 && result.Diagnostics[0].Message.Contains("pb36")), Is.EqualTo(((IrModule?)null, true)), () => string.Join("\n", result.Diagnostics));
  }

  /// <summary>
  /// A generic <c>TYPE</c> may point at its own instance (pbc prints " 5  8" for this program); the instance is made
  /// once, but the lowering does not yet declare a <c>TYPE</c> that points at itself.
  /// </summary>
  [Test]
  public void ASelfPointer_IsInstantiatedOnce() {
    var result = Import("TYPE Node OF T\n  v AS T\n  n AS Node OF T PTR\nEND TYPE\nDIM x AS Node OF LONG\nx.v = 5\nPRINT x.v; LEN(x)\n", "pb36");
    Assert.That(result.Diagnostics[0].Message, Does.Contain("the type 'NODE@LONG' is not declared"));
  }
}
