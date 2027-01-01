using System.Collections.Generic;
using NUnit.Framework;
using Polypiler.Core.Frontends.PowerBasic;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Frontends.PowerBasic;

/// <summary>
/// The array initializer literals of pb36 (#4127): <c>DIM a%() = {10, 20, 30}</c> and <c>DIM a%() = {99 TO 105}</c>,
/// with values, ranges <c>lo TO hi</c> and spreads <c>..arr</c>, as PB-Compiler's docs/PB36-LANGUAGE.md specifies them;
/// an array without a suffix or a type takes the widest type of its values, and the bracket form <c>[ ]</c> is refused. Every expected value below is what
/// <c>pbc --platform x64 --dialect pb36</c> (Hawkynt/PB-Compiler@5db87d643d1250588ca1315018218ce1c33f038e) prints for the
/// same program.
/// </summary>
[TestFixture]
public sealed class PowerBasicArrayInitializerTests {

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

  [TestCase("DIM A%() = {10, 20, 30}\nPRINT A%(0); A%(1); A%(2); LBOUND(A%); UBOUND(A%)\n", " 10  20  30  0  2")]
  [TestCase("DIM F%() = {99 TO 105}\nPRINT F%(0); F%(6); UBOUND(F%)\n", " 99  105  6")]
  [TestCase("DIM B&(5) = {1, 2 TO 4}\nPRINT B&(0); B&(1); B&(2); B&(3); B&(4); B&(5); UBOUND(B&)\n", " 1  2  3  4  0  0  5")]
  [TestCase("DIM C$() = {\"x\", \"yz\"}\nPRINT C$(0); C$(1); UBOUND(C$)\n", "xyz 1")]
  [TestCase("DIM D#() = {1.5, -2}\nPRINT D#(0); D#(1)\n", " 1.5 -2")]
  [TestCase("DIM Q() = {1, 2.5}\nPRINT Q(0); Q(1)\n", " 1  2.5")]
  [TestCase("DIM A%() = {10, 20, 30}\nDIM E%() = {1, ..A%, 9}\nPRINT E%(0); E%(1); E%(3); E%(4); UBOUND(E%)\n", " 1  10  30  9  4")]
  [TestCase("DIM Z%(2) = {1, 2}\nDIM Z2%(2) = {..Z%, 7}\nPRINT Z2%(0); Z2%(1); Z2%(2)\n", " 1  2  0")]
  [TestCase("DIM G%() = {5 TO 3}\nPRINT G%(0); G%(1); G%(2)\n", " 5  4  3")]
  [TestCase("DIM H%() = {7}\nPRINT H%(0); UBOUND(H%)\n", " 7  0")]
  [TestCase("DIM Z%() = {}\nPRINT LBOUND(Z%); UBOUND(Z%)\n", " 0 -1")]
  [TestCase("DIM W = {3, 4}\nPRINT W(1); UBOUND(W)\n", " 4  1")]
  [TestCase("DIM Z%(1) = {1, 2, 3}\nPRINT Z%(0); Z%(1); UBOUND(Z%)\n", " 1  2  1")]
  [TestCase("DIM Z%(1 TO 3) = {1, 2}\nPRINT LBOUND(Z%); Z%(1); Z%(2); Z%(3)\n", " 1  1  2  0")]
  [TestCase("x% = 4\nDIM I%() = {x%, x% * 2}\nPRINT I%(0); I%(1)\n", " 4  8")]
  [TestCase("SUB S\nDIM L%() = {4, 5}\nPRINT L%(1)\nEND SUB\nS\n", " 5")]
  [TestCase("DIM Q() = {1, 2.5}\nQ(0) = 1 / 3\nPRINT Q(0); UBOUND(Q)\n", " .333333333333333  1")]
  [TestCase("DIM W = {3, 4}\nW(0) = 2.6\nPRINT W(0); W(1)\n", " 3  4")]
  [TestCase("DIM L() = {1, 100000}\nL(0) = 2.6\nPRINT L(0); L(1)\n", " 3  100000")]
  [TestCase("DIM S() = {1.5, 2.5}\nS(0) = 1 / 3\nPRINT S(0)\n", " .3333333")]
  [TestCase("DIM T() = {\"x\", \"yz\"}\nPRINT T(0); T(1)\n", "xyz")]
  [TestCase("DIM G() = {5 TO 3}\nG(0) = 2.6\nPRINT G(0); G(2)\n", " 3  3")]
  [TestCase("DIM A%() = {10, 20}\nDIM E() = {1, ..A%, 9}\nE(0) = 2.6\nPRINT E(0); E(2)\nDIM F&() = {1, 2}\nDIM H() = {..F&}\nH(0) = 2.6\nPRINT H(0)\n", " 3  20\n 3")]
  [TestCase("DIM X%\nX% = 4\nDIM I() = {X%, X% * 2}\nI(0) = 2.6\nPRINT I(0); I(1)\n", " 3  8")]
  [TestCase("DEFSNG A-Z\nDIM N() = {1, 2}\nN(0) = 2.6\nPRINT N(0)\n", " 3")]
  [TestCase("DIM Q() = {1, -2}\nQ(0) = 2.6\nPRINT Q(0); Q(1)\nDIM D() = {1, 1.23456789012}\nD(0) = 1 / 3\nPRINT D(0)\n", " 3 -2\n .333333333333333")]
  [TestCase("DIM B&(2) = {1, 2}\nB&(0) = 2.6\nPRINT B&(0); B&(2)\nDIM C(1) AS DOUBLE = {1, 2}\nC(0) = 1 / 3\nPRINT C(0)\n", " 3  0\n .333333333333333")]
  public void AnInitializer_FillsTheArray(string program, string expected)
    => Assert.That(Run(program), Is.EqualTo(expected));

  private const string Operands = "DIM K%, N&, X!, Q&&, W??, B?, D???\nK% = 3 : N& = 5 : X! = 1.5 : Q&& = 7 : W?? = 4 : B? = 2 : D??? = 9\n";

  /// <summary>The type an element takes: what a store of 70000.6 and of 1 / 3 into it prints.</summary>
  [TestCase("K% + 1.5", " 70000.6015625\n .333333333333333")]
  [TestCase("X! + 1", " 70000.6015625\n .333333333333333")]
  [TestCase("X! + 1.5#", " 70000.6015625\n .333333333333333")]
  [TestCase("K% / 2", " 70000.6\n .3333333")]
  [TestCase("N& / 2", " 70000.6015625\n .333333333333333")]
  [TestCase("K% / 2&", " 70000.6\n .3333333")]
  [TestCase("X! / K%", " 70000.6\n .3333333")]
  [TestCase("K% / X!", " 70000.6\n .3333333")]
  [TestCase("X! / 1.5#", " 70000.6015625\n .333333333333333")]
  [TestCase("2 ^ 3", " 70000.6015625\n .333333333333333")]
  [TestCase("K% AND 1", " 4465\n 0")]
  [TestCase("N& \\ 2", " 70001\n 0")]
  [TestCase("K% MOD 3", " 4465\n 0")]
  [TestCase("D??? \\ 2", " 70001\n 0")]
  [TestCase("Q&& + 1", " 70001\n 0")]
  [TestCase("W?? + 1", " 70001\n 0")]
  [TestCase("B? * B?", " 70001\n 0")]
  [TestCase("D??? + 1", " 70001\n 0")]
  [TestCase("N& * N&", " 70001\n 0")]
  [TestCase("K% * 1234 - 32000", " 70001\n 0")]
  [TestCase("-(K% + 1)", " 4465\n 0")]
  [TestCase("-N&", " 70001\n 0")]
  [TestCase("-X!", " 70000.6\n .3333333")]
  [TestCase("-Q&&", " 70001\n 0")]
  [TestCase("(K% + 1) * 2", " 70001\n 0")]
  [TestCase("K% > 1", " 4465\n 0")]
  [TestCase("NOT K%", " 4465\n 0")]
  [TestCase("NOT X!", " 70001\n 0")]
  [TestCase("-1&", " 70001\n 0")]
  [TestCase("-32768", " 4465\n 0")]
  [TestCase("-32769", " 70001\n 0")]
  [TestCase("-B?", " 4465\n 0")]
  [TestCase("1.5 + 2.5", " 70000.6\n .3333333")]
  [TestCase("X! * K%", " 70000.6015625\n .333333333333333")]
  [TestCase("LEN(\"abc\")", " 70001\n 0")]
  [TestCase("3000000000", " 70001\n 0")]
  [TestCase("W?? OR K%", " 70001\n 0")]
  [TestCase("D??? AND K%", " 70001\n 0")]
  [TestCase("B? OR B?", " 113\n 0")]
  [TestCase("N& - K%", " 70001\n 0")]
  [TestCase("K% * K%", " 70001\n 0")]
  [TestCase("1, 100000", " 70001\n 0")]
  [TestCase("1, 2.5", " 70000.6015625\n .333333333333333")]
  [TestCase("1.5, 2.5", " 70000.6\n .3333333")]
  [TestCase("1, -2", " 4465\n 0")]
  [TestCase("1, 1.23456789012", " 70000.6015625\n .333333333333333")]
  [TestCase("5 TO 3", " 4465\n 0")]
  public void AnElement_TypesTheArray(string values, string expected)
    => Assert.That(Run(Operands + "DIM M() = {" + values + "}\nM(0) = 70000.6\nPRINT M(0)\nM(0) = 1 / 3\nPRINT M(0)\n"), Is.EqualTo(expected));

  [TestCase("DIM Z%() = []\n")]
  [TestCase("DIM F%() = [99 TO 105]\n")]
  [TestCase("DIM Z() = {}\n")]
  [TestCase("DIM Z() = {1, \"a\"}\n")]
  public void ABracketOrAnUntypedEmptyLiteral_IsRefused(string program)
    => Assert.That(Import(program, "pb36").Module, Is.Null);

  [Test]
  public void AStringAmongNumbers_IsRefused()
    => Assert.That(Import("DIM Z%() = {1, \"a\"}\n", "pb36").Module, Is.Null);

  [TestCase("DIM A%() = {10, 20, 30}\n")]
  [TestCase("DIM A%() = [99 TO 105]\n")]
  public void AnInitializer_IsPb36(string program) {
    var result = Import(program, "pb35");
    Assert.That((result.Module, result.Diagnostics.Count > 0 && result.Diagnostics[0].Message.Contains("pb36")), Is.EqualTo(((IrModule?)null, true)));
  }
}
