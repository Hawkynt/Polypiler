using System.Collections.Generic;
using NUnit.Framework;
using Polypiler.Core.Frontends.PowerBasic;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Frontends.PowerBasic;

/// <summary>
/// pb36's compound assignment, shift and rotate operators and <c>IN</c> (#4233), as PB-Compiler's
/// docs/PB36-LANGUAGE.md ("Compound assignment", "Shift and rotate operators", "IN membership test") specifies
/// them. Every expected value and message below is what <c>pbc --platform x64 --dialect pb36</c>
/// (Hawkynt/PB-Compiler@5db87d643d1250588ca1315018218ce1c33f038e) prints for the same program; the second
/// bare-name refusal, on an array element, names the target as this frontend does.
/// </summary>
[TestFixture]
public sealed class PowerBasicOperatorTests {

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

  [TestCase("n% = 5 : s$ = \"a\"\nn% += 1 : n% *= 3 : n% <<= 1\ns$ &= \"b\"\nPRINT n%; s$\nx& = 100 : x& -= 1 : x& \\= 4 : PRINT x&\nd# = 2 : d# ^= 10 : d# /= 4 : PRINT d#\n", " 36 ab\n 24\n 256")]
  [TestCase("FUNCTION F%\n  x% = 1\n  F% = 4\n  x% += F%\n  F% = x%\nEND FUNCTION\nPRINT F%\nn% = 2 : n% -= 1 : PRINT n%\nDIM a%(5) : a%(1) = 3 : a%(1) <<= 2 : PRINT a%(1)\nq&& = 1 : PRINT q&& << 63; q&& <<> 64; -1&& >>> 60\nPRINT 2.6 << 1\nPRINT 1 << -1; -4 >> -1\n", " 5\n 1\n 12\n-9223372036854775808  1  15\n 6\n 0 -1")]
  [TestCase("a% = -8 : b?? = &HF0F0 : c& = 1\nPRINT a% << 1; a% >> 1; a% >>> 1; a% <<> 1; a% <>> 1\nPRINT b?? >> 4; b?? <<> 4; b?? <>> 4; c& << 31; c& << 32\nPRINT 1 + 2 << 1; 3 << 1 = 6\nPRINT a% >> 20; a% >>> 16; a% <<> 17\nb?? >>>= 8 : PRINT b??\nc& <<>= 33 : PRINT c&\n", "-16 -4  32764 -15  32764\n 3855  3855  3855 -2147483648  0\n 6 -1\n-1  0 -15\n 240\n 2")]
  [TestCase("x% = 7\nIF x% IN 1 TO 10 THEN PRINT \"in range\"\nIF x% IN {2, 3, 5, 7 TO 9} THEN PRINT \"listed\"\nIF x% IN {1, 2} THEN PRINT \"no\" ELSE PRINT \"not listed\"\nPRINT x% IN 8 TO 9; (x% IN {7}) + 1\ns$ = \"b\" : PRINT s$ IN {\"a\", \"b\"}\n", "in range\nlisted\nnot listed\n 0  0\n-1")]
  [TestCase("s$ = \"abc\"\nREPLACE \"b\" WITH \"x\" IN s$\nPRINT s$; 5 IN {5}\n", "axc-1")]
  public void AnOperator_RunsAsPbcRunsIt(string program, string expected)
    => Assert.That(Run(program), Is.EqualTo(expected));

  /// <summary>An operand with an effect is evaluated once, in its place among the operands, arguments and conditions around it.</summary>
  [TestCase("FUNCTION H%(BYVAL n%)\n  PRINT \"h\"; n%\n  H% = n%\nEND FUNCTION\nx% = H%(1) + (H%(2) << 1)\nPRINT x%\n", "h 1\nh 2\n 5")]
  [TestCase("FUNCTION H%(BYVAL n%)\n  PRINT \"h\"; n%\n  H% = n%\nEND FUNCTION\nx% = H%(1) * 100 + (H%(5) <<> H%(3)) + H%(4)\nPRINT x%\n", "h 1\nh 5\nh 3\nh 4\n 144")]
  [TestCase("FUNCTION H%(BYVAL n%)\n  PRINT \"h\"; n%\n  H% = n%\nEND FUNCTION\nSUB P(BYVAL a%, BYVAL b%)\n  PRINT a%; b%\nEND SUB\nP H%(1), H%(2) << 2\nP H%(3) >> 1, H%(4)\n", "h 1\nh 2\n 1  8\nh 3\nh 4\n 1  4")]
  [TestCase("FUNCTION H%(BYVAL n%)\n  PRINT \"h\"; n%\n  H% = n%\nEND FUNCTION\nPRINT (H%(-9) >> H%(1)) - (H%(-9) >>> H%(1))\nPRINT H%(-9) >> H%(-1)\nPRINT H%(9) >> H%(20)\nPRINT H%(9) <>> H%(1)\nPRINT H%(9) << H%(16)\n", "h-9\nh 1\nh-9\nh 1\n-32768\nh-9\nh-1\n-1\nh 9\nh 20\n 0\nh 9\nh 1\n-32764\nh 9\nh 16\n 0")]
  [TestCase("i% = 0\nDO\n  i% = i% + 1\n  IF i% = 2 THEN ITERATE DO\n  PRINT i%\nLOOP UNTIL (i% << 1) >= 4\nPRINT \"e\"; i%\n", " 1\ne 2")]
  [TestCase("FUNCTION H%(BYVAL n%)\n  PRINT \"h\"; n%\n  H% = n%\nEND FUNCTION\nDIM a%(5)\na%(2) = 5\na%(H%(2)) <<= H%(1)\nPRINT a%(2)\n", "h 2\nh 2\nh 1\n 10")]
  public void AnOperandWithAnEffect_StaysInItsPlace(string program, string expected)
    => Assert.That(Run(program), Is.EqualTo(expected));

  /// <summary>A shift works in the type PB-Compiler's binder gives its left operand, a <c>LONG</c> for a real.</summary>
  [TestCase("h??? = 2166136261 : i% = 1\nPRINT (h??? XOR i%) <<> 7; (h??? \\ 3) <<> 7; (h??? AND 65535) << 20\n", " 2387534400  2227500565  3696230400")]
  [TestCase("a% = 9 : b? = 5 : c& = 14 : w?? = 77 : d??? = 9 : q&& = 5 : d# = 5.5\nPRINT (b? AND a%) <<> 13; (w?? XOR d???) << 30; (a% EQV b?) << 14; (b? \\ b?) <>> 1; (c& MOD a%) << 30; (d??? \\ a%) <>> 1\n", " 8192  0 -16384 -32768  1073741824  2147483648")]
  [TestCase("a% = 9 : b? = 5 : c& = 14 : w?? = 77 : d??? = 9 : q&& = 5 : d# = 5.5\nPRINT (NOT b?) << 1; (NOT a%) >>> 1; (NOT d???) >> 1; ABS(a%) << 14; ABS(b?) << 7; ABS(c&) << 30; CBYT(5) << 7\n", " 244  32763  2147483643  16384  128 -2147483648  640")]
  [TestCase("a% = 9 : b? = 5 : c& = 14 : w?? = 77 : d??? = 9 : q&& = 5 : d# = 5.5\nPRINT d# << 30; INT(d#) << 30; (d# AND 3) << 30; (d# AND q&&) << 30; (NOT d#) >>> 1; -d# >>> 1; 1 << d#\n", "-2147483648  1073741824 -2147483648  4294967296  2147483644  2147483645  64")]
  [TestCase("d# = 5.5 : q&& = 5\nDIM x = d# << 30\nx = 5000000000\nPRINT x\nDIM y = d# AND q&&\ny = 5000000000\nPRINT y\nDIM z = ABS(-5)\nz = 40000\nPRINT z\n", " 705032704\n 5000000000\n-25536")]
  public void AShift_WorksInTheTypeOfItsLeftOperand(string program, string expected)
    => Assert.That(Run(program), Is.EqualTo(expected));

  /// <summary>Counts on, inside and past each width, constant, in a variable and from a call.</summary>
  [TestCase("FUNCTION N%(BYVAL v%)\n  N% = v%\nEND FUNCTION\na% = -5\nk% = 0\nPRINT a% << 0; a% << k%; a% << N%(0)\nPRINT a% >> 0; a% >> k%; a% >> N%(0)\nPRINT a% >>> 0; a% >>> k%; a% >>> N%(0)\nPRINT a% <<> 0; a% <<> k%; a% <<> N%(0)\nPRINT a% <>> 0; a% <>> k%; a% <>> N%(0)\nk% = 1\nPRINT a% << 1; a% << k%; a% << N%(1)\nPRINT a% >> 1; a% >> k%; a% >> N%(1)\nPRINT a% >>> 1; a% >>> k%; a% >>> N%(1)\nPRINT a% <<> 1; a% <<> k%; a% <<> N%(1)\nPRINT a% <>> 1; a% <>> k%; a% <>> N%(1)\nk% = 15\nPRINT a% << 15; a% << k%; a% << N%(15)\nPRINT a% >> 15; a% >> k%; a% >> N%(15)\nPRINT a% >>> 15; a% >>> k%; a% >>> N%(15)\nPRINT a% <<> 15; a% <<> k%; a% <<> N%(15)\nPRINT a% <>> 15; a% <>> k%; a% <>> N%(15)\nk% = 16\nPRINT a% << 16; a% << k%; a% << N%(16)\nPRINT a% >> 16; a% >> k%; a% >> N%(16)\nPRINT a% >>> 16; a% >>> k%; a% >>> N%(16)\nPRINT a% <<> 16; a% <<> k%; a% <<> N%(16)\nPRINT a% <>> 16; a% <>> k%; a% <>> N%(16)\nk% = 17\nPRINT a% << 17; a% << k%; a% << N%(17)\nPRINT a% >> 17; a% >> k%; a% >> N%(17)\nPRINT a% >>> 17; a% >>> k%; a% >>> N%(17)\nPRINT a% <<> 17; a% <<> k%; a% <<> N%(17)\nPRINT a% <>> 17; a% <>> k%; a% <>> N%(17)\nk% = -1\nPRINT a% << -1; a% << k%; a% << N%(-1)\nPRINT a% >> -1; a% >> k%; a% >> N%(-1)\nPRINT a% >>> -1; a% >>> k%; a% >>> N%(-1)\nPRINT a% <<> -1; a% <<> k%; a% <<> N%(-1)\nPRINT a% <>> -1; a% <>> k%; a% <>> N%(-1)\n", "-5 -5 -5\n-5 -5 -5\n-5 -5 -5\n-5 -5 -5\n-5 -5 -5\n-10 -10 -10\n-3 -3 -3\n 32765  32765  32765\n-9 -9 -9\n-3 -3 -3\n-32768 -32768 -32768\n-1 -1 -1\n 1  1  1\n-3 -3 -3\n-9 -9 -9\n 0  0  0\n-1 -1 -1\n 0  0  0\n-5 -5 -5\n-5 -5 -5\n 0  0  0\n-1 -1 -1\n 0  0  0\n-9 -9 -9\n-3 -3 -3\n 0  0  0\n-1 -1 -1\n 0  0  0\n-3 -3 -3\n-9 -9 -9")]
  [TestCase("FUNCTION N%(BYVAL v%)\n  N% = v%\nEND FUNCTION\nb? = 200\nk% = 0\nPRINT b? << 0; b? << k%; b? << N%(0)\nPRINT b? >> 0; b? >> k%; b? >> N%(0)\nPRINT b? >>> 0; b? >>> k%; b? >>> N%(0)\nPRINT b? <<> 0; b? <<> k%; b? <<> N%(0)\nPRINT b? <>> 0; b? <>> k%; b? <>> N%(0)\nk% = 1\nPRINT b? << 1; b? << k%; b? << N%(1)\nPRINT b? >> 1; b? >> k%; b? >> N%(1)\nPRINT b? >>> 1; b? >>> k%; b? >>> N%(1)\nPRINT b? <<> 1; b? <<> k%; b? <<> N%(1)\nPRINT b? <>> 1; b? <>> k%; b? <>> N%(1)\nk% = 7\nPRINT b? << 7; b? << k%; b? << N%(7)\nPRINT b? >> 7; b? >> k%; b? >> N%(7)\nPRINT b? >>> 7; b? >>> k%; b? >>> N%(7)\nPRINT b? <<> 7; b? <<> k%; b? <<> N%(7)\nPRINT b? <>> 7; b? <>> k%; b? <>> N%(7)\nk% = 8\nPRINT b? << 8; b? << k%; b? << N%(8)\nPRINT b? >> 8; b? >> k%; b? >> N%(8)\nPRINT b? >>> 8; b? >>> k%; b? >>> N%(8)\nPRINT b? <<> 8; b? <<> k%; b? <<> N%(8)\nPRINT b? <>> 8; b? <>> k%; b? <>> N%(8)\nk% = 9\nPRINT b? << 9; b? << k%; b? << N%(9)\nPRINT b? >> 9; b? >> k%; b? >> N%(9)\nPRINT b? >>> 9; b? >>> k%; b? >>> N%(9)\nPRINT b? <<> 9; b? <<> k%; b? <<> N%(9)\nPRINT b? <>> 9; b? <>> k%; b? <>> N%(9)\nk% = -1\nPRINT b? << -1; b? << k%; b? << N%(-1)\nPRINT b? >> -1; b? >> k%; b? >> N%(-1)\nPRINT b? >>> -1; b? >>> k%; b? >>> N%(-1)\nPRINT b? <<> -1; b? <<> k%; b? <<> N%(-1)\nPRINT b? <>> -1; b? <>> k%; b? <>> N%(-1)\n", " 200  200  200\n 200  200  200\n 200  200  200\n 200  200  200\n 200  200  200\n 144  144  144\n 100  100  100\n 100  100  100\n 145  145  145\n 100  100  100\n 0  0  0\n 1  1  1\n 1  1  1\n 100  100  100\n 145  145  145\n 0  0  0\n 0  0  0\n 0  0  0\n 200  200  200\n 200  200  200\n 0  0  0\n 0  0  0\n 0  0  0\n 145  145  145\n 100  100  100\n 0  0  0\n 0  0  0\n 0  0  0\n 100  100  100\n 145  145  145")]
  [TestCase("FUNCTION N%(BYVAL v%)\n  N% = v%\nEND FUNCTION\nw?? = 50000\nk% = 0\nPRINT w?? << 0; w?? << k%; w?? << N%(0)\nPRINT w?? >> 0; w?? >> k%; w?? >> N%(0)\nPRINT w?? >>> 0; w?? >>> k%; w?? >>> N%(0)\nPRINT w?? <<> 0; w?? <<> k%; w?? <<> N%(0)\nPRINT w?? <>> 0; w?? <>> k%; w?? <>> N%(0)\nk% = 1\nPRINT w?? << 1; w?? << k%; w?? << N%(1)\nPRINT w?? >> 1; w?? >> k%; w?? >> N%(1)\nPRINT w?? >>> 1; w?? >>> k%; w?? >>> N%(1)\nPRINT w?? <<> 1; w?? <<> k%; w?? <<> N%(1)\nPRINT w?? <>> 1; w?? <>> k%; w?? <>> N%(1)\nk% = 15\nPRINT w?? << 15; w?? << k%; w?? << N%(15)\nPRINT w?? >> 15; w?? >> k%; w?? >> N%(15)\nPRINT w?? >>> 15; w?? >>> k%; w?? >>> N%(15)\nPRINT w?? <<> 15; w?? <<> k%; w?? <<> N%(15)\nPRINT w?? <>> 15; w?? <>> k%; w?? <>> N%(15)\nk% = 16\nPRINT w?? << 16; w?? << k%; w?? << N%(16)\nPRINT w?? >> 16; w?? >> k%; w?? >> N%(16)\nPRINT w?? >>> 16; w?? >>> k%; w?? >>> N%(16)\nPRINT w?? <<> 16; w?? <<> k%; w?? <<> N%(16)\nPRINT w?? <>> 16; w?? <>> k%; w?? <>> N%(16)\nk% = 17\nPRINT w?? << 17; w?? << k%; w?? << N%(17)\nPRINT w?? >> 17; w?? >> k%; w?? >> N%(17)\nPRINT w?? >>> 17; w?? >>> k%; w?? >>> N%(17)\nPRINT w?? <<> 17; w?? <<> k%; w?? <<> N%(17)\nPRINT w?? <>> 17; w?? <>> k%; w?? <>> N%(17)\nk% = -1\nPRINT w?? << -1; w?? << k%; w?? << N%(-1)\nPRINT w?? >> -1; w?? >> k%; w?? >> N%(-1)\nPRINT w?? >>> -1; w?? >>> k%; w?? >>> N%(-1)\nPRINT w?? <<> -1; w?? <<> k%; w?? <<> N%(-1)\nPRINT w?? <>> -1; w?? <>> k%; w?? <>> N%(-1)\n", " 50000  50000  50000\n 50000  50000  50000\n 50000  50000  50000\n 50000  50000  50000\n 50000  50000  50000\n 34464  34464  34464\n 25000  25000  25000\n 25000  25000  25000\n 34465  34465  34465\n 25000  25000  25000\n 0  0  0\n 1  1  1\n 1  1  1\n 25000  25000  25000\n 34465  34465  34465\n 0  0  0\n 0  0  0\n 0  0  0\n 50000  50000  50000\n 50000  50000  50000\n 0  0  0\n 0  0  0\n 0  0  0\n 34465  34465  34465\n 25000  25000  25000\n 0  0  0\n 0  0  0\n 0  0  0\n 25000  25000  25000\n 34465  34465  34465")]
  [TestCase("FUNCTION N%(BYVAL v%)\n  N% = v%\nEND FUNCTION\nc& = -100000\nk% = 0\nPRINT c& << 0; c& << k%; c& << N%(0)\nPRINT c& >> 0; c& >> k%; c& >> N%(0)\nPRINT c& >>> 0; c& >>> k%; c& >>> N%(0)\nPRINT c& <<> 0; c& <<> k%; c& <<> N%(0)\nPRINT c& <>> 0; c& <>> k%; c& <>> N%(0)\nk% = 1\nPRINT c& << 1; c& << k%; c& << N%(1)\nPRINT c& >> 1; c& >> k%; c& >> N%(1)\nPRINT c& >>> 1; c& >>> k%; c& >>> N%(1)\nPRINT c& <<> 1; c& <<> k%; c& <<> N%(1)\nPRINT c& <>> 1; c& <>> k%; c& <>> N%(1)\nk% = 31\nPRINT c& << 31; c& << k%; c& << N%(31)\nPRINT c& >> 31; c& >> k%; c& >> N%(31)\nPRINT c& >>> 31; c& >>> k%; c& >>> N%(31)\nPRINT c& <<> 31; c& <<> k%; c& <<> N%(31)\nPRINT c& <>> 31; c& <>> k%; c& <>> N%(31)\nk% = 32\nPRINT c& << 32; c& << k%; c& << N%(32)\nPRINT c& >> 32; c& >> k%; c& >> N%(32)\nPRINT c& >>> 32; c& >>> k%; c& >>> N%(32)\nPRINT c& <<> 32; c& <<> k%; c& <<> N%(32)\nPRINT c& <>> 32; c& <>> k%; c& <>> N%(32)\nk% = 33\nPRINT c& << 33; c& << k%; c& << N%(33)\nPRINT c& >> 33; c& >> k%; c& >> N%(33)\nPRINT c& >>> 33; c& >>> k%; c& >>> N%(33)\nPRINT c& <<> 33; c& <<> k%; c& <<> N%(33)\nPRINT c& <>> 33; c& <>> k%; c& <>> N%(33)\nk% = -1\nPRINT c& << -1; c& << k%; c& << N%(-1)\nPRINT c& >> -1; c& >> k%; c& >> N%(-1)\nPRINT c& >>> -1; c& >>> k%; c& >>> N%(-1)\nPRINT c& <<> -1; c& <<> k%; c& <<> N%(-1)\nPRINT c& <>> -1; c& <>> k%; c& <>> N%(-1)\n", "-100000 -100000 -100000\n-100000 -100000 -100000\n-100000 -100000 -100000\n-100000 -100000 -100000\n-100000 -100000 -100000\n-200000 -200000 -200000\n-50000 -50000 -50000\n 2147433648  2147433648  2147433648\n-199999 -199999 -199999\n 2147433648  2147433648  2147433648\n 0  0  0\n-1 -1 -1\n 1  1  1\n 2147433648  2147433648  2147433648\n-199999 -199999 -199999\n 0  0  0\n-1 -1 -1\n 0  0  0\n-100000 -100000 -100000\n-100000 -100000 -100000\n 0  0  0\n-1 -1 -1\n 0  0  0\n-199999 -199999 -199999\n 2147433648  2147433648  2147433648\n 0  0  0\n-1 -1 -1\n 0  0  0\n 2147433648  2147433648  2147433648\n-199999 -199999 -199999")]
  [TestCase("FUNCTION N%(BYVAL v%)\n  N% = v%\nEND FUNCTION\nd??? = 4000000000\nk% = 0\nPRINT d??? << 0; d??? << k%; d??? << N%(0)\nPRINT d??? >> 0; d??? >> k%; d??? >> N%(0)\nPRINT d??? >>> 0; d??? >>> k%; d??? >>> N%(0)\nPRINT d??? <<> 0; d??? <<> k%; d??? <<> N%(0)\nPRINT d??? <>> 0; d??? <>> k%; d??? <>> N%(0)\nk% = 1\nPRINT d??? << 1; d??? << k%; d??? << N%(1)\nPRINT d??? >> 1; d??? >> k%; d??? >> N%(1)\nPRINT d??? >>> 1; d??? >>> k%; d??? >>> N%(1)\nPRINT d??? <<> 1; d??? <<> k%; d??? <<> N%(1)\nPRINT d??? <>> 1; d??? <>> k%; d??? <>> N%(1)\nk% = 31\nPRINT d??? << 31; d??? << k%; d??? << N%(31)\nPRINT d??? >> 31; d??? >> k%; d??? >> N%(31)\nPRINT d??? >>> 31; d??? >>> k%; d??? >>> N%(31)\nPRINT d??? <<> 31; d??? <<> k%; d??? <<> N%(31)\nPRINT d??? <>> 31; d??? <>> k%; d??? <>> N%(31)\nk% = 32\nPRINT d??? << 32; d??? << k%; d??? << N%(32)\nPRINT d??? >> 32; d??? >> k%; d??? >> N%(32)\nPRINT d??? >>> 32; d??? >>> k%; d??? >>> N%(32)\nPRINT d??? <<> 32; d??? <<> k%; d??? <<> N%(32)\nPRINT d??? <>> 32; d??? <>> k%; d??? <>> N%(32)\nk% = 33\nPRINT d??? << 33; d??? << k%; d??? << N%(33)\nPRINT d??? >> 33; d??? >> k%; d??? >> N%(33)\nPRINT d??? >>> 33; d??? >>> k%; d??? >>> N%(33)\nPRINT d??? <<> 33; d??? <<> k%; d??? <<> N%(33)\nPRINT d??? <>> 33; d??? <>> k%; d??? <>> N%(33)\nk% = -1\nPRINT d??? << -1; d??? << k%; d??? << N%(-1)\nPRINT d??? >> -1; d??? >> k%; d??? >> N%(-1)\nPRINT d??? >>> -1; d??? >>> k%; d??? >>> N%(-1)\nPRINT d??? <<> -1; d??? <<> k%; d??? <<> N%(-1)\nPRINT d??? <>> -1; d??? <>> k%; d??? <>> N%(-1)\n", " 4000000000  4000000000  4000000000\n 4000000000  4000000000  4000000000\n 4000000000  4000000000  4000000000\n 4000000000  4000000000  4000000000\n 4000000000  4000000000  4000000000\n 3705032704  3705032704  3705032704\n 2000000000  2000000000  2000000000\n 2000000000  2000000000  2000000000\n 3705032705  3705032705  3705032705\n 2000000000  2000000000  2000000000\n 0  0  0\n 1  1  1\n 1  1  1\n 2000000000  2000000000  2000000000\n 3705032705  3705032705  3705032705\n 0  0  0\n 0  0  0\n 0  0  0\n 4000000000  4000000000  4000000000\n 4000000000  4000000000  4000000000\n 0  0  0\n 0  0  0\n 0  0  0\n 3705032705  3705032705  3705032705\n 2000000000  2000000000  2000000000\n 0  0  0\n 0  0  0\n 0  0  0\n 2000000000  2000000000  2000000000\n 3705032705  3705032705  3705032705")]
  [TestCase("FUNCTION N%(BYVAL v%)\n  N% = v%\nEND FUNCTION\nq&& = -5000000000\nk% = 0\nPRINT q&& << 0; q&& << k%; q&& << N%(0)\nPRINT q&& >> 0; q&& >> k%; q&& >> N%(0)\nPRINT q&& >>> 0; q&& >>> k%; q&& >>> N%(0)\nPRINT q&& <<> 0; q&& <<> k%; q&& <<> N%(0)\nPRINT q&& <>> 0; q&& <>> k%; q&& <>> N%(0)\nk% = 1\nPRINT q&& << 1; q&& << k%; q&& << N%(1)\nPRINT q&& >> 1; q&& >> k%; q&& >> N%(1)\nPRINT q&& >>> 1; q&& >>> k%; q&& >>> N%(1)\nPRINT q&& <<> 1; q&& <<> k%; q&& <<> N%(1)\nPRINT q&& <>> 1; q&& <>> k%; q&& <>> N%(1)\nk% = 63\nPRINT q&& << 63; q&& << k%; q&& << N%(63)\nPRINT q&& >> 63; q&& >> k%; q&& >> N%(63)\nPRINT q&& >>> 63; q&& >>> k%; q&& >>> N%(63)\nPRINT q&& <<> 63; q&& <<> k%; q&& <<> N%(63)\nPRINT q&& <>> 63; q&& <>> k%; q&& <>> N%(63)\nk% = 64\nPRINT q&& << 64; q&& << k%; q&& << N%(64)\nPRINT q&& >> 64; q&& >> k%; q&& >> N%(64)\nPRINT q&& >>> 64; q&& >>> k%; q&& >>> N%(64)\nPRINT q&& <<> 64; q&& <<> k%; q&& <<> N%(64)\nPRINT q&& <>> 64; q&& <>> k%; q&& <>> N%(64)\nk% = 65\nPRINT q&& << 65; q&& << k%; q&& << N%(65)\nPRINT q&& >> 65; q&& >> k%; q&& >> N%(65)\nPRINT q&& >>> 65; q&& >>> k%; q&& >>> N%(65)\nPRINT q&& <<> 65; q&& <<> k%; q&& <<> N%(65)\nPRINT q&& <>> 65; q&& <>> k%; q&& <>> N%(65)\nk% = -1\nPRINT q&& << -1; q&& << k%; q&& << N%(-1)\nPRINT q&& >> -1; q&& >> k%; q&& >> N%(-1)\nPRINT q&& >>> -1; q&& >>> k%; q&& >>> N%(-1)\nPRINT q&& <<> -1; q&& <<> k%; q&& <<> N%(-1)\nPRINT q&& <>> -1; q&& <>> k%; q&& <>> N%(-1)\n", "-5000000000 -5000000000 -5000000000\n-5000000000 -5000000000 -5000000000\n-5000000000 -5000000000 -5000000000\n-5000000000 -5000000000 -5000000000\n-5000000000 -5000000000 -5000000000\n-10000000000 -10000000000 -10000000000\n-2500000000 -2500000000 -2500000000\n 9223372034354775808  9223372034354775808  9223372034354775808\n-9999999999 -9999999999 -9999999999\n 9223372034354775808  9223372034354775808  9223372034354775808\n 0  0  0\n-1 -1 -1\n 1  1  1\n 9223372034354775808  9223372034354775808  9223372034354775808\n-9999999999 -9999999999 -9999999999\n 0  0  0\n-1 -1 -1\n 0  0  0\n-5000000000 -5000000000 -5000000000\n-5000000000 -5000000000 -5000000000\n 0  0  0\n-1 -1 -1\n 0  0  0\n-9999999999 -9999999999 -9999999999\n 9223372034354775808  9223372034354775808  9223372034354775808\n 0  0  0\n-1 -1 -1\n 0  0  0\n 9223372034354775808  9223372034354775808  9223372034354775808\n-9999999999 -9999999999 -9999999999")]
  public void ACount_IsDefinedPastTheWidth(string program, string expected)
    => Assert.That(Run(program), Is.EqualTo(expected));

  /// <summary>A shift of constants is a constant, where the bound of an array or the length of a string needs one.</summary>
  [TestCase("DIM a%(1 << 3, 16 >> 2)\nTYPE T\n  x(1 << 1) AS INTEGER\n  s AS STRING * (1 << 2)\nEND TYPE\nPRINT UBOUND(a%, 1); UBOUND(a%, 2)\n", " 8  4")]
  [TestCase("PRINT 1 << 15; 1 << 16; -8 >> 1; -8 >> 40; -1 >>> 1; -1& >>> 1; 1 <>> 1; 3 <<> 15; &HF0F0 >> 4; 1&& << 63; 1&& <>> 1; 5 << -1; -5 >> -1\n", "-32768  0 -4 -1  32767  2147483647 -32768 -32767 -241 -9223372036854775808 -9223372036854775808  0 -1")]
  public void AShiftOfConstants_IsAConstant(string program, string expected)
    => Assert.That(Run(program), Is.EqualTo(expected));

  /// <summary><c>FUNCTION OP= value</c> reads and writes the result of the function it stands in.</summary>
  [TestCase("FUNCTION F&(BYVAL n&)\n  FUNCTION = n&\n  FUNCTION <<= 2\n  FUNCTION -= 1\n  IF n& > 1 THEN FUNCTION *= 2\nEND FUNCTION\nPRINT F&(1); F&(3)\n", " 3  22")]
  [TestCase("FUNCTION F$(BYVAL n%)\n  DIM i AS INTEGER\n  FOR i = 1 TO n%\n    FUNCTION &= CHR$(64 + i)\n  NEXT\nEND FUNCTION\nPRINT F$(4)\n", "ABCD")]
  public void ACompoundAssignmentOfTheResult_ReadsIt(string program, string expected)
    => Assert.That(Run(program), Is.EqualTo(expected));

  [TestCase("n% = 1\nn% <<<= 1\n", "'<<<=' was removed in pb36: write '<<=' (it is the same shift)")]
  [TestCase("n% = 1\nn% |= 2\n", "'|=' was removed in pb36: write target = target OR value")]
  [TestCase("a% = 1 : b% = 2\nPRINT a% | b%\n", "'|' was removed in pb36: write OR")]
  [TestCase("a% = 1\nPRINT a% <<< 1\n", "'<<<' was removed in pb36: write '<<' (it is the same shift)")]
  [TestCase("FUNCTION F%\n  F% = 2\nEND FUNCTION\nn% = 1\nn% += F%\nPRINT n%\n", "'+=' takes a bare procedure name only on an EVENT, and 'n%' is not one: write F() to use its result, or CODEPTR32(F) for its address")]
  [TestCase("FUNCTION F%\n  F% = 2\nEND FUNCTION\nDIM a%(2)\na%(1) -= F%\n", "'-=' takes a bare procedure name only on an EVENT, and 'the target' is not one: write F() to use its result, or CODEPTR32(F) for its address")]
  [TestCase("FUNCTION F%\n  F% = 2\nEND FUNCTION\nn% = 1\nn% += (F%)\n", "'+=' takes a bare procedure name only on an EVENT, and 'n%' is not one: write F() to use its result, or CODEPTR32(F) for its address")]
  [TestCase("PRINT \"a\" << 1\n", "type mismatch")]
  [TestCase("FUNCTION += 1\n", "FUNCTION = stands only in a FUNCTION")]
  public void AWrongOperator_IsRefused(string program, string message) {
    var result = Import(program, "pb36");
    Assert.That((result.Module, result.Diagnostics.Count > 0 && result.Diagnostics[0].Message.Contains(message)), Is.EqualTo(((IrModule?)null, true)), () => string.Join("\n", result.Diagnostics));
  }

  [TestCase("n% = 5\nn% += 1\n")]
  [TestCase("a% = 1\nPRINT a% << 1\n")]
  [TestCase("FUNCTION F%\n  FUNCTION += 1\nEND FUNCTION\nPRINT F%\n")]
  [TestCase("x% = 7\nPRINT x% IN 1 TO 10\n")]
  [TestCase("x% = 7\nPRINT x% IN {7}\n")]
  public void AnOperator_IsPb36(string program) {
    var result = Import(program, "pb35");
    Assert.That((result.Module, result.Diagnostics.Count > 0 && result.Diagnostics[0].Message.Contains("pb36")), Is.EqualTo(((IrModule?)null, true)), () => string.Join("\n", result.Diagnostics));
  }

  /// <summary>A shift reads its operands once, however often its result needs them (pbc prints the same).</summary>
  [Test]
  public void AShift_EvaluatesItsOperandsOnce()
    => Assert.That(Run("FUNCTION N%\n  SHARED c%\n  INCR c%\n  N% = c%\nEND FUNCTION\nPRINT N% <<> N%; c%\n"), Is.EqualTo(" 4  2"));
}
