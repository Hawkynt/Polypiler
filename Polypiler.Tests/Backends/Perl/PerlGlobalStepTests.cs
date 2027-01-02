using NUnit.Framework;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Perl.PerlIr;

namespace Polypiler.Tests.Backends.Perl;

/// <summary>A step of a variable of the module used as a value (#3022), <c>a[s++]</c>.</summary>
[TestFixture]
public sealed class PerlGlobalStepTests {

  private static IrModule Stepping(IrType type, IrConst first, bool increment, bool postfix, bool trap) {
    var global = new IrGlobal("s", type, first);
    return new("M", [Function("f", type, [], new IrReturn(new IrStep(new IrGlobalRef(global), increment, postfix, trap)))]) { Globals = [global] };
  }

  /// <summary>Each form gives the value before or after the step, and the next call goes on from the stored one.</summary>
  [TestCase(true, true, "5 6 7")]
  [TestCase(true, false, "6 7 8")]
  [TestCase(false, true, "5 4 3")]
  [TestCase(false, false, "4 3 2")]
  public void AStep_GivesItsValueAndStoresTheNext(bool increment, bool postfix, string expected)
    => Assert.That(PerlReferenceTests.Run(Stepping(IrType.I32, I(5), increment, postfix, false), "print join ' ', M::f(), M::f(), M::f();"), Is.EqualTo(expected));

  /// <summary>The bound of the type: a wrap to the other end, or a trap before anything is stored.</summary>
  [Test]
  public void AStepPastTheBound_WrapsOrTraps() {
    Assert.That(PerlReferenceTests.Run(Stepping(IrType.I32, I(int.MaxValue), true, false, false), "print M::f();"), Is.EqualTo("-2147483648"));
    Assert.That(PerlReferenceTests.Run(Stepping(IrType.I32, I(int.MaxValue - 1), true, false, true), "print M::f(), ' '; for (1, 2) { eval { M::f(); 1 } or print $@ =~ /^(Overflow)/; }"),
      Is.EqualTo("2147483647 OverflowOverflow"));
  }

  [Test]
  public void AStepOfADouble_AddsOne()
    => Assert.That(PerlReferenceTests.Run(Stepping(IrType.F64, F64(0.5), true, true, false), "print join ' ', M::f(), M::f();"), Is.EqualTo("0.5 1.5"));

  /// <summary>The index of an element moves on with every call, the example of the issue.</summary>
  [Test]
  public void AStepAsAnIndex_ReadsTheNextElement() {
    var global = new IrGlobal("s", IrType.I32, I(0));
    var a = L("a", IrType.Array(IrType.I32));
    var module = new IrModule("M", [Function("f", IrType.I32, [a], new IrReturn(new IrArrayLoad(R(a), new IrStep(new IrGlobalRef(global), true, true, false))))]) { Globals = [global] };
    Assert.That(PerlReferenceTests.Run(module, "print join ' ', M::f([4, 5]), M::f([4, 5]);"), Is.EqualTo("4 5"));
  }

}
