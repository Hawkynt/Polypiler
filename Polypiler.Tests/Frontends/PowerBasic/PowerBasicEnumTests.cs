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

  [TestCase("TYPE A AS B\nTYPE B AS A\nDIM x AS A\n", "type alias 'A' is circular")]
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
