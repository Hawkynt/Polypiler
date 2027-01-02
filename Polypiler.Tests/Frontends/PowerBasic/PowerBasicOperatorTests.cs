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

  /// <summary>A nullable (#4208) is an operand and a target of the operators: what it holds, error 5 where it is empty.</summary>
  [TestCase("DIM m AS INTEGER?, e AS INTEGER?, i AS INTEGER, k AS LONG\nm = 5\ni = 3\nk = 70000\nm += 2\nPRINT m ?? 0\nm -= 1\nPRINT m ?? 0\nm *= 3\nPRINT m ?? 0\nm \\= 2\nPRINT m ?? 0\n", " 7\n 6\n 18\n 9")]
  [TestCase("DIM m AS INTEGER?, e AS INTEGER?, i AS INTEGER, k AS LONG\nm = 5\ni = 3\nk = 70000\ni += m\nPRINT i\ni -= m ?? 9\nPRINT i\ni += e ?? 9\nPRINT i\n", " 8\n 3\n 12")]
  [TestCase("DIM m AS INTEGER?, e AS INTEGER?, i AS INTEGER, k AS LONG\nm = 5\ni = 3\nk = 70000\nON ERROR GOTO H\ni += e\nPRINT i\nEND\nH:\nPRINT \"err\"; ERR\nRESUME NEXT\n", "err 5\n 3")]
  [TestCase("DIM m AS INTEGER?, e AS INTEGER?, i AS INTEGER, k AS LONG\nm = 5\ni = 3\nk = 70000\nm <<= 2\nPRINT m ?? 0\nm >>= 1\nPRINT m ?? 0\nm <<>= 3\nPRINT m ?? 0\nm <>>= 5\nPRINT m ?? 0\nm >>>= 1\nPRINT m ?? 0\n", " 20\n 10\n 80\n-32766\n 16385")]
  [TestCase("DIM m AS INTEGER?, e AS INTEGER?, i AS INTEGER, k AS LONG\nm = 5\ni = 3\nk = 70000\nm.Value += 2\nPRINT m ?? 0\ne.Value += 2\nPRINT e ?? 8\n", " 7\n 8")]
  [TestCase("TYPE R\n A AS INTEGER\n B AS LONG\n S AS STRING * 4\nEND TYPE\nDIM r AS R?, z AS R?, q AS R\nq.A = 6\nq.B = 70000\nr = q\nr.Value.A += 2\nPRINT r?.A\nq.B <<= 1\nPRINT q.B\n", " 8\n 140000")]
  [TestCase("DIM m AS INTEGER?, e AS INTEGER?, i AS INTEGER, k AS LONG\nm = 5\ni = 3\nk = 70000\nON ERROR GOTO H\nPRINT e << 2\nPRINT \"z\"\nPRINT 1 << e\nEND\nH:\nPRINT \"err\"; ERR\nRESUME NEXT\n", "err 5\nz\nerr 5")]
  [TestCase("DIM m AS INTEGER?, e AS INTEGER?, i AS INTEGER, k AS LONG\nm = 5\ni = 3\nk = 70000\nPRINT (m ?? 1) << 3; (e ?? 1) << 3\n", " 40  8")]
  [TestCase("DIM m AS INTEGER?, e AS INTEGER?, i AS INTEGER, k AS LONG\nm = 5\ni = 3\nk = 70000\nPRINT (e ?? k) << 3; (e ?? -1) >>> 3; (m ?? k) >>> 1; (m ?? -7&) >>> 1\n", " 560000  8191  2  2")]
  [TestCase("DIM d AS DWORD?, w AS WORD?, b AS BYTE?, l AS LONG?, qq AS QUAD?, s AS SINGLE?\nd = 4000000000\nw = 40000\nb = 200\nl = -5\nqq = -9\ns = 2.5\nPRINT d <<> 5; w <<> 5; b <<> 5; l <<> 5; qq <<> 5\nPRINT d <>> 5; w <>> 5; b <>> 5; l <>> 5; qq <>> 5\n", " 3445948445  34835  25 -129 -257\n 125000000  1250  70 -536870913 -4611686018427387905")]
  [TestCase("DIM d AS DWORD?, w AS WORD?, b AS BYTE?, l AS LONG?, qq AS QUAD?, s AS SINGLE?\nd = 4000000000\nw = 40000\nb = 200\nl = -5\nqq = -9\ns = 2.5\nPRINT (d ?? 1) <<> 5; (w ?? 1) <<> 5; (b ?? 1) <<> 5; (l ?? 1) <<> 5; (b ?? 300) <<> 5\n", " 3445948445  1280000  6400 -129  6400")]
  [TestCase("TYPE R\n A AS INTEGER\n B AS LONG\n S AS STRING * 4\nEND TYPE\nDIM r AS R?, z AS R?, q AS R\nq.A = 6\nq.B = 70000\nr = q\nPRINT r?.A << 2; r?.B <<> 9; z?.A << 2; (z?.B ?? -1) >>> 30\n", " 24  35840000  0  3")]
  [TestCase("DIM d AS DWORD?, w AS WORD?, b AS BYTE?, l AS LONG?, qq AS QUAD?, s AS SINGLE?\nd = 4000000000\nw = 40000\nb = 200\nl = -5\nqq = -9\ns = 2.5\nPRINT (d ?? 1 XOR 5) <<> 7; ((w ?? 1) AND 255) <<> 7; ((b ?? 1) OR 1) <<> 7; ((l ?? 1) XOR 3) >>> 7\n", " 898891895  8192  25728  33554431")]
  [TestCase("a?? = 40000\nPRINT a??<<1; a?? << 1; a??>>1; a??>>>1\na??<<=1\nPRINT a??\na?? += 1\nPRINT a??\na??+=1\nPRINT a??\n", " 14464  14464  20000  20000\n 14464\n 14465\n 14466")]
  [TestCase("DIM m AS INTEGER?, e AS INTEGER?, i AS INTEGER, k AS LONG\nm = 5\ni = 3\nk = 70000\nPRINT m ??1<<2\nPRINT e ?? i<<2\n", " 5\n 12")]
  [TestCase("DIM m AS INTEGER?, e AS INTEGER?, i AS INTEGER, k AS LONG\nm = 5\ni = 3\nk = 70000\nPRINT m??<<2\n", " 0")]
  public void ANullable_IsShiftedAndCompounded(string program, string expected)
    => Assert.That(Run(program), Is.EqualTo(expected));

  /// <summary>The ternary (#4198) and the operators within each other.</summary>
  [TestCase("DIM m AS INTEGER?, e AS INTEGER?, i AS INTEGER, k AS LONG\nm = 5\ni = 3\nk = 70000\nPRINT IF(i = 3, 1, 2) << 4; IF(i = 4, 1, 70000) <<> 4; 1 << IF(i = 3, 4, 5)\n", " 16  1120000  16")]
  [TestCase("DIM m AS INTEGER?, e AS INTEGER?, i AS INTEGER, k AS LONG\nm = 5\ni = 3\nk = 70000\nPRINT IF(i = 3, i << 2, i >> 1); IF(i << 1 = 6, 1, 0); IF(i IN 1 TO 5, 8, 9)\n", " 12  1  8")]
  [TestCase("b? = 200\nw?? = 50000\nd??? = 4000000000\nn% = -3\nPRINT IF(n% < 0, b?, w??) <<> 3; IF(n% < 0, w??, n%) >>> 3; IF(n% < 0, d???, n%) >> 3; IF(n% > 0, b?, b?) << 3\n", " 1600  6250  500000000  64")]
  [TestCase("w?? = 50000\nn% = -3\nPRINT (w?? XOR IF(n% < 0, 1, 2)) <<> 3; (IF(n% < 0, n%, 2) XOR w??) >>> 3\n", " 400008  536864661")]
  [TestCase("x# = 2.6\nn% = 1\nPRINT IF(n% = 1, x#, n%) << 2; IF(n% = 0, x#, n%) << 2\n", " 12  4")]
  [TestCase("DIM m AS INTEGER?, e AS INTEGER?, i AS INTEGER, k AS LONG\nm = 5\ni = 3\nk = 70000\nDIM x = IF(i = 3, i << 2, k)\nPRINT x\nDIM y = IF(i = 3, 1, 2) << 3\ny = 1.5\nPRINT y\n", " 12\n 2")]
  [TestCase("%N = IF(1, 3, 4) << 2\nDIM a%(%N)\nPRINT UBOUND(a%); %N\n", " 12  12")]
  [TestCase("PRINT A%(3); B&(1)\nFUNCTION A%(BYVAL n%)\n FUNCTION = n%\n FUNCTION += 2\n FUNCTION <<= IF(n% = 3, 2, 1)\nEND FUNCTION\nFUNCTION B&(BYVAL n%) = IF(n% IN {1, 2}, n% << 18, 0)\n", " 20  0")]
  public void ATernary_IsShiftedAndShifts(string program, string expected)
    => Assert.That(Run(program), Is.EqualTo(expected));

  /// <summary>A <c>TYPE</c> with members (#4177) that shift and compound its fields and their results, and variables of it.</summary>
  private const string _members = "TYPE C\n N AS INTEGER\n W AS WORD\n L AS LONG\n D AS DWORD\n B AS BYTE\n SUB Bump(BYVAL k AS INTEGER)\n  THIS.N += k\n END SUB\n SUB Sh\n  THIS.N <<= 2\n  THIS.L -= 5\n  THIS.W <<>= 3\n END SUB\n FUNCTION F AS INTEGER\n  PRINT \"F\"; THIS.N\n  INCR THIS.N\n  FUNCTION = THIS.N\n END FUNCTION\n FUNCTION G(BYVAL k AS INTEGER) AS LONG\n  PRINT \"G\"; k\n  FUNCTION = k * 2\n  FUNCTION += 1\n  FUNCTION <<= 2\n END FUNCTION\n FUNCTION H(BYVAL k AS INTEGER) AS WORD\n  H = k\n  H += 3\n  H <<= 1\n END FUNCTION\n FUNCTION R(k AS INTEGER) AS INTEGER\n  k += 1\n  FUNCTION = k\n END FUNCTION\n FUNCTION O1 AS INTEGER = THIS.N << 2\n FUNCTION O2(BYVAL k AS INTEGER) AS INTEGER = IF(k IN {1, 3 TO 5}, 8, 9)\n FUNCTION DW AS DWORD = THIS.D\n FUNCTION BB AS BYTE = THIS.B\n FUNCTION IQ AS INTEGER = THIS.N IN 1 TO 5\nEND TYPE\nDIM c AS C, q AS C?, z AS C?, a(3) AS C, i AS INTEGER, k AS LONG\nc.N = 3\nc.W = 50000\nc.L = 70000\nc.D = 4000000000\nc.B = 200\na(1) = c\nq = c\ni = 2\n";

  /// <summary>The operators on fields and member calls (#4177), and within the members.</summary>
  [TestCase(_members + "c.Bump 4\nPRINT c.N\nc.Sh\nPRINT c.N; c.L; c.W\n", " 7\n 28  69995  6790")]
  [TestCase(_members + "c.N += 2\nc.N <<= 1\nc.W <<>= 4\nc.D >>= 3\nc.B <<= 1\nPRINT c.N; c.W; c.D; c.B\n", " 10  13580  500000000  144")]
  [TestCase(_members + "PRINT c.F << 2\nPRINT c.N\nPRINT 1 << c.F\nPRINT c.N\n", "F 3\n 16\n 4\nF 4\n 32\n 5")]
  [TestCase(_members + "PRINT c.G(3)\nPRINT c.G(1) >>> 1; c.H(5); c.H(32767) << 1; c.H(32767) <<> 3\n", "G 3\n 28\nG 1\n 6  16  8  32")]
  [TestCase(_members + "PRINT c.DW << 1; c.DW <<> 5; c.BB <<> 5; c.BB << 1; c.BB <>> 3; c.DW >> 4\n", " 3705032704  3445948445  25  144  25  250000000")]
  [TestCase(_members + "PRINT (c.DW XOR 5) <<> 7; (c.BB OR 1) <<> 7; (c.H(5) XOR c.N) <<> 9\nPRINT (NOT c.BB) >>> 2; ABS(c.F) << 1; (c.DW AND 255) >>> 1; (c.H(5) \\ c.N) << 14\n", " 898892535  25728  9728\n 13 F 3\n 8  0  65536")]
  [TestCase(_members + "PRINT c.O1; c.O2(1); c.O2(2); c.O2(4); c.IQ\n", " 12  8  9  8 -1")]
  [TestCase(_members + "i *= c.F\nPRINT i\ni <<= c.F\nPRINT i\n", "F 3\n 8\nF 4\n 256")]
  [TestCase(_members + "i += c.G(2)\nPRINT i\nk -= c.G(2)\nPRINT k\nk += c.N\nPRINT k\n", "G 2\n 22\nG 2\n-20\n-17")]
  [TestCase(_members + "IF c.F IN 4 TO 5 THEN PRINT \"y\" ELSE PRINT \"n\"\nPRINT c.N\n", "F 3\nF 4\ny\n 5")]
  [TestCase(_members + "IF c.F IN {1, 2, 9} THEN PRINT \"y\" ELSE PRINT \"n\"\nPRINT c.N\n", "F 3\nF 4\nF 5\nn\n 6")]
  [TestCase(_members + "IF i IN {c.F, c.G(1)} THEN PRINT \"y\" ELSE PRINT \"n\"\nIF i IN c.O1 TO 99 THEN PRINT \"y\" ELSE PRINT \"n\"\nIF i IN 1 TO c.O1 THEN PRINT \"y\" ELSE PRINT \"n\"\n", "F 3\nG 1\nn\nn\ny")]
  [TestCase(_members + "PRINT q?.F << 2; (q?.N ?? 1) << 1; (q?.F ?? 1) << 1; (z?.F ?? 7) << 1\nPRINT q?.N\n", "F 3\n 16  8 F 4\n 10  14\n 5")]
  [TestCase(_members + "PRINT c.R(i) << 1; i\nPRINT c.R(i + 1) << c.R(i); i\nPRINT (c.R(i + 1) XOR (q?.N ?? 3)) << 2; i\n", " 6  3\n 80  4\n 20  4")]
  [TestCase(_members + "DIM x = c.F << 2\nPRINT x\nDIM y = c.DW <<> 2\nPRINT y\nDIM w = ABS(c.H(2))\nw = 2.6\nPRINT w\nDIM v = c.BB XOR 3\nv = 255\nPRINT v\n", "F 3\n 16\n 3115098115\n 3\n 255")]
  [TestCase(_members + "DO WHILE c.F << 1 < 20\n i += 1\n IF i = 4 THEN ITERATE DO\nLOOP\nPRINT i; c.N\nDO\n i += 1\nLOOP UNTIL c.F IN 12 TO 20\nPRINT i; c.N\n", "F 3\nF 4\nF 5\nF 6\nF 7\nF 8\nF 9\n 8  10\nF 10\nF 11\nF 12\nF 13\n 10  14")]
  [TestCase(_members + "IF i = 2 ANDALSO c.F << 1 = 8 THEN PRINT \"y\"\nIF i = 3 ANDALSO c.F << 1 = 8 THEN PRINT \"z\"\nPRINT c.N; IF(c.F IN 1 TO 9, c.F << 1, c.G(1))\n", "F 3\ny\n 4 F 4\nF 5\nF 6\n 14")]
  [TestCase(_members + "c.L += c.G(2) << 3\nPRINT c.L\nc.N += c.F\nPRINT c.N\n", "G 2\n 70160\nF 3\n 7")]
  [TestCase(_members + "c.Bump i << 1\nPRINT c.N\nc.Bump i IN 1 TO 3\nPRINT c.N\nc.Bump(c.F << 1)\nPRINT c.N\n", " 7\n 6\nF 6\n 21")]
  [TestCase(_members + "PRINT (z?.DW ?? 1) <<> 3; (q?.DW ?? 1) <<> 3; (q?.BB ?? 1) <<> 3\nFUNCTION I1%(BYVAL x%)\n PRINT \"i\"; x%\n I1% = x%\nEND FUNCTION\n", " 8  1935228935  1600")]
  [TestCase("FUNCTION F AS INTEGER\n F = 40\nEND FUNCTION\nTYPE C\n N AS INTEGER\n FUNCTION F AS INTEGER\n  F = 3\n  F += 4\n  THIS.N += F()\n END FUNCTION\nEND TYPE\nDIM c AS C\nPRINT c.F; c.N\n", " 7  40")]
  [TestCase("TYPE C\n S AS STRING * 6\n FUNCTION F(BYVAL t AS STRING) AS STRING\n  FUNCTION = \"<\"\n  FUNCTION += t\n  FUNCTION &= \">\"\n END FUNCTION\nEND TYPE\nDIM c AS C\nt$ = \"a\"\nt$ &= c.F(\"x\")\nt$ += c.F(\"y\") & \"z\"\nPRINT t$\nIF c.F(\"x\") IN {\"<x>\", \"q\"} THEN PRINT \"y\"\nPRINT c.F(\"x\") IN \"<a\" TO \"<z\"\n", "a<x><y>z\ny\n-1")]
  [TestCase("TYPE C\n L(3) AS INTEGER\n FUNCTION S AS INTEGER\n  DIM i AS INTEGER\n  FOR i = 0 TO 3\n   THIS.L(i) += i\n   THIS.L(i) <<= 1\n   FUNCTION += THIS.L(i)\n  NEXT\n END FUNCTION\nEND TYPE\nDIM c AS C\nPRINT c.S; c.S\nc.L(2) += 5\nc.L(2) <<>= 15\nPRINT c.L(2)\n", " 12  36\n-32760")]
  [TestCase("TYPE C\n X AS DOUBLE\n FUNCTION F AS DOUBLE = THIS.X / 2\n FUNCTION G AS SINGLE = THIS.X * 2\nEND TYPE\nDIM c AS C\nc.X = 9.4\nPRINT c.F << 1; c.G >> 1; c.F IN 4 TO 5\nc.X += 1\nc.X /= 2\nc.X ^= 2\nc.X \\= 3\nPRINT c.X\n", " 10  9 -1\n 9")]
  [TestCase("TYPE C\n N AS INTEGER\n FUNCTION M(x AS C) AS INTEGER\n  x.N += THIS.N\n  THIS.N <<= 1\n  FUNCTION = x.N\n END FUNCTION\nEND TYPE\nDIM c AS C, d AS C\nc.N = 1\nd.N = 10\nPRINT c.M(d) + c.M(d) << 1; c.N; d.N\nPRINT c.M(c) << 1; c.N\n", " 48  4  13\n 32  16")]
  public void AMember_IsShiftedCompoundedAndTested(string program, string expected)
    => Assert.That(Run(program), Is.EqualTo(expected));

  /// <summary>After <c>+=</c> and <c>-=</c> a variable, a parameter and the result of the function or member itself are no bare procedure name.</summary>
  [TestCase("FUNCTION F AS INTEGER\n F = 40\nEND FUNCTION\nTYPE C\n N AS INTEGER\n FUNCTION F AS INTEGER\n  DIM x AS INTEGER\n  F = 3\n  x = 1\n  x += F\n  F = x\n END FUNCTION\nEND TYPE\nDIM c AS C\nPRINT c.F; F\n", " 4  40")]
  [TestCase("TYPE C\n N AS INTEGER\n FUNCTION F AS INTEGER\n  DIM x AS INTEGER\n  F = 3\n  x += F\n  F = x + 1\n END FUNCTION\nEND TYPE\nDIM c AS C\nPRINT c.F\n", " 4")]
  [TestCase("FUNCTION F AS INTEGER\n F = 40\nEND FUNCTION\nTYPE C\n N AS INTEGER\n FUNCTION F AS INTEGER\n  DIM x AS INTEGER\n  F = 3\n  x -= F\n  x -= (F)\n  F <<= 1\n  F += x\n END FUNCTION\nEND TYPE\nDIM c AS C\nPRINT c.F; F\n", " 0  40")]
  [TestCase("FUNCTION F AS INTEGER\n F = 40\nEND FUNCTION\nTYPE C\n N AS INTEGER\n FUNCTION G AS INTEGER\n  DIM F AS INTEGER\n  F = 5\n  THIS.N += F\n  G = THIS.N\n END FUNCTION\nEND TYPE\nDIM c AS C\nPRINT c.G\n", " 5")]
  [TestCase("FUNCTION F AS INTEGER\n F = 40\nEND FUNCTION\nSUB P\n DIM F AS INTEGER, x AS INTEGER\n F = 5\n x += F\n x -= F + 1\n PRINT x\nEND SUB\nP\n", "-1")]
  [TestCase("FUNCTION F AS INTEGER\n F = 40\nEND FUNCTION\nSUB P(BYVAL F AS INTEGER)\n DIM x AS INTEGER\n x += F\n PRINT x\nEND SUB\nP 6\n", " 6")]
  [TestCase("DIM F AS INTEGER, x AS INTEGER\nF = 5\nx += F\nPRINT x\nFUNCTION F AS INTEGER\n F = 40\nEND FUNCTION\n", " 5")]
  [TestCase("FUNCTION F AS INTEGER\n F = 40\nEND FUNCTION\nTYPE C\n N AS INTEGER\n FUNCTION G(BYVAL F AS INTEGER) AS INTEGER\n  THIS.N += F\n  FUNCTION = THIS.N\n END FUNCTION\nEND TYPE\nDIM c AS C\nPRINT c.G(4)\n", " 4")]
  [TestCase("SUB S\nEND SUB\nSUB P\n DIM S AS INTEGER, x AS INTEGER\n S = 4\n x += S\n PRINT x\nEND SUB\nP\n", " 4")]
  public void ANameThatIsNoProcedureThere_IsAdded(string program, string expected)
    => Assert.That(Run(program), Is.EqualTo(expected));

  /// <summary>The type of a <c>??</c> is asked for while the operands before it wait for their temporaries, which stay.</summary>
  [TestCase("DIM m AS INTEGER?, e AS INTEGER?, i AS INTEGER, k AS LONG\nm = 5\ni = 3\nk = 70000\nPRINT (F%(i) XOR (m ?? 3)) << 2; i\nFUNCTION F%(x AS INTEGER)\n PRINT \"f\"; x\n x = x + 1\n F% = x\nEND FUNCTION\nFUNCTION G%(BYVAL x AS INTEGER)\n PRINT \"g\"; x\n G% = x\nEND FUNCTION\n", "f 3\n 4  4")]
  [TestCase("DIM m AS INTEGER?, e AS INTEGER?, i AS INTEGER, k AS LONG\nm = 5\ni = 3\nk = 70000\nPRINT (F%(i + 1) XOR (m ?? 3)) << 2; i\nFUNCTION F%(x AS INTEGER)\n PRINT \"f\"; x\n x = x + 1\n F% = x\nEND FUNCTION\nFUNCTION G%(BYVAL x AS INTEGER)\n PRINT \"g\"; x\n G% = x\nEND FUNCTION\n", "f 4\n 0  3")]
  [TestCase("DIM m AS INTEGER?, e AS INTEGER?, i AS INTEGER, k AS LONG\nm = 5\ni = 3\nk = 70000\nPRINT (F%(i + 1) XOR (e ?? G%(7))) << G%(2); i\nFUNCTION F%(x AS INTEGER)\n PRINT \"f\"; x\n x = x + 1\n F% = x\nEND FUNCTION\nFUNCTION G%(BYVAL x AS INTEGER)\n PRINT \"g\"; x\n G% = x\nEND FUNCTION\n", "f 4\ng 7\ng 2\n 8  3")]
  [TestCase("DIM m AS INTEGER?, e AS INTEGER?, i AS INTEGER, k AS LONG\nm = 5\ni = 3\nk = 70000\nPRINT IF(i = 3, F%(i + 1) << G%(1), G%(9))\nPRINT IF(i = 4, F%(i + 1) << G%(1), G%(9))\nFUNCTION F%(x AS INTEGER)\n PRINT \"f\"; x\n x = x + 1\n F% = x\nEND FUNCTION\nFUNCTION G%(BYVAL x AS INTEGER)\n PRINT \"g\"; x\n G% = x\nEND FUNCTION\n", "f 4\ng 1\n 10\ng 9\n 9")]
  [TestCase("DIM m AS INTEGER?, e AS INTEGER?, i AS INTEGER, k AS LONG\nm = 5\ni = 3\nk = 70000\nPRINT F%(i + 1) + ((z% XOR (m ?? 3)) << 1)\nFUNCTION F%(x AS INTEGER)\n PRINT \"f\"; x\n x = x + 1\n F% = x\nEND FUNCTION\nFUNCTION G%(BYVAL x AS INTEGER)\n PRINT \"g\"; x\n G% = x\nEND FUNCTION\n", "f 4\n 15")]
  [TestCase("DIM m AS INTEGER?, e AS INTEGER?, i AS INTEGER, k AS LONG\nm = 5\ni = 3\nk = 70000\nPRINT F%(i + 1) + (ABS(m ?? F%(i + 5)) >>> 1)\nFUNCTION F%(x AS INTEGER)\n PRINT \"f\"; x\n x = x + 1\n F% = x\nEND FUNCTION\nFUNCTION G%(BYVAL x AS INTEGER)\n PRINT \"g\"; x\n G% = x\nEND FUNCTION\n", "f 4\n 7")]
  public void AnOperandBeforeACoalescedOne_KeepsItsTemporary(string program, string expected)
    => Assert.That(Run(program), Is.EqualTo(expected));

  /// <summary>An element of an <c>IN</c> list is a whole expression, a range between two of them too.</summary>
  [TestCase("DIM m AS INTEGER?, e AS INTEGER?, i AS INTEGER, k AS LONG\nm = 5\ni = 3\nk = 70000\nIF m IN 1 TO 9 THEN PRINT \"y\" ELSE PRINT \"n\"\nIF m IN {1, 2, 7 TO 9} THEN PRINT \"y\" ELSE PRINT \"n\"\n", "y\nn")]
  [TestCase("DIM m AS INTEGER?, e AS INTEGER?, i AS INTEGER, k AS LONG\nm = 5\ni = 3\nk = 70000\nIF (e ?? 4) IN 1 TO 9 THEN PRINT \"y\" ELSE PRINT \"n\"\nIF i IN {m, e ?? 3} THEN PRINT \"y\" ELSE PRINT \"n\"\n", "y\ny")]
  [TestCase("DIM m AS INTEGER?, e AS INTEGER?, i AS INTEGER, k AS LONG\nm = 5\ni = 3\nk = 70000\nIF i IN 1 TO 3 ANDALSO m IN {5} THEN PRINT \"y\" ELSE PRINT \"n\"\nIF i IN 4 TO 9 ORELSE m IN {5} THEN PRINT \"y\" ELSE PRINT \"n\"\nIF i IN 4 TO 9 ANDALSO e IN {5} THEN PRINT \"y\" ELSE PRINT \"n\"\n", "y\ny\nn")]
  [TestCase("TYPE R\n A AS INTEGER\n B AS LONG\n S AS STRING * 4\nEND TYPE\nDIM r AS R?, z AS R?, q AS R\nq.A = 6\nq.B = 70000\nr = q\nIF r?.A IN 1 TO 9 THEN PRINT \"y\" ELSE PRINT \"n\"\nIF z?.A IN {0} THEN PRINT \"y\" ELSE PRINT \"n\"\n", "y\ny")]
  [TestCase("DIM m AS INTEGER?, e AS INTEGER?, i AS INTEGER, k AS LONG\nm = 5\ni = 3\nk = 70000\nIF i IN {1 OR 2, 9} THEN PRINT \"y\" ELSE PRINT \"n\"\n", "y")]
  [TestCase("DIM m AS INTEGER?, e AS INTEGER?, i AS INTEGER, k AS LONG\nm = 5\ni = 3\nk = 70000\nIF -1 IN {i = 3, 9} THEN PRINT \"y\" ELSE PRINT \"n\"\n", "y")]
  [TestCase("DIM m AS INTEGER?, e AS INTEGER?, i AS INTEGER, k AS LONG\nm = 5\ni = 3\nk = 70000\nIF i IN {NOT 1, 9} THEN PRINT \"y\" ELSE PRINT \"n\"\n", "n")]
  [TestCase("DIM m AS INTEGER?, e AS INTEGER?, i AS INTEGER, k AS LONG\nm = 5\ni = 3\nk = 70000\nIF i IN {1 TO 2 OR 4} THEN PRINT \"y\" ELSE PRINT \"n\"\n", "y")]
  [TestCase("DIM m AS INTEGER?, e AS INTEGER?, i AS INTEGER, k AS LONG\nm = 5\ni = 3\nk = 70000\nIF i IN {1 AND 1 TO 2 OR 4, 9} THEN PRINT \"y\" ELSE PRINT \"n\"\n", "y")]
  [TestCase("DIM m AS INTEGER?, e AS INTEGER?, i AS INTEGER, k AS LONG\nm = 5\ni = 3\nk = 70000\nIF i IN {e ?? 1 TO e ?? 5} THEN PRINT \"y\" ELSE PRINT \"n\"\n", "y")]
  [TestCase("DIM m AS INTEGER?, e AS INTEGER?, i AS INTEGER, k AS LONG\nm = 5\ni = 3\nk = 70000\nIF i IN {i IN {3}, 9} THEN PRINT \"y\" ELSE PRINT \"n\"\nIF -1 IN {i IN {3}, 9} THEN PRINT \"y\" ELSE PRINT \"n\"\n", "n\ny")]
  [TestCase("DIM m AS INTEGER?, e AS INTEGER?, i AS INTEGER, k AS LONG\nm = 5\ni = 3\nk = 70000\nIF i IN {i > 2 ANDALSO 1, 3} THEN PRINT \"y\" ELSE PRINT \"n\"\n", "y")]
  public void AnElementOfIn_IsAnExpression(string program, string expected)
    => Assert.That(Run(program), Is.EqualTo(expected));

  /// <summary><c>ABS</c> and <c>SGN</c> evaluate an operand with an effect once, in its place.</summary>
  [TestCase("DIM m AS INTEGER?, e AS INTEGER?, i AS INTEGER, k AS LONG\nm = 5\ni = 3\nk = 70000\nPRINT ABS(F%(i + 5))\nPRINT ABS(F%(i))\nFUNCTION F%(x AS INTEGER)\n PRINT \"f\"; x\n x = x + 1\n F% = x\nEND FUNCTION\nFUNCTION G%(BYVAL x AS INTEGER)\n PRINT \"g\"; x\n G% = x\nEND FUNCTION\n", "f 8\n 9\nf 3\n 4")]
  [TestCase("DIM m AS INTEGER?, e AS INTEGER?, i AS INTEGER, k AS LONG\nm = 5\ni = 3\nk = 70000\nPRINT ABS(IF(i = 3, F%(i + 5), 2))\nFUNCTION F%(x AS INTEGER)\n PRINT \"f\"; x\n x = x + 1\n F% = x\nEND FUNCTION\nFUNCTION G%(BYVAL x AS INTEGER)\n PRINT \"g\"; x\n G% = x\nEND FUNCTION\n", "f 8\n 9")]
  [TestCase("DIM m AS INTEGER?, e AS INTEGER?, i AS INTEGER, k AS LONG\nm = 5\ni = 3\nk = 70000\nPRINT F%(i + 1) + (ABS(e ?? F%(i + 5)) >>> 1)\nFUNCTION F%(x AS INTEGER)\n PRINT \"f\"; x\n x = x + 1\n F% = x\nEND FUNCTION\nFUNCTION G%(BYVAL x AS INTEGER)\n PRINT \"g\"; x\n G% = x\nEND FUNCTION\n", "f 4\nf 8\n 9")]
  [TestCase("DIM m AS INTEGER?, e AS INTEGER?, i AS INTEGER, k AS LONG\nm = 5\ni = 3\nk = 70000\nPRINT SGN(F%(i + 5)); SGN(-F%(i)); SGN(F%(-1))\nFUNCTION F%(x AS INTEGER)\n PRINT \"f\"; x\n x = x + 1\n F% = x\nEND FUNCTION\nFUNCTION G%(BYVAL x AS INTEGER)\n PRINT \"g\"; x\n G% = x\nEND FUNCTION\n", "f 8\n 1 f 3\n-1 f-1\n 0")]
  [TestCase("DIM m AS INTEGER?, e AS INTEGER?, i AS INTEGER, k AS LONG\nm = 5\ni = 3\nk = 70000\nPRINT G%(1) + ABS(G%(-2)) + G%(3)\nPRINT G%(1) + SGN(G%(-2)) * G%(3)\nFUNCTION F%(x AS INTEGER)\n PRINT \"f\"; x\n x = x + 1\n F% = x\nEND FUNCTION\nFUNCTION G%(BYVAL x AS INTEGER)\n PRINT \"g\"; x\n G% = x\nEND FUNCTION\n", "g 1\ng-2\ng 3\n 6\ng 1\ng-2\ng 3\n-2")]
  [TestCase("DIM m AS INTEGER?, e AS INTEGER?, i AS INTEGER, k AS LONG\nm = 5\ni = 3\nk = 70000\nDO\n i += 1\nLOOP UNTIL ABS(G%(-i)) > 5\nPRINT i\nDO WHILE ABS(G%(i - 9)) > 1\n i += 1\n IF i = 7 THEN ITERATE DO\nLOOP\nPRINT i\nFUNCTION F%(x AS INTEGER)\n PRINT \"f\"; x\n x = x + 1\n F% = x\nEND FUNCTION\nFUNCTION G%(BYVAL x AS INTEGER)\n PRINT \"g\"; x\n G% = x\nEND FUNCTION\n", "g-4\ng-5\ng-6\n 6\ng-3\ng-2\ng-1\n 8")]
  [TestCase("DIM m AS INTEGER?, e AS INTEGER?, i AS INTEGER, k AS LONG\nm = 5\ni = 3\nk = 70000\nFOR j% = ABS(G%(-1)) TO ABS(G%(-3)) STEP SGN(G%(4))\n PRINT j%\nNEXT\nSELECT CASE ABS(G%(-3))\nCASE 1, 3\n PRINT \"three\"\nEND SELECT\nFUNCTION F%(x AS INTEGER)\n PRINT \"f\"; x\n x = x + 1\n F% = x\nEND FUNCTION\nFUNCTION G%(BYVAL x AS INTEGER)\n PRINT \"g\"; x\n G% = x\nEND FUNCTION\n", "g-1\ng-3\ng 4\n 1\n 2\n 3\ng-3\nthree")]
  [TestCase("DIM m AS INTEGER?, e AS INTEGER?, i AS INTEGER, k AS LONG\nm = 5\ni = 3\nk = 70000\nDIM a%(5)\na%(ABS(G%(-2))) = SGN(G%(-7))\nPRINT a%(2)\na%(ABS(G%(-2))) += ABS(G%(-7))\nPRINT a%(2)\nPRINT ABS(ABS(G%(-4)) - G%(9))\nFUNCTION F%(x AS INTEGER)\n PRINT \"f\"; x\n x = x + 1\n F% = x\nEND FUNCTION\nFUNCTION G%(BYVAL x AS INTEGER)\n PRINT \"g\"; x\n G% = x\nEND FUNCTION\n", "g-2\ng-7\n-1\ng-2\ng-2\ng-7\n 6\ng-4\ng 9\n 5")]
  [TestCase("DIM m AS INTEGER?, e AS INTEGER?, i AS INTEGER, k AS LONG\nm = 5\ni = 3\nk = 70000\nIF i = 4 ANDALSO ABS(G%(-1)) = 1 THEN PRINT \"y\"\nIF ABS(G%(-1)) = 1 ORELSE SGN(G%(-2)) = 1 THEN PRINT \"z\"\nPRINT IF(i = 3, ABS(G%(-6)), SGN(G%(5)))\nFUNCTION F%(x AS INTEGER)\n PRINT \"f\"; x\n x = x + 1\n F% = x\nEND FUNCTION\nFUNCTION G%(BYVAL x AS INTEGER)\n PRINT \"g\"; x\n G% = x\nEND FUNCTION\n", "g-1\nz\ng-6\n 6")]
  [TestCase("DIM m AS INTEGER?, e AS INTEGER?, i AS INTEGER, k AS LONG\nm = 5\ni = 3\nk = 70000\nPRINT F%(i) + ABS(F%(i)) + F%(i); i\nFUNCTION F%(x AS INTEGER)\n PRINT \"f\"; x\n x = x + 1\n F% = x\nEND FUNCTION\nFUNCTION G%(BYVAL x AS INTEGER)\n PRINT \"g\"; x\n G% = x\nEND FUNCTION\n", "f 3\nf 4\nf 5\n 15  6")]
  public void AbsAndSgn_EvaluateTheirOperandOnce(string program, string expected)
    => Assert.That(Run(program), Is.EqualTo(expected));

  [TestCase("n% = 1\nn% <<<= 1\n", "'<<<=' was removed in pb36: write '<<=' (it is the same shift)")]
  [TestCase("n% = 1\nn% |= 2\n", "'|=' was removed in pb36: write target = target OR value")]
  [TestCase("a% = 1 : b% = 2\nPRINT a% | b%\n", "'|' was removed in pb36: write OR")]
  [TestCase("a% = 1\nPRINT a% <<< 1\n", "'<<<' was removed in pb36: write '<<' (it is the same shift)")]
  [TestCase("FUNCTION F%\n  F% = 2\nEND FUNCTION\nn% = 1\nn% += F%\nPRINT n%\n", "'+=' takes a bare procedure name only on an EVENT, and 'n%' is not one: write F() to use its result, or CODEPTR32(F) for its address")]
  [TestCase("FUNCTION F%\n  F% = 2\nEND FUNCTION\nDIM a%(2)\na%(1) -= F%\n", "'-=' takes a bare procedure name only on an EVENT, and 'the target' is not one: write F() to use its result, or CODEPTR32(F) for its address")]
  [TestCase("FUNCTION F%\n  F% = 2\nEND FUNCTION\nn% = 1\nn% += (F%)\n", "'+=' takes a bare procedure name only on an EVENT, and 'n%' is not one: write F() to use its result, or CODEPTR32(F) for its address")]
  [TestCase("FUNCTION F AS INTEGER\n F = 40\nEND FUNCTION\nTYPE C\n N AS INTEGER\n SUB F\n  THIS.N += F\n END SUB\nEND TYPE\nDIM c AS C\nc.F\nPRINT c.N\n", "'+=' takes a bare procedure name only on an EVENT, and 'the target' is not one: write F() to use its result, or CODEPTR32(F) for its address")]
  [TestCase("FUNCTION F AS INTEGER\n F = 40\nEND FUNCTION\nTYPE C\n N AS INTEGER\n FUNCTION G AS INTEGER\n  DIM x AS INTEGER\n  x += F\n  G = x\n END FUNCTION\nEND TYPE\nDIM c AS C\nPRINT c.G\n", "'+=' takes a bare procedure name only on an EVENT, and 'x' is not one: write F() to use its result, or CODEPTR32(F) for its address")]
  [TestCase("SUB S\n DIM x AS INTEGER\n x += S\n PRINT x\nEND SUB\nS\n", "'+=' takes a bare procedure name only on an EVENT, and 'x' is not one: write CODEPTR32(S) for its address")]
  [TestCase("SUB S\nEND SUB\nDIM a%(2)\na%(1) -= (S)\n", "'-=' takes a bare procedure name only on an EVENT, and 'the target' is not one: write CODEPTR32(S) for its address")]
  [TestCase("SUB S\nEND SUB\nx% += S\n", "'+=' takes a bare procedure name only on an EVENT, and 'x%' is not one: write CODEPTR32(S) for its address")]
  [TestCase("PRINT \"a\" << 1\n", "type mismatch")]
  [TestCase("n% = 1\nn% -= NOTHING\n", "NOTHING is only valid assigned to a nullable")]
  [TestCase("n% = 1\nIF n% IN {} THEN PRINT 1\n", "syntax error")]
  [TestCase("n% = 1\nIF n% IN {1, 2,} THEN PRINT 1\n", "syntax error")]
  [TestCase("DIM e AS INTEGER?\nIF 3 IN 1 TO e ?? 2 THEN PRINT 1\n", "'??' needs a nullable on its left")]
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
