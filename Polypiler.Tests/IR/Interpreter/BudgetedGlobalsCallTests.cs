using System;
using System.Collections.Generic;
using NUnit.Framework;
using Polypiler.Core.IR;

namespace Polypiler.Tests.IR.Interpreter;

/// <summary>
/// A call within a budget in an instance whose globals hold their initial values, which says what the globals hold after it (#2754):
/// the JavaScript frontend folds a module constant a call computes so, and sees whether the call changed a global.
/// </summary>
[TestFixture]
public sealed class BudgetedGlobalsCallTests {

  private static IrConst I32(long value) => new(IrType.I32, value);

  private static readonly IrGlobal Table = new("table", IrType.Array(IrType.I32), new IrIntrinsic(IrIntrinsicOp.ArrayOf, IrType.Array(IrType.I32), [I32(1), I32(2)]));
  private static readonly IrGlobal Count = new("count", IrType.I32, null);
  private static readonly IrGlobal Items = new("items", IrType.List(IrType.I32), new IrCollection(IrCollectionOp.ListOf, IrType.List(IrType.I32), [I32(7)]));

  private static IrModule Module(params IrFunction[] functions) => new("budget", functions, []) { Globals = [Table, Count, Items] };

  /// <summary>Happy path: the value returned, and the globals as the call left them - an element written, a scalar assigned, a list given as a list.</summary>
  [Test]
  public void TheCall_GivesItsValueAndTheGlobalsAfterIt() {
    var module = Module(new IrFunction("touch", false, IrType.I32, [], [], new IrBlock([
      new IrStore(new IrGlobalRef(Table), I32(0), I32(5)),
      new IrGlobalAssign(Count, I32(3)),
      new IrReturn(new IrBinary(IrBinaryOp.Add, new IrArrayLoad(new IrGlobalRef(Table), I32(1)), new IrGlobalRef(Count)))
    ])));
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var result = IrInterpreter.Call(module, "touch", 1000, out var globals);
    Assert.That(result, Is.EqualTo(5));
    Assert.That(globals[Table], Is.EqualTo(new[] { 5, 2 }));
    Assert.That(globals[Count], Is.EqualTo(3));
    Assert.That(globals[Items], Is.EqualTo(new List<object?> { 7 }));
  }

  /// <summary>Equivalence class: a list the call returns is a list of its elements.</summary>
  [Test]
  public void AListReturned_IsAListOfItsElements() {
    var module = Module(new IrFunction("items", false, IrType.List(IrType.I32), [], [], new IrBlock([new IrReturn(new IrGlobalRef(Items))])));
    Assert.That(IrInterpreter.Call(module, "items", 1000, out _), Is.EqualTo(new List<object?> { 7 }));
  }

  /// <summary>Error paths: a function the module lacks, one that takes arguments, and a call past its budget.</summary>
  [Test]
  public void AMissingFunctionAFunctionWithParametersAndACallPastTheBudget_Throw() {
    var x = new IrLocal("x", IrType.I32);
    var loop = new IrFunction("loop", false, IrType.Void, [], [], new IrBlock([new IrWhile(new IrConst(IrType.Bool, 1), new IrBlock([]))]));
    var module = Module(loop, new IrFunction("take", false, IrType.I32, [x], [], new IrBlock([new IrReturn(new IrLocalRef(x))])));
    Assert.That(() => IrInterpreter.Call(module, "none", 1000, out _), Throws.ArgumentException);
    Assert.That(() => IrInterpreter.Call(module, "take", 1000, out _), Throws.ArgumentException);
    Assert.That(() => IrInterpreter.Call(module, "loop", 1000, out _), Throws.InstanceOf<IrBudgetException>());
    Assert.That(() => IrInterpreter.Call(null!, "loop", 1000, out _), Throws.ArgumentNullException);
  }

}
