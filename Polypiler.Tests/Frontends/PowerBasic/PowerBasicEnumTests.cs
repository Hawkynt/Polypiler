using System.Collections.Generic;
using NUnit.Framework;
using Polypiler.Core.Frontends.PowerBasic;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Frontends.PowerBasic;

/// <summary>
/// pb36's <c>ENUM</c> blocks and type aliases (#4242), as PB-Compiler's docs/PB36-LANGUAGE.md ("ENUM blocks", "Type
/// aliases") specifies them. Every expected value and message below is what <c>pbc --platform x64 --dialect pb36</c>
/// (Hawkynt/PB-Compiler@5db87d643d1250588ca1315018218ce1c33f038e) prints for the same program, but for the refusals of an
/// <c>ENUM</c> of a type that is no integer, which the specification rules out and pbc lets pass; the keyword and the
/// TYPE taken again as an alias name follow the specification's "reusing an existing type name".
/// </summary>
[TestFixture]
public sealed class PowerBasicEnumTests {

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

  [TestCase("ENUM Color AS INTEGER\n  Red\n  Green = 5\n  Blue\nEND ENUM\nDIM c AS Color\nc = Blue\nPRINT c; Red; Green\nSELECT CASE c\n  CASE Blue: PRINT \"blue\"\nEND SELECT\nDIM a(Blue) AS INTEGER\nPRINT UBOUND(a)\n", " 6  0  5\nblue\n 6")]
  [TestCase("ENUM Big AS LONG\n  A = 70000\n  B\nEND ENUM\nDIM x AS Big\nx = B\nPRINT x\nENUM Small\n  P\n  Q\nEND ENUM\nDIM y AS Small\ny = Q : PRINT y; Q + 0.5\n", " 70001\n 1  1.5")]
  [TestCase("ENUM Color\n  Red\nEND ENUM\nRed = 9\nPRINT Red\n", " 9")]
  [TestCase("ENUM Color\n  Red\n  Red\nEND ENUM\nPRINT Red\n", " 1")]
  [TestCase("ENUM E\n  A = -2\n  B\n  C = &H7FFF\nEND ENUM\nPRINT A; B; C\nDIM e AS E\ne = 40000\nPRINT e\n", "-2 -1  32767\n-25536")]
  [TestCase("ENUM X\n  A = 3\n  B = A * 2\n  C\nEND ENUM\nPRINT A; B; C\nSUB S\n  PRINT C + 1\nEND SUB\nS\n", " 3  6  7\n 8")]
  [TestCase("TYPE Handle AS DWORD\nTYPE H2 AS Handle\nDIM h AS H2\nh = 7\nPRINT h; h - 8\nTYPE Name8 AS STRING * 8\nDIM n AS Name8\nn = \"ab\" : PRINT \"[\" + n + \"]\"\nTYPE Pt\n  x AS INTEGER\nEND TYPE\nTYPE P2 AS Pt\nDIM p AS P2\np.x = 4 : PRINT p.x\n", " 7 -1\n[ab      ]\n 4")]
  public void AnEnumOrAnAlias_RunsAsPbcRunsIt(string program, string expected)
    => Assert.That(Run(program), Is.EqualTo(expected));

  /// <summary>A member is a value until a variable of its name is there: passed by reference it is a copy, the first assignment still reads it.</summary>
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nPRINT Red; Blue\nBlue = 9\nPRINT Blue\n", " 0  6\n 9")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nBlue = 9\nP\nPRINT Blue\nSUB P\n PRINT Blue\n Blue = 3\n PRINT Blue\nEND SUB\n", " 6\n 3\n 9")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nPRINT Blue%; Blue\nBlue% = 4\nPRINT Blue%; Blue\n", " 0  6\n 4  6")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nFOR i% = 1 TO 2\n PRINT Blue\n Blue = 9\nNEXT\nPRINT Blue\n", " 6\n 6\n 9")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nDIM Blue(3) AS INTEGER\nBlue(1) = 4\nPRINT Blue; Blue(1)\n", " 6  4")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nPRINT Blue\nFUNCTION Blue%\n Blue% = 77\nEND FUNCTION\n", " 6")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nP Blue\nPRINT Blue\nSUB P(a%)\n a% = a% + 1\n PRINT a%\nEND SUB\n", " 7\n 6")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nINCR Blue\nPRINT Blue\n", " 1")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nREAD Blue\nPRINT Blue\nDATA 44\n", " 44")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nPRINT F%(Blue) + F%(Green)\nPRINT Blue\nFUNCTION F%(a%)\n a% = a% + 1\n F% = a%\nEND FUNCTION\n", " 13\n 6")]
  [TestCase("ENUM E AS LONG\n A = 70000\nEND ENUM\nP A\nP (A)\nSUB P(x&)\n x& = x& + 1\n PRINT x&\nEND SUB\n", " 70001\n 70001")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nP Blue\nSUB P(x&)\n x& = x& + 1\n PRINT x&\nEND SUB\n", " 7")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nLET Blue = Blue + 1\nPRINT Blue\n", " 7")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nBlue = Blue\nPRINT Blue\n", " 6")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nFOR i% = 1 TO 2\n Blue = Blue + 1\n PRINT Blue\nNEXT\n", " 7\n 7")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nP\nPRINT Blue\nSUB P\n Blue = Blue * 2\n PRINT Blue\nEND SUB\n", " 12\n 6")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nDIM Blue AS SHARED INTEGER\nBlue = 9\nP\nSUB P\n PRINT Blue\nEND SUB\n", " 9")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nBlue = 9\nx% = 6\nSELECT CASE x%\nCASE Blue\n PRINT \"member\"\nCASE ELSE\n PRINT \"variable\"\nEND SELECT\n", "variable")]
  public void AMember_ReadsAsPbcReadsIt(string program, string expected)
    => Assert.That(Run(program), Is.EqualTo(expected));

  /// <summary>Values, equates, bounds and lengths are constant integers of 64 bits, a member its value there whatever variable has its name.</summary>
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\n%N = Blue\nPRINT %N\n", " 6")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\n%N = Blue + 1\nDIM a%(%N)\nPRINT UBOUND(a%)\n", " 7")]
  [TestCase("%N = 4\nENUM E\n A = %N\n B\nEND ENUM\nPRINT A; B\n", " 4  5")]
  [TestCase("ENUM E\n A = 1 OR 6\n B = NOT 0\n C = 12 AND 10\n D = 5 XOR 1\nEND ENUM\nPRINT A; B; C; D\n", " 7 -1  8  4")]
  [TestCase("ENUM E\n A = 3 > 2\nEND ENUM\nPRINT A\n", "-1")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nENUM F\n P = Blue * 2\n Q\nEND ENUM\nPRINT P; Q\n", " 12  13")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nOPTION BASE 1\nDIM a%(Blue)\nPRINT LBOUND(a%); UBOUND(a%)\n", " 1  6")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nDIM a%(Green TO Blue + 2)\nPRINT LBOUND(a%); UBOUND(a%)\n", " 5  8")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nTYPE T\n v(Blue) AS INTEGER\n s AS STRING * Blue\nEND TYPE\nDIM t AS T\nt.v(6) = 3\nt.s = \"abcdefgh\"\nPRINT t.v(6); t.s\n", " 3 abcdef")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nDIM a%() = {Red, Green, Blue}\nPRINT a%(0); a%(1); a%(2)\n", " 0  5  6")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nP\nSUB P\n DIM a%(Blue)\n a%(6) = 1\n PRINT UBOUND(a%); a%(6)\nEND SUB\n", " 6  1")]
  [TestCase("ENUM F\n R = 1\n W = 2\n RW = R OR W\n X = RW AND NOT R\nEND ENUM\nm% = RW\nPRINT m% AND W; X; RW\n", " 2  2  3")]
  [TestCase("ENUM F\n A = 1 EQV 3\n B = 1 IMP 0\n C = 5 = 5\n D = 5 <> 5\n E = 3 >= 4\nEND ENUM\nPRINT A; B; C; D; E\n", "-3 -2 -1  0  0")]
  [TestCase("ENUM E\n A = -7 MOD 4\n B = -7 \\ 2\nEND ENUM\nPRINT A; B\n", "-3 -3")]
  [TestCase("ENUM E\n A = &HFFFF\n B = &H8000\n C\n D = &B101\nEND ENUM\nPRINT A; B; C; D\n", "-1 -32768 -32767  5")]
  [TestCase("ENUM E AS LONG\n A = 40000 OR 1\n B = &H10000 OR 1\n C = 65535 AND 40000\nEND ENUM\nPRINT A; B; C\n", " 40001  65537  40000")]
  [TestCase("ENUM E AS LONG\n A = NOT 40000\n B = NOT 5\nEND ENUM\nPRINT A; B\n", "-40001 -6")]
  [TestCase("ENUM E AS QUAD\n A = 5000000000 OR 1\n B = NOT 5000000000\nEND ENUM\nPRINT A; B\n", " 5000000001 -5000000001")]
  [TestCase("ENUM E AS QUAD\n A = 9223372036854775807\n B\nEND ENUM\nPRINT A; B\n", " 9223372036854775807 -9223372036854775808")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nBlue = 9\nDIM a%(Blue)\nPRINT UBOUND(a%)\n", " 6")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nGOTO L\nM:\nDIM a%(Blue)\nPRINT UBOUND(a%); a%(2)\nEND\nL:\na%(2) = 7\nGOTO M\n", " 6  7")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nFOR i% = 1 TO 2\n DIM a%(Blue)\n a%(1) = a%(1) + 1\n PRINT a%(1)\nNEXT\n", " 1\n 2")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nBlue = 9\nDIM s AS STRING * Blue\ns = \"abcdefghijk\"\nPRINT s\n", "abcdef")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nBlue = 9\n%N = Blue\nPRINT %N; Blue\n", " 6  9")]
  [TestCase("ENUM E AS BYTE\n A = 300\nEND ENUM\n%N = A\nPRINT A; %N\n", " 44  300")]
  [TestCase("ENUM E AS BYTE\n A = 300\nEND ENUM\nDIM a%(A)\nPRINT UBOUND(a%)\n", " 300")]
  [TestCase("ENUM E AS BYTE\n A = 300\n B = A + 1\nEND ENUM\nPRINT A; B\n", " 44  45")]
  [TestCase("DIM a%(7 \\ 2), b%(1 OR 6)\nPRINT UBOUND(a%); UBOUND(b%)\n", " 3  7")]
  [TestCase("%A = 17 MOD 5\n%B = %A * 100000 OR 1\nPRINT %A; %B\n", " 2  200001")]
  [TestCase("%A = 1 OR 6\n%B = NOT 0\n%C = 3 > 2\n%D = 12 AND 10\nPRINT %A; %B; %C; %D\nDIM a%(%A OR 8)\nPRINT UBOUND(a%)\n", " 7 -1 -1  8\n 15")]
  [TestCase("ENUM E AS BYTE\n A = 255\n B\n C = -1\nEND ENUM\nPRINT A; B; C\n", " 255  0  255")]
  [TestCase("ENUM E AS WORD\n A = 65535\n B\nEND ENUM\nPRINT A; B; A + 1\n", " 65535  0  65536")]
  [TestCase("ENUM E AS DWORD\n A = 4000000000\n B\nEND ENUM\nPRINT A; B; A + B\n", " 4000000000  4000000001  8000000001")]
  [TestCase("ENUM E AS QUAD\n A = 5000000000\n B\nEND ENUM\nPRINT A; B; A * 2\n", " 5000000000  5000000001  10000000000")]
  [TestCase("ENUM E\n A = 5&\n B = 7&&\n C = &O17\nEND ENUM\nPRINT A; B; C\n", " 5  7  15")]
  [TestCase("ENUM E\n A = 1 + 2 * 3\n B = NOT 1 AND 7\n C = 2 * 3 = 6\n D = 1 XOR 3 OR 4\nEND ENUM\nPRINT A; B; C; D\n", " 7  6 -1  6")]
  public void AConstant_FoldsAsPbcFoldsIt(string program, string expected)
    => Assert.That(Run(program), Is.EqualTo(expected));

  /// <summary>Members after commas or on lines of their own; ENUM names a variable, an array or a procedure where no name follows it.</summary>
  [TestCase("ENUM E\n A, B, C = 7, D\nEND ENUM\nPRINT A; B; C; D\n", " 0  1  7  8")]
  [TestCase("ENUM E\n A, B,\n C,\n D = 9,\nEND ENUM\nPRINT A; B; C; D\n", " 0  1  2  9")]
  [TestCase("ENUM E : A = 4, B : END ENUM\nPRINT A; B\n", " 4  5")]
  [TestCase("ENUM E : A : B : END ENUM\nPRINT A; B\n", " 0  1")]
  [TestCase("ENUM E  ' names\n\n ' first\n A ' the first\n\n B\n REM x\n C\nEND ENUM ' done\nPRINT A; B; C\n", " 0  1  2")]
  [TestCase("ENUM E\nEND ENUM\nDIM x AS E\nx = 3\nPRINT x\n", " 3")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nENUM Other\n Blue = 50\nEND ENUM\nPRINT Blue\n", " 50")]
  [TestCase("ENUM = 5\nPRINT ENUM\n", " 5")]
  [TestCase("DIM ENUM(3) AS INTEGER\nENUM(1) = 5\nPRINT ENUM(1)\n", " 5")]
  [TestCase("CALL Enum(5)\nSUB Enum(BYVAL x%)\n PRINT x%\nEND SUB\n", " 5")]
  [TestCase("ENUM Enum\n A = 3\nEND ENUM\nDIM x AS Enum\nx = A\nPRINT x\n", " 3")]
  public void AnEnumsShape_IsPbcs(string program, string expected)
    => Assert.That(Run(program), Is.EqualTo(expected));

  /// <summary>An alias of a pointer is the pointer, of a TYPE the TYPE, and SIZEOF takes the name of either.</summary>
  [TestCase("TYPE LP AS LONG PTR\nDIM x AS LONG, p AS LP\nx = 5\np = VARPTR32(x)\nPRINT @p\n@p = 8\nPRINT x\n", " 5\n 8")]
  [TestCase("TYPE LP AS LONG\nDIM x AS LONG, p AS LP PTR\nx = 5\np = VARPTR32(x)\nPRINT @p\n@p = 8\nPRINT x\n", " 5\n 8")]
  [TestCase("TYPE R\n v AS LONG\n w AS INTEGER\nEND TYPE\nTYPE RP AS R PTR\nDIM r AS R, p AS RP\nr.w = 3\np = VARPTR32(r)\nPRINT @p.w\n", " 3")]
  [TestCase("TYPE LP AS LONG PTR\nTYPE L2 AS LP\nDIM x AS LONG, p AS L2\nx = 5\np = VARPTR32(x)\nPRINT @p\n", " 5")]
  [TestCase("TYPE LP AS LONG PTR\nTYPE P2 AS LP\nDIM x AS LONG, p AS P2\nx = 5\np = VARPTR32(x)\n@p = @p + 70000\nPRINT x\n", " 70005")]
  [TestCase("TYPE H AS LONG\nPRINT F(70000)\nFUNCTION F(BYVAL x AS H) AS H\n F = x * 2\nEND FUNCTION\n", " 140000")]
  [TestCase("TYPE R\n v AS LONG\nEND TYPE\nTYPE Q AS R\nDIM a AS Q\na.v = 5\nP a\nPRINT a.v\nSUB P(x AS R)\n x.v = x.v + 1\nEND SUB\n", " 6")]
  [TestCase("TYPE Pt\n x AS INTEGER\nEND TYPE\nTYPE P2 AS Pt\nTYPE L\n a AS P2\n b AS Pt\nEND TYPE\nDIM l AS L\nl.a.x = 1\nl.b.x = 2\nPRINT l.a.x; l.b.x\n", " 1  2")]
  [TestCase("TYPE H AS LONG\nDIM a(3) AS H\na(2) = 70000\nPRINT a(2)\nREDIM a(5) AS H\nPRINT UBOUND(a)\n", " 70000\n 5")]
  [TestCase("TYPE H AS LONG\nP\nP\nSUB P\n STATIC n AS H\n n = n + 40000\n PRINT n\nEND SUB\n", " 40000\n 80000")]
  [TestCase("UNION U\n l AS LONG\n b AS BYTE\nEND UNION\nTYPE V AS U\nDIM v AS V\nv.l = 258\nPRINT v.b\n", " 2")]
  [TestCase("TYPE H AS LONG\nENUM E AS H\n A = 70000\nEND ENUM\nPRINT A\nDIM x AS E\nx = 80000\nPRINT x\n", " 70000\n 80000")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nTYPE K AS Color\nDIM x AS K\nx = 40000\nPRINT x\n", "-25536")]
  [TestCase("TYPE H AS QUAD\nPRINT SIZEOF(H)\n", " 8")]
  [TestCase("TYPE R\n a AS QUAD\n b AS LONG\nEND TYPE\nTYPE H AS R\nPRINT SIZEOF(H)\nPRINT SIZEOF(R)\n", " 12\n 12")]
  [TestCase("ENUM E AS QUAD\n A\nEND ENUM\nPRINT SIZEOF(E)\nPRINT SIZEOF(A)\n", " 8\n 8")]
  [TestCase("TYPE H AS QUAD\nDIM H AS INTEGER\nPRINT SIZEOF(H)\n", " 2")]
  [TestCase("TYPE H AS STRING * 9\nTYPE U AS STRING * 5\nPRINT SIZEOF(H) + SIZEOF(U)\n", " 14")]
  [TestCase("TYPE S AS STRING\nDIM a AS S\na = \"abc\"\nPRINT a; LEN(a)\nP a\nPRINT a\nSUB P(x AS S)\n x = x + \"d\"\nEND SUB\n", "abc 3\nabcd")]
  [TestCase("TYPE H AS LONG\nDIM a(3) AS H\na(1) = 70000\nP a()\nPRINT a(1)\nSUB P(x() AS H)\n x(1) = x(1) + 1\nEND SUB\n", " 70001")]
  [TestCase("TYPE R\n a AS LONG\nEND TYPE\nTYPE Q AS R\nDIM a AS Q, b AS R\na.a = 1\nb.a = 1\nPRINT a.a = b.a\n", "-1")]
  public void AnAlias_IsWhatItNames(string program, string expected)
    => Assert.That(Run(program), Is.EqualTo(expected));

  /// <summary>A nullable of an alias or an ENUM (#4208) is one of the type it names, and an alias may name a nullable.</summary>
  [TestCase("ENUM E AS LONG\n A = 70000\nEND ENUM\nDIM x AS E?\nPRINT x ?? 1\nx = A\nPRINT x + 1\n", " 1\n 70001")]
  [TestCase("TYPE R\n a AS LONG\nEND TYPE\nTYPE Q AS R\nDIM x AS Q?\nPRINT x?.a ?? 9\nDIM r AS R\nr.a = 4\nx = r\nPRINT x?.a\n", " 9\n 4")]
  [TestCase("TYPE H AS LONG\nTYPE N AS H?\nDIM x AS N\nPRINT x ?? 2\nx = 70000\nPRINT x ?? 2\n", " 2\n 70000")]
  [TestCase("TYPE N AS LONG?\nDIM x AS N\nP\nPRINT x ?? 2\nSUB P\n SHARED x\n x = 5\nEND SUB\n", " 5")]
  [TestCase("TYPE N AS LONG?\nDIM x AS N\nx = 4\nP x\nPRINT x ?? 2\nSUB P(y AS N)\n PRINT y ?? 3\n y = NOTHING\nEND SUB\n", " 4\n 2")]
  [TestCase("TYPE N AS LONG?\nDIM x AS LONG?\nx = 4\nP x\nPRINT x ?? 2\nSUB P(y AS N)\n PRINT y ?? 3\n y = NOTHING\nEND SUB\n", " 4\n 2")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nDIM x AS Color?\nx = Green\nPRINT x ?? Blue\nx = NOTHING\nPRINT x ?? Blue\n", " 5\n 6")]
  [TestCase("TYPE H AS LONG\nDIM x AS H?\nDIM y AS LONG\nON ERROR GOTO L\ny = x\nEND\nL:\nPRINT ERR\n", " 5")]
  [TestCase("TYPE N AS LONG?\nDIM x AS N, y AS LONG?\ny = 5\nx = y\nPRINT x ?? 1\n", " 5")]
  [TestCase("TYPE N AS LONG?\nTYPE M AS N\nDIM x AS N, y AS M\ny = 5\nx = y\nPRINT x ?? 1\n", " 5")]
  [TestCase("TYPE H AS LONG\nTYPE N AS H?\nPRINT SIZEOF(N)\nDIM x AS N\nPRINT LEN(x); SIZEOF(x)\n", " 6\n 6  6")]
  [TestCase("TYPE H AS LONG\nDIM x AS H?\nx = 3\nDIM y AS H?\ny = x\nPRINT y ?? 1\n", " 3")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nDIM x AS INTEGER?\nx = 3\nBlue = x\nPRINT Blue\n", " 3")]
  public void ANullableOfAnAlias_IsOneOfItsType(string program, string expected)
    => Assert.That(Run(program), Is.EqualTo(expected));

  /// <summary>A constant IF(), ANDALSO or ORELSE (#4198) is the value of the arm taken, in members, equates, bounds and lengths.</summary>
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nENUM E\n A = IF(1, 3, 4)\n B\nEND ENUM\nPRINT A; B\n", " 3  4")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nENUM E\n A = IF(Red, 3, Blue)\n B = IF(Blue > 5, Blue * 2, 0)\nEND ENUM\nPRINT A; B\n", " 6  12")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nENUM E\n A = Blue ANDALSO Green\n B = Red ORELSE 0\n C = Red ANDALSO 1\n D = Red ORELSE Blue\nEND ENUM\nPRINT A; B; C; D\n", "-1  0  0 -1")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\n%N = IF(Blue > 5, Blue, 0)\n%M = Red ORELSE Blue\nPRINT %N; %M\n", " 6 -1")]
  [TestCase("%N = IF(1 = 2, 3, 4)\n%M = IF(0, 1, 2) + 5\nPRINT %N; %M\n", " 4  7")]
  [TestCase("%N = IF(0, 1 \\ 0, 4)\nPRINT %N\n", " 4")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nDIM a(IF(Blue > 3, Blue, 2)) AS INTEGER\nPRINT UBOUND(a)\n", " 6")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nBlue = 1\nDIM a(IF(Blue > 3, Blue, 2)) AS INTEGER\nPRINT UBOUND(a)\n", " 6")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nDIM s AS STRING * IF(Blue, 5, 2)\ns = \"abcdefgh\"\nPRINT s; LEN(s)\n", "abcde 5")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nx% = 1\nPRINT IF(x%, Blue, Green)\nPRINT IF(x% = 0, Blue, Green)\n", " 6\n 5")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nPRINT IF(Red, 1, 2); IF(Blue, 1, 2)\n", " 2  1")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nx% = 6\nSELECT CASE x%\n CASE Red TO Green: PRINT \"a\"\n CASE IF(1, Blue, 0): PRINT \"b\"\nEND SELECT\n", "b")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nDIM a() = {Red, Blue, IF(Green, 9, 1)}\nPRINT a(0); a(1); a(2)\nFOR EACH v IN a()\n PRINT v;\nNEXT\nPRINT\n", " 0  6  9\n 0  6  9")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\ni% = 0\nDO\n i% = i% + 1\n IF i% < 3 THEN ITERATE\nLOOP UNTIL i% >= Blue ORELSE F%(Red) > 9\nPRINT i%\nFUNCTION F%(a%)\n a% = a% + 1\n F% = a%\nEND FUNCTION\n", " 6")]
  public void AConstantTernary_FoldsToItsArm(string program, string expected)
    => Assert.That(Run(program), Is.EqualTo(expected));

  /// <summary>The value of a first assignment to the name of a member reads the member where pbc binds it before it makes the variable; an argument, the operand of - or NOT, an IF() and a ?? read the new variable.</summary>
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nx% = 2\nBlue = Blue + x%\nPRINT Blue\n", " 8")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nx% = 2\nBlue = Blue * (x% + 1)\nPRINT Blue\n", " 18")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nx% = 2\nBlue = Blue + 1 + x%\nPRINT Blue\n", " 9")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nBlue = Blue + Green\nPRINT Blue\n", " 11")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nBlue = Blue > 3\nPRINT Blue\n", "-1")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nBlue = (Blue)\nPRINT Blue\n", " 6")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nBlue = Blue ^ 2\nPRINT Blue\n", " 36")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nDIM Blue AS LONG\nBlue = Blue + 1\nPRINT Blue\n", " 1")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nDIM Blue AS LONG\nx% = 1\nBlue = Blue + x%\nPRINT Blue\n", " 1")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nBlue = 9\nBlue = Blue + 1\nPRINT Blue\n", " 10")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nBlue = ABS(Blue)\nPRINT Blue\n", " 0")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nDIM a%(9)\na%(6) = 4\na%(0) = 3\nBlue = a%(Blue)\nPRINT Blue\n", " 3")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nBlue = -Blue\nPRINT Blue\n", " 0")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nBlue = NOT Blue\nPRINT Blue\n", "-1")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nBlue = F%(Blue)\nPRINT Blue\nFUNCTION F%(a%)\n a% = a% + 1\n F% = a%\nEND FUNCTION\n", " 1")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nx% = 1\nBlue = F%(IF(x%, Blue, 4))\nPRINT Blue\nFUNCTION F%(a%)\n a% = a% + 1\n F% = a%\nEND FUNCTION\n", " 1")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nBlue = 1 + IF(Blue = 6, 3, 4)\nPRINT Blue\n", " 5")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nBlue = Blue + IF(Blue = 6, 3, 4)\nPRINT Blue\n", " 10")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nBlue = (IF(Blue = 6, 3, 4))\nPRINT Blue\n", " 4")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nBlue = Blue ANDALSO 1\nPRINT Blue\n", " 0")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nBlue = IF(1, Blue, 4)\nPRINT Blue\n", " 0")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nBlue = IF(Red, 1, Blue + 1)\nPRINT Blue\n", " 1")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nx% = 1\nBlue = IF(x%, Blue, 4)\nPRINT Blue\n", " 0")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nx% = 0\nBlue = IF(x%, 4, Blue)\nPRINT Blue\n", " 0")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nDIM x AS INTEGER?\nBlue = x ?? Blue\nPRINT Blue\n", " 0")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nDIM x AS INTEGER?\nBlue = 1 + (x ?? Blue)\nPRINT Blue\n", " 1")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nFOR i% = 1 TO 2\n Blue = IF(i%, Blue + 1, 4)\n PRINT Blue\nNEXT\n", " 1\n 2")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nBlue = 1\nBlue = IF(Blue, Blue + 1, 4)\nPRINT Blue\n", " 2")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nx% = 1\nP\nSUB P\n SHARED x%\n Blue = IF(x%, Blue, 4)\n PRINT Blue\nEND SUB\n", " 0")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nDIM x AS INTEGER?\nBlue = x ?? Blue\nPRINT Blue\nx = 2\nBlue = x ?? Blue\nPRINT Blue\n", " 0\n 2")]
  public void AFirstAssignment_ReadsTheNewVariableElsewhere(string program, string expected)
    => Assert.That(Run(program), Is.EqualTo(expected));

  /// <summary>The value of a first assignment to the name of a member reads the member in all its outermost operator has on the left and in a name or a member access alone (#4177), the new variable anywhere else, as pbc binds them.</summary>
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nTYPE R\n a AS LONG\n FUNCTION F(n AS LONG) AS LONG\n  FUNCTION = n + 1\n END FUNCTION\n FUNCTION H(n AS LONG, m AS LONG) AS LONG = n * 10 + m\n b(9) AS LONG\nEND TYPE\nDIM r AS R, a(9) AS LONG\na(0) = 50: a(6) = 60\nr.b(0) = 70: r.b(6) = 80\nBlue = r.F(-Blue)\nPRINT Blue\nFUNCTION G(n AS LONG) AS LONG\n FUNCTION = n + 1\nEND FUNCTION\n", "-5")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nTYPE R\n a AS LONG\n FUNCTION F(n AS LONG) AS LONG\n  FUNCTION = n + 1\n END FUNCTION\n FUNCTION H(n AS LONG, m AS LONG) AS LONG = n * 10 + m\n b(9) AS LONG\nEND TYPE\nDIM r AS R, a(9) AS LONG\na(0) = 50: a(6) = 60\nr.b(0) = 70: r.b(6) = 80\nBlue = r.F(Blue + 1)\nPRINT Blue\nFUNCTION G(n AS LONG) AS LONG\n FUNCTION = n + 1\nEND FUNCTION\n", " 8")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nTYPE R\n a AS LONG\n FUNCTION F(n AS LONG) AS LONG\n  FUNCTION = n + 1\n END FUNCTION\n FUNCTION H(n AS LONG, m AS LONG) AS LONG = n * 10 + m\n b(9) AS LONG\nEND TYPE\nDIM r AS R, a(9) AS LONG\na(0) = 50: a(6) = 60\nr.b(0) = 70: r.b(6) = 80\nBlue = r.F(G(Blue))\nPRINT Blue\nFUNCTION G(n AS LONG) AS LONG\n FUNCTION = n + 1\nEND FUNCTION\n", " 8")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nTYPE R\n a AS LONG\n FUNCTION F(n AS LONG) AS LONG\n  FUNCTION = n + 1\n END FUNCTION\n FUNCTION H(n AS LONG, m AS LONG) AS LONG = n * 10 + m\n b(9) AS LONG\nEND TYPE\nDIM r AS R, a(9) AS LONG\na(0) = 50: a(6) = 60\nr.b(0) = 70: r.b(6) = 80\nBlue = G(r.F(Blue))\nPRINT Blue\nFUNCTION G(n AS LONG) AS LONG\n FUNCTION = n + 1\nEND FUNCTION\n", " 2")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nTYPE R\n a AS LONG\n FUNCTION F(n AS LONG) AS LONG\n  FUNCTION = n + 1\n END FUNCTION\n FUNCTION H(n AS LONG, m AS LONG) AS LONG = n * 10 + m\n b(9) AS LONG\nEND TYPE\nDIM r AS R, a(9) AS LONG\na(0) = 50: a(6) = 60\nr.b(0) = 70: r.b(6) = 80\nBlue = r.F(r.F(Blue))\nPRINT Blue\nFUNCTION G(n AS LONG) AS LONG\n FUNCTION = n + 1\nEND FUNCTION\n", " 8")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nTYPE R\n a AS LONG\n FUNCTION F(n AS LONG) AS LONG\n  FUNCTION = n + 1\n END FUNCTION\n FUNCTION H(n AS LONG, m AS LONG) AS LONG = n * 10 + m\n b(9) AS LONG\nEND TYPE\nDIM r AS R, a(9) AS LONG\na(0) = 50: a(6) = 60\nr.b(0) = 70: r.b(6) = 80\nBlue = -r.F(Blue)\nPRINT Blue\nFUNCTION G(n AS LONG) AS LONG\n FUNCTION = n + 1\nEND FUNCTION\n", "-1")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nTYPE R\n a AS LONG\n FUNCTION F(n AS LONG) AS LONG\n  FUNCTION = n + 1\n END FUNCTION\n FUNCTION H(n AS LONG, m AS LONG) AS LONG = n * 10 + m\n b(9) AS LONG\nEND TYPE\nDIM r AS R, a(9) AS LONG\na(0) = 50: a(6) = 60\nr.b(0) = 70: r.b(6) = 80\nBlue = IF(1, r.F(Blue), 2)\nPRINT Blue\nFUNCTION G(n AS LONG) AS LONG\n FUNCTION = n + 1\nEND FUNCTION\n", " 1")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nTYPE R\n a AS LONG\n FUNCTION F(n AS LONG) AS LONG\n  FUNCTION = n + 1\n END FUNCTION\n FUNCTION H(n AS LONG, m AS LONG) AS LONG = n * 10 + m\n b(9) AS LONG\nEND TYPE\nDIM r AS R, a(9) AS LONG\na(0) = 50: a(6) = 60\nr.b(0) = 70: r.b(6) = 80\nBlue = r.H(Blue, -Blue)\nPRINT Blue\nFUNCTION G(n AS LONG) AS LONG\n FUNCTION = n + 1\nEND FUNCTION\n", " 54")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nTYPE R\n a AS LONG\n FUNCTION F(n AS LONG) AS LONG\n  FUNCTION = n + 1\n END FUNCTION\n FUNCTION H(n AS LONG, m AS LONG) AS LONG = n * 10 + m\n b(9) AS LONG\nEND TYPE\nDIM r AS R, a(9) AS LONG\na(0) = 50: a(6) = 60\nr.b(0) = 70: r.b(6) = 80\nBlue = r.F(a(Blue))\nPRINT Blue\nFUNCTION G(n AS LONG) AS LONG\n FUNCTION = n + 1\nEND FUNCTION\n", " 61")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nTYPE R\n a AS LONG\n FUNCTION F(n AS LONG) AS LONG\n  FUNCTION = n + 1\n END FUNCTION\n FUNCTION H(n AS LONG, m AS LONG) AS LONG = n * 10 + m\n b(9) AS LONG\nEND TYPE\nDIM r AS R, a(9) AS LONG\na(0) = 50: a(6) = 60\nr.b(0) = 70: r.b(6) = 80\nBlue = r.b(Blue)\nPRINT Blue\nFUNCTION G(n AS LONG) AS LONG\n FUNCTION = n + 1\nEND FUNCTION\n", " 80")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nTYPE R\n a AS LONG\n FUNCTION F(n AS LONG) AS LONG\n  FUNCTION = n + 1\n END FUNCTION\n FUNCTION H(n AS LONG, m AS LONG) AS LONG = n * 10 + m\n b(9) AS LONG\nEND TYPE\nDIM r AS R, a(9) AS LONG\na(0) = 50: a(6) = 60\nr.b(0) = 70: r.b(6) = 80\nBlue = 1 + r.F(Blue)\nPRINT Blue\nFUNCTION G(n AS LONG) AS LONG\n FUNCTION = n + 1\nEND FUNCTION\n", " 2")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nTYPE R\n a AS LONG\n FUNCTION F(n AS LONG) AS LONG\n  FUNCTION = n + 1\n END FUNCTION\n FUNCTION H(n AS LONG, m AS LONG) AS LONG = n * 10 + m\n b(9) AS LONG\nEND TYPE\nDIM r AS R, a(9) AS LONG\na(0) = 50: a(6) = 60\nr.b(0) = 70: r.b(6) = 80\nBlue = Blue + r.F(Blue)\nPRINT Blue\nFUNCTION G(n AS LONG) AS LONG\n FUNCTION = n + 1\nEND FUNCTION\n", " 7")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nTYPE R\n a AS LONG\n FUNCTION F(n AS LONG) AS LONG = n + 1\n SUB S\n  Blue = THIS.F(Blue)\n  THIS.a = Blue\n END SUB\nEND TYPE\nDIM r AS R\nr.S\nPRINT r.a; Blue\n", " 7  6")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nTYPE R\n a AS LONG\n FUNCTION F(n AS LONG) AS LONG\n  FUNCTION = n + 1\n END FUNCTION\n FUNCTION H(n AS LONG, m AS LONG) AS LONG = n * 10 + m\n b(9) AS LONG\nEND TYPE\nDIM r AS R, a(9) AS LONG\na(0) = 50: a(6) = 60\nr.b(0) = 70: r.b(6) = 80\nBlue = 1\nBlue = r.F(Blue)\nPRINT Blue\nFUNCTION G(n AS LONG) AS LONG\n FUNCTION = n + 1\nEND FUNCTION\n", " 2")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nTYPE R\n a AS LONG\nEND TYPE\nDIM q(9) AS R\nq(0).a = 50: q(6).a = 70\nBlue = q(Blue).a\nPRINT Blue\n", " 70")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nTYPE R\n a AS LONG\n FUNCTION F(n AS LONG) AS LONG = THIS.a + n\nEND TYPE\nDIM q(9) AS R\nq(0).a = 50: q(6).a = 70\nBlue = q(Blue).F(Blue)\nPRINT Blue\n", " 76")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nTYPE R\n a AS LONG\n FUNCTION F(n AS LONG) AS LONG\n  FUNCTION = n + 1\n END FUNCTION\n FUNCTION H(n AS LONG, m AS LONG) AS LONG = n * 10 + m\n b(9) AS LONG\nEND TYPE\nDIM r AS R, a(9) AS LONG\na(0) = 50: a(6) = 60\nr.b(0) = 70: r.b(6) = 80\nBlue = r.F(IF(1, Blue, 2))\nPRINT Blue\nFUNCTION G(n AS LONG) AS LONG\n FUNCTION = n + 1\nEND FUNCTION\n", " 7")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\na.b = 4\nBlue = a.b + Blue\nPRINT Blue\n", " 4")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nTYPE R\n a AS LONG\nEND TYPE\nDIM r AS R, p AS R PTR\nr.a = 7\np = VARPTR32(r)\nBlue = @p.a + Blue\nPRINT Blue\n", " 7")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nTYPE R\n a AS LONG\n FUNCTION F(n AS LONG) AS LONG = n + 1\nEND TYPE\nDIM r AS R, q(9) AS R, a(9) AS LONG\nq(0).a = 50: q(6).a = 70: a(0) = 50: a(6) = 60: x% = 2\nBlue = x% + Blue\nPRINT Blue\nFUNCTION G(n AS LONG) AS LONG\n FUNCTION = n + 1\nEND FUNCTION\n", " 2")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nTYPE R\n a AS LONG\n FUNCTION F(n AS LONG) AS LONG = n + 1\nEND TYPE\nDIM r AS R, q(9) AS R, a(9) AS LONG\nq(0).a = 50: q(6).a = 70: a(0) = 50: a(6) = 60: x% = 2\nBlue = Blue + Blue\nPRINT Blue\nFUNCTION G(n AS LONG) AS LONG\n FUNCTION = n + 1\nEND FUNCTION\n", " 6")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nTYPE R\n a AS LONG\n FUNCTION F(n AS LONG) AS LONG = n + 1\nEND TYPE\nDIM r AS R, q(9) AS R, a(9) AS LONG\nq(0).a = 50: q(6).a = 70: a(0) = 50: a(6) = 60: x% = 2\nBlue = G(Blue) + 1\nPRINT Blue\nFUNCTION G(n AS LONG) AS LONG\n FUNCTION = n + 1\nEND FUNCTION\n", " 8")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nTYPE R\n a AS LONG\n FUNCTION F(n AS LONG) AS LONG = n + 1\nEND TYPE\nDIM r AS R, q(9) AS R, a(9) AS LONG\nq(0).a = 50: q(6).a = 70: a(0) = 50: a(6) = 60: x% = 2\nBlue = 1 + G(Blue)\nPRINT Blue\nFUNCTION G(n AS LONG) AS LONG\n FUNCTION = n + 1\nEND FUNCTION\n", " 2")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nTYPE R\n a AS LONG\n FUNCTION F(n AS LONG) AS LONG = n + 1\nEND TYPE\nDIM r AS R, q(9) AS R, a(9) AS LONG\nq(0).a = 50: q(6).a = 70: a(0) = 50: a(6) = 60: x% = 2\nBlue = -Blue + 1\nPRINT Blue\nFUNCTION G(n AS LONG) AS LONG\n FUNCTION = n + 1\nEND FUNCTION\n", "-5")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nTYPE R\n a AS LONG\n FUNCTION F(n AS LONG) AS LONG = n + 1\nEND TYPE\nDIM r AS R, q(9) AS R, a(9) AS LONG\nq(0).a = 50: q(6).a = 70: a(0) = 50: a(6) = 60: x% = 2\nBlue = 1 + -Blue\nPRINT Blue\nFUNCTION G(n AS LONG) AS LONG\n FUNCTION = n + 1\nEND FUNCTION\n", " 1")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nTYPE R\n a AS LONG\n FUNCTION F(n AS LONG) AS LONG = n + 1\nEND TYPE\nDIM r AS R, q(9) AS R, a(9) AS LONG\nq(0).a = 50: q(6).a = 70: a(0) = 50: a(6) = 60: x% = 2\nBlue = (x% + 1) * Blue\nPRINT Blue\nFUNCTION G(n AS LONG) AS LONG\n FUNCTION = n + 1\nEND FUNCTION\n", " 0")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nTYPE R\n a AS LONG\n FUNCTION F(n AS LONG) AS LONG = n + 1\nEND TYPE\nDIM r AS R, q(9) AS R, a(9) AS LONG\nq(0).a = 50: q(6).a = 70: a(0) = 50: a(6) = 60: x% = 2\nBlue = (1 + Blue) * x%\nPRINT Blue\nFUNCTION G(n AS LONG) AS LONG\n FUNCTION = n + 1\nEND FUNCTION\n", " 14")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nTYPE R\n a AS LONG\n FUNCTION F(n AS LONG) AS LONG = n + 1\nEND TYPE\nDIM r AS R, q(9) AS R, a(9) AS LONG\nq(0).a = 50: q(6).a = 70: a(0) = 50: a(6) = 60: x% = 2\nBlue = IF(x%, Blue, 1) + 1\nPRINT Blue\nFUNCTION G(n AS LONG) AS LONG\n FUNCTION = n + 1\nEND FUNCTION\n", " 7")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nTYPE R\n a AS LONG\n FUNCTION F(n AS LONG) AS LONG = n + 1\nEND TYPE\nDIM r AS R, q(9) AS R, a(9) AS LONG\nq(0).a = 50: q(6).a = 70: a(0) = 50: a(6) = 60: x% = 2\nBlue = (NOT Blue) + x%\nPRINT Blue\nFUNCTION G(n AS LONG) AS LONG\n FUNCTION = n + 1\nEND FUNCTION\n", "-5")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nTYPE R\n a AS LONG\n FUNCTION F(n AS LONG) AS LONG = n + 1\nEND TYPE\nDIM r AS R, q(9) AS R, a(9) AS LONG\nq(0).a = 50: q(6).a = 70: a(0) = 50: a(6) = 60: x% = 2\nBlue = 6 = Blue\nPRINT Blue\nFUNCTION G(n AS LONG) AS LONG\n FUNCTION = n + 1\nEND FUNCTION\n", " 0")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nTYPE R\n a AS LONG\n FUNCTION F(n AS LONG) AS LONG = n + 1\nEND TYPE\nDIM r AS R, q(9) AS R, a(9) AS LONG\nq(0).a = 50: q(6).a = 70: a(0) = 50: a(6) = 60: x% = 2\nBlue = -1 AND Blue\nPRINT Blue\nFUNCTION G(n AS LONG) AS LONG\n FUNCTION = n + 1\nEND FUNCTION\n", " 0")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nTYPE R\n a AS LONG\n FUNCTION F(n AS LONG) AS LONG = n + 1\nEND TYPE\nDIM r AS R, q(9) AS R, a(9) AS LONG\nq(0).a = 50: q(6).a = 70: a(0) = 50: a(6) = 60: x% = 2\nBlue = x% + Blue + 1\nPRINT Blue\nFUNCTION G(n AS LONG) AS LONG\n FUNCTION = n + 1\nEND FUNCTION\n", " 9")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nTYPE R\n a AS LONG\n FUNCTION F(n AS LONG) AS LONG = n + 1\nEND TYPE\nDIM r AS R, q(9) AS R, a(9) AS LONG\nq(0).a = 50: q(6).a = 70: a(0) = 50: a(6) = 60: x% = 2\nBlue = x% + 1 + Blue\nPRINT Blue\nFUNCTION G(n AS LONG) AS LONG\n FUNCTION = n + 1\nEND FUNCTION\n", " 3")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nTYPE R\n a AS LONG\n FUNCTION F(n AS LONG) AS LONG = n + 1\nEND TYPE\nDIM r AS R, q(9) AS R, a(9) AS LONG\nq(0).a = 50: q(6).a = 70: a(0) = 50: a(6) = 60: x% = 2\nBlue = 1 + Blue * x%\nPRINT Blue\nFUNCTION G(n AS LONG) AS LONG\n FUNCTION = n + 1\nEND FUNCTION\n", " 1")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nTYPE R\n a AS LONG\n FUNCTION F(n AS LONG) AS LONG = n + 1\nEND TYPE\nDIM r AS R, q(9) AS R, a(9) AS LONG\nq(0).a = 50: q(6).a = 70: a(0) = 50: a(6) = 60: x% = 2\nBlue = (r.F(Blue)) + Blue\nPRINT Blue\nFUNCTION G(n AS LONG) AS LONG\n FUNCTION = n + 1\nEND FUNCTION\n", " 7")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nTYPE R\n a AS LONG\n FUNCTION F(n AS LONG) AS LONG = n + 1\nEND TYPE\nDIM r AS R, q(9) AS R, a(9) AS LONG\nq(0).a = 50: q(6).a = 70: a(0) = 50: a(6) = 60: x% = 2\nBlue = ABS(Blue) + x%\nPRINT Blue\nFUNCTION G(n AS LONG) AS LONG\n FUNCTION = n + 1\nEND FUNCTION\n", " 8")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nTYPE R\n a AS LONG\n FUNCTION F(n AS LONG) AS LONG = n + 1\nEND TYPE\nDIM r AS R, q(9) AS R, a(9) AS LONG\nq(0).a = 50: q(6).a = 70: a(0) = 50: a(6) = 60: x% = 2\nBlue = LEN(STRING$(Blue, \"a\")) + 1\nPRINT Blue\nFUNCTION G(n AS LONG) AS LONG\n FUNCTION = n + 1\nEND FUNCTION\n", " 7")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nTYPE R\n a AS LONG\n FUNCTION F(n AS LONG) AS LONG = n + 1\nEND TYPE\nDIM r AS R, q(9) AS R, a(9) AS LONG\nq(0).a = 50: q(6).a = 70: a(0) = 50: a(6) = 60: x% = 2\nBlue = Blue = 6 ANDALSO x% = 2\nPRINT Blue\nFUNCTION G(n AS LONG) AS LONG\n FUNCTION = n + 1\nEND FUNCTION\n", " 0")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nDIM n AS LONG?\nn = 4\nBlue = (n ?? 1) + Blue\nPRINT Blue\n", " 4")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nSUB S\n LOCAL x%\n x% = 2\n Blue = x% + Blue\n PRINT Blue\nEND SUB\nS\n", " 2")]
  public void AFirstAssignment_ReadsTheMemberInWhatPbcBindsFirst(string program, string expected)
    => Assert.That(Run(program), Is.EqualTo(expected));

  /// <summary>Members and aliases in and around the SUB and FUNCTION members of a TYPE (#4177): a method hides a member of its name only inside itself, and an alias of a TYPE has its methods.</summary>
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nTYPE R\n a AS LONG\n FUNCTION F AS LONG\n  FUNCTION = THIS.a + Blue\n END FUNCTION\nEND TYPE\nDIM r AS R\nr.a = 4\nPRINT r.F\n", " 10")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nTYPE R\n a AS LONG\n SUB S(n AS LONG)\n  n = n + 1\n  THIS.a = n\n END SUB\nEND TYPE\nDIM r AS R\nr.S Blue\nPRINT r.a; Blue\n", " 7  6")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nTYPE R\n a AS LONG\n FUNCTION F(n AS INTEGER) AS LONG\n  n = n + 1\n  FUNCTION = n\n END FUNCTION\nEND TYPE\nDIM r AS R\nPRINT r.F(Blue); Blue\n", " 7  6")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nTYPE R\n a AS LONG\n FUNCTION Blue AS LONG\n  FUNCTION = 77\n END FUNCTION\nEND TYPE\nDIM r AS R\nPRINT r.Blue; Blue\n", " 77  6")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nTYPE R\n a AS LONG\n FUNCTION Blue AS LONG\n  Blue = 2\n  Blue = Blue + 1\n END FUNCTION\nEND TYPE\nDIM r AS R\nPRINT r.Blue; Blue\n", " 3  6")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nTYPE R\n a AS LONG\n FUNCTION Blue AS LONG\n  Blue = Blue + 1\n END FUNCTION\nEND TYPE\nDIM r AS R\nPRINT r.Blue; Blue\n", " 1  6")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nTYPE R\n Blue AS LONG\n FUNCTION F AS LONG\n  FUNCTION = THIS.Blue + Blue\n END FUNCTION\nEND TYPE\nDIM r AS R\nr.Blue = 40\nPRINT r.F; r.Blue; Blue\n", " 46  40  6")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nTYPE R\n a AS LONG\n SUB S\n  Blue = Blue + 1\n  THIS.a = Blue\n END SUB\nEND TYPE\nDIM r AS R\nr.S\nPRINT r.a; Blue\n", " 7  6")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nTYPE R\n a AS LONG\n FUNCTION F AS LONG\n  FUNCTION = 9\n END FUNCTION\nEND TYPE\nDIM r AS R\nBlue = Blue + r.F\nPRINT Blue\n", " 15")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nTYPE R\n a AS LONG\n SUB Blue\n  THIS.a = 5\n END SUB\nEND TYPE\nDIM r AS R\nr.Blue\nPRINT r.a; Blue\n", " 5  6")]
  [TestCase("TYPE R\n a AS LONG\n FUNCTION F AS LONG\n  FUNCTION = THIS.a + 1\n END FUNCTION\n SUB S(n AS LONG)\n  THIS.a = n\n END SUB\nEND TYPE\nTYPE Q AS R\nDIM r AS Q\nr.S 8\nPRINT r.F\n", " 9")]
  [TestCase("TYPE R\n a AS LONG\n FUNCTION F AS LONG\n  FUNCTION = THIS.a + 1\n END FUNCTION\nEND TYPE\nTYPE Q AS R\nTYPE P AS Q\nDIM r AS P\nr.a = 3\nPRINT r.F\n", " 4")]
  [TestCase("TYPE Q AS R\nTYPE R\n a AS LONG\n SUB S\n  THIS.a = 4\n END SUB\nEND TYPE\nDIM r AS Q\nr.S\nPRINT r.a\n", " 4")]
  [TestCase("TYPE R\n a AS LONG\n SUB S(n AS LONG)\n  THIS.a = n\n END SUB\nEND TYPE\nTYPE Q AS R\nDIM r AS R\nP r\nPRINT r.a\nSUB P(x AS Q)\n x.S 12\nEND SUB\n", " 12")]
  [TestCase("TYPE R\n a AS LONG\n SUB S(n AS LONG)\n  THIS.a = n\n END SUB\nEND TYPE\nTYPE Q AS R\nTYPE O\n q AS Q\n b AS INTEGER\nEND TYPE\nDIM o AS O\no.q.S 8\nPRINT o.q.a; o.b\n", " 8  0")]
  [TestCase("TYPE R\n a AS LONG\n FUNCTION F AS LONG\n  FUNCTION = THIS.a + 1\n END FUNCTION\nEND TYPE\nTYPE Q AS R\nDIM x AS Q?, r AS R\nPRINT x?.F ?? 9\nr.a = 4\nx = r\nPRINT x?.F ?? 9\n", " 9\n 5")]
  [TestCase("TYPE R\n a AS LONG\n FUNCTION F AS LONG\n  FUNCTION = THIS.a + 1\n END FUNCTION\nEND TYPE\nTYPE Q AS R?\nDIM x AS Q, r AS R\nPRINT x?.F\nr.a = 4\nx = r\nPRINT x?.F\n", " 0\n 5")]
  [TestCase("TYPE H AS LONG\nTYPE R\n a AS LONG\n FUNCTION F AS H\n  FUNCTION = 70000\n END FUNCTION\nEND TYPE\nDIM r AS R\nPRINT r.F\n", " 70000")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nTYPE R\n a AS LONG\n FUNCTION F AS Color\n  FUNCTION = Blue\n END FUNCTION\nEND TYPE\nDIM r AS R\nPRINT r.F\n", " 6")]
  [TestCase("TYPE H AS LONG\nTYPE R\n a AS LONG\n SUB S(n AS H)\n  n = n + 1\n  THIS.a = n\n END SUB\nEND TYPE\nDIM r AS R, k AS H\nk = 70000\nr.S k\nPRINT r.a; k\n", " 70001  70001")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nTYPE R\n a AS LONG\n SUB S(n AS Color)\n  n = n + 1\n  THIS.a = n\n END SUB\nEND TYPE\nDIM r AS R, k AS Color\nk = Blue\nr.S k\nPRINT r.a; k\n", " 7  7")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nTYPE R\n a AS LONG\n FUNCTION F AS LONG\n  DIM x AS Color\n  x = Blue\n  DIM y = Blue + 1\n  FUNCTION = x * 10 + y\n END FUNCTION\nEND TYPE\nDIM r AS R\nPRINT r.F\n", " 67")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nTYPE R\n a AS LONG\n FUNCTION F AS LONG\n  SELECT CASE THIS.a\n   CASE Red: FUNCTION = 1\n   CASE Green TO Blue: FUNCTION = 2\n   CASE ELSE: FUNCTION = 3\n  END SELECT\n END FUNCTION\nEND TYPE\nDIM r AS R\nPRINT r.F\nr.a = 6\nPRINT r.F\nr.a = 7\nPRINT r.F\n", " 1\n 2\n 3")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nTYPE R\n a AS LONG\n FUNCTION F AS LONG\n  DIM z(Blue) AS LONG\n  FUNCTION = UBOUND(z)\n END FUNCTION\nEND TYPE\nDIM r AS R\nPRINT r.F\n", " 6")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nTYPE R\n a(Blue) AS LONG\n SUB S\n  THIS.a(Blue) = Green\n END SUB\nEND TYPE\nDIM r AS R\nr.S\nPRINT r.a(6); r.a(5)\n", " 5  0")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nTYPE R\n a(7) AS LONG\n SUB S(n AS LONG)\n  THIS.a(Blue) = n\n  THIS.a(Green + 2) = Blue\n END SUB\nEND TYPE\nDIM r AS R\nr.S 9\nPRINT r.a(6); r.a(7)\n", " 9  6")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nTYPE R\n a AS STRING * Blue\n SUB S\n  THIS.a = \"abcdefghij\"\n END SUB\nEND TYPE\nDIM r AS R\nr.S\nPRINT r.a; \"|\"\n", "abcdef|")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nTYPE R\n a AS LONG\n SUB S\n  SHARED Blue\n  THIS.a = Blue\n END SUB\nEND TYPE\nDIM r AS R\nBlue = 9\nr.S\nPRINT r.a\n", " 9")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nTYPE R\n a AS LONG\n SUB S\n  THIS.a = Blue\n END SUB\nEND TYPE\nDIM r AS R\nBlue = 9\nr.S\nPRINT r.a; Blue\n", " 6  9")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nTYPE R\n a AS LONG\n FUNCTION F(n AS LONG) AS LONG = THIS.a + n\n FUNCTION G AS LONG = THIS.F(Blue) + THIS.F(Green)\nEND TYPE\nDIM r AS R\nr.a = 100\nPRINT r.G\n", " 211")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nTYPE R\n a AS LONG\n FUNCTION F AS LONG\n  DIM s AS LONG, i AS Color\n  FOR i = Red TO Blue\n   s = s + i\n  NEXT\n  FUNCTION = s\n END FUNCTION\nEND TYPE\nDIM r AS R\nPRINT r.F\n", " 21")]
  [TestCase("ENUM R\n F = 3\nEND ENUM\nTYPE T\n x AS LONG\n FUNCTION F AS LONG\n  FUNCTION = F + 10\n END FUNCTION\nEND TYPE\nDIM t AS T\nPRINT t.F; F\n", " 10  3")]
  [TestCase("ENUM E\n F = 3\nEND ENUM\nTYPE T\n x AS LONG\n FUNCTION F AS LONG\n  F = 10\n  F = F + 1\n END FUNCTION\n FUNCTION G AS LONG\n  FUNCTION = F\n END FUNCTION\nEND TYPE\nDIM t AS T\nPRINT t.F; t.G\n", " 11  3")]
  [TestCase("TYPE H AS LONG\nTYPE R\n a AS H\n b AS INTEGER\n SUB S\n END SUB\nEND TYPE\nTYPE Q AS R\nPRINT SIZEOF(R); SIZEOF(Q)\n", " 6  6")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nTYPE R\n a AS LONG\n FUNCTION F(n AS LONG) AS LONG = IF(n > Green, Blue, Red)\nEND TYPE\nDIM r AS R\nPRINT r.F(6); r.F(5)\n", " 6  0")]
  public void MembersAndAliases_MeetTheMethodsOfAType(string program, string expected)
    => Assert.That(Run(program), Is.EqualTo(expected));

  /// <summary>Members and aliases in and around the PROPERTY members of a TYPE (#4178): the type of an accessor and of its hidden field, a member named FIELD or VALUE, which the accessor's own hides, and a property named as a member.</summary>
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nTYPE R\n a AS LONG\n PROPERTY P AS Color\nEND TYPE\nDIM r AS R\nr.P = Blue\nPRINT r.P; LEN(r)\nr.P = r.P + Green\nPRINT r.P\n", " 6  6\n 11")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nTYPE R\n a AS LONG\n PROPERTY P AS Color\nEND TYPE\nDIM r AS R\nr.P = 40000\nPRINT r.P\n", "-25536")]
  [TestCase("ENUM Big AS LONG\n Huge = 70000\n More\nEND ENUM\nTYPE R\n a AS LONG\n PROPERTY P AS Big\nEND TYPE\nDIM r AS R\nr.P = More\nPRINT r.P; LEN(r); SIZEOF(r)\n", " 70001  8  8")]
  [TestCase("TYPE H AS LONG\nTYPE H2 AS H\nTYPE R\n a AS LONG\n PROPERTY P AS H2\nEND TYPE\nDIM r AS R\nr.P = 70000\nPRINT r.P + 1; LEN(r)\n", " 70001  8")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nTYPE R\n a AS LONG\n PROPERTY GET P AS Color\n PROPERTY SET P\n  FIELD = VALUE + Green\n END PROPERTY\nEND TYPE\nDIM r AS R\nr.P = Blue\nPRINT r.P\n", " 11")]
  [TestCase("ENUM Big AS LONG\n Huge = 70000\n More\nEND ENUM\nTYPE R\n a AS LONG\n PROPERTY GET P AS Big\n PROPERTY SET P\n  FIELD = VALUE + 1\n END PROPERTY\nEND TYPE\nDIM r AS R\nr.P = Huge\nPRINT r.P; LEN(r)\n", " 70001  8")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nTYPE R\n a AS LONG\n PROPERTY GET P AS Color = FIELD + Blue\n PROPERTY SET P AS Color\nEND TYPE\nDIM r AS R\nr.P = Green\nPRINT r.P; LEN(r)\n", " 11  6")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nTYPE R\n a AS LONG\n PROPERTY GET P AS LONG\n PROPERTY SET P AS LONG = VALUE * Blue\nEND TYPE\nDIM r AS R\nr.P = Green\nPRINT r.P\n", " 30")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nTYPE R\n a AS LONG\n PROPERTY GET P AS LONG\n PROPERTY SET P AS LONG\n  FIELD = FIELD + Blue\n  FIELD = Blue + FIELD\n END PROPERTY\nEND TYPE\nDIM r AS R\nr.P = 1\nPRINT r.P\nr.P = 1\nPRINT r.P\n", " 12\n 24")]
  [TestCase("ENUM Q\n FIELD = 3\n Z\nEND ENUM\nTYPE R\n a AS LONG\n PROPERTY P AS LONG\nEND TYPE\nDIM r AS R\nr.P = 9\nPRINT r.P; Z\n", " 9  4")]
  [TestCase("ENUM Q\n FIELD = 3\n Z\nEND ENUM\nTYPE R\n a AS LONG\n PROPERTY GET P AS LONG = FIELD * 2\n PROPERTY SET P AS LONG\nEND TYPE\nDIM r AS R\nr.P = 9\nPRINT r.P\n", " 18")]
  [TestCase("ENUM Q\n VALUE = 3\n Z\nEND ENUM\nTYPE R\n a AS LONG\n PROPERTY GET P AS LONG\n PROPERTY SET P AS LONG\n  FIELD = VALUE * 2\n END PROPERTY\nEND TYPE\nDIM r AS R\nr.P = 10\nPRINT r.P; VALUE\n", " 20  3")]
  [TestCase("ENUM Q\n VALUE = 3\n Z\nEND ENUM\nTYPE R\n a AS LONG\n PROPERTY GET P AS LONG\n PROPERTY SET P AS LONG = VALUE + 1\nEND TYPE\nDIM r AS R\nr.P = 10\nPRINT r.P; VALUE\n", " 11  3")]
  [TestCase("ENUM Q\n VALUE = 3\n Z\nEND ENUM\nTYPE R\n a AS LONG\n PROPERTY GET P AS LONG = VALUE + 1\nEND TYPE\nDIM r AS R\nPRINT r.P; VALUE\n", " 4  3")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nTYPE R\n a AS LONG\n PROPERTY GET Blue AS LONG\n  Blue = Green\n  Blue = Blue + 1\n END PROPERTY\nEND TYPE\nDIM r AS R\nPRINT r.Blue; Blue\n", " 6  6")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nTYPE R\n a AS LONG\n PROPERTY Blue AS LONG\nEND TYPE\nDIM r AS R\nr.Blue = 77\nPRINT r.Blue; Blue\nr.Blue = Blue\nPRINT r.Blue\n", " 77  6\n 6")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nTYPE R\n a AS LONG\n PROPERTY GET Blue AS LONG\n  Blue = THIS.a\n END PROPERTY\n PROPERTY SET Blue AS LONG\n  THIS.a = Blue + VALUE\n END PROPERTY\nEND TYPE\nDIM r AS R\nr.Blue = 1\nPRINT r.Blue; Blue\n", " 7  6")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nTYPE R\n a AS LONG\n PROPERTY SET Blue AS LONG\n  Blue = VALUE\n  THIS.a = Blue\n END PROPERTY\nEND TYPE\nDIM r AS R\nr.Blue = 1\nPRINT r.a; Blue\n", " 1  6")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nTYPE R\n a AS LONG\n PROPERTY GET Blue AS LONG = Blue + 1\nEND TYPE\nDIM r AS R\nPRINT r.Blue; Blue\n", " 1  6")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nTYPE R\n a AS LONG\n PROPERTY Color AS Color\nEND TYPE\nDIM r AS R\nr.Color = Blue\nPRINT r.Color\n", " 6")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nTYPE R\n a AS LONG\n PROPERTY P AS LONG\nEND TYPE\nDIM r AS R\nr.P = 10\nBlue = r.P + Blue\nPRINT Blue\n", " 10")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nTYPE R\n a AS LONG\n PROPERTY P AS LONG\nEND TYPE\nDIM r AS R\nr.P = 10\nBlue = Blue + r.P\nPRINT Blue\n", " 16")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nTYPE R\n PROPERTY P AS LONG\nEND TYPE\nDIM q(9) AS R\nq(6).P = 7\nq(0).P = 3\nBlue = q(Blue).P\nPRINT Blue\n", " 7")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nTYPE R\n PROPERTY P AS LONG\nEND TYPE\nDIM q(9) AS R\nq(6).P = 7\nq(0).P = 3\nBlue = q(Blue).P + Blue\nPRINT Blue\n", " 7")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nTYPE R\n PROPERTY P AS LONG\nEND TYPE\nDIM q(9) AS R\nq(6).P = 7\nq(0).P = 3\nBlue = 1 + q(Blue).P\nPRINT Blue\n", " 4")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nTYPE R\n a AS LONG\n PROPERTY GET P AS LONG\n PROPERTY SET P AS LONG\n  Blue = FIELD + Blue\n  FIELD = Blue + 4\n END PROPERTY\nEND TYPE\nDIM r AS R\nr.P = 10\nPRINT r.P; Blue\nr.P = 1\nPRINT r.P\n", " 4  6\n 8")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nTYPE R\n a AS LONG\n PROPERTY GET P AS LONG\n PROPERTY SET P AS LONG\n  Blue = FIELD\n  FIELD = Blue + 4\n END PROPERTY\nEND TYPE\nDIM r AS R\nr.P = 10\nPRINT r.P; Blue\nr.P = 1\nPRINT r.P\n", " 4  6\n 8")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nTYPE R\n a AS LONG\n PROPERTY P AS LONG\nEND TYPE\nDIM r AS R\nBlue = 9\nr.P = Blue\nPRINT r.P\n", " 9")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nTYPE R\n a AS LONG\n PROPERTY GET P AS STRING\n  SELECT CASE THIS.a\n  CASE Red TO Green: P = \"low\"\n  CASE Blue: P = \"blue\"\n  CASE ELSE: P = \"none\"\n  END SELECT\n END PROPERTY\nEND TYPE\nDIM r AS R\nPRINT r.P\nr.a = 6: PRINT r.P\nr.a = 7: PRINT r.P\n", "low\nblue\nnone")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nTYPE R\n a AS LONG\n PROPERTY P AS Color\nEND TYPE\nDIM r AS R\nr.P = Green\nS r.P\nPRINT r.P\nSUB S(n AS Color)\n n = n + 1\n PRINT n\nEND SUB\n", " 6\n 5")]
  [TestCase("TYPE Q AS R\nTYPE R\n a AS LONG\n PROPERTY P AS LONG\nEND TYPE\nTYPE Q2 AS Q\nDIM r(2) AS Q2\nr(1).P = 4\nPRINT r(1).P; r(2).P\n", " 4  0")]
  [TestCase("TYPE R\n a AS LONG\n PROPERTY P AS LONG\nEND TYPE\nTYPE Q AS R\nDIM r AS R\nS r\nPRINT r.P\nSUB S(x AS Q)\n x.P = 8\nEND SUB\n", " 8")]
  [TestCase("TYPE R\n a AS LONG\n PROPERTY P AS LONG\nEND TYPE\nDIM r AS R\nTYPE Q AS R\nTYPE O\n q AS Q\n b AS INTEGER\nEND TYPE\nDIM o AS O\no.q.P = 8\nPRINT o.q.P; o.b; LEN(o)\n", " 8  0  10")]
  [TestCase("TYPE S AS STRING * 4\nTYPE R\n s AS S\n PROPERTY GET P AS STRING = THIS.s\nEND TYPE\nDIM r AS R\nr.s = \"ab\"\nPRINT r.P; \"|\"; LEN(r)\n", "ab  | 4")]
  [TestCase("ENUM B AS BYTE\n X = 250\n Y\nEND ENUM\nTYPE R\n a AS LONG\n PROPERTY P AS B\nEND TYPE\nDIM r AS R\nr.P = Y\nPRINT r.P + Y; LEN(r)\n", " 502  5")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nTYPE R\n a AS LONG\n PROPERTY P AS Color\nEND TYPE\nDIM r AS R\nDIM m AS R?\nPRINT m?.P ?? Blue\nr.P = Green\nm = r\nPRINT m?.P ?? Blue; m?.P\n", " 6\n 5  5")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nTYPE R\n a AS LONG\n PROPERTY P AS Color\nEND TYPE\nDIM r AS R\nTYPE Q AS R?\nDIM m AS Q\nPRINT m?.P ?? 9\nr.P = Blue\nm = r\nPRINT m?.P ?? 9\n", " 9\n 6")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nTYPE R\n a AS LONG\n PROPERTY P AS Color\nEND TYPE\nDIM r AS R\nr.P = IF(r.a = 0, Blue, Green)\nPRINT r.P; IF(r.P = Blue, Green, Red)\n", " 6  5")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nTYPE R\n a AS LONG\n PROPERTY P AS Color\nEND TYPE\nDIM r AS R\nr.P = Blue\nIF r.a = 0 ANDALSO r.P = Blue THEN PRINT \"y\"\nIF r.a = 1 ORELSE r.P = Red THEN PRINT \"n\"\n", "y")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nTYPE R\n a AS LONG\n PROPERTY P AS Color\nEND TYPE\nDIM r AS R\nr.P = Blue\nDIM x = r.P\nx = x + 40000\nPRINT x\n", "-25530")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nTYPE R\n a AS LONG\n PROPERTY GET P AS LONG\n  DIM z(Blue) AS LONG\n  z(Blue) = 4\n  P = z(Blue) + UBOUND(z)\n END PROPERTY\nEND TYPE\nDIM r AS R\nPRINT r.P\n", " 10")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nTYPE R\n a AS LONG\n PROPERTY GET P AS LONG = Blue\n PROPERTY SET P AS LONG\n  SHARED Blue\n  THIS.a = Blue\n END PROPERTY\nEND TYPE\nDIM r AS R\nDIM Blue AS LONG\nBlue = 50\nr.P = 1\nPRINT r.P; r.a\n", " 6  50")]
  public void MembersAndAliases_MeetThePropertiesOfAType(string program, string expected)
    => Assert.That(Run(program), Is.EqualTo(expected));

  /// <summary>pb36 types an operation on a member or an equate as one on any value of its type, on a literal as on that value, and an equate by its value alone.</summary>
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nDIM u = Blue + 1\nu = 40000\nPRINT u\n", " 40000")]
  [TestCase("DIM u = 6 + 1\nu = 40000\nPRINT u\n", "-25536")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nDIM u = -Blue\nu = 40000\nPRINT u\n", " 40000")]
  [TestCase("%B = 6\nDIM u = %B + 1\nu = 40000\nPRINT u\n", " 40000")]
  [TestCase("ENUM E AS BYTE\n A = 2\nEND ENUM\nDIM u = A + A\nu = 40000\nPRINT u\n", "-25536")]
  [TestCase("ENUM E AS DWORD\n A = 2\nEND ENUM\nDIM u = A + A\nu = 3000000000\nPRINT u\n", " 3000000000")]
  [TestCase("ENUM E AS LONG\n A = 2\nEND ENUM\nDIM u = A * A\nu = 3000000000\nPRINT u\n", " 3000000000")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nDIM a() = {Blue + 1, 2}\na(0) = 40000\nPRINT a(0)\n", " 40000")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nx% = 1\nDIM u = IF(x%, Blue + 1, 2)\nu = 40000\nPRINT u\n", " 40000")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nDIM u = IF(1, Blue, 70000)\nu = 40000\nPRINT u\n", " 40000")]
  [TestCase("DIM u = IF(1, 3, 70000)\nu = 40000\nPRINT u\n", " 40000")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\n%B = 6\nPRINT (%B + 1) / 3; (Blue + 1) / 3; (6 + 1) / 3\n", " 2.33333333333333  2.33333333333333  2.333333")]
  [TestCase("%C = 70000\nDIM u = %C + 1\nu = 3000000000\nPRINT u\n", " 3000000000")]
  [TestCase("%B = 6\n%C = %B + 1\nDIM u = %C\nu = 40000\nPRINT u\n", "-25536")]
  [TestCase("ENUM E AS LONG\n A = 2\nEND ENUM\n%N = A\nDIM u = %N\nu = 40000\nPRINT u\n", "-25536")]
  [TestCase("ENUM E AS LONG\n A = 2\nEND ENUM\n%N = A + 1\nDIM u = %N\nu = 40000\nPRINT u\n", "-25536")]
  [TestCase("%N = 5&\nDIM u = %N\nu = 40000\nPRINT u\n", "-25536")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nPRINT Blue * Blue * Blue; Blue * 30000 * 30000 * 30000\n", " 216  162000000000000")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\nDIM u = Red - Blue - Green\nPRINT u\nu = 40000\nPRINT u\n", "-11\n 40000")]
  [TestCase("%C = 70000\nDIM u = -%C\nu = 3000000000\nPRINT u\n", " 3000000000")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\n%B = 6\nSELECT CASE 7\n CASE Blue + 1: PRINT \"m\"\nEND SELECT\nSELECT CASE 7\n CASE %B + 1: PRINT \"e\"\nEND SELECT\n", "m\ne")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\n%B = 32767\nx% = %B + 1\nPRINT x%; %B + 1\n", "-32768  32768")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\n%B = 6\nx% = 1\nDIM u = IF(x%, %B + 1, 2)\nu = 40000\nPRINT u\n", " 40000")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\n%B = 6\nDIM u = (%B + 1) AND 3\nu = 40000\nPRINT u\n", " 40000")]
  [TestCase("ENUM E AS BYTE\n A = 200\nEND ENUM\nDIM u = -A\nPRINT u\nDIM v = A * 2\nPRINT v\nv = 40000\nPRINT v\n", "-200\n 400\n-25536")]
  [TestCase("ENUM Color\n Red\n Green = 5\n Blue\nEND ENUM\n%B = 2\nFOR i% = %B - 1 TO Blue - 2 STEP %B - 1\n PRINT i%;\nNEXT\nPRINT\n", " 1  2  3  4")]
  [TestCase("%B = 6\nDIM a() = {%B + 1, 1}\na(0) = 40000\nPRINT a(0)\n", " 40000")]
  [TestCase("%N = 5???\nDIM u = %N\nu = 40000\nPRINT u\nPRINT %N - 6\n", "-25536\n-1")]
  [TestCase("%N = 7&\nPRINT %N / 3\n%M = 70000\nPRINT %M / 3\n", " 2.333333\n 23333.3333333333")]
  [TestCase("%N = -5\nPRINT %N; -%N; %N * %N\n", "-5  5  25")]
  public void ANamedConstant_IsTypedByItsType(string program, string expected)
    => Assert.That(Run(program), Is.EqualTo(expected));

  [TestCase("TYPE A AS B\nTYPE B AS A\nDIM x AS A\n", "type alias 'A' is circular")]
  [TestCase("TYPE A AS B?\nTYPE B AS A\nDIM x AS A\n", "type alias 'A' is circular")]
  [TestCase("TYPE N AS LONG?\nDIM x AS N?\n", "a nullable of 'N', which is a nullable already")]
  [TestCase("TYPE P AS LONG PTR\nDIM x AS P?\n", "a nullable LONG PTR")]
  [TestCase("TYPE F AS STRING * 4\nDIM x AS F?\n", "a nullable STRING * n")]
  [TestCase("ENUM E AS LONG?\n A\nEND ENUM\n", "the ENUM 'E' of a type that is no integer")]
  [TestCase("ENUM E\n A = IF(x%, 1, 2)\nEND ENUM\n", "ENUM member A value is not a compile-time constant")]
  [TestCase("ENUM E\n A = IF(1, x%, 2)\nEND ENUM\n", "ENUM member A value is not a compile-time constant")]
  [TestCase("TYPE LONG2 AS LONG\nTYPE LONG2 AS INTEGER\n", "duplicate type name 'LONG2'")]
  [TestCase("TYPE LONG AS INTEGER\n", "duplicate type name 'LONG'")]
  [TestCase("TYPE Pt\n  x AS INTEGER\nEND TYPE\nENUM Pt\n  A\nEND ENUM\n", "duplicate type name 'Pt'")]
  [TestCase("ENUM X\n  A\n", "END ENUM")]
  [TestCase("ENUM E\n A,, B\nEND ENUM\n", "expected a name")]
  [TestCase("ENUM E\n A = 1 \\ 0\nEND ENUM\n", "ENUM member A value is not a compile-time constant")]
  [TestCase("ENUM E\n A = 7 MOD 0\nEND ENUM\n", "ENUM member A value is not a compile-time constant")]
  [TestCase("ENUM E\n A = 8 / 2\nEND ENUM\n", "ENUM member A value is not a compile-time constant")]
  [TestCase("ENUM E\n A = B\n B\nEND ENUM\n", "ENUM member A value is not a compile-time constant")]
  [TestCase("ENUM E\n A = %N\nEND ENUM\n%N = 4\n", "ENUM member A value is not a compile-time constant")]
  [TestCase("ENUM E\n A = 2.5\nEND ENUM\n", "ENUM member A value is not a compile-time constant")]
  [TestCase("ENUM E\n A = ASC(\"A\")\nEND ENUM\n", "ENUM member A value is not a compile-time constant")]
  [TestCase("ENUM E AS QUAD\n A = 9223372036854775807 + 1\nEND ENUM\n", "ENUM member A value is not a compile-time constant")]
  [TestCase("ENUM E AS SINGLE\n A\nEND ENUM\n", "the ENUM 'E' of a type that is no integer")]
  [TestCase("ENUM E AS STRING\n A\nEND ENUM\n", "the ENUM 'E' of a type that is no integer")]
  [TestCase("TYPE LP AS LONG PTR\nENUM E AS LP\n A\nEND ENUM\n", "the ENUM 'E' of a type that is no integer")]
  [TestCase("%N = Blue\nENUM E\n Blue\nEND ENUM\n", "the equate %N is not a constant")]
  [TestCase("ENUM E\n A = 4\nEND ENUM\nPRINT VARPTR(A)\n", "VARPTR takes a variable")]
  public void AWrongEnumOrAlias_IsRefused(string program, string message) {
    var result = Import(program, "pb36");
    Assert.That((result.Module, result.Diagnostics.Count > 0 && result.Diagnostics[0].Message.Contains(message)), Is.EqualTo(((IrModule?)null, true)), () => string.Join("\n", result.Diagnostics));
  }

  [TestCase("ENUM = 5\nPRINT ENUM\n", " 5")]
  [TestCase("DIM ENUM(3) AS INTEGER\nENUM(1) = 5\nPRINT ENUM(1)\n", " 5")]
  [TestCase("CALL Enum(5)\nSUB Enum(BYVAL x%)\n PRINT x%\nEND SUB\n", " 5")]
  [TestCase("DIM a%(7 \\ 2), b%(1 OR 6)\nPRINT UBOUND(a%); UBOUND(b%)\n", " 3  7")]
  [TestCase("%A = 1 OR 6\n%B = NOT 0\n%C = 3 > 2\n%D = 12 AND 10\nPRINT %A; %B; %C; %D\nDIM a%(%A OR 8)\nPRINT UBOUND(a%)\n", " 7 -1 -1  8\n 15")]
  public void UnderPb35_EnumIsANameLikeAnother_AndConstantsFold(string program, string expected)
    => Assert.That(Run(program, "pb35"), Is.EqualTo(expected));

  [TestCase("ENUM X\n  A\nEND ENUM\n")]
  [TestCase("TYPE H AS DWORD\n")]
  public void AnEnumOrAnAlias_IsPb36(string program) {
    var result = Import(program, "pb35");
    Assert.That((result.Module, result.Diagnostics.Count > 0 && result.Diagnostics[0].Message.Contains("pb36")), Is.EqualTo(((IrModule?)null, true)), () => string.Join("\n", result.Diagnostics));
  }
}
