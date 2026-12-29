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

  [TestCase("n% = 1\nn% <<<= 1\n", "'<<<=' was removed in pb36: write '<<=' (it is the same shift)")]
  [TestCase("n% = 1\nn% |= 2\n", "'|=' was removed in pb36: write target = target OR value")]
  [TestCase("a% = 1 : b% = 2\nPRINT a% | b%\n", "'|' was removed in pb36: write OR")]
  [TestCase("a% = 1\nPRINT a% <<< 1\n", "'<<<' was removed in pb36: write '<<' (it is the same shift)")]
  [TestCase("FUNCTION F%\n  F% = 2\nEND FUNCTION\nn% = 1\nn% += F%\nPRINT n%\n", "'+=' takes a bare procedure name only on an EVENT, and 'n%' is not one: write F() to use its result, or CODEPTR32(F) for its address")]
  [TestCase("FUNCTION F%\n  F% = 2\nEND FUNCTION\nDIM a%(2)\na%(1) -= F%\n", "'-=' takes a bare procedure name only on an EVENT, and 'the target' is not one: write F() to use its result, or CODEPTR32(F) for its address")]
  public void AWrongOperator_IsRefused(string program, string message) {
    var result = Import(program, "pb36");
    Assert.That((result.Module, result.Diagnostics.Count > 0 && result.Diagnostics[0].Message.Contains(message)), Is.EqualTo(((IrModule?)null, true)), () => string.Join("\n", result.Diagnostics));
  }

  [TestCase("n% = 5\nn% += 1\n")]
  [TestCase("a% = 1\nPRINT a% << 1\n")]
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
