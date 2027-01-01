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

  private const string Steps = "TYPE C\n  V AS INTEGER\n  FUNCTION Nxt() AS INTEGER\n    INCR THIS.V\n    Nxt = THIS.V\n  END FUNCTION\n  FUNCTION Out(x AS INTEGER) AS INTEGER\n    x = x + 10\n    Out = x + THIS.V\n  END FUNCTION\n  SUB Bump(BYVAL n AS INTEGER)\n    THIS.V = THIS.V + n\n  END SUB\nEND TYPE\nDIM c AS C, d AS C, a(2) AS C\n";
  private const string Through = Steps + "DIM n AS INTEGER\nn = 1\nU c, n\nPRINT c.V; n\nSUB U(q AS C, z AS INTEGER)\n";
  private const string One = "FUNCTION K%()\n  PRINT \"k\"\n  K% = 1\nEND FUNCTION\n";
  private const string InUnion = "TYPE A\n  N AS INTEGER\n  SUB B()\n    INCR THIS.N\n  END SUB\n  FUNCTION F() AS INTEGER\n    INCR THIS.N\n    F = THIS.N * 2\n  END FUNCTION\nEND TYPE\nUNION U\n  R AS A\n  L AS INTEGER\nEND UNION\nDIM u AS U\nu.L = 4\n";

  /// <summary>A FUNCTION member called in an expression writes its record and its arguments, which a procedure passes on by reference.</summary>
  [TestCase(Through + "  PRINT q.Nxt\nEND SUB\n", " 1\n 1  1")]
  [TestCase(Through + "  PRINT q.Nxt()\nEND SUB\n", " 1\n 1  1")]
  [TestCase(Through + "  PRINT q.Out(z)\nEND SUB\n", " 11\n 0  11")]
  [TestCase(Through + "  IF q.Nxt = 1 THEN PRINT \"a\"\n  IF q.Out(z) > 1 THEN PRINT \"b\"\nEND SUB\n", "a\nb\n 1  11")]
  [TestCase(Through + "  FOR i% = q.Nxt TO q.Out(z) - 10\n    PRINT i%\n  NEXT\nEND SUB\n", " 1\n 2\n 1  11")]
  [TestCase(Through + "  PRINT q.Out(q.V)\nEND SUB\n", " 20\n 10  1")]
  public void AMemberInAnExpression_WritesThroughTheParametersOfItsCaller(string program, string expected)
    => Assert.That(Run(program), Is.EqualTo(expected));

  /// <summary>What names the record is evaluated once, though its TYPE decides what a name after it is.</summary>
  [TestCase(One + Steps + "PRINT a(K%()).V\n", "k\n 0")]
  [TestCase(One + Steps + "PRINT a(K%()).Nxt\nPRINT a(1).V\n", "k\n 1\n 1")]
  [TestCase(One + Steps + "a(K%()).Bump 2\nPRINT a(1).V\n", "k\n 2")]
  public void TheRecordOfAMember_IsEvaluatedOnce(string program, string expected)
    => Assert.That(Run(program), Is.EqualTo(expected));

  /// <summary>A member call is a value wherever one stands: at the left of a comparison, in a condition, as an argument.</summary>
  [TestCase(Steps + "IF c.Nxt = 2 THEN\n  PRINT \"a\"\nELSEIF c.Nxt = 2 THEN\n  PRINT \"b\"\nEND IF\n", "b")]
  [TestCase(Steps + "DO\n  PRINT \"x\"\nLOOP UNTIL c.Nxt = 3\n", "x\nx\nx")]
  [TestCase(Steps + "IF c.V = 1 AND c.Nxt = 1 THEN PRINT \"y\"\nPRINT c.V\nIF c.V = 1 OR c.Out(2) = 3 THEN PRINT \"z\"\nIF NOT c.Nxt = 2 THEN PRINT \"n\"\nPRINT c.V\n", " 1\nz\n 2")]
  [TestCase(Steps + "PRINT c.Out(c.Nxt)\n", " 12")]
  [TestCase(Steps + "U c.Nxt\nU c.Out(3)\nPRINT c.V\nSUB U(x AS INTEGER)\n  x = x + 1\n  PRINT x\nEND SUB\n", " 2\n 15\n 1")]
  [TestCase("TYPE A\n  S AS STRING * 5\n  FUNCTION G() AS STRING\n    G = \"[\" + THIS.S + \"]\"\n  END FUNCTION\nEND TYPE\nDIM a AS A\na.S = \"ab\"\nPRINT LEN(a.G); LEN(a.G())\nIF a.G = \"[ab   ]\" THEN PRINT \"eq\"\n", " 7  7\neq")]
  public void AMemberCall_IsAValue(string program, string expected)
    => Assert.That(Run(program), Is.EqualTo(expected));

  /// <summary>A member call is the value a variable starts with (#4143), and the expression of a one-line FUNCTION, whose parameters it writes.</summary>
  [TestCase(Steps + "U c\nPRINT c.V\nSUB U(q AS C)\n  DIM x = q.Nxt\n  DIM y = q.Out(x)\n  PRINT x; y\nEND SUB\n", " 11  12\n 1")]
  [TestCase(Steps + "DIM x = c.Nxt\nx = 2.6\nPRINT x; c.V\n", " 3  1")]
  [TestCase(Steps + "DIM n AS INTEGER\nn = 1\nPRINT W2%(c, n); n; c.V\nFUNCTION W2%(q AS C, z AS INTEGER) = q.Out(z) + q.Nxt\n", " 12  11  1")]
  public void AMemberCall_StartsAVariableAndIsAOneLineFunction(string program, string expected)
    => Assert.That(Run(program), Is.EqualTo(expected));

  /// <summary>A record that lies in a UNION is changed by its members as any other.</summary>
  [TestCase(InUnion + "u.R.B\nPRINT u.L\n", " 5")]
  [TestCase(InUnion + "PRINT u.R.F; u.L\n", " 10  5")]
  [TestCase(InUnion + "CALL S\nPRINT u.L\nSUB S()\n  SHARED u AS U\n  u.R.B\n  PRINT u.R.F\nEND SUB\n", " 12\n 6")]
  public void AMemberOfARecordInAUnion_ChangesTheUnion(string program, string expected)
    => Assert.That(Run(program), Is.EqualTo(expected));

  /// <summary>
  /// A member that resizes the array it is given resizes the caller's, as a SUB does under PowerBASIC 3.5; pbc's
  /// x64 target resizes it for neither.
  /// </summary>
  [TestCase("TYPE A\n  N AS INTEGER\n  SUB G(x%())\n    REDIM x%(9)\n    x%(9) = 7\n  END SUB\n  FUNCTION H(x%()) AS INTEGER\n    REDIM x%(12)\n    x%(12) = 6\n    H = 1\n  END FUNCTION\nEND TYPE\nDIM a AS A\nDIM z%(3)\na.G z%()\nPRINT UBOUND(z%); z%(9)\n", " 9  7")]
  [TestCase("TYPE A\n  N AS INTEGER\n  SUB G(x%())\n    REDIM x%(9)\n    x%(9) = 7\n  END SUB\n  FUNCTION H(x%()) AS INTEGER\n    REDIM x%(12)\n    x%(12) = 6\n    H = 1\n  END FUNCTION\nEND TYPE\nDIM a AS A\nREDIM z%(3)\nPRINT a.H(z%()); UBOUND(z%); z%(12)\n", " 1  12  6")]
  [TestCase("TYPE A\n  N AS INTEGER\n  SUB G(x%())\n    REDIM x%(9)\n    x%(9) = 7\n  END SUB\n  FUNCTION H(x%()) AS INTEGER\n    REDIM x%(12)\n    x%(12) = 6\n    H = 1\n  END FUNCTION\nEND TYPE\nDIM a AS A\nREDIM z%(3)\nU z%()\nV z%()\nPRINT UBOUND(z%); z%(12)\nSUB U(y%())\n  DIM a AS A\n  a.G y%()\nEND SUB\nSUB V(y%())\n  DIM a AS A\n  PRINT a.H(y%()); y%(12)\nEND SUB\n", " 1  6\n 12  6")]
  public void AMember_ResizesTheArrayOfItsCaller(string program, string expected)
    => Assert.That(Run(program), Is.EqualTo(expected));

  [TestCase("c.Bump\n", "'C.Bump' takes 1 argument(s), not 0")]
  [TestCase("PRINT c.Nxt(1)\n", "'C.Nxt' takes 0 argument(s), not 1")]
  [TestCase("c.Nxt = 5\n", "the target is no variable")]
  [TestCase("PRINT c.Bump(3)\n", "Bump")]
  public void AMemberUsedWrong_IsRefusedByName(string statement, string message) {
    var result = Import(Steps + statement, "pb36");
    Assert.That((result.Module, result.Diagnostics.Count > 0 && result.Diagnostics[0].Message.Contains(message)), Is.EqualTo(((IrModule?)null, true)));
  }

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

  /// <summary>
  /// <c>m?.F</c> of a nullable (#4208) calls the member on the value it holds, which the member changes, and not at
  /// all when it holds none.
  /// </summary>
  [TestCase("TYPE C\n V AS INTEGER\n FUNCTION Nxt() AS INTEGER\n  INCR THIS.V\n  PRINT \"N\"; THIS.V\n  Nxt = THIS.V\n END FUNCTION\n FUNCTION Wr(x AS INTEGER) AS INTEGER\n  x = x + 10\n  Wr = x + THIS.V\n END FUNCTION\n SUB Bump(BYVAL n AS INTEGER)\n  THIS.V = THIS.V + n\n END SUB\nEND TYPE\nDIM o AS C, q AS C, n AS INTEGER\nDIM m AS C?\nPRINT m?.Nxt ?? 5\n", " 5")]
  [TestCase("TYPE C\n V AS INTEGER\n FUNCTION Nxt() AS INTEGER\n  INCR THIS.V\n  PRINT \"N\"; THIS.V\n  Nxt = THIS.V\n END FUNCTION\n FUNCTION Wr(x AS INTEGER) AS INTEGER\n  x = x + 10\n  Wr = x + THIS.V\n END FUNCTION\n SUB Bump(BYVAL n AS INTEGER)\n  THIS.V = THIS.V + n\n END SUB\nEND TYPE\nDIM o AS C, q AS C, n AS INTEGER\nDIM m AS C?\nm = o\nPRINT m?.Nxt ?? 5\n", "N 1\n 1")]
  [TestCase("TYPE C\n V AS INTEGER\n FUNCTION Nxt() AS INTEGER\n  INCR THIS.V\n  PRINT \"N\"; THIS.V\n  Nxt = THIS.V\n END FUNCTION\n FUNCTION Wr(x AS INTEGER) AS INTEGER\n  x = x + 10\n  Wr = x + THIS.V\n END FUNCTION\n SUB Bump(BYVAL n AS INTEGER)\n  THIS.V = THIS.V + n\n END SUB\nEND TYPE\nDIM o AS C, q AS C, n AS INTEGER\nDIM m AS C?\nm = o\nU m\nPRINT m.Value.V\nSUB U(z AS C?)\n PRINT z?.Nxt\nEND SUB\n", "N 1\n 1\n 1")]
  [TestCase("TYPE C\n V AS INTEGER\n FUNCTION Nxt() AS INTEGER\n  INCR THIS.V\n  PRINT \"N\"; THIS.V\n  Nxt = THIS.V\n END FUNCTION\n FUNCTION Wr(x AS INTEGER) AS INTEGER\n  x = x + 10\n  Wr = x + THIS.V\n END FUNCTION\n SUB Bump(BYVAL n AS INTEGER)\n  THIS.V = THIS.V + n\n END SUB\nEND TYPE\nDIM o AS C, q AS C, n AS INTEGER\nDIM m AS C?\nm = o\nU m\nPRINT m.Value.V\nSUB U(z AS C?)\n x% = z?.Nxt ?? 4\n PRINT x%\nEND SUB\n", "N 1\n 1\n 1")]
  [TestCase("TYPE C\n V AS INTEGER\n FUNCTION Nxt() AS INTEGER\n  INCR THIS.V\n  PRINT \"N\"; THIS.V\n  Nxt = THIS.V\n END FUNCTION\n FUNCTION Wr(x AS INTEGER) AS INTEGER\n  x = x + 10\n  Wr = x + THIS.V\n END FUNCTION\n SUB Bump(BYVAL n AS INTEGER)\n  THIS.V = THIS.V + n\n END SUB\nEND TYPE\nDIM o AS C, q AS C, n AS INTEGER\nDIM m AS C?\nm = o\nDIM x = m?.Nxt\nx = 2.6\nPRINT x\n", "N 1\n 3")]
  [TestCase("TYPE C\n V AS INTEGER\n FUNCTION Nxt() AS INTEGER\n  INCR THIS.V\n  PRINT \"N\"; THIS.V\n  Nxt = THIS.V\n END FUNCTION\n FUNCTION Wr(x AS INTEGER) AS INTEGER\n  x = x + 10\n  Wr = x + THIS.V\n END FUNCTION\n SUB Bump(BYVAL n AS INTEGER)\n  THIS.V = THIS.V + n\n END SUB\nEND TYPE\nDIM o AS C, q AS C, n AS INTEGER\nDIM m AS C?\nm = o\nIF n = 1 AND m?.Nxt = 1 THEN PRINT \"y\"\nPRINT m.Value.V\n", "N 1\n 1")]
  [TestCase("TYPE C\n V AS INTEGER\n FUNCTION S() AS STRING = \"v\" + STR$(THIS.V)\nEND TYPE\nDIM m AS C?, o AS C\nPRINT \"[\"; m?.S; \"]\"; m?.S ?? \"none\"\no.V = 3\nm = o\nPRINT \"[\"; m?.S; \"]\"; m?.S ?? \"none\"\n", "[]none\n[v 3]v 3")]
  [TestCase("TYPE C\n V AS INTEGER\n FUNCTION Nxt() AS INTEGER\n  INCR THIS.V\n  PRINT \"N\"; THIS.V\n  Nxt = THIS.V\n END FUNCTION\n FUNCTION Wr(x AS INTEGER) AS INTEGER\n  x = x + 10\n  Wr = x + THIS.V\n END FUNCTION\n SUB Bump(BYVAL n AS INTEGER)\n  THIS.V = THIS.V + n\n END SUB\nEND TYPE\nDIM o AS C, q AS C, n AS INTEGER\nDIM m AS C?\nm = o\nPRINT m?.Nxt ?? o.Nxt; (m?.Nxt) + 1; IF(m?.Nxt = 3, 7, 8)\n", "N 1\n 1 N 2\n 3 N 3\n 7")]
  [TestCase("TYPE C\n V AS INTEGER\n FUNCTION Nxt() AS INTEGER\n  INCR THIS.V\n  PRINT \"N\"; THIS.V\n  Nxt = THIS.V\n END FUNCTION\n FUNCTION Wr(x AS INTEGER) AS INTEGER\n  x = x + 10\n  Wr = x + THIS.V\n END FUNCTION\n SUB Bump(BYVAL n AS INTEGER)\n  THIS.V = THIS.V + n\n END SUB\nEND TYPE\nDIM o AS C, q AS C, n AS INTEGER\nDIM m AS C?\nPRINT m?.Nxt ?? o.Nxt\nPRINT o.V; m.Value.V\n", "N 1\n 1\n 1  0")]
  [TestCase("TYPE C\n V AS INTEGER\n FUNCTION Nxt() AS INTEGER\n  INCR THIS.V\n  PRINT \"N\"; THIS.V\n  Nxt = THIS.V\n END FUNCTION\n FUNCTION Wr(x AS INTEGER) AS INTEGER\n  x = x + 10\n  Wr = x + THIS.V\n END FUNCTION\n SUB Bump(BYVAL n AS INTEGER)\n  THIS.V = THIS.V + n\n END SUB\nEND TYPE\nDIM o AS C, q AS C, n AS INTEGER\nDIM m AS C?\nm = o\nDO\nLOOP UNTIL m?.Nxt = 3\nPRINT m?.V\n", "N 1\nN 2\nN 3\n 3")]
  [TestCase("TYPE C\n V AS INTEGER\n FUNCTION Nxt() AS INTEGER\n  INCR THIS.V\n  PRINT \"N\"; THIS.V\n  Nxt = THIS.V\n END FUNCTION\n FUNCTION Wr(x AS INTEGER) AS INTEGER\n  x = x + 10\n  Wr = x + THIS.V\n END FUNCTION\n SUB Bump(BYVAL n AS INTEGER)\n  THIS.V = THIS.V + n\n END SUB\nEND TYPE\nDIM o AS C, q AS C, n AS INTEGER\nDIM m AS C?\nm = o\nn = m?.Nxt + m?.Nxt * 10\nPRINT n\n", "N 1\nN 2\n 21")]
  [TestCase("TYPE C\n V AS INTEGER\n FUNCTION F() AS LONG\n  F = 70000\n END FUNCTION\nEND TYPE\nDIM m AS C?\nPRINT m?.F\nDIM x = m?.F\nx = 70000\nPRINT x\n", " 0\n 70000")]
  public void AMemberOfWhatANullableHolds_IsCalledWhenItHoldsOne(string program, string expected)
    => Assert.That(Run(program), Is.EqualTo(expected));

  /// <summary>Members in the arms of <c>IF(c, a, b)</c>, in <c>ANDALSO</c> and <c>ORELSE</c> (#4198) run only where their side does, and take nullables (#4208) as parameters.</summary>
  [TestCase("TYPE C\n V AS INTEGER\n FUNCTION Nxt() AS INTEGER\n  INCR THIS.V\n  PRINT \"N\"; THIS.V\n  Nxt = THIS.V\n END FUNCTION\n FUNCTION Wr(x AS INTEGER) AS INTEGER\n  x = x + 10\n  Wr = x + THIS.V\n END FUNCTION\n SUB Bump(BYVAL n AS INTEGER)\n  THIS.V = THIS.V + n\n END SUB\nEND TYPE\nDIM o AS C, q AS C, n AS INTEGER\nPRINT IF(n = 0, o.Nxt, q.Nxt); o.V; q.V\n", "N 1\n 1  1  0")]
  [TestCase("TYPE C\n V AS INTEGER\n FUNCTION Nxt() AS INTEGER\n  INCR THIS.V\n  PRINT \"N\"; THIS.V\n  Nxt = THIS.V\n END FUNCTION\n FUNCTION Wr(x AS INTEGER) AS INTEGER\n  x = x + 10\n  Wr = x + THIS.V\n END FUNCTION\n SUB Bump(BYVAL n AS INTEGER)\n  THIS.V = THIS.V + n\n END SUB\nEND TYPE\nDIM o AS C, q AS C, n AS INTEGER\nPRINT IF(n = 1, o.Nxt(), q.Nxt()); o.V; q.V\n", "N 1\n 1  0  1")]
  [TestCase("TYPE C\n V AS INTEGER\n FUNCTION Nxt() AS INTEGER\n  INCR THIS.V\n  PRINT \"N\"; THIS.V\n  Nxt = THIS.V\n END FUNCTION\n FUNCTION Wr(x AS INTEGER) AS INTEGER\n  x = x + 10\n  Wr = x + THIS.V\n END FUNCTION\n SUB Bump(BYVAL n AS INTEGER)\n  THIS.V = THIS.V + n\n END SUB\nEND TYPE\nDIM o AS C, q AS C, n AS INTEGER\nx% = IF(n = 0, o.Wr(n), 5)\nPRINT x%; n\n", " 10  10")]
  [TestCase("TYPE C\n V AS INTEGER\n FUNCTION Nxt() AS INTEGER\n  INCR THIS.V\n  PRINT \"N\"; THIS.V\n  Nxt = THIS.V\n END FUNCTION\n FUNCTION Wr(x AS INTEGER) AS INTEGER\n  x = x + 10\n  Wr = x + THIS.V\n END FUNCTION\n SUB Bump(BYVAL n AS INTEGER)\n  THIS.V = THIS.V + n\n END SUB\nEND TYPE\nDIM o AS C, q AS C, n AS INTEGER\nx% = IF(n = 1, o.Wr(n), 5)\nPRINT x%; n\n", " 5  0")]
  [TestCase("TYPE C\n V AS INTEGER\n FUNCTION Nxt() AS INTEGER\n  INCR THIS.V\n  PRINT \"N\"; THIS.V\n  Nxt = THIS.V\n END FUNCTION\n FUNCTION Wr(x AS INTEGER) AS INTEGER\n  x = x + 10\n  Wr = x + THIS.V\n END FUNCTION\n SUB Bump(BYVAL n AS INTEGER)\n  THIS.V = THIS.V + n\n END SUB\nEND TYPE\nDIM o AS C, q AS C, n AS INTEGER\nIF n = 1 ANDALSO o.Nxt = 1 THEN PRINT \"y\" ELSE PRINT \"n\"\nPRINT o.V\n", "n\n 0")]
  [TestCase("TYPE C\n V AS INTEGER\n FUNCTION Nxt() AS INTEGER\n  INCR THIS.V\n  PRINT \"N\"; THIS.V\n  Nxt = THIS.V\n END FUNCTION\n FUNCTION Wr(x AS INTEGER) AS INTEGER\n  x = x + 10\n  Wr = x + THIS.V\n END FUNCTION\n SUB Bump(BYVAL n AS INTEGER)\n  THIS.V = THIS.V + n\n END SUB\nEND TYPE\nDIM o AS C, q AS C, n AS INTEGER\nIF n = 0 ORELSE o.Nxt = 1 THEN PRINT \"y\" ELSE PRINT \"n\"\nPRINT o.V\n", "y\n 0")]
  [TestCase("TYPE C\n V AS INTEGER\n FUNCTION Nxt() AS INTEGER\n  INCR THIS.V\n  PRINT \"N\"; THIS.V\n  Nxt = THIS.V\n END FUNCTION\n FUNCTION Wr(x AS INTEGER) AS INTEGER\n  x = x + 10\n  Wr = x + THIS.V\n END FUNCTION\n SUB Bump(BYVAL n AS INTEGER)\n  THIS.V = THIS.V + n\n END SUB\nEND TYPE\nDIM o AS C, q AS C, n AS INTEGER\nDO\n PRINT \"b\"\nLOOP UNTIL o.V > 0 ANDALSO o.Nxt > 2 ORELSE o.Nxt > 5\nPRINT o.V\n", "b\nN 1\nb\nN 2\nN 3\nb\nN 4\n 4")]
  [TestCase("TYPE C\n V AS INTEGER\n FUNCTION Nxt() AS INTEGER\n  INCR THIS.V\n  PRINT \"N\"; THIS.V\n  Nxt = THIS.V\n END FUNCTION\n FUNCTION Wr(x AS INTEGER) AS INTEGER\n  x = x + 10\n  Wr = x + THIS.V\n END FUNCTION\n SUB Bump(BYVAL n AS INTEGER)\n  THIS.V = THIS.V + n\n END SUB\nEND TYPE\nDIM o AS C, q AS C, n AS INTEGER\nDO WHILE o.Nxt < 3 ANDALSO q.Nxt < 9\n PRINT \"b\"\nLOOP\nPRINT o.V; q.V\n", "N 1\nN 1\nb\nN 2\nN 2\nb\nN 3\n 3  2")]
  [TestCase("TYPE C\n V AS INTEGER\n FUNCTION Nxt() AS INTEGER\n  INCR THIS.V\n  PRINT \"N\"; THIS.V\n  Nxt = THIS.V\n END FUNCTION\n FUNCTION Wr(x AS INTEGER) AS INTEGER\n  x = x + 10\n  Wr = x + THIS.V\n END FUNCTION\n SUB Bump(BYVAL n AS INTEGER)\n  THIS.V = THIS.V + n\n END SUB\nEND TYPE\nDIM o AS C, q AS C, n AS INTEGER\nU o, n\nPRINT o.V; n\nSUB U(z AS C, k AS INTEGER)\n PRINT IF(k = 0, z.Nxt, 3)\n PRINT IF(k = 0, z.Wr(k), 3)\nEND SUB\n", "N 1\n 1\n 11\n 1  10")]
  [TestCase("TYPE C\n V AS INTEGER\n FUNCTION Nxt() AS INTEGER\n  INCR THIS.V\n  PRINT \"N\"; THIS.V\n  Nxt = THIS.V\n END FUNCTION\n FUNCTION Wr(x AS INTEGER) AS INTEGER\n  x = x + 10\n  Wr = x + THIS.V\n END FUNCTION\n SUB Bump(BYVAL n AS INTEGER)\n  THIS.V = THIS.V + n\n END SUB\nEND TYPE\nDIM o AS C, q AS C, n AS INTEGER\nDIM x = IF(n = 0, o.Nxt, 2)\nx = 2.6\nPRINT x\n", "N 1\n 3")]
  [TestCase("TYPE C\n V AS INTEGER\n FUNCTION Nxt() AS INTEGER\n  INCR THIS.V\n  PRINT \"N\"; THIS.V\n  Nxt = THIS.V\n END FUNCTION\n FUNCTION Wr(x AS INTEGER) AS INTEGER\n  x = x + 10\n  Wr = x + THIS.V\n END FUNCTION\n SUB Bump(BYVAL n AS INTEGER)\n  THIS.V = THIS.V + n\n END SUB\nEND TYPE\nDIM o AS C, q AS C, n AS INTEGER\nPRINT F%(o); o.V\nFUNCTION F%(z AS C) = IF(z.V = 0, z.Nxt, 9)\n", "N 1\n 1  1")]
  [TestCase("TYPE C\n V AS INTEGER\n FUNCTION Nxt() AS INTEGER\n  INCR THIS.V\n  PRINT \"N\"; THIS.V\n  Nxt = THIS.V\n END FUNCTION\n FUNCTION Wr(x AS INTEGER) AS INTEGER\n  x = x + 10\n  Wr = x + THIS.V\n END FUNCTION\n SUB Bump(BYVAL n AS INTEGER)\n  THIS.V = THIS.V + n\n END SUB\nEND TYPE\nDIM o AS C, q AS C, n AS INTEGER\nIF n = 0 AND IF(n = 0, o.Nxt, 2) = 1 THEN PRINT \"y\"\nIF n = 1 AND IF(n = 0, o.Nxt, 2) = 1 THEN PRINT \"z\"\nPRINT o.V\n", "N 1\ny\nN 2\n 2")]
  [TestCase("TYPE C\n V AS INTEGER\n FUNCTION K() AS INTEGER = IF(THIS.V > 2, 1, 0)\n FUNCTION S() AS STRING = IF(THIS.V > 2, \"big\", \"small\")\nEND TYPE\nDIM o AS C\nPRINT o.K; o.S\no.V = 3\nPRINT o.K; o.S\n", " 0 small\n 1 big")]
  [TestCase("TYPE C\n V AS INTEGER\n SUB S(a AS INTEGER?)\n  THIS.V = a ?? 8\n  a = 5\n END SUB\n FUNCTION F(a AS INTEGER?) AS INTEGER\n  F = a ?? 2\n  a = NOTHING\n END FUNCTION\nEND TYPE\nDIM o AS C, k AS INTEGER?\no.S k\nPRINT o.V; k ?? 0\nPRINT o.F(k); k ?? 1\n", " 8  5\n 5  1")]
  [TestCase("TYPE C\n V AS INTEGER\n FUNCTION Nxt() AS INTEGER\n  INCR THIS.V\n  PRINT \"N\"; THIS.V\n  Nxt = THIS.V\n END FUNCTION\n FUNCTION Wr(x AS INTEGER) AS INTEGER\n  x = x + 10\n  Wr = x + THIS.V\n END FUNCTION\n SUB Bump(BYVAL n AS INTEGER)\n  THIS.V = THIS.V + n\n END SUB\nEND TYPE\nDIM o AS C, q AS C, n AS INTEGER\nDIM m AS C?\nm = o\nm.Value.Bump 3\nPRINT m.Value.V\n", " 3")]
  [TestCase("TYPE C\n V AS INTEGER\n FUNCTION Nxt() AS INTEGER\n  INCR THIS.V\n  PRINT \"N\"; THIS.V\n  Nxt = THIS.V\n END FUNCTION\n FUNCTION Wr(x AS INTEGER) AS INTEGER\n  x = x + 10\n  Wr = x + THIS.V\n END FUNCTION\n SUB Bump(BYVAL n AS INTEGER)\n  THIS.V = THIS.V + n\n END SUB\nEND TYPE\nDIM o AS C, q AS C, n AS INTEGER\nDIM m AS C?\nm = o\nPRINT m.Value.Nxt; m.Value.V\n", "N 1\n 1  1")]
  [TestCase("TYPE C\n V AS INTEGER\n FUNCTION Nxt() AS INTEGER\n  INCR THIS.V\n  PRINT \"N\"; THIS.V\n  Nxt = THIS.V\n END FUNCTION\n FUNCTION Wr(x AS INTEGER) AS INTEGER\n  x = x + 10\n  Wr = x + THIS.V\n END FUNCTION\n SUB Bump(BYVAL n AS INTEGER)\n  THIS.V = THIS.V + n\n END SUB\nEND TYPE\nDIM o AS C, q AS C, n AS INTEGER\nON ERROR GOTO H\nDIM a AS INTEGER?\nPRINT o.Wr(n) + a\nPRINT n\nEND\nH:\nPRINT \"err\"; ERR\nRESUME NEXT\n", "err 5\n 10")]
  [TestCase("TYPE C\n V AS INTEGER\n FUNCTION Nxt() AS INTEGER\n  INCR THIS.V\n  PRINT \"N\"; THIS.V\n  Nxt = THIS.V\n END FUNCTION\n FUNCTION Wr(x AS INTEGER) AS INTEGER\n  x = x + 10\n  Wr = x + THIS.V\n END FUNCTION\n SUB Bump(BYVAL n AS INTEGER)\n  THIS.V = THIS.V + n\n END SUB\nEND TYPE\nDIM o AS C, q AS C, n AS INTEGER\nON ERROR GOTO H\nDIM a AS INTEGER?\nx% = a + o.Nxt\nPRINT o.V\nEND\nH:\nPRINT \"err\"; ERR\nRESUME NEXT\n", "err 5\n 0")]
  [TestCase("TYPE C\n V AS INTEGER\n FUNCTION HasValue() AS INTEGER = THIS.V + 1\nEND TYPE\nDIM o AS C, k AS INTEGER?\nk = 1\nPRINT o.HasValue; k.HasValue\n", " 1 -1")]
  [TestCase("TYPE C\n V AS INTEGER\n FUNCTION Value() AS INTEGER = THIS.V + 1\nEND TYPE\nDIM o AS C, k AS INTEGER?\nk = 9\nPRINT o.Value; k.Value; k ?? 0\n", " 1  9  9")]
  public void AMember_StandsBesideTernariesAndNullables(string program, string expected)
    => Assert.That(Run(program), Is.EqualTo(expected));

  /// <summary>An element of an array of nullables, which pbc's x64 target cannot assign, is evaluated once.</summary>
  [Test]
  public void AMemberOfANullableElement_EvaluatesItsSubscriptOnce()
    => Assert.That(Run("TYPE C\n V AS INTEGER\n FUNCTION Nxt() AS INTEGER\n  INCR THIS.V\n  PRINT \"N\"; THIS.V\n  Nxt = THIS.V\n END FUNCTION\n FUNCTION Wr(x AS INTEGER) AS INTEGER\n  x = x + 10\n  Wr = x + THIS.V\n END FUNCTION\n SUB Bump(BYVAL n AS INTEGER)\n  THIS.V = THIS.V + n\n END SUB\nEND TYPE\nDIM o AS C, q AS C, n AS INTEGER\nFUNCTION K%\n PRINT \"k\"\n K% = 2\nEND FUNCTION\nDIM a(3) AS C?\nPRINT a(K%)?.Nxt ?? 6\na(2) = o\nPRINT a(K%)?.Nxt ?? 6\nPRINT a(2).Value.V\n"), Is.EqualTo("k\n 6\nk\nN 1\n 1\n 1"));

  private const string OfNullable = Counter + "DIM m AS C?\n";

  [TestCase(OfNullable + "m.S\n", "has no method S")]
  [TestCase(OfNullable + "PRINT m?.S\n", "has no field 'S'")]
  [TestCase("DIM k AS INTEGER?\nPRINT k?.Nxt\n", "needs a nullable of a TYPE")]
  public void AWrongMemberOfANullable_IsRefused(string program, string message)
    => this.AWrongMemberCall_IsRefused(program, message);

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
