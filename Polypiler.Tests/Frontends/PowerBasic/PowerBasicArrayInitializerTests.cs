using System.Collections.Generic;
using NUnit.Framework;
using Polypiler.Core.Frontends.PowerBasic;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Frontends.PowerBasic;

/// <summary>
/// The array initializer literals of pb36 (#4127): <c>DIM a%() = {10, 20, 30}</c> and <c>DIM a%() = [99 TO 105]</c>,
/// with values, ranges <c>lo TO hi</c> and spreads <c>..arr</c>, as PB-Compiler's docs/PB36.md specifies them.
/// Every expected value below is what <c>pbc --platform x64 --dialect pb36</c> (Hawkynt/PB-Compiler@8e2e306)
/// prints for the same program.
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
  [TestCase("DIM F%() = [99 TO 105]\nPRINT F%(0); F%(6); UBOUND(F%)\n", " 99  105  6")]
  [TestCase("DIM B&(5) = {1, 2 TO 4}\nPRINT B&(0); B&(1); B&(2); B&(3); B&(4); B&(5); UBOUND(B&)\n", " 1  2  3  4  0  0  5")]
  [TestCase("DIM C$() = {\"x\", \"yz\"}\nPRINT C$(0); C$(1); UBOUND(C$)\n", "xyz 1")]
  [TestCase("DIM D#() = {1.5, -2}\nPRINT D#(0); D#(1)\n", " 1.5 -2")]
  [TestCase("DIM Q() = {1, 2.5}\nPRINT Q(0); Q(1)\n", " 1  2.5")]
  [TestCase("DIM A%() = {10, 20, 30}\nDIM E%() = {1, ..A%, 9}\nPRINT E%(0); E%(1); E%(3); E%(4); UBOUND(E%)\n", " 1  10  30  9  4")]
  [TestCase("DIM Z%(2) = {1, 2}\nDIM Z2%(2) = {..Z%, 7}\nPRINT Z2%(0); Z2%(1); Z2%(2)\n", " 1  2  0")]
  [TestCase("DIM G%() = {5 TO 3}\nPRINT G%(0); G%(1); G%(2)\n", " 5  4  3")]
  [TestCase("DIM H%() = {7}\nPRINT H%(0); UBOUND(H%)\n", " 7  0")]
  [TestCase("DIM Z%() = {}\nPRINT LBOUND(Z%); UBOUND(Z%)\n", " 0 -1")]
  [TestCase("DIM Z%() = []\nPRINT LBOUND(Z%); UBOUND(Z%)\n", " 0 -1")]
  [TestCase("DIM W = {3, 4}\nPRINT W(1); UBOUND(W)\n", " 4  1")]
  [TestCase("DIM Z%(1) = {1, 2, 3}\nPRINT Z%(0); Z%(1); UBOUND(Z%)\n", " 1  2  1")]
  [TestCase("DIM Z%(1 TO 3) = {1, 2}\nPRINT LBOUND(Z%); Z%(1); Z%(2); Z%(3)\n", " 1  1  2  0")]
  [TestCase("x% = 4\nDIM I%() = {x%, x% * 2}\nPRINT I%(0); I%(1)\n", " 4  8")]
  [TestCase("SUB S\nDIM L%() = {4, 5}\nPRINT L%(1)\nEND SUB\nS\n", " 5")]
  public void AnInitializer_FillsTheArray(string program, string expected)
    => Assert.That(Run(program), Is.EqualTo(expected));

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
