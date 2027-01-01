using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.VisualBasic;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize;
using Polypiler.Core.Optimize.Passes;
using Polypiler.Core.Optimize.Specialize;

namespace Polypiler.Tests.IR;

/// <summary>
/// #1994: an expression that runs statements and then yields a value - its tree, its checks, its run, its
/// bytes - and the lowering that takes it out of a module: its body in front of the statement where the
/// statement evaluates it first, the call of a lambda everywhere else. Every lowered module verifies and
/// computes what the module it came from computes.
/// </summary>
[TestFixture]
public sealed class IrBlockValueTests {

  private static readonly IrLocal X = new("x", IrType.I32);
  private static readonly IrLocal Y = new("y", IrType.I32);
  private static readonly IrLocal T = new("t", IrType.I32);
  private static readonly IrLocal Flag = new("flag", IrType.Bool);

  private static IrExpr I(int value) => new IrConst(IrType.I32, value);

  private static IrExpr R(IrLocal local) => new IrLocalRef(local);

  private static IrExpr Add(IrExpr left, IrExpr right) => new IrBinary(IrBinaryOp.Add, left, right);

  /// <summary><c>x++</c> as a value: the old value of <c>x</c>, which is one more after it.</summary>
  private static IrBlockValue PostIncrement() => new(new IrBlock([new IrDeclare(T, R(X)), new IrAssign(X, Add(R(X), I(1)))]), R(T));

  /// <summary><c>F(flag)</c>, which declares <c>x</c> as 5, runs the statements and returns <c>x * 100 + y</c>.</summary>
  private static IrModule Module(IReadOnlyList<IrLocal> locals, params IrStmt[] statements) => new("M", [
    new IrFunction("F", true, IrType.I32, [Flag], [X, Y, .. locals], new IrBlock([
      new IrDeclare(X, I(5)),
      new IrDeclare(Y, I(0)),
      .. statements,
      new IrReturn(Add(new IrBinary(IrBinaryOp.Multiply, R(X), I(100)), R(Y)))
    ]))
  ]);

  /// <summary>The module verifies, its lowering has no block value left and verifies, and both compute the same for both flags.</summary>
  private static IrModule Lowered(IrModule module, params int[] expected) {
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var lowered = IrBlockValues.Lower(module, IrBlockValueForms.Lambda);
    Assert.That(IrVerifier.Verify(lowered), Is.Empty);
    Assert.That(lowered.Functions.SelectMany(function => IrTree.Nodes(function.Body)).OfType<IrBlockValue>(), Is.Empty);
    foreach (var (flag, index) in new[] { true, false }.Select((flag, index) => (flag, index))) {
      Assert.That(IrInterpreter.Call(module, "F", [flag]), Is.EqualTo(expected[index]), $"F({flag})");
      Assert.That(IrInterpreter.Call(lowered, "F", [flag]), Is.EqualTo(expected[index]), $"lowered F({flag})");
    }

    var read = IrModuleFormat.Read(IrModuleFormat.Write(module));
    Assert.That(IrModuleFormat.Write(read), Is.EqualTo(IrModuleFormat.Write(module)), "the bytes of the module read back");
    return lowered;
  }

  private static IrFunction F(IrModule module) => module.Functions.Single(function => function.Name == "F");

  [Test]
  public void AStepFirstInTheStatement_RunsInFrontOfIt() {
    var lowered = Lowered(Module([T], new IrAssign(Y, Add(PostIncrement(), I(1)))), 606, 606);
    Assert.That(F(lowered).Body.Statements.OfType<IrDeclare>().Select(declare => declare.Local), Has.Member(T), "the body is the function's");
    Assert.That(IrTree.Nodes(F(lowered).Body).OfType<IrLambda>(), Is.Empty);
  }

  /// <summary>A step in a nested block is lowered in its block; a lambda without a block value beside it stays as it is.</summary>
  [Test]
  public void ANestedBlock_AndALambdaWithoutABlockValue() {
    var f = new IrLocal("f", IrType.Function(IrType.I32));
    var lambda = IrLambda.Of([], IrType.I32, [], new IrBlock([new IrReturn(I(4))]));
    var module = Module([T, f], new IrDeclare(f, lambda), new IrBlock([new IrAssign(Y, Add(PostIncrement(), new IrInvoke(IrType.I32, R(f), [])))]));
    var lowered = Lowered(module, 609, 609);
    Assert.That(F(lowered).Body.Statements.OfType<IrBlock>().Single().Statements.OfType<IrDeclare>().Select(declare => declare.Local), Has.Member(T));
    Assert.That(IrTree.Nodes(F(lowered).Body).OfType<IrLambda>().Single(), Is.SameAs(lambda));
  }

  [Test]
  public void AStepUnderAnd_RunsOnlyWhenTheLeftHolds() {
    var condition = new IrBinary(IrBinaryOp.LogicalAnd, R(Flag), new IrBinary(IrBinaryOp.Greater, PostIncrement(), I(2)));
    var lowered = Lowered(Module([T], new IrIf(condition, new IrBlock([new IrAssign(Y, I(1))]), null)), 601, 500);
    Assert.That(IrTree.Nodes(F(lowered).Body).OfType<IrLambda>().Single().Locals, Is.EqualTo(new[] { T }));
    Assert.That(F(lowered).Locals, Has.No.Member(T), "the local is the lambda's");
  }

  [Test]
  public void AStepInAChoice_RunsOnlyInItsBranch() {
    var choice = new IrConditional(R(Flag), PostIncrement(), I(9));
    Lowered(Module([T], new IrAssign(Y, choice)), 605, 509);
  }

  [Test]
  public void AStepInALoopsCondition_RunsBeforeEveryTest() {
    var loop = new IrWhile(new IrBinary(IrBinaryOp.Less, PostIncrement(), I(8)), new IrBlock([new IrAssign(Y, Add(R(Y), I(1)))]));
    Lowered(Module([T], loop), 903, 903);
  }

  [Test]
  public void AStepAfterAnotherArgument_KeepsTheOrderOfTheArguments() {
    var call = new IrCall("G", IrType.I32, [R(X), PostIncrement()]);
    var module = Module([T], new IrAssign(Y, call));
    var g = new IrLocal("a", IrType.I32);
    var h = new IrLocal("b", IrType.I32);
    module = module with { Functions = [.. module.Functions, new IrFunction("G", false, IrType.I32, [g, h], [], new IrBlock([new IrReturn(new IrBinary(IrBinaryOp.Subtract, R(g), R(h)))]))] };
    Lowered(module, 600, 600);
  }

  [Test]
  public void NestedBlockValues_AndOnesWithoutStatements_OrOnlyDeclarations() {
    var u = new IrLocal("u", IrType.I32);
    var inner = new IrBlockValue(new IrBlock([new IrDeclare(u, I(7))]), R(u));
    var outer = new IrBlockValue(new IrBlock([new IrAssign(X, inner)]), new IrBlockValue(new IrBlock([]), R(X)));
    Lowered(Module([u], new IrAssign(Y, new IrConditional(R(Flag), outer, I(1)))), 707, 501);
    Lowered(Module([u], new IrAssign(Y, outer)), 707, 707);
  }

  [Test]
  public void AVoidValue_IsAStatementsAndRunsInFrontOfIt() {
    var nothing = new IrFunction("Nothing", false, IrType.Void, [], [], new IrBlock([new IrReturn(null)]));
    var value = new IrBlockValue(new IrBlock([new IrAssign(X, I(3))]), new IrCall("Nothing", IrType.Void, []));
    var module = Module([], new IrIf(R(Flag), new IrBlock([new IrExprStmt(value)]), null));
    module = module with { Functions = [.. module.Functions, nothing] };
    var lowered = Lowered(module, 300, 500);
    Assert.That(IrTree.Nodes(F(lowered).Body).OfType<IrLambda>(), Is.Empty, "a value of no type is a statement's, and runs in front of it");
  }

  [Test]
  public void ALambdaHoldingABlockValue_HasItLoweredInItsBody() {
    var f = new IrLocal("f", IrType.Function(IrType.I32));
    var lambda = IrLambda.Of([], IrType.I32, [T], new IrBlock([new IrReturn(new IrBinary(IrBinaryOp.LogicalOr, R(Flag), new IrBinary(IrBinaryOp.Equal, PostIncrement(), I(5))) is var test ? new IrConditional(test, I(1), I(2)) : null)]));
    var module = Module([f], new IrDeclare(f, lambda), new IrAssign(Y, new IrInvoke(IrType.I32, R(f), [])));
    var lowered = Lowered(module, 501, 601);
    Assert.That(IrTree.Nodes(F(lowered).Body).OfType<IrLambda>().First().Locals, Has.No.Member(T));
  }

  [Test]
  public void ABodyThatThrows_StopsTheExpression_BeforeTheLaterOperands() {
    var thrown = new IrThrow(new IrNew(IrType.Object(IrExceptionClass.Exception), IrExceptionClass.Constructor(IrExceptionClass.Exception, 0), []));
    var value = new IrBlockValue(new IrBlock([new IrIf(R(Flag), new IrBlock([thrown]), null)]), I(1));
    var module = Module([], new IrAssign(Y, new IrBinary(IrBinaryOp.LogicalOr, new IrConst(IrType.Bool, 0), new IrBinary(IrBinaryOp.Equal, value, new IrBlockValue(new IrBlock([new IrAssign(X, I(9))]), I(1)))) is var test ? new IrConditional(test, I(1), I(0)) : I(0)));
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var lowered = IrBlockValues.Lower(module, IrBlockValueForms.Lambda);
    foreach (var each in new[] { module, lowered }) {
      Assert.That(() => IrInterpreter.Call(each, "F", [true]), Throws.Exception);
      Assert.That(IrInterpreter.Call(each, "F", [false]), Is.EqualTo(901));
    }
  }

  [Test]
  public void TheTree_SeesTheBody_AndRebuildsTheValue() {
    var value = PostIncrement();
    Assert.That(IrTree.Operands(value), Is.EqualTo(new[] { R(T) }));
    Assert.That(IrTree.Nodes(value).OfType<IrBinary>(), Has.Exactly(1).Items, "the step in the body");
    var rebuilt = (IrBlockValue)IrTree.With(value, [I(4)]);
    Assert.That((rebuilt.Body, rebuilt.Value), Is.EqualTo((value.Body, I(4))));
  }

  /// <summary>The verifier: the body's declarations are seen by the value and nowhere after; nothing leaves the body but its end.</summary>
  [TestCase("return", "a block value whose body leaves it other than by its end")]
  [TestCase("break", "a block value whose body leaves it other than by its end")]
  [TestCase("continue in a switch", "a block value whose body leaves it other than by its end")]
  [TestCase("read after", "'t' is used outside the scope that declares it")]
  public void TheVerifier_RefusesABodyThatLeaves_AndALocalOfItReadAfter(string form, string message) {
    var leaving = form switch {
      "return" => new IrBlockValue(new IrBlock([new IrIf(R(Flag), new IrBlock([new IrReturn(I(1))]), null)]), I(1)),
      "break" => new IrBlockValue(new IrBlock([new IrBreak()]), I(1)),
      "continue in a switch" => new IrBlockValue(new IrBlock([new IrSwitch(I(1), [new IrSwitchSection([1], false, new IrBlock([new IrContinue()]))])]), I(1)),
      _ => (IrExpr)PostIncrement()
    };
    IrStmt[] statements = form == "read after"
      ? [new IrAssign(Y, leaving), new IrAssign(Y, R(T))]
      : [new IrWhile(R(Flag), new IrBlock([new IrAssign(Y, leaving), new IrBreak()]))];
    Assert.That(IrVerifier.Verify(Module([T], statements)).Select(problem => problem.ToString()), Has.Some.Contains(message));
  }

  [Test]
  public void LoopsAndSwitchesOfTheBody_MayBeLeft() {
    var u = new IrLocal("u", IrType.I32);
    var body = new IrBlock([
      new IrDeclare(u, I(0)),
      new IrWhile(new IrConst(IrType.Bool, 1), new IrBlock([new IrAssign(u, Add(R(u), I(1))), new IrIf(new IrBinary(IrBinaryOp.Less, R(u), I(3)), new IrBlock([new IrContinue()]), null), new IrBreak()])),
      new IrSwitch(R(u), [new IrSwitchSection([3], false, new IrBlock([new IrBreak()]))])
    ]);
    Lowered(Module([u], new IrAssign(Y, new IrConditional(R(Flag), new IrBlockValue(body, R(u)), I(4)))), 503, 504);
  }

  /// <summary>The variable a loop over a collection binds in the body goes into the lambda with the body, as a declared one does (#2924).</summary>
  [Test]
  public void TheVariableOfALoopOfTheBody_IsTheLambdas() {
    var (u, list, element) = (new IrLocal("u", IrType.I32), new IrLocal("l", IrType.List(IrType.I32)), new IrLocal("e", IrType.I32));
    IrStmt Added(int value) => new IrExprStmt(new IrCollection(IrCollectionOp.ListAdd, IrType.Void, [R(list), I(value)]));
    var body = new IrBlock([
      new IrDeclare(u, I(0)),
      new IrDeclare(list, new IrCollection(IrCollectionOp.ListNew, list.Type, [])),
      Added(2),
      Added(3),
      new IrForEachCollection(R(list), EnumerationMode.Checked, element, null, new IrBlock([new IrAssign(u, Add(R(u), R(element)))]))
    ]);
    var lowered = Lowered(Module([u, list, element], new IrAssign(Y, new IrConditional(R(Flag), new IrBlockValue(body, R(u)), I(4)))), 505, 504);
    Assert.That(lowered.Functions[0].Locals, Has.No.Member(element));
  }

  [Test]
  public void AModuleWithoutBlockValues_IsReturnedAsItIs() {
    var module = Module([], new IrAssign(Y, I(1)));
    Assert.That(IrBlockValues.Lower(module, IrBlockValueForms.Lambda), Is.SameAs(module));
    Assert.That(() => IrBlockValues.Lower((IrModule)null!, IrBlockValueForms.Lambda), Throws.ArgumentNullException);
    Assert.That(() => IrBlockValues.Lower((IrFunction)null!, IrBlockValueForms.Lambda), Throws.ArgumentNullException);
    Assert.That(IrBlockValues.Refusals(module, "python"), Is.Empty);
    Assert.That(() => IrBlockValues.Refusals(null!, "python"), Throws.ArgumentNullException);
    Assert.That(() => IrBlockValues.Named(null!), Throws.ArgumentNullException);
  }

  /// <summary>A target without the lambda form: the step that runs first becomes statements, the one under <c>&amp;&amp;</c> stays and is named.</summary>
  [Test]
  public void WithoutTheLambdaForm_OnlyAStepThatRunsFirst_IsTakenOut() {
    var u = new IrLocal("u", IrType.I32);
    var first = new IrBlockValue(new IrBlock([new IrDeclare(u, R(X)), new IrAssign(X, Add(R(X), I(2)))]), R(u));
    var hoisted = Lowered(Module([u], new IrAssign(Y, Add(first, I(1)))), 706, 706);
    Assert.That(IrBlockValues.Lower(Module([u], new IrAssign(Y, Add(first, I(1)))), IrBlockValueForms.None).Functions.Any(IrBlockValues.Holds), Is.False);
    Assert.That(IrTree.Nodes(F(hoisted).Body).OfType<IrLambda>(), Is.Empty);

    var condition = new IrBinary(IrBinaryOp.LogicalAnd, R(Flag), new IrBinary(IrBinaryOp.Greater, PostIncrement(), I(2)));
    var module = Module([T, u], new IrAssign(Y, Add(first, I(1))), new IrIf(condition, new IrBlock([new IrAssign(Y, I(1))]), null));
    var lowered = IrBlockValues.Lower(module, IrBlockValueForms.None);
    Assert.That(IrVerifier.Verify(lowered), Is.Empty);
    Assert.That(IrTree.Nodes(F(lowered).Body).OfType<IrBlockValue>().Single(), Is.SameAs(condition.Right is IrBinary test ? test.Left : null), "the step under && stays as it is");
    Assert.That(IrBlockValues.Refusals(lowered, "python").Select(problem => problem.ToString()),
      Is.EqualTo(new[] { "error PLY0102: 'F': python has no form yet for a statement inside an expression that does not run first in its statement" }));
    Assert.That(IrBlockValues.Refusals(lowered, "python").Single().Code, Is.EqualTo(IrBlockValues.Code));
    Assert.That(IrInterpreter.Call(lowered, "F", [true]), Is.EqualTo(IrInterpreter.Call(module, "F", [true])));
  }

  /// <summary>The body of <c>u = 0; while (u &lt; 3) u = u + 1;</c> with the value <c>u</c>, which no form but the lambda writes as an expression.</summary>
  private static IrBlockValue Counted(IrLocal u)
    => new(new IrBlock([new IrAssign(u, I(0)), new IrWhile(new IrBinary(IrBinaryOp.Less, R(u), I(3)), new IrBlock([new IrAssign(u, Add(R(u), I(1)))]))]), R(u));

  /// <summary>#2445: a store whose array a variable holds and whose index is a constant runs the loop of its value in front of it, without a lambda.</summary>
  [Test]
  public void BlockValue_AfterAnUnchangedVariableAndAConstant_RunsInFrontOfTheStatement() {
    var u = new IrLocal("u", IrType.I32);
    var a = new IrLocal("a", IrType.Array(IrType.I32));
    var module = Module([u, a], new IrDeclare(u, I(0)), new IrDeclare(a, new IrNewArray(IrType.Array(IrType.I32), I(2))), new IrStore(R(a), I(1), Counted(u)), new IrAssign(Y, new IrArrayLoad(R(a), I(1))));
    var lowered = Lowered(module, 503, 503);
    Assert.That(IrTree.Nodes(F(lowered).Body).OfType<IrLambda>(), Is.Empty);
    Assert.That(IrBlockValues.Lower(module, IrBlockValueForms.None).Functions.Any(IrBlockValues.Holds), Is.False);
  }

  /// <summary>#2445: an operand the body writes, or one that computes, keeps the block value where it stands, and the value is the one of the source.</summary>
  [Test]
  public void BlockValue_AfterAVariableItsBodyWrites_OrAComputedOperand_StaysWhereItIs() {
    var u = new IrLocal("u", IrType.I32);
    var a = new IrLocal("a", IrType.Array(IrType.I32));
    var b = new IrLocal("b", IrType.Array(IrType.I32));
    // a[0] = (a = b, 7): the store goes into the array a held before.
    var swap = new IrBlockValue(new IrBlock([new IrAssign(a, R(b))]), I(7));
    var written = Module([a, b, u], new IrDeclare(a, new IrNewArray(IrType.Array(IrType.I32), I(1))), new IrDeclare(b, new IrNewArray(IrType.Array(IrType.I32), I(1))),
      new IrDeclare(u, I(0)), new IrStore(R(a), I(0), swap), new IrAssign(Y, new IrArrayLoad(R(b), I(0))));
    var lowered = Lowered(written, 500, 500);
    Assert.That(IrTree.Nodes(F(lowered).Body).OfType<IrLambda>(), Has.Exactly(1).Items);
    var computed = Module([u, a], new IrDeclare(u, I(0)), new IrDeclare(a, new IrNewArray(IrType.Array(IrType.I32), I(2))), new IrStore(R(a), Add(I(0), I(1)), Counted(u)), new IrAssign(Y, new IrArrayLoad(R(a), I(1))));
    Assert.That(IrTree.Nodes(F(Lowered(computed, 503, 503)).Body).OfType<IrLambda>(), Has.Exactly(1).Items);
  }

  /// <summary>
  /// #2445: the arguments of a construction before one whose block value runs in front of the statement are
  /// evaluated first, into temporaries, unless a constant or a variable the body does not write: the array
  /// is { x, x + 0, 7, (x = 9, the loop) } with the values x had before.
  /// </summary>
  [Test]
  public void BlockValue_InALaterArgument_RunsInFront_AfterTheArgumentsBeforeIt() {
    var u = new IrLocal("u", IrType.I32);
    var a = new IrLocal("a", IrType.Array(IrType.I32));
    var counted = Counted(u);
    var body = new IrBlockValue(new IrBlock([new IrAssign(X, I(9)), .. counted.Body.Statements]), counted.Value);
    IrExpr At(int index) => new IrArrayLoad(R(a), I(index));
    var array = new IrIntrinsic(IrIntrinsicOp.ArrayOf, IrType.Array(IrType.I32), [R(X), Add(R(X), I(0)), I(7), body]);
    var module = Module([u, a], new IrDeclare(u, I(0)), new IrDeclare(a, array),
      new IrAssign(Y, Add(Add(new IrBinary(IrBinaryOp.Multiply, At(0), I(1000)), new IrBinary(IrBinaryOp.Multiply, At(1), I(100))), Add(new IrBinary(IrBinaryOp.Multiply, At(2), I(10)), At(3)))));
    var lowered = Lowered(module, 900 + 5573, 900 + 5573);
    Assert.That(IrTree.Nodes(F(lowered).Body).OfType<IrLambda>(), Is.Empty);
    Assert.That(F(lowered).Locals.Select(local => local.Name), Is.SupersetOf(new[] { "$spill0", "$spill1" }).And.Not.Contains("$spill2"));
  }

  /// <summary>
  /// #4303: an operator and a concatenation evaluate both operands, left to right: the block value of the right one runs
  /// in front of the statement, after a temporary holds the left one; under <c>&amp;&amp;</c> it stays where it is.
  /// </summary>
  [Test]
  public void BlockValue_AfterTheLeftOperandOfAnOperator_RunsInFront_AfterATemporaryOfIt() {
    var sum = Module([T], new IrAssign(Y, Add(new IrBinary(IrBinaryOp.Multiply, R(X), I(1)), PostIncrement())));
    var lowered = Lowered(sum, 610, 610);
    Assert.That(IrTree.Nodes(F(lowered).Body).OfType<IrLambda>(), Is.Empty);
    Assert.That(F(lowered).Locals.Select(local => local.Name), Does.Contain("$spill0"));
    var s = new IrLocal("s", IrType.String);
    IrExpr Unit(IrExpr code) => new IrIntrinsic(IrIntrinsicOp.StrFromCodeUnit, IrType.String, [new IrConvert(IrType.U16, Add(code, I(60)), IrConversion.Wrap)]);
    var text = new IrIntrinsic(IrIntrinsicOp.StrConcat, IrType.String, [Unit(R(X)), Unit(PostIncrement())]);
    var first = new IrConvert(IrType.I32, new IrIntrinsic(IrIntrinsicOp.StrCodeUnitAt, IrType.U16, [R(s), I(0)]), IrConversion.Wrap);
    var concatenated = Module([T, s], new IrDeclare(s, text), new IrAssign(Y, first));
    Assert.That(IrTree.Nodes(F(Lowered(concatenated, 665, 665)).Body).OfType<IrLambda>(), Is.Empty);
    var both = Module([T], new IrAssign(Y, new IrConditional(new IrBinary(IrBinaryOp.LogicalAnd, R(Flag), new IrBinary(IrBinaryOp.Equal, PostIncrement(), I(5))), I(1), I(0))));
    Assert.That(IrTree.Nodes(F(Lowered(both, 601, 500)).Body).OfType<IrLambda>(), Has.Exactly(1).Items);
  }

  /// <summary>
  /// #4303: a variable the statements in front change without naming it - in a lambda they call, through a reference or
  /// in an expression of theirs - is held in a temporary like one they assign: x + (step(), x) with step = () =&gt; x = x + 1.
  /// </summary>
  [TestCase("lambda")]
  [TestCase("reference")]
  [TestCase("bind")]
  [TestCase("step")]
  [TestCase("nested")]
  public void BlockValue_AfterAVariableItsBodyChangesWithoutAssigningIt_RunsInFront_AfterATemporaryOfIt(string how) {
    var step = new IrLocal("step", IrType.Function(IrType.I32));
    var place = new IrLocal("place", IrType.I32) { Mode = IrLocalMode.Ref };
    var increment = Add(R(X), I(1));
    var lambda = IrLambda.Of([], IrType.I32, [], new IrBlock([new IrAssign(X, increment), new IrReturn(R(X))]));
    IrExpr change = how switch {
      "lambda" => new IrInvoke(IrType.I32, R(step), []),
      "bind" => new IrBind(X, increment),
      "step" => new IrStep(R(X), true, false, false),
      "nested" => new IrConditional(R(Flag), new IrBlockValue(new IrBlock([new IrAssign(X, increment)]), R(X)), new IrBind(X, increment)),
      _ => I(0)
    };
    IrStmt body = how == "reference" ? new IrRefStore(place, increment) : new IrExprStmt(change);
    IrStmt[] declared = how switch { "lambda" => [new IrDeclare(step, lambda)], "reference" => [new IrDeclare(place, new IrRef(R(X)))], _ => [] };
    var module = Module(how switch { "lambda" => [step], "reference" => [place], _ => [] },
      [.. declared, new IrAssign(Y, Add(R(X), new IrBlockValue(new IrBlock([body]), R(X))))]);
    var lowered = Lowered(module, 611, 611);
    Assert.That(F(lowered).Locals.Select(local => local.Name), Does.Contain("$spill0"));
  }

  /// <summary>
  /// #3744: a call of a function value evaluates its callee and then its arguments, left to right, before
  /// it checks the callee: a block value in an argument runs in front, after the callee, which is held in
  /// a temporary when the body writes the variable it reads (f(x++), then f(f = g, x++)).
  /// </summary>
  [Test]
  public void BlockValue_InAnArgumentOfAnInvoke_RunsInFront_AfterTheCallee() {
    var f = new IrLocal("f", IrType.Function(IrType.I32, IrType.I32));
    var v = new IrLocal("v", IrType.I32);
    var w = new IrLocal("w", IrType.I32);
    var plusOne = IrLambda.Of([v], IrType.I32, [], new IrBlock([new IrReturn(Add(R(v), I(1)))]));
    var plusTwo = IrLambda.Of([w], IrType.I32, [], new IrBlock([new IrReturn(Add(R(w), I(2)))]));
    var plain = Module([T, f], new IrDeclare(f, plusOne), new IrAssign(Y, new IrInvoke(IrType.I32, R(f), [PostIncrement()])));
    var lowered = Lowered(plain, 606, 606);
    Assert.That(IrTree.Nodes(F(lowered).Body).OfType<IrLambda>(), Has.Exactly(1).Items);
    var increment = PostIncrement();
    var swapped = new IrBlockValue(new IrBlock([new IrAssign(f, plusTwo), .. increment.Body.Statements]), increment.Value);
    var held = Module([T, f], new IrDeclare(f, plusOne), new IrAssign(Y, new IrInvoke(IrType.I32, R(f), [swapped])));
    var spilled = Lowered(held, 606, 606);
    Assert.That(F(spilled).Locals.Select(local => local.Name), Has.Member("$spill0"));
    Assert.That(IrTree.Nodes(F(spilled).Body).OfType<IrLambda>(), Has.Exactly(2).Items);
  }

  /// <summary>#2445: an argument passed by reference before the block value is no value to hold: the block value stays where it is.</summary>
  [Test]
  public void BlockValue_AfterAnArgumentPassedByReference_StaysWhereItIs() {
    var p = new IrLocal("p", IrType.I32) { Mode = IrLocalMode.Ref };
    var q = new IrLocal("q", IrType.I32);
    var g = new IrFunction("G", false, IrType.I32, [p, q], [], new IrBlock([new IrReturn(Add(new IrBinary(IrBinaryOp.Multiply, new IrRefLoad(p), I(10)), R(q)))]));
    var u = new IrLocal("u", IrType.I32);
    var f = new IrFunction("F", true, IrType.I32, [Flag], [X, Y, u], new IrBlock([
      new IrDeclare(X, I(5)), new IrDeclare(u, I(0)),
      new IrDeclare(Y, new IrCall("G", IrType.I32, [new IrRef(R(X)), Counted(u)])),
      new IrReturn(R(Y))
    ]));
    var module = new IrModule("M", [g, f]);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var lowered = IrBlockValues.Lower(module, IrBlockValueForms.Lambda);
    Assert.That(IrVerifier.Verify(lowered), Is.Empty);
    Assert.That(IrTree.Nodes(lowered.Functions[1].Body).OfType<IrLambda>(), Has.Exactly(1).Items);
    Assert.That(IrInterpreter.Call(lowered, "F", [true]), Is.EqualTo(53));
  }

  /// <summary>#2444: the assignments form writes a block value of declarations, assignments and expressions; one with a loop is refused.</summary>
  [Test]
  public void AssignmentsForm_WritesABodyOfAssignments_AndRefusesALoop() {
    Assert.That(IrBlockValues.IsAssignments(PostIncrement()), Is.True);
    Assert.That(IrBlockValues.IsAssignments(new IrBlockValue(new IrBlock([new IrBlock([new IrDeclare(T, null), new IrExprStmt(R(X))])]), R(T))), Is.True);
    Assert.That(IrBlockValues.IsAssignments(Counted(T)), Is.False);
    Assert.That(() => IrBlockValues.IsAssignments(null!), Throws.ArgumentNullException);
    var step = Module([T], new IrIf(new IrBinary(IrBinaryOp.LogicalAnd, R(Flag), new IrBinary(IrBinaryOp.Greater, PostIncrement(), I(2))), new IrBlock([new IrAssign(Y, I(1))]), null));
    var lowered = IrBlockValues.Lower(step, IrBlockValueForms.Assignments);
    Assert.That(lowered.Functions.Any(IrBlockValues.Holds), Is.True, "the form keeps the block value for the target");
    Assert.That(IrBlockValues.Refusals(lowered, "python", IrBlockValueForms.Assignments), Is.Empty);
    Assert.That(IrBlockValues.Refusals(lowered, "python", IrBlockValueForms.None), Has.Count.EqualTo(1));
    var loop = Module([T], new IrDeclare(T, I(0)), new IrIf(new IrBinary(IrBinaryOp.LogicalAnd, R(Flag), new IrBinary(IrBinaryOp.Greater, Counted(T), I(2))), new IrBlock([new IrAssign(Y, I(1))]), null));
    Assert.That(IrBlockValues.Refusals(IrBlockValues.Lower(loop, IrBlockValueForms.Assignments), "python", IrBlockValueForms.Assignments).Single().Code, Is.EqualTo(IrBlockValues.Code));
  }

  /// <summary>
  /// #2602: a target with both forms keeps a block value of assignments for that form and makes any other the
  /// call of a lambda, also one inside a block value of assignments, which stays where it stands.
  /// </summary>
  [Test]
  public void BothForms_KeepAssignments_AndMakeEveryOtherBlockValueALambda() {
    const IrBlockValueForms both = IrBlockValueForms.Assignments | IrBlockValueForms.Lambda;
    var u = new IrLocal("u", IrType.I32);
    var w = new IrLocal("w", IrType.I32);
    IrExpr Under(IrExpr value) => new IrBinary(IrBinaryOp.LogicalAnd, R(Flag), new IrBinary(IrBinaryOp.Greater, value, I(2)));
    IrBlock Set() => new([new IrAssign(Y, Add(R(Y), I(1)))]);

    var step = Module([T], new IrIf(Under(PostIncrement()), Set(), null));
    var kept = IrBlockValues.Lower(step, both);
    Assert.That(IrVerifier.Verify(kept), Is.Empty);
    Assert.That(IrTree.Nodes(F(kept).Body).OfType<IrBlockValue>(), Has.Exactly(1).Items, "the step stays for the assignments form");
    Assert.That(IrTree.Nodes(F(kept).Body).OfType<IrLambda>(), Is.Empty);
    Assert.That(IrBlockValues.Refusals(kept, "python", both), Is.Empty);

    var loop = Module([u], new IrDeclare(u, I(0)), new IrIf(Under(Counted(u)), Set(), null));
    var called = IrBlockValues.Lower(loop, both);
    Assert.That(IrVerifier.Verify(called), Is.Empty);
    Assert.That(IrTree.Nodes(F(called).Body).OfType<IrBlockValue>(), Is.Empty);
    Assert.That(IrTree.Nodes(F(called).Body).OfType<IrLambda>(), Has.Exactly(1).Items);
    foreach (var flag in new[] { true, false })
      Assert.That(IrInterpreter.Call(called, "F", [flag]), Is.EqualTo(IrInterpreter.Call(loop, "F", [flag])), $"F({flag})");

    // w = (u = 0; while (u < 3) u = u + 1; u) + x; { w; }: the loop is a lambda inside the assignments.
    var outer = new IrBlockValue(new IrBlock([new IrDeclare(w, Add(Counted(u), R(X))), new IrBlock([new IrExprStmt(R(w))])]), R(w));
    var nested = Module([u, w], new IrDeclare(u, I(0)), new IrIf(Under(outer), Set(), null));
    var inPlace = IrBlockValues.Lower(nested, both);
    Assert.That(IrVerifier.Verify(inPlace), Is.Empty);
    var value = IrTree.Nodes(F(inPlace).Body).OfType<IrBlockValue>().Single();
    Assert.That(IrBlockValues.IsAssignments(value), Is.True);
    Assert.That(IrTree.Nodes(value).OfType<IrLambda>(), Has.Exactly(1).Items);
    Assert.That(IrBlockValues.Refusals(inPlace, "python", both), Is.Empty);
    foreach (var flag in new[] { true, false })
      Assert.That(IrInterpreter.Call(inPlace, "F", [flag]), Is.EqualTo(IrInterpreter.Call(nested, "F", [flag])), $"F({flag})");

    // One form alone lowers as before: the assignments form leaves the loop, the lambda form takes the step too.
    Assert.That(IrBlockValues.Refusals(IrBlockValues.Lower(loop, IrBlockValueForms.Assignments), "python", IrBlockValueForms.Assignments), Has.Count.EqualTo(1));
    Assert.That(IrTree.Nodes(F(IrBlockValues.Lower(step, IrBlockValueForms.Lambda)).Body).OfType<IrLambda>(), Has.Exactly(1).Items);
    Assert.That(IrTree.Nodes(F(IrBlockValues.Lower(nested, IrBlockValueForms.Lambda)).Body).OfType<IrBlockValue>(), Is.Empty);
  }

  /// <summary>The variables a function's block values read or write, whatever statement of the body writes them.</summary>
  [Test]
  public void Named_TheVariablesOfTheBlockValues_AndNoOthers() {
    IrLocal L(string name) => new(name, IrType.I32);
    var (declared, assigned, iterated, element, value, sequenced, resource, caught, bound, captured, read, outside) =
      (L("declared"), L("assigned"), L("iterated"), L("element"), L("value"), L("sequenced"), L("resource"), L("caught"), L("bound"), L("captured"), L("read"), L("outside"));
    var empty = new IrBlock([]);
    var dispose = new IrMethod("Dispose", "Dispose", false);
    var body = new IrBlock([
      new IrDeclare(declared, I(1)),
      new IrAssign(assigned, R(read)),
      new IrFor(new IrConst(IrType.Bool, 0), empty, empty) { PerIteration = [iterated] },
      new IrForEachCollection(R(read), EnumerationMode.Checked, element, value, empty),
      new IrForEachCollection(R(read), EnumerationMode.Checked, null, null, empty),
      new IrForEachSequence(sequenced, R(read), empty),
      new IrUsing(resource, R(read), dispose, empty),
      new IrTry(empty, [new IrCatch(IrExceptionClass.Exception, caught, null, empty), new IrCatch(IrExceptionClass.Exception, null, null, empty)], null),
      new IrIf(new IrConst(IrType.Bool, 1), new IrBlock([new IrExprStmt(new IrBind(bound, I(2)))]), null)
    ]);
    var lambda = IrLambda.Of([], IrType.I32, [], new IrBlock([new IrReturn(R(captured))]));
    var function = new IrBlock([
      new IrAssign(outside, I(0)),
      new IrExprStmt(new IrBlockValue(body, new IrInvoke(IrType.I32, lambda, [])))
    ]);
    Assert.That(IrBlockValues.Named(function), Is.EquivalentTo(new[] { declared, assigned, iterated, element, value, sequenced, resource, caught, bound, captured, read }));
    Assert.That(IrBlockValues.Named(new IrBlock([new IrAssign(outside, I(0))])), Is.Empty);
  }

  [Test]
  public void ABlockValue_IsNoExpressionWithoutEffects() {
    Assert.That(Polypiler.Core.Recognize.IrShape.IsSideEffectFreeNode(new IrBlockValue(new IrBlock([]), I(1))), Is.False);
    Assert.That(Polypiler.Core.Recognize.IrShape.IsSideEffectFree(new IrBinary(IrBinaryOp.Add, I(1), PostIncrement())), Is.False);
  }

  /// <summary>The passes after legalization leave a module that still holds a block value, which is refused, as it is; the rules look into one (#2019).</summary>
  [Test]
  public void ThePassesAfterLegalization_LeaveAModuleWithABlockValue_AsItIs() {
    var condition = new IrBinary(IrBinaryOp.LogicalAnd, R(Flag), new IrBinary(IrBinaryOp.Greater, PostIncrement(), I(2)));
    var module = Module([T], new IrAssign(Y, Add(I(2), I(3))), new IrIf(condition, new IrBlock([new IrAssign(Y, I(1))]), null));
    var passed = IrPassPipeline.Default.Run(module, new OptimizerOptions());
    Assert.That((passed.Module, passed.Applications.Count), Is.EqualTo((module, 0)));
  }

  /// <summary>A variable a block value writes is one the de-dynamicization does not follow: it stays a variant, and the module computes what it computed.</summary>
  [Test]
  public void TheDeDynamicization_LeavesAVariableABlockValueWrites_AVariant() {
    const string source = "Public Function F(ByVal c As Boolean)\nDim s, t\ns = CDbl(1)\nt = CDbl(2)\nF = s & t\nEnd Function\n";
    var imported = VisualBasicFrontend.Import("Test.bas", source, new VisualBasicImportOptions { Inference = VisualBasicInference.Dynamic });
    Assert.That(imported.Diagnostics, Is.Empty);
    var function = imported.Module!.Functions.Single(candidate => candidate.Name == "F");
    var s = function.Locals.Single(local => local.Name == "s");
    IrStmt Map(IrStmt statement) => statement is IrAssign { Local.Name: "t" } assign
      ? assign with { Value = new IrBlockValue(new IrBlock([new IrAssign(s, new IrVariantOf(IrVariantTag.String, new IrStrConst("a")))]), assign.Value) }
      : statement is IrBlock block ? block with { Statements = [.. block.Statements.Select(Map)] }
      : IrTree.With(statement, IrTree.Expressions(statement), [.. IrTree.Blocks(statement).Select(inner => (IrBlock)Map(inner))]);
    var module = imported.Module with { Functions = [.. imported.Module.Functions.Select(candidate => candidate == function ? function with { Body = (IrBlock)Map(function.Body) } : candidate)] };
    Assert.That(module.Functions.Any(IrBlockValues.Holds), Is.True);
    var typed = DeDynamicize.Run(module, VisualBasicFrontend.Semantics, DeDynamicizeOptions.Default);
    Assert.That(IrVerifier.Verify(typed), Is.Empty);
    Assert.That(typed.Functions.Single(candidate => candidate.Name == "F").Locals.Single(local => local.Name == "s").Type, Is.EqualTo(IrType.Variant));
    Assert.That(IrInterpreter.Call(typed, "F", [true]), Is.EqualTo(IrInterpreter.Call(module, "F", [true])));
    Assert.That(IrInterpreter.Call(module, "F", [true]), Is.EqualTo(new IrVariant(IrVariantTag.String, "a2")));
  }

}
