using System.Collections.Generic;
using NUnit.Framework;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize.Passes;
using Polypiler.Core.Recognize;

namespace Polypiler.Tests.Optimize;

/// <summary>
/// The operands of a host operation are seen by the walks the optimizer asks what an expression reads: a
/// variable written to standard output is read there, so a declaration is not moved below that write.
/// </summary>
[TestFixture]
public sealed class HostOperandTests {

  [Test]
  public void TheOperandsOfAHostOperation_AreItsArguments() {
    var write = IrHost.Of(IrHostOp.WriteOutput, new IrStrConst("a"));
    var other = new IrExpr[] { new IrStrConst("b") };
    Assert.That(IrShape.Operands(write), Is.EqualTo(write.Arguments));
    Assert.That(((IrHost)IrShape.With(write, other)).Arguments, Is.EqualTo(other));
    Assert.That(((IrHost)IrShape.With(write, other)).Op, Is.EqualTo(IrHostOp.WriteOutput));
  }

  [Test]
  public void ADeclaration_StaysAboveTheOperationThatReadsIt() {
    var pause = new IrLocal("pause", IrType.I64);
    var main = new IrFunction("Main", true, IrType.Void, [], [pause], new IrBlock([
      new IrDeclare(pause, new IrConst(IrType.I64, 1)),
      new IrExprStmt(IrHost.Of(IrHostOp.Sleep, new IrLocalRef(pause))),
      new IrAssign(pause, new IrConst(IrType.I64, 2)),
      new IrExprStmt(IrHost.Of(IrHostOp.Sleep, new IrLocalRef(pause))),
      new IrReturn(null)]));
    var module = new IrModule("M", [main], []);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var result = new O0003ConstantPropagation().Run(module, _ => true, (_, _) => { });
    Assert.That(IrVerifier.Verify(result), Is.Empty);
    var host = new FixedHost([], new Dictionary<string, string>());
    IrInterpreter.InstantiateHosted(result, host).Call("Main", []);
    Assert.That(host.Slept, Is.EqualTo(new long[] { 1, 2 }));
  }
}
