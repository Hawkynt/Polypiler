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

  private const string Sized = "TYPE Box\n  V AS LONG\n  PROPERTY GET Twice AS LONG = THIS.V * 2\n  PROPERTY Size AS LONG\nEND TYPE\nFUNCTION Max OF T (BYVAL a AS T, BYVAL b AS T) AS T\n  Max = IF(a > b, a, b)\nEND FUNCTION\nDIM b AS Box\nb.V = 21\nb.Size = 7\n";

  private const string Cell = "TYPE Cell OF T\n  PROPERTY Held AS T\n  V AS T\n  PROPERTY GET Copy AS T = THIS.V\n  PROPERTY SET Copy AS T\n    THIS.V = VALUE\n  END PROPERTY\nEND TYPE\nFUNCTION Id OF T (BYVAL a AS T) AS T\n  Id = a\nEND FUNCTION\nDIM c AS Cell OF DOUBLE, n AS Cell OF LONG\n";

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

  /// <summary>
  /// The type pbc infers from a ternary (#4198) and from a nullable (#4208) is the binder's widest of the two values;
  /// the size of the parameter tells which. Where pbc's x64 target does not link a procedure of <c>LEN</c> of a
  /// number, its message names the instance, <c>Zed@Long</c>.
  /// </summary>
  [TestCase("Zed IF(i = 0, i, l)", " 4")]
  [TestCase("Zed IF(i = 0, i, i)", " 2")]
  [TestCase("Zed IF(i = 0, l, 2)", " 4")]
  [TestCase("Zed IF(i = 0, 1, 100000)", " 4")]
  [TestCase("Zed IF(i = 0, i, f)", " 8")]
  [TestCase("Zed IF(i = 0, f, 2.5)", " 4")]
  [TestCase("Zed IF(i = 0, i, w)", " 4")]
  [TestCase("Zed IF(i = 0, by, i)", " 2")]
  [TestCase("Zed IF(i = 0, q, dw)", " 8")]
  [TestCase("Zed IF(i = 0, by, w)", " 2")]
  [TestCase("Zed IF(i = 0, \"abc\", \"d\")", " 3")]
  [TestCase("Zed (k ?? 1)", " 2")]
  [TestCase("Zed (k ?? l)", " 4")]
  [TestCase("Zed (kl ?? i)", " 4")]
  [TestCase("Zed (kl ?? 2.5)", " 8")]
  [TestCase("Zed kl.Value", " 4")]
  [TestCase("Zed k.HasValue", " 2")]
  [TestCase("Zed (i = 1 ANDALSO l = 0)", " 2")]
  [TestCase("Zed kl", " 6")]
  [TestCase("Zed OF LONG? (kl)", " 6")]
  [TestCase("Zed (l = 1)", " 2")]
  public void AnArgument_GivesItsTypeFromTernariesAndNullables(string call, string expected)
    => Assert.That(Run("SUB Zed OF T (BYVAL v AS T)\n  PRINT LEN(v);\nEND SUB\nDIM i AS INTEGER, l AS LONG, f AS SINGLE, w AS WORD, dw AS DWORD, by AS BYTE, q AS QUAD, d AS DOUBLE, k AS INTEGER?, kl AS LONG?\n" + call + "\n"), Is.EqualTo(expected));

  [TestCase("SUB Zed OF T (BYVAL v AS T)\n  PRINT LEN(v);\nEND SUB\nTYPE C\n  V AS DOUBLE\nEND TYPE\nDIM m AS C?\nZed m?.V\n", " 8")]
  [TestCase("SUB Zed OF T (BYVAL v AS T)\n  PRINT LEN(v);\nEND SUB\nTYPE C\n  V AS DOUBLE\nEND TYPE\nDIM m AS C?\nZed (m?.V ?? 1)\n", " 8")]
  [TestCase("SUB S OF T (v AS T)\n  PRINT v ?? 8\n  v = 4\nEND SUB\nDIM k AS LONG?, i AS INTEGER?\nS k\nPRINT k ?? 1\n", " 8\n 4")]
  [TestCase("SUB S OF T (v AS T)\n  PRINT v ?? 8\n  v = 4\nEND SUB\nDIM k AS LONG?, i AS INTEGER?\nk = 70000\ni = 3\nS k\nS i\nS OF LONG? (k)\n", " 70000\n 3\n 4")]
  [TestCase("TYPE Box OF T\n  V AS T\nEND TYPE\nDIM b AS Box OF INTEGER, m AS Box OF (INTEGER)?\nb.V = 4\nPRINT m?.V ?? 2\nm = b\nPRINT m?.V ?? 2\n", " 2\n 4")]
  [TestCase("TYPE Box OF T\n  V AS T\n  FUNCTION G() AS T = THIS.V + 1\nEND TYPE\nDIM b AS Box OF (LONG)\nDIM m AS Box OF (LONG)?\nPRINT m?.G ?? 2\nb.V = 70000\nm = b\nPRINT m?.G ?? 2; m.Value.V\n", " 2\n 70001  70000")]
  [TestCase("FUNCTION Pick OF T (a AS T, b AS T) AS T = IF(a > b, a, b)\nPRINT Pick(3, 7); Pick OF DOUBLE (2.5, 1.5)\n", " 7  2.5")]
  [TestCase("FUNCTION Twice OF T (BYVAL a AS T) AS T = a * 2\nDIM k AS LONG?\nPRINT k ?? Twice(4); IF(k.HasValue, Twice(1), Twice(70000&)); Twice(k ?? 7)\n", " 8  140000  14")]
  [TestCase("FUNCTION G OF T (a AS T) AS T\n  G = a + 1\nEND FUNCTION\nDIM n AS INTEGER\nn = 2\nPRINT IF(G(n) = 3, G(n), 0)\nIF n = 1 ORELSE G(n) = 3 THEN PRINT \"y\"\n", " 3\ny")]
  [TestCase("SUB S OF T (v AS T)\n  v = v + 4\nEND SUB\nDIM k AS INTEGER\nS OF INTEGER (k)\nPRINT k\nS OF INTEGER ((k))\nPRINT k\nS OF INTEGER k\nPRINT k\n", " 4\n 4\n 8")]
  [TestCase(Sized + "PRINT Max(b.Twice, b.V)\n", " 42")]
  [TestCase(Sized + "PRINT Max(b.Size, b.Twice)\n", " 42")]
  [TestCase(Sized + "DIM m AS Box?\nm = b\nPRINT Max(m?.Twice ?? 1, b.V)\n", " 42")]
  [TestCase(Sized + "DIM s = b.Size\nPRINT Max(s, b.V)\n", " 21")]
  [TestCase(Cell + "c.Held = 2.5\nc.Copy = 1.25\nn.Held = 70000\nn.Copy = 5\nPRINT c.Held; c.Copy; n.Held; n.Copy\n", " 2.5  1.25  70000  5")]
  [TestCase(Cell + "n.Held = 70000\nc.Copy = 1.25\nPRINT Id(n.Held); Id(c.Copy)\n", " 70000  1.25")]
  [TestCase("TYPE Box OF T\n  V AS T\n  PROPERTY GET Dbl AS T = THIS.V * 2\n  PROPERTY GET Cnt AS INTEGER = FIELD\n  PROPERTY SET Cnt = VALUE + 1\nEND TYPE\nDIM b AS Box OF LONG\nb.V = 40000\nb.Cnt = 4\nb.Cnt = b.Cnt + 1\nPRINT b.Dbl; b.Cnt; LEN(b)\n", " 80000  7  6")]
  [TestCase("FUNCTION Max OF T (BYVAL a AS T, BYVAL b AS T) AS T\n  Max = IF(a > b, a, b)\nEND FUNCTION\nTYPE Box\n  PROPERTY GET S AS LONG = Max(FIELD, 3&)\n  PROPERTY SET S AS LONG = Max(VALUE, 1&)\nEND TYPE\nDIM b AS Box\nPRINT b.S\nb.S = 70000\nPRINT b.S\n", " 3\n 70000")]
  [TestCase("FUNCTION Max OF T (BYVAL a AS T, BYVAL b AS T) AS T\n  Max = IF(a > b, a, b)\nEND FUNCTION\nTYPE Box OF T\n  PROPERTY GET S AS T = Max(FIELD, FIELD)\n  PROPERTY SET S AS T = VALUE\nEND TYPE\nDIM b AS Box OF DOUBLE\nb.S = 2.5\nPRINT b.S\n", " 2.5")]
  public void AGeneric_StandsBesideTernariesAndNullables(string program, string expected)
    => Assert.That(Run(program), Is.EqualTo(expected));

  /// <summary>Type aliases, <c>ENUM</c>s (#4242), constructors, <c>USING</c> (#4180), <c>DEFER</c> and the pb36 operators (#4233) beside generics.</summary>
  [TestCase("TYPE Handle AS LONG\nTYPE Box OF T\n  Item AS T\n  SUB Box(BYVAL v AS T)\n    THIS.Item = v\n  END SUB\n  SUB Dispose()\n    PRINT \"bye\"; THIS.Item\n  END SUB\nEND TYPE\nDIM b AS Box OF Handle\nb.Item = 70000\nPRINT b.Item\n", " 70000")]
  [TestCase("TYPE Handle AS LONG\nFUNCTION Max OF T (BYVAL a AS T, BYVAL b AS T) AS T\n  Max = a\n  IF b > a THEN Max = b\nEND FUNCTION\nDIM h AS Handle\nh = 70000\nPRINT Max(h, 3&)\n", " 70000")]
  [TestCase("TYPE Handle AS LONG\nSUB Zed OF T (BYVAL a AS T)\n  PRINT a\nEND SUB\nDIM h AS Handle\nh = 70000\nZed h + 1\nZed IF(h > 1, h, 2)\n", " 70001\n 70000")]
  [TestCase("TYPE Handle AS LONG\nFUNCTION Tw OF T AS NUMERIC (BYVAL a AS T) AS T\n  Tw = a * 2\nEND FUNCTION\nPRINT Tw OF Handle (40000)\n", " 80000")]
  [TestCase("TYPE Box OF T\n  Item AS T\n  SUB Box(BYVAL v AS T)\n    THIS.Item = v\n  END SUB\n  SUB Dispose()\n    PRINT \"bye\"; THIS.Item\n  END SUB\nEND TYPE\nTYPE LBox AS Box OF LONG\nDIM b AS LBox\nb.Item = 70000\nPRINT b.Item\n", " 70000")]
  [TestCase("TYPE LB AS Box OF LONG\nTYPE Box OF T\n  Item AS T\nEND TYPE\nDIM b AS LB\nb.Item = 70001\nPRINT b.Item\n", " 70001")]
  [TestCase("TYPE H AS LONG\nTYPE K AS H\nTYPE Box OF T\n  Item AS T\nEND TYPE\nDIM b AS Box OF K, x AS K\nb.Item = 70001\nx = 4\nSUB Zed OF T (BYVAL a AS T)\n  PRINT a\nEND SUB\nZed b.Item\nZed x\n", " 70001\n 4")]
  [TestCase("TYPE Box OF T\n  Item AS T\nEND TYPE\nTYPE LB AS Box OF LONG\nSUB Zed OF T (BYVAL a AS T)\n  PRINT a\nEND SUB\nDIM b AS LB\nb.Item = 70001\nZed b.Item\n", " 70001")]
  [TestCase("TYPE H AS LONG\nTYPE R\n  f AS H\n  FUNCTION G() AS H\n    G = THIS.f + 1\n  END FUNCTION\nEND TYPE\nSUB Zed OF T (BYVAL a AS T)\n  PRINT a\nEND SUB\nDIM r AS R\nr.f = 70001\nZed r.f\nZed r.G()\n", " 70001\n 70002")]
  [TestCase("TYPE H AS LONG\nTYPE T AS STRING\nSUB Zed OF T (BYVAL a AS T)\n  PRINT a\nEND SUB\nZed 5\nDIM s AS T\ns = \"q\"\nZed s\n", " 5\nq")]
  [TestCase("ENUM Color AS LONG\n  Red = 70000\n  Green\nEND ENUM\nSUB Zed OF T (BYVAL a AS T)\n  PRINT a\nEND SUB\nZed Red\nZed Green + 1\n", " 70000\n 70002")]
  [TestCase("ENUM Color AS LONG\n  Red = 70000\n  Green\nEND ENUM\nTYPE Box OF T\n  Item AS T\n  SUB Box(BYVAL v AS T)\n    THIS.Item = v\n  END SUB\n  SUB Dispose()\n    PRINT \"bye\"; THIS.Item\n  END SUB\nEND TYPE\nDIM b AS Box OF Color\nb.Item = Green\nPRINT b.Item\n", " 70001")]
  [TestCase("ENUM Color AS LONG\n  Red = 70000\n  Green\nEND ENUM\nSUB Zed OF T (BYVAL a AS T)\n  PRINT a\nEND SUB\nDIM c AS Color\nc = Green\nZed c\n", " 70001")]
  [TestCase("ENUM Color\n  Red\nEND ENUM\nFUNCTION Tw OF T AS NUMERIC (BYVAL a AS T) AS T\n  Tw = a * 2\nEND FUNCTION\nPRINT Tw OF Color (4)\n", " 8")]
  [TestCase("ENUM C AS QUAD\n  Red = 16777217\nEND ENUM\nSUB Zed OF T (BYVAL a AS T)\n  PRINT a\nEND SUB\nZed Red\nZed Red + 1\n", " 16777217\n 16777218")]
  [TestCase("ENUM C AS LONG\n  Red = 70001\nEND ENUM\nSUB Zed OF T (BYVAL a AS T)\n  PRINT a\nEND SUB\nSUB G\n  DIM Red AS STRING\n  Red = \"x\"\n  Zed Red\nEND SUB\nG\n", "x")]
  [TestCase("TYPE Res\n  H AS LONG\n  SUB Res(BYVAL h AS LONG)\n    THIS.H = h\n  END SUB\n  SUB Dispose()\n    PRINT \"bye\"; THIS.H\n  END SUB\nEND TYPE\nSUB Show OF T (BYVAL a AS T)\n  PRINT a\nEND SUB\nDIM r = Res(70000)\nShow r.H\n", " 70000")]
  [TestCase("TYPE Res\n  H AS LONG\n  SUB Res(BYVAL h AS LONG)\n    THIS.H = h\n  END SUB\n  SUB Dispose()\n    PRINT \"bye\"; THIS.H\n  END SUB\nEND TYPE\nSUB Show OF T (BYVAL a AS T)\n  PRINT a\nEND SUB\nSUB W()\n  USING r = Res(70000)\n  Show r.H\nEND SUB\nW\n", " 70000\nbye 70000")]
  [TestCase("TYPE Res\n  H AS LONG\n  SUB Res(BYVAL h AS LONG)\n    THIS.H = h\n  END SUB\n  SUB Dispose()\n    PRINT \"bye\"; THIS.H\n  END SUB\nEND TYPE\nSUB Go OF T (BYVAL a AS T)\n  USING r = Res(7)\n  DEFER PRINT \"d\"; a\n  PRINT \"in\"; a\nEND SUB\nGo 70000\n", "in 70000\nd 70000\nbye 7")]
  [TestCase("FUNCTION Max OF T (BYVAL a AS T, BYVAL b AS T) AS T\n  Max = a\n  IF b > a THEN Max = b\nEND FUNCTION\nSUB W()\n  DEFER PRINT Max(3, 4)\n  PRINT \"in\"\nEND SUB\nW\n", "in\n 4")]
  [TestCase("TYPE R\n  H AS LONG\n  SUB R(BYVAL v AS LONG)\n    THIS.H = v\n  END SUB\nEND TYPE\nFUNCTION G OF T (r AS T) AS LONG\n  G = r.H\nEND FUNCTION\nDIM r = R(70001)\nPRINT G(r)\n", " 70001")]
  [TestCase("TYPE R\n  H AS LONG\n  SUB R(BYVAL v AS LONG)\n    THIS.H = v\n  END SUB\nEND TYPE\nSUB W()\n  DIM q = R(5)\n  DIM b = q.H\n  PRINT b\nEND SUB\nSUB Zed OF T (BYVAL a AS T)\n  PRINT a\nEND SUB\nW\nDIM z = R(8)\nDIM y = z.H\nZed y\n", " 5\n 8")]
  [TestCase("TYPE Box OF T\n  Item AS T\n  SUB Box(BYVAL v AS T)\n    THIS.Item = v\n  END SUB\n  SUB Dispose()\n    PRINT \"bye\"; THIS.Item\n  END SUB\nEND TYPE\nDIM b AS Box OF LONG\nb.Item = 5\nb.Item += 70000\nPRINT b.Item\n", " 70005")]
  [TestCase("FUNCTION Tw OF T (BYVAL a AS T) AS T\n  FUNCTION = a\n  FUNCTION += a\nEND FUNCTION\nPRINT Tw(21&)\n", " 42")]
  [TestCase("SUB Zed OF T (BYVAL a AS T)\n  PRINT a\nEND SUB\nDIM a AS LONG\na = 70000\nZed a << 1\n", " 140000")]
  [TestCase("SUB Zed OF T (BYVAL a AS T)\n  PRINT a\nEND SUB\nDIM a AS LONG\na = 3\nZed a IN {1, 2 TO 4}\n", "-1")]
  [TestCase("TYPE Box OF T\n  Item AS T\nEND TYPE\nFUNCTION G OF T (b AS Box OF (Box OF T)) AS T\n  G = b.Item.Item\nEND FUNCTION\nDIM a AS Box OF (Box OF LONG)\na.Item.Item = 70001\nPRINT G(a)\n", " 70001")]
  [TestCase("TYPE Box OF T\n  Item AS T\nEND TYPE\nTYPE LB AS Box OF LONG\nFUNCTION G OF T (b AS Box OF T) AS T\n  G = b.Item\nEND FUNCTION\nDIM a AS LB\na.Item = 70001\nPRINT G(a)\n", " 70001")]
  [TestCase("TYPE Box OF T\n  Item AS T\nEND TYPE\nFUNCTION G OF T (b AS Box OF T, BYVAL x AS T) AS T\n  G = b.Item + x\nEND FUNCTION\nDIM a AS Box OF LONG\na.Item = 70001\nPRINT G(a, 1&)\n", " 70002")]
  [TestCase("SUB Zed OF T (BYVAL a AS T)\n  PRINT a\nEND SUB\nDIM l AS LONG\nl = 2000000000\nZed l * 2\nDIM v = l + l\nZed v\n", " 4000000000\n 4000000000")]
  public void AGeneric_StandsBesideAliasesConstructorsAndOperators(string program, string expected)
    => Assert.That(Run(program), Is.EqualTo(expected));

  /// <summary>Type arguments from a nested generic <c>TYPE</c> and from a pointer: pbc names these instances but its x64 target links neither a <c>STRING</c> field nor the pointer.</summary>
  [TestCase("TYPE Box OF T\n  Item AS T\nEND TYPE\nFUNCTION G OF T (b AS Box OF T) AS T\n  G = b.Item\nEND FUNCTION\nDIM a AS Box OF LONG, c AS Box OF STRING\na.Item = 70001\nc.Item = \"zz\"\nPRINT G(a); G(c)\n", " 70001 zz")]
  [TestCase("TYPE Pair OF (K, V)\n  A AS K\n  B AS V\nEND TYPE\nFUNCTION G OF (K, V) (p AS Pair OF (K, V)) AS V\n  G = p.B\nEND FUNCTION\nDIM a AS Pair OF (LONG, STRING)\na.B = \"yy\"\nPRINT G(a)\n", "yy")]
  [TestCase("FUNCTION G OF T (BYVAL p AS T PTR) AS T\n  G = @p\nEND FUNCTION\nDIM x AS LONG, p AS LONG PTR\nx = 70001\np = VARPTR32(x)\nPRINT G(p)\n", " 70001")]
  public void ANestedParameter_TakesItsTypeArguments(string program, string expected)
    => Assert.That(Run(program), Is.EqualTo(expected));

  /// <summary>
  /// The type pbc infers from an operator, as the size of the instance it names (<c>Zed@Quad</c>): integer
  /// <c>+ - *</c> and negation are as wide as their results can be (#4166), a <c>FIX</c> or a <c>BCD</c> computes as an <c>EXT</c>.
  /// </summary>
  [TestCase("b - 1", 2)] // INTEGER
  [TestCase("b * 2", 2)] // INTEGER
  [TestCase("b AND 7", 2)] // INTEGER
  [TestCase("b + b", 2)] // INTEGER
  [TestCase("b \\ 2", 2)] // INTEGER
  [TestCase("b - b", 2)] // INTEGER
  [TestCase("d + d", 8)] // QUAD
  [TestCase("i / l", 8)] // DOUBLE
  [TestCase("f / i", 10)] // EXT
  [TestCase("d - 1", 8)] // QUAD
  [TestCase("d * d", 8)] // QUAD
  [TestCase("d OR i", 4)] // DWORD
  [TestCase("d + i", 8)] // QUAD
  [TestCase("s + 1.5#", 8)] // DOUBLE
  [TestCase("d \\ 2", 4)] // DWORD
  [TestCase("d MOD 7", 4)] // DWORD
  [TestCase("1 + e", 8)] // DOUBLE
  [TestCase("Red + 1", 4)] // LONG
  [TestCase("Red", 2)] // INTEGER
  [TestCase("f + i", 10)] // EXT
  [TestCase("i + 1.5", 8)] // DOUBLE
  [TestCase("l + 1.5", 8)] // DOUBLE
  [TestCase("l + 1.5#", 8)] // DOUBLE
  [TestCase("f + s", 10)] // EXT
  [TestCase("i + &HFFFF", 4)] // LONG
  [TestCase("i + 1", 4)] // LONG
  [TestCase("i \\ 2 + 1", 4)] // LONG
  [TestCase("i + i", 4)] // LONG
  [TestCase("i + l", 8)] // QUAD
  [TestCase("i - 1 - 1 - 1", 4)] // LONG
  [TestCase("%K", 2)] // INTEGER
  [TestCase("%K + 1", 4)] // LONG
  [TestCase("l + 1", 8)] // QUAD
  [TestCase("1 + 2", 2)] // INTEGER
  [TestCase("40000 * 2", 4)] // LONG
  [TestCase("l * l", 8)] // QUAD
  [TestCase("l * l * l", 8)] // QUAD
  [TestCase("l ^ 2", 10)] // EXT
  [TestCase("i + 1&", 4)] // LONG
  [TestCase("i * 100000", 8)] // QUAD
  [TestCase("-i", 4)] // LONG
  [TestCase("-32768", 2)] // INTEGER
  [TestCase("-b", 2)] // INTEGER
  [TestCase("-d", 8)] // QUAD
  [TestCase("-l", 8)] // QUAD
  [TestCase("-5", 2)] // INTEGER
  [TestCase("-q", 8)] // QUAD
  [TestCase("-40000", 4)] // LONG
  [TestCase("NOT b", 1)] // BYTE
  [TestCase("NOT i", 2)] // INTEGER
  [TestCase("q + d", 8)] // QUAD
  [TestCase("q + 1", 8)] // QUAD
  [TestCase("s + 1", 8)] // DOUBLE
  [TestCase("s / e", 8)] // DOUBLE
  [TestCase("s \\ 2", 4)] // LONG
  [TestCase("s + e", 8)] // DOUBLE
  [TestCase("s * i", 8)] // DOUBLE
  [TestCase("s + l", 8)] // DOUBLE
  [TestCase("s + 1.5", 4)] // SINGLE
  [TestCase("IF(i > 1, i, l) + 1", 8)] // QUAD
  [TestCase("w AND 7", 4)] // LONG
  [TestCase("w \\ 2", 4)] // LONG
  [TestCase("w * w", 8)] // QUAD
  [TestCase("-w", 4)] // LONG
  [TestCase("w + w", 4)] // LONG
  [TestCase("x + s", 10)] // EXT
  [TestCase("f AND 2", 4)] // LONG
  [TestCase("f / f", 10)] // EXT
  [TestCase("f + f", 10)] // EXT
  [TestCase("f \\ 2", 4)] // LONG
  [TestCase("f * 2", 10)] // EXT
  [TestCase("-f", 10)] // EXT
  [TestCase("NOT f", 4)] // LONG
  [TestCase("f ^ 2", 10)] // EXT
  [TestCase("f << 1", 4)] // LONG
  [TestCase("g + f", 10)] // EXT
  [TestCase("g + g", 10)] // EXT
  [TestCase("g * i", 10)] // EXT
  [TestCase("-g", 10)] // EXT
  [TestCase("NOT s", 4)] // LONG
  [TestCase("-5???", 2)] // INTEGER
  [TestCase("-1&", 4)] // LONG
  [TestCase("-70000&", 4)] // LONG
  [TestCase("- -i", 2)] // INTEGER
  [TestCase("-(1)", 2)] // INTEGER
  public void AnOperator_GivesTheTypeOfItsResult(string argument, int size)
    => Assert.That(Run("SUB Zed OF T (BYVAL a AS T)\n  PRINT LEN(a)\nEND SUB\n%K = 10\nENUM En\n  Red\nEND ENUM\nDIM i AS INTEGER, l AS LONG, d AS DWORD, w AS WORD, b AS BYTE, q AS QUAD, s AS SINGLE, e AS DOUBLE, x AS EXT, f AS FIX, g AS BCD\ni = 1 : l = 1\nZed " + argument + "\n"), Is.EqualTo($" {size}"));

  /// <summary>pb36 types an equate by the value it folds to, here the one its instance prints the size of.</summary>
  [TestCase("%A + 1", 2)]
  [TestCase("-%A", 2)]
  [TestCase("(%A * 10000)", 4)]
  [TestCase("%A", 2)]
  [TestCase("70000", 4)]
  public void AnEquate_GivesTheTypeOfItsValue(string value, int size)
    => Assert.That(Run("SUB Zed OF T (BYVAL a AS T)\n  PRINT LEN(a)\nEND SUB\n%A = 5\n%B = " + value + "\nZed %B\n"), Is.EqualTo($" {size}"));

  [TestCase("FUNCTION Twice OF T AS NUMERIC (BYVAL a AS T) AS T\n  Twice = a * 2\nEND FUNCTION\nPRINT Twice(21); Twice(1.25)\nPRINT Twice(\"x\")\n", "generic Twice: type argument for 'T' violates constraint NUMERIC")]
  [TestCase(Max + "PRINT Max(3, 4.5)\n", "conflicting inference for generic FUNCTION Max")]
  [TestCase(Sized + "PRINT Max(b.Size, 3)\n", "conflicting inference for generic FUNCTION Max")]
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
  [TestCase(Max + "DIM a%\nDIM v = a% + 1\nPRINT Max(v, 3)\n", "conflicting inference for generic FUNCTION Max")]
  [TestCase("SUB Zed OF T AS NUMERIC (v AS T)\n  PRINT 1\nEND SUB\nDIM k AS LONG?\nZed k\n", "generic Zed: type argument for 'T' violates constraint NUMERIC")]
  [TestCase("FUNCTION F OF T (a AS T, b AS T) AS INTEGER = 1\nDIM k AS INTEGER?, n AS INTEGER\nPRINT F(k, n)\n", "conflicting inference for generic FUNCTION F")]
  [TestCase("SUB S OF T (v AS T)\n  DIM h AS T?\n  h = v\nEND SUB\nDIM n AS LONG\nS n\n", "a nullable of the type parameter T")]
  [TestCase("TYPE Box OF T\n  V AS T\n  PROPERTY Me AS Box OF T\nEND TYPE\nDIM b AS Box OF LONG\nPRINT b.V\n", "recursive TYPE Box@Long: field Me contains itself by value")]
  [TestCase("TYPE H AS STRING\nFUNCTION Tw OF T AS NUMERIC (BYVAL a AS T) AS T\n  Tw = a * 2\nEND FUNCTION\nPRINT Tw OF H (4)\n", "generic Tw: type argument for 'T' violates constraint NUMERIC")]
  [TestCase("TYPE H AS LONG PTR\nFUNCTION Tw OF T AS NUMERIC (BYVAL a AS T) AS LONG\n  Tw = 2\nEND FUNCTION\nDIM p AS H\nPRINT Tw OF H (p)\n", "generic Tw: type argument for 'T' violates constraint NUMERIC")]
  [TestCase("TYPE Box OF T\n  Item AS T\nEND TYPE\nFUNCTION G OF T (b AS Box OF T, BYVAL x AS T) AS T\n  G = b.Item + x\nEND FUNCTION\nDIM a AS Box OF LONG\na.Item = 70001\nPRINT G(a, 1&)\nPRINT G(a, 1.5)\n", "conflicting inference for generic FUNCTION G")]
  [TestCase("TYPE Box OF T\n  Item AS T\nEND TYPE\nFUNCTION G OF T (b AS Box OF T) AS T\n  G = b.Item\nEND FUNCTION\nPRINT G(5)\n", "conflicting inference for generic FUNCTION G")]
  [TestCase("TYPE Handle AS LONG\nTYPE Box OF T\n  Item AS T\n  SUB Box(BYVAL v AS T)\n    THIS.Item = v\n  END SUB\n  SUB Dispose()\n    PRINT \"bye\"; THIS.Item\n  END SUB\nEND TYPE\nDIM b AS Box OF Handle, c AS Box OF LONG\nb.Item = 70000\nc = b\nPRINT c.Item\n", "type mismatch")]
  [TestCase("TYPE Box OF T\n  Item AS T\n  SUB Box(BYVAL v AS T)\n    THIS.Item = v\n  END SUB\n  SUB Dispose()\n    PRINT \"bye\"; THIS.Item\n  END SUB\nEND TYPE\nDIM b AS Box OF LONG\nb = Box OF LONG(70000)\nPRINT b.Item\n", "type mismatch")]
  [TestCase("TYPE Box OF T\n  Item AS T\n  SUB Box(BYVAL v AS T)\n    THIS.Item = v\n  END SUB\n  SUB Dispose()\n    PRINT \"bye\"; THIS.Item\n  END SUB\nEND TYPE\nDIM b = Box OF LONG(70000)\nPRINT b.Item\n", "'Box'")]
  [TestCase("FUNCTION G OF T (BYVAL p AS T PTR) AS INTEGER = 1\nPRINT G(5)\n", "cannot infer type parameter 'T' of generic FUNCTION G")]
  [TestCase("TYPE H AS K\nTYPE K AS H\nSUB Zed OF T (BYVAL a AS T)\n  PRINT a\nEND SUB\nDIM x AS H\nZed x\n", "is circular")]
  // a member's name that is assigned is a variable of its own, which pbc infers and this asks the type argument of
  [TestCase("ENUM E AS LONG\n  Red = 7\nEND ENUM\nSUB Zed OF T (BYVAL a AS T)\n  PRINT a\nEND SUB\nRed = 1.5\nZed Red\n", "cannot infer type parameter 'T' of generic SUB Zed")]
  [TestCase("SUB Zed OF T (BYVAL a AS T)\n  PRINT a\nEND SUB\n%A = 5\n%B = %A \\ 2\nZed %B\n", "cannot infer type parameter 'T' of generic SUB Zed")]
  [TestCase("SUB Zed OF T (BYVAL a AS T)\n  PRINT a\nEND SUB\nDIM t AS STRING\nZed t - 1\n", "cannot infer type parameter 'T' of generic SUB Zed")]
  [TestCase("SUB Zed OF T (BYVAL a AS T)\n  PRINT a\nEND SUB\nDIM t AS STRING\nZed -t\n", "cannot infer type parameter 'T' of generic SUB Zed")]
  // pbc says "unknown type in field Box.$Inner"; here the instance is known, but no FUNCTION returns a record
  [TestCase("TYPE Cell OF T\n  V AS T\nEND TYPE\nTYPE Box\n  N AS INTEGER\n  PROPERTY Inner AS Cell OF LONG\nEND TYPE\nDIM b AS Box, c AS Cell OF LONG\nc.V = 70000\nb.Inner = c\nc.V = 1\nc = b.Inner\nPRINT c.V\n", "'Box.get_Inner' that returns a Cell@Long")]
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

  /// <summary>A generic <c>TYPE</c> may point at its own instance, which is made once.</summary>
  [Test]
  public void ASelfPointer_IsInstantiatedOnce()
    => Assert.That(Run("TYPE Node OF T\n  v AS T\n  n AS Node OF T PTR\nEND TYPE\nDIM x AS Node OF LONG\nx.v = 5\nPRINT x.v; LEN(x)\n"), Is.EqualTo(" 5  8"));
}
