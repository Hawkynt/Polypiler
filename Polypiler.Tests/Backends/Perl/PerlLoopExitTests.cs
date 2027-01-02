using System;
using NUnit.Framework;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Perl.PerlIr;

namespace Polypiler.Tests.Backends.Perl;

/// <summary>
/// The blocks a break or a continue leaves in Perl: a bare block, which perl takes for a loop that runs once, stands for a
/// block of the IR, for the body of a loop that continues and for a switch.
/// </summary>
[TestFixture]
public sealed class PerlLoopExitTests {

  private static readonly IrLocal _i = L("i", IrType.I32);
  private static readonly IrLocal _s = L("s", IrType.I32);

  private static IrStmt Add(IrLocal local, long value) => new IrAssign(local, Bin(IrBinaryOp.Add, R(local), I(value)));

  private static IrStmt When(long value, IrStmt then) => new IrIf(Bin(IrBinaryOp.Equal, R(_i), I(value)), Block(then), null);

  private static IrSwitch On(long value, params IrStmt[] body) => new(R(_i), [new IrSwitchSection([value], false, Block(body))]);

  /// <summary>Counts to ten, adds 100 after the body of each pass that gets there, and gives 1000 passes and that sum as one number.</summary>
  private static string Counted(params IrStmt[] body) {
    var passes = L("p", IrType.I32);
    var module = new IrModule("M", [Function("f", IrType.I32, [], new IrDeclare(_i, I(0)), new IrDeclare(_s, I(0)), new IrDeclare(passes, I(0)),
      new IrFor(Bin(IrBinaryOp.Less, R(_i), I(10)), Block([Add(passes, 1), .. body, Add(_s, 1)]), Block(Add(_i, 1))),
      new IrReturn(Bin(IrBinaryOp.Add, Bin(IrBinaryOp.Multiply, R(passes), I(1000)), R(_s))))]);
    var expected = Convert.ToString(IrInterpreter.Call(module, "f", []), System.Globalization.CultureInfo.InvariantCulture);
    Assert.That(PerlReferenceTests.Run(module, "print M::f();"), Is.EqualTo(expected), Emit(module));
    return expected!;
  }

  /// <summary>The body of a loop with a continue is a block of its own, which the break leaves as well.</summary>
  [Test]
  public void ABreakBesideAContinue_LeavesTheLoop() => Assert.That(Counted(When(2, new IrContinue()), When(5, new IrBreak())), Is.EqualTo("6004"));

  [Test]
  public void ABreakInABlock_LeavesTheLoop() => Assert.That(Counted(Block(Add(_s, 1), When(5, new IrBreak()))), Is.EqualTo("6011"));

  [Test]
  public void AContinueInABlock_GoesOnWithTheLoop() => Assert.That(Counted(Block(Add(_s, 1), When(5, new IrContinue()))), Is.EqualTo("10019"));

  /// <summary>A break in a switch leaves the switch, a continue the pass of the loop around it.</summary>
  [Test]
  public void ASwitch_IsLeftByItsBreakAndContinuesItsLoop()
    => Assert.That(Counted(On(5, Add(_s, 1), When(5, new IrBreak()), Add(_s, 50)), On(7, When(7, new IrContinue()), new IrBreak()), On(8, When(9, new IrContinue()), Add(_s, 7), new IrBreak())), Is.EqualTo("10017"));

  /// <summary>A loop in a block is left without its name.</summary>
  [Test]
  public void ALoopInABlock_NeedsNoLabel() {
    var module = new IrModule("M", [Function("f", IrType.I32, [], new IrDeclare(_i, I(0)), Block(new IrWhile(B(true), Block(When(3, new IrBreak()), Add(_i, 1)))), new IrReturn(R(_i)))]);
    Assert.That(Emit(module), Does.Contain("last if $i == 3;"));
    Assert.That(PerlReferenceTests.Run(module, "print M::f();"), Is.EqualTo("3"));
  }

}
