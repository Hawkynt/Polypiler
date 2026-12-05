using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Analysis.Dynamic;
using Polypiler.Core.Frontends.VisualBasic;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize.Specialize;

namespace Polypiler.Tests.Optimize;

/// <summary>
/// The globals of a module (#1977): a variant global is typed by the whole-module fixpoint where its
/// initial value and every value any function assigns it join to one exact type, and stays a variant
/// otherwise. Built by hand around the helpers of a Visual Basic module; every rewritten module
/// verifies and computes what the module it came from computes.
/// </summary>
[TestFixture]
public sealed class DeDynamicizeGlobalTests {

  private static readonly IrLocal B = new("b", IrType.Bool);

  private static IrExpr Double(double value) => new IrVariantOf(IrVariantTag.F64, new IrConst(IrType.F64, BitConverter.DoubleToInt64Bits(value)));

  private static IrExpr Text(string value) => new IrVariantOf(IrVariantTag.String, new IrStrConst(value));

  private static IrExpr Times(IrExpr left, IrExpr right) => new IrCall("PlyVarArith", IrType.Variant, [new IrConst(IrType.I16, 2), left, right]);

  private static IrGlobalRef R(IrGlobal global) => new(global);

  /// <summary>A module of the Visual Basic helpers with the globals and functions the test builds; <c>T(b)</c> is what it runs.</summary>
  private static IrModule Module(IReadOnlyList<IrGlobal> globals, params IrFunction[] functions) {
    var result = VisualBasicFrontend.Import("H.bas", "Public Function G(a, b)\nG = a * b + a\nEnd Function\n", new VisualBasicImportOptions { Inference = VisualBasicInference.Dynamic });
    var module = result.Module! with { Functions = [.. result.Module!.Functions, .. functions], Globals = [.. result.Module!.Globals, .. globals] };
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    return module;
  }

  private static IrModule Typed(IrModule module, IDynamicSemantics? semantics = null, DeDynamicizeOptions? options = null) {
    var typed = DeDynamicize.Run(module, semantics ?? VisualBasicFrontend.Semantics, options ?? DeDynamicizeOptions.Default);
    Assert.That(IrVerifier.Verify(typed), Is.Empty);
    foreach (var flag in new[] { true, false })
      Assert.That(IrInterpreter.Call(typed, "T", [flag]), Is.EqualTo(IrInterpreter.Call(module, "T", [flag])), $"T({flag})");
    return typed;
  }

  private static IrType TypeOf(IrModule module, string global) => module.Globals.Single(candidate => candidate.Name == global).Type;

  /// <summary>A sub that doubles the global, and <c>T</c>, which calls it when <c>b</c> holds and returns the global.</summary>
  private static IrFunction[] Doubling(IrGlobal global, params IrStmt[] before) => Doubling(global, [], before);

  private static IrFunction[] Doubling(IrGlobal global, IrLocal[] locals, params IrStmt[] before) => [
    new IrFunction("Twice", false, IrType.Void, [], [], new IrBlock([new IrGlobalAssign(global, Times(R(global), Double(2)))])),
    new IrFunction("T", true, IrType.Variant, [B], locals, new IrBlock([
      .. before,
      new IrIf(new IrLocalRef(B), new IrBlock([new IrExprStmt(new IrCall("Twice", IrType.Void, []))]), null),
      new IrReturn(Times(R(global), Double(3)))
    ]))
  ];

  [Test]
  public void AGlobalEveryFunctionAssignsOneKind_IsTyped() {
    var count = new IrGlobal("count", IrType.Variant, Double(1));
    var typed = Typed(Module([count], Doubling(count)));
    Assert.That(TypeOf(typed, "count"), Is.EqualTo(IrType.F64));
    Assert.That(IrTree.Nodes(typed.Functions.Single(function => function.Name == "T").Body).OfType<IrCall>().Select(call => call.Function), Has.Member("PlyCheckD"), "a read of it is typed");
  }

  [Test]
  public void AGlobalAssignedAnotherKind_StaysAVariant() {
    var count = new IrGlobal("count", IrType.Variant, Double(1));
    var typed = Typed(Module([count], [.. Doubling(count), new IrFunction("S", true, IrType.Void, [], [], new IrBlock([new IrGlobalAssign(count, Text("a"))]))]));
    Assert.That(TypeOf(typed, "count"), Is.EqualTo(IrType.Variant));
  }

  [Test]
  public void AGlobalWithoutAValueBeforeItsAssignments_StaysAVariant() {
    var count = new IrGlobal("count", IrType.Variant, null);
    var empty = new IrGlobal("empty", IrType.Variant, new IrVariantOf(IrVariantTag.Empty, null));
    var typed = Typed(Module([count, empty], Doubling(count, new IrGlobalAssign(count, Double(1)), new IrExprStmt(R(empty)))));
    Assert.That(TypeOf(typed, "count"), Is.EqualTo(IrType.Variant));
    Assert.That(TypeOf(typed, "empty"), Is.EqualTo(IrType.Variant), "never assigned, it holds nothing but its missing value");
  }

  [Test]
  public void AGlobalAssignedWhereTheWalkDoesNotFollow_StaysAVariant() {
    var count = new IrGlobal("count", IrType.Variant, Double(1));
    var list = new IrLocal("l", IrType.List(IrType.I32));
    var element = new IrLocal("e", IrType.I32);
    var typed = Typed(Module([count], Doubling(count, [list, element],
      new IrDeclare(list, new IrCollection(IrCollectionOp.ListOf, IrType.List(IrType.I32), [new IrConst(IrType.I32, 1)])),
      new IrForEachCollection(new IrLocalRef(list), EnumerationMode.Checked, element, null, new IrBlock([new IrGlobalAssign(count, Text("4"))])))));
    Assert.That(TypeOf(typed, "count"), Is.EqualTo(IrType.Variant));
  }

  [Test]
  public void AGlobalAnotherGlobalsInitializerNames_StaysAVariant() {
    var named = new IrGlobal("named", IrType.Variant, Double(1));
    var copy = new IrGlobal("copy", IrType.Variant, R(named));
    var t = new IrFunction("T", true, IrType.Variant, [B], [], new IrBlock([new IrReturn(Times(R(copy), R(named)))]));
    var typed = Typed(Module([named, copy], t));
    Assert.That(TypeOf(typed, "named"), Is.EqualTo(IrType.Variant));
    Assert.That(TypeOf(typed, "copy"), Is.EqualTo(IrType.Variant), "its initializer is no variant made of a value");
  }

  /// <summary>Visual Basic's table with one more function taken for a helper of the language.</summary>
  private sealed class OneMoreHelper(string helper) : IDynamicSemantics {

    private static readonly IDynamicSemantics _table = VisualBasicFrontend.Semantics;

    public string Language => _table.Language;

    public IJoinPolicy Joins => _table.Joins;

    public DynamicType Result(DynamicOperation operation, DynamicType left, DynamicType right) => _table.Result(operation, left, right);

    public DynamicTrap Trap(DynamicOperation operation, DynamicType left, DynamicType right) => _table.Trap(operation, left, right);

    public IrExpr? Expand(DynamicOperation operation, IrExpr left, DynamicType leftType, IrExpr? right, DynamicType rightType) => _table.Expand(operation, left, leftType, right, rightType);

    public DynamicCall? Classify(IrExpr expression) => _table.Classify(expression);

    public bool IsHelper(string function) => function == helper || _table.IsHelper(function);

    public string Name(DynamicExact element) => _table.Name(element);

  }

  [Test]
  public void AGlobalAHelperOfTheLanguageReadsOrAssigns_StaysAVariant() {
    var read = new IrGlobal("read", IrType.Variant, Double(1));
    var assigned = new IrGlobal("assigned", IrType.Variant, Double(1));
    var helper = new IrFunction("Helper", false, IrType.Void, [], [], new IrBlock([new IrGlobalAssign(assigned, R(read))]));
    var copy = new IrLocal("copy", IrType.Variant);
    var t = new IrFunction("T", true, IrType.Variant, [B], [copy], new IrBlock([
      new IrExprStmt(new IrCall("Helper", IrType.Void, [])),
      new IrDeclare(copy, R(read)),
      new IrReturn(Times(R(read), R(assigned)))
    ]));
    var typed = Typed(Module([read, assigned], helper, t), new OneMoreHelper("Helper"));
    Assert.That(TypeOf(typed, "read"), Is.EqualTo(IrType.Variant));
    Assert.That(TypeOf(typed, "assigned"), Is.EqualTo(IrType.Variant));
  }

  [Test]
  public void RoundsBeyondTheBudget_LeaveEveryGlobalAVariant() {
    var count = new IrGlobal("count", IrType.Variant, Double(1));
    var typed = Typed(Module([count], Doubling(count)), options: new DeDynamicizeOptions { MostRounds = 1 });
    Assert.That(TypeOf(typed, "count"), Is.EqualTo(IrType.Variant));
  }

  [Test]
  public void AGlobalAClosureAssigns_JoinsWhatTheClosureStores() {
    var count = new IrGlobal("count", IrType.Variant, Double(1));
    var f = new IrLocal("f", IrType.Function(IrType.Void));
    var t = new IrFunction("T", true, IrType.Variant, [B], [f], new IrBlock([
      new IrDeclare(f, IrLambda.Of([], IrType.Void, [], new IrBlock([new IrGlobalAssign(count, Times(R(count), Double(2)))]))),
      new IrIf(new IrLocalRef(B), new IrBlock([new IrExprStmt(new IrInvoke(IrType.Void, new IrLocalRef(f), []))]), null),
      new IrReturn(R(count))
    ]));
    var typed = Typed(Module([count], t));
    Assert.That(TypeOf(typed, "count"), Is.EqualTo(IrType.F64));
  }

}
