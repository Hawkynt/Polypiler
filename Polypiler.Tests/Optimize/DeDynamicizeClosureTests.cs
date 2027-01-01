using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.VisualBasic;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize.Specialize;

namespace Polypiler.Tests.Optimize;

/// <summary>
/// The locals a closure captures (#1976): typed by the walk as one place shared by the function and
/// every closure over it, the join of every value any of them assigns; the lambdas' own locals typed as
/// the function's are. Built by hand around the helpers of a Visual Basic module, as Visual Basic has
/// no lambdas; every rewritten module verifies and computes what the module it came from computes.
/// </summary>
[TestFixture]
public sealed class DeDynamicizeClosureTests {

  private static readonly IrLocal B = new("b", IrType.Bool);
  private static readonly IrLocal V = new("v", IrType.Variant);
  private static readonly IrLocal W = new("w", IrType.Variant);
  private static readonly IrType Thunk = IrType.Function(IrType.Variant);
  private static readonly IrLocal F = new("f", Thunk);
  private static readonly IrLocal G = new("g", Thunk);

  private static IrLocalRef R(IrLocal local) => new(local);

  private static IrExpr Double(double value) => new IrVariantOf(IrVariantTag.F64, new IrConst(IrType.F64, BitConverter.DoubleToInt64Bits(value)));

  private static IrExpr Text(string value) => new IrVariantOf(IrVariantTag.String, new IrStrConst(value));

  private static IrExpr Times(IrExpr left, IrExpr right) => new IrCall("PlyVarArith", IrType.Variant, [new IrConst(IrType.I16, 2), left, right]);

  private static IrExpr Plus(IrExpr left, IrExpr right) => new IrCall("PlyVarArith", IrType.Variant, [new IrConst(IrType.I16, 0), left, right]);

  private static IrExpr Call(IrLocal function) => new IrInvoke(IrType.Variant, R(function), []);

  private static IrLambda Lambda(IrLocal[] locals, params IrStmt[] body) => IrLambda.Of([], IrType.Variant, locals, new IrBlock(body));

  /// <summary>A module of the Visual Basic helpers with one more function, which the test builds.</summary>
  private static IrModule Module(IrFunction function) {
    var result = VisualBasicFrontend.Import("H.bas", "Public Function G(a, b)\nG = a * b + a\nEnd Function\nPrivate Function P(a)\nP = a\nEnd Function\n",
      new VisualBasicImportOptions { Inference = VisualBasicInference.Dynamic });
    var module = result.Module! with { Functions = [.. result.Module!.Functions, function] };
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    return module;
  }

  private static IrModule Typed(IrModule module, DeDynamicizeOptions? options = null) {
    var typed = DeDynamicize.Run(module, VisualBasicFrontend.Semantics, options ?? DeDynamicizeOptions.Default);
    Assert.That(IrVerifier.Verify(typed), Is.Empty);
    foreach (var flag in new[] { true, false })
      Assert.That(IrInterpreter.Call(typed, "T", [flag]), Is.EqualTo(IrInterpreter.Call(module, "T", [flag])), $"T({flag})");
    return typed;
  }

  private static IrFunction T(IrModule module) => module.Functions.Single(function => function.Name == "T");

  private static IrType TypeOf(IrModule module, string local) => T(module).Locals.Single(candidate => candidate.Name == local).Type;

  /// <summary>The lambdas of the function, outermost first.</summary>
  private static IrLambda[] Lambdas(IrModule module) => [.. IrTree.Nodes(T(module).Body).OfType<IrLambda>()];

  [Test]
  public void ALocalAClosureOnlyReads_IsTyped_InTheFunctionAndInTheClosure() {
    var lambda = Lambda([], new IrReturn(Times(R(V), Double(2))));
    var body = new IrBlock([
      new IrDeclare(V, Double(2)),
      new IrDeclare(F, lambda),
      new IrReturn(Plus(Call(F), R(V)))
    ]);
    var typed = Typed(Module(new IrFunction("T", true, IrType.Variant, [B], [V, F], body)));
    Assert.That(TypeOf(typed, "v"), Is.EqualTo(IrType.F64));
    Assert.That(Lambdas(typed)[0].Captures.Single().Type, Is.EqualTo(IrType.F64), "the closure captures the typed local");
    Assert.That(IrTree.Nodes(Lambdas(typed)[0].Body).OfType<IrCall>().Select(call => call.Function), Has.Member("PlyCheckD"), "the closure's product is typed");
  }

  [Test]
  public void AClosuresParameter_HoldsAnything_AndStaysAVariant() {
    var x = new IrLocal("x", IrType.Variant);
    var lambda = IrLambda.Of([x], IrType.Variant, [], new IrBlock([new IrReturn(Times(R(x), R(V)))]));
    var function = new IrLocal("h", lambda.Type);
    var body = new IrBlock([
      new IrDeclare(V, Double(2)),
      new IrDeclare(function, lambda),
      new IrReturn(new IrInvoke(IrType.Variant, R(function), [Double(3)]))
    ]);
    var typed = Typed(Module(new IrFunction("T", true, IrType.Variant, [B], [V, function], body)));
    Assert.That(TypeOf(typed, "v"), Is.EqualTo(IrType.F64));
    Assert.That(Lambdas(typed)[0].Parameters.Single().Type, Is.EqualTo(IrType.Variant), "a closure may be called with any value");
  }

  [Test]
  public void ALocalAClosureWritesWithItsOwnKind_IsTyped() {
    var lambda = Lambda([], new IrAssign(V, Plus(R(V), Double(1))), new IrReturn(R(V)));
    var body = new IrBlock([
      new IrDeclare(V, Double(1)),
      new IrDeclare(F, lambda),
      new IrExprStmt(Call(F)),
      new IrReturn(Plus(Call(F), R(V)))
    ]);
    var typed = Typed(Module(new IrFunction("T", true, IrType.Variant, [B], [V, F], body)));
    Assert.That(TypeOf(typed, "v"), Is.EqualTo(IrType.F64));
    Assert.That(IrInterpreter.Call(typed, "T", [true]), Is.EqualTo(new IrVariant(IrVariantTag.F64, 6.0)));
  }

  [Test]
  public void ALocalAssignedAnotherKindAfterTheCapture_StaysAVariant() {
    var lambda = Lambda([], new IrReturn(R(V)));
    var body = new IrBlock([
      new IrDeclare(V, Double(1)),
      new IrDeclare(F, lambda),
      new IrIf(R(B), new IrBlock([new IrAssign(V, Text("a"))]), null),
      new IrReturn(Call(F))
    ]);
    var typed = Typed(Module(new IrFunction("T", true, IrType.Variant, [B], [V, F], body)));
    Assert.That(TypeOf(typed, "v"), Is.EqualTo(IrType.Variant));
  }

  [Test]
  public void ALocalANestedClosureWritesWithAnotherKind_StaysAVariant_AsDoesTheOuterClosuresLocalItWrites() {
    var inner = Lambda([], new IrAssign(V, Text("a")), new IrAssign(W, Text("b")), new IrReturn(R(W)));
    var outer = Lambda([W, G],
      new IrDeclare(W, Double(3)),
      new IrDeclare(G, inner),
      new IrIf(R(B), new IrBlock([new IrExprStmt(Call(G))]), null),
      new IrReturn(Plus(R(W), R(V))));
    var body = new IrBlock([
      new IrDeclare(V, Double(1)),
      new IrDeclare(F, outer),
      new IrReturn(Plus(Call(F), R(V)))
    ]);
    var module = Module(new IrFunction("T", true, IrType.Variant, [B], [V, F], body));
    var typed = Typed(module);
    Assert.That(TypeOf(typed, "v"), Is.EqualTo(IrType.Variant));
    Assert.That(Lambdas(typed)[0].Locals.Single(local => local.Name == "w").Type, Is.EqualTo(IrType.Variant));
  }

  [Test]
  public void ALambdasOwnLocal_IsTyped_AndItsReturnsAreItsOwn() {
    var lambda = Lambda([W],
      new IrDeclare(W, Double(3)),
      new IrWhile(R(B), new IrBlock([new IrAssign(W, Times(R(W), Double(2))), new IrBreak()])),
      new IrReturn(Times(R(W), R(V))));
    var body = new IrBlock([
      new IrDeclare(V, Double(2)),
      new IrDeclare(F, null),
      new IrTry(new IrBlock([
        new IrWhile(new IrConst(IrType.Bool, 1), new IrBlock([
          new IrAssign(F, lambda),
          new IrBreak()
        ]))
      ]), [], new IrBlock([])),
      new IrReturn(Call(F))
    ]);
    var module = Module(new IrFunction("T", true, IrType.Variant, [B], [V, F], body));
    var typed = Typed(module);
    Assert.That(Lambdas(typed)[0].Locals.Single(local => local.Name == "w").Type, Is.EqualTo(IrType.F64));
    Assert.That(T(typed).ReturnType, Is.EqualTo(IrType.Variant), "the closure's return is not the function's");
  }

  [Test]
  public void ATagTestOfALocalAClosureWrites_DoesNotNarrowIt() {
    IrExpr Tagged(IrVariantTag tag) => new IrBinary(IrBinaryOp.Equal, new IrVariantTagOf(R(V)), new IrConst(IrType.I32, (long)tag));
    var lambda = Lambda([], new IrAssign(V, Text("a")), new IrReturn(R(V)));
    var body = new IrBlock([
      new IrDeclare(V, Double(1)),
      new IrDeclare(F, lambda),
      new IrIf(R(B), new IrBlock([new IrExprStmt(Call(F))]), null),
      new IrIf(Tagged(IrVariantTag.Bool), new IrBlock([new IrReturn(R(V))]), null),
      new IrIf(Tagged(IrVariantTag.F64), new IrBlock([new IrReturn(Times(R(V), Double(2)))]), new IrBlock([new IrReturn(R(V))]))
    ]);
    var typed = Typed(Module(new IrFunction("T", true, IrType.Variant, [B], [V, F], body)));
    Assert.That(TypeOf(typed, "v"), Is.EqualTo(IrType.Variant));
    var test = (IrIf)T(typed).Body.Statements[^1];
    Assert.That(IrTree.Nodes(test.Then).OfType<IrCall>().Select(call => call.Function), Has.Member("PlyVarArith"), "the closure may change it after the test");
  }

  [Test]
  public void AClosureThatKeepsGrowingWhatItAssigns_LeavesItsCapturesAsTheyAre_OutOfRounds() {
    var lambda = Lambda([], new IrAssign(V, Plus(R(V), Double(1))), new IrReturn(R(V)));
    var body = new IrBlock([
      new IrDeclare(V, Double(1)),
      new IrDeclare(F, lambda),
      new IrReturn(Call(F))
    ]);
    var typed = Typed(Module(new IrFunction("T", true, IrType.Variant, [B], [V, F], body)), new DeDynamicizeOptions { MostRounds = 0 });
    Assert.That(TypeOf(typed, "v"), Is.EqualTo(IrType.Variant));
  }

  [Test]
  public void ACallInAClosure_GoesToItsClone_AndAUnionItPassesIsMadeThere() {
    var p = new IrCall("P", IrType.Variant, [new IrConditional(R(B), Double(1), Text("a"))]);
    var lambda = Lambda([], new IrReturn(Plus(p, p)));
    var body = new IrBlock([
      new IrDeclare(F, lambda),
      new IrReturn(Call(F))
    ]);
    var typed = Typed(Module(new IrFunction("T", true, IrType.Variant, [B], [F], body)), new DeDynamicizeOptions { Unions = true });
    var call = IrTree.Nodes(Lambdas(typed)[0].Body).OfType<IrCall>().First(candidate => candidate.Function.StartsWith('P') && candidate.Function != "PlyVarArith");
    Assert.That(typed.Functions.Single(function => function.Name == call.Function).Parameters.Single().Type.IsUnion, Is.True, "the closure calls the clone");
    Assert.That(Lambdas(typed)[0].Locals.Select(local => local.Name), Is.SupersetOf(new[] { "union1", "union2" }), "the temporaries are the closure's, each of a name of its own");
  }

}
