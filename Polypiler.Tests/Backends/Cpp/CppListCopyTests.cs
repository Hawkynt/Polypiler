using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.IR;
using Polypiler.Core.IR.Interpreter;
using Polypiler.Core.Optimize;
using Polypiler.Core.Optimize.Target;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>
/// Slices that take a whole list (#4401). Every module is run by the interpreter before and after. The C++ is compiled and run
/// in <c>tests/features/lang/cpp/be-cpp-element-copies.feature</c>.
/// </summary>
[TestFixture]
public sealed class CppListCopyTests {

  private static readonly IrType _bytes = IrType.Array(IrType.U8);
  private static readonly IrType _list = IrType.List(IrType.U8);
  private static readonly IrLocal _n = L("n", IrType.I32);
  private static readonly IrLocal _a = L("a", _list);
  private static readonly IrLocal _c = L("c", _list);
  private static readonly IrLocal _l = L("l", _list);
  private static readonly IrLocal _s = L("s", IrType.I32);
  private static readonly IrLocal _e = L("e", IrType.I32);
  private static readonly IrLocal _count = L("m", IrType.I32);
  private static readonly IrLocal _r = L("r", _list);
  private static readonly IrLocal _i = L("i", IrType.I32);
  private static readonly IrLocal _j = L("j", IrType.I32);

  private static IrCollection Op(IrCollectionOp op, IrType type, params IrExpr[] arguments) => new(op, type, arguments);

  private static IrExpr Count(IrLocal list) => Op(IrCollectionOp.ListCount, IrType.I32, R(list));

  private static IrStmt Add(IrLocal list, IrExpr value) => new IrExprStmt(Op(IrCollectionOp.ListAdd, IrType.Void, R(list), value));

  private static IrExpr Listed(params long[] values) => Op(IrCollectionOp.ListFromArray, _list, new IrIntrinsic(IrIntrinsicOp.ArrayOf, _bytes, [.. values.Select(value => C(IrType.U8, value))]));

  private static IrExpr Min(IrExpr left, IrExpr right) => new IrIntrinsic(IrIntrinsicOp.Min, IrType.I32, [left, right]);

  /// <summary>The position a frontend clamps: one below 0 is counted from the end.</summary>
  private static IrExpr Clamped(IrExpr position) {
    IrExpr Wide(IrExpr value) => new IrConvert(IrType.I64, value, IrConversion.Wrap);
    var fromEnd = new IrIntrinsic(IrIntrinsicOp.Max, IrType.I64, [Bin(IrBinaryOp.Add, Wide(R(_count)), Wide(position)), C(IrType.I64, 0)]);
    return new IrConditional(Bin(IrBinaryOp.Less, position, I(0)), new IrConvert(IrType.I32, fromEnd, IrConversion.Wrap), Min(position, R(_count)));
  }

  /// <summary>The function a frontend writes for a slice, with other parts where they are given.</summary>
  private static IrFunction Slice(IrExpr? first = null, IrExpr? last = null, bool isPublic = false, long step = 1, IrExpr? made = null, IrLocal? result = null, IrStmt? inLoop = null, IrStmt? before = null, IrLocal? source = null) => Function("slice", isPublic, _list, [_l, _s, _e], [
    .. before is null ? System.Array.Empty<IrStmt>() : [before],
    new IrDeclare(_count, Count(_l)),
    new IrDeclare(_r, made ?? Op(IrCollectionOp.ListNew, _list)),
    new IrDeclare(_i, first ?? Clamped(R(_s))),
    new IrDeclare(_j, last ?? Clamped(R(_e))),
    new IrWhile(Bin(IrBinaryOp.Less, R(_i), R(_j)), new([
      .. inLoop is null ? System.Array.Empty<IrStmt>() : [inLoop],
      Add(_r, Op(IrCollectionOp.ListGet, IrType.U8, R(source ?? _l), R(_i))),
      new IrAssign(_i, Bin(IrBinaryOp.Add, R(_i), I(step)))
    ])),
    new IrReturn(R(result ?? _r))
  ]);

  private static IrCall Sliced(IrExpr list, IrExpr start, IrExpr end) => new("slice", _list, [list, start, end]);

  /// <summary>A function that makes the copy, changes it and then the list, and gives back the one or the other.</summary>
  private static IrModule Module(IrExpr copy, IrFunction? slice = null, IrLocal? result = null, IrExpr? list = null) => new("M", [
    Function("f", _list, [_n], new IrDeclare(_a, list ?? Listed(1, 2, 200)), new IrDeclare(_c, copy), Add(_c, new IrConvert(IrType.U8, R(_n))), Add(_a, C(IrType.U8, 9)), new IrReturn(R(result ?? _c))),
    slice ?? Slice()
  ]);

  private static string Ran(IrModule module, long n) {
    var ran = IrInterpreter.Run(module, "f", [IrValue.Of(IrType.I32, n)]);
    return ran.Trap is { } trap ? $"{trap}" : $"{ran.Value}";
  }

  /// <summary>The module afterwards, which is well typed, gives what it gave and is not changed again.</summary>
  private static IrModule After(IrModule module) {
    var copied = CppListCopies.Run(module);
    Assert.That(IrVerifier.Verify(module).Concat(IrVerifier.Verify(copied)), Is.Empty);
    foreach (var n in new long[] { 0, 1, 255 })
      Assert.That(Ran(copied, n), Is.EqualTo(Ran(module, n)), $"f({n})");
    Assert.That(CppListCopies.Run(copied), Is.SameAs(copied), "a second run finds nothing");
    return copied;
  }

  /// <summary>Whether the slice of a module is a copy: then its function is gone.</summary>
  private static bool IsCopy(IrModule module) {
    var after = After(module);
    var isCopy = after.Functions.All(function => function.Name != "slice");
    Assert.That(ReferenceEquals(after, module), Is.Not.EqualTo(isCopy));
    return isCopy;
  }

  [TestCase(0L, int.MaxValue, true)]
  [TestCase(1L, int.MaxValue, false)]
  [TestCase(-1L, int.MaxValue, false)]
  [TestCase(int.MinValue, int.MaxValue, false)]
  [TestCase(0L, int.MaxValue - 1L, false)]
  [TestCase(0L, -1L, false)]
  [TestCase(0L, 3L, false)]
  [TestCase(0L, 0L, false)]
  [TestCase(int.MaxValue, int.MaxValue, false)]
  public void ASliceOfEveryElement_IsACopy(long start, long end, bool isCopy) => Assert.That(IsCopy(Module(Sliced(R(_a), I(start), I(end)))), Is.EqualTo(isCopy));

  [Test]
  public void TheCopyAndTheList_DoNotSeeEachOther() => Assert.Multiple(() => {
    Assert.That(IsCopy(Module(Sliced(R(_a), I(0), I(int.MaxValue)))), Is.True, "the copy");
    Assert.That(IsCopy(Module(Sliced(R(_a), I(0), I(int.MaxValue)), result: _a)), Is.True, "the list");
    Assert.That(IsCopy(Module(Sliced(R(_a), I(0), I(int.MaxValue)), list: Listed())), Is.True, "without elements");
    Assert.That(IsCopy(Module(Sliced(R(_a), I(0), I(int.MaxValue)), list: Listed(4))), Is.True, "of one element");
    Assert.That(IsCopy(Module(Sliced(R(_a), I(0), I(int.MaxValue)), list: new IrNull(_list))), Is.True, "null traps as before");
  });

  [Test]
  public void ASliceOfASlice_IsACopyOfACopy() {
    Assert.That(IsCopy(Module(Sliced(Sliced(R(_a), I(0), I(int.MaxValue)), I(0), I(int.MaxValue)))), Is.True);
    var after = After(Module(Sliced(Sliced(R(_a), I(1), I(int.MaxValue)), I(0), I(int.MaxValue))));
    Assert.That(IrTree.Nodes(after.Functions[0].Body).OfType<IrCall>().Count(), Is.EqualTo(1), "the inner one leaves an element out");
  }

  [Test]
  public void APositionAVariableGives_LeavesTheCall() => Assert.Multiple(() => {
    Assert.That(IsCopy(Module(Sliced(R(_a), R(_n), I(int.MaxValue)))), Is.False);
    Assert.That(IsCopy(Module(Sliced(R(_a), I(0), R(_n)))), Is.False);
  });

  [Test]
  public void PositionsTheOptimizerWroteAnew_AreRead() {
    bool Whole(IrExpr first, IrExpr last) => IsCopy(Module(Sliced(R(_a), I(0), I(int.MaxValue)), Slice(first, last)));
    Assert.Multiple(() => {
      Assert.That(Whole(Min(I(0), R(_count)), Min(I(int.MaxValue), R(_count))), Is.True, "constants");
      Assert.That(Whole(Min(R(_count), R(_s)), Min(R(_count), R(_e))), Is.True, "the length first");
      Assert.That(Whole(I(0), R(_count)), Is.True, "nothing to clamp");
      Assert.That(Whole(I(0), Count(_l)), Is.True, "the length itself");
      Assert.That(Whole(R(_s), Min(R(_count), Min(R(_e), I(int.MaxValue)))), Is.True, "no smaller than the largest");
      Assert.That(Whole(Min(R(_s), Bin(IrBinaryOp.Subtract, R(_count), I(1))), R(_count)), Is.False, "one before the end");
      Assert.That(Whole(I(0), Bin(IrBinaryOp.Subtract, R(_count), I(1))), Is.False, "without the last element");
      Assert.That(Whole(I(0), new IrConditional(Bin(IrBinaryOp.Less, Bin(IrBinaryOp.Subtract, R(_count), I(2)), I(0)), I(0), R(_count))), Is.False, "a choice by what is not known");
    });
  }

  [Test]
  public void ALoopToTheLengthItself_CopiesEverything() {
    var slice = Function("slice", false, _list, [_l, _s, _e], new IrDeclare(_r, Op(IrCollectionOp.ListNew, _list)), new IrDeclare(_i, I(0)),
      new IrFor(Bin(IrBinaryOp.Less, R(_i), Count(_l)), new([Add(_r, Op(IrCollectionOp.ListGet, IrType.U8, R(_l), R(_i)))]), new([new IrAssign(_i, Bin(IrBinaryOp.Add, R(_i), I(1)))])), new IrReturn(R(_r)));
    Assert.That(IsCopy(Module(Sliced(R(_a), R(_n), R(_n)), slice)), Is.True, "whatever the arguments are");
  }

  [Test]
  public void AnotherFunction_StaysACall() {
    bool Copies(IrFunction slice) => IsCopy(Module(Sliced(R(_a), I(0), I(int.MaxValue)), slice));
    Assert.Multiple(() => {
      Assert.That(Copies(Slice(isPublic: true)), Is.False, "a public one");
      Assert.That(Copies(Slice(step: 2)), Is.False, "every other element");
      Assert.That(Copies(Slice(made: Listed(7))), Is.False, "a list that holds something");
      Assert.That(Copies(Slice(result: _l)), Is.False, "the list itself");
      Assert.That(Copies(Slice(inLoop: Add(_r, C(IrType.U8, 5)))), Is.False, "more than the elements");
      Assert.That(Copies(Slice(before: Add(_l, C(IrType.U8, 5)))), Is.False, "a list that is changed first");
      Assert.That(Copies(Slice(before: new IrDeclare(_c, R(_l)), source: _c)), Is.False, "another variable");
      Assert.That(Copies(Slice(before: new IrDeclare(L("d", IrType.I32), Bin(IrBinaryOp.Divide, I(1), Count(_l))))), Is.False, "a division, which may trap");
      Assert.That(Copies(Slice(Clamped(R(_e)), Clamped(R(_s)))), Is.False, "the positions exchanged");
    });
  }

  [Test]
  public void ASliceStillTaken_KeepsItsFunction() {
    var part = Sliced(R(_a), I(1), I(2));
    var after = After(new IrModule("M", [Function("f", _list, [_n], new IrDeclare(_a, Listed(1, 2, 3)), new IrDeclare(_c, Sliced(R(_a), I(0), I(int.MaxValue))), new IrReturn(part)), Slice()]));
    Assert.That(IrTree.Nodes(after.Functions[0].Body).OfType<IrCall>().Single().Arguments[1], Is.EqualTo(I(1)));
  }

  [Test]
  public void AModuleWithoutSlices_IsLeftAlone() {
    var module = new IrModule("M", [Function("f", _list, [_n], new IrReturn(Listed(1)))]);
    Assert.That(CppListCopies.Run(module), Is.SameAs(module));
  }

  [Test]
  public void AJoinAndAConvertedCopy_ReadTheListItself() {
    var whole = new IrCollection(IrCollectionOp.ListFromArray, _list, [new IrCollection(IrCollectionOp.ListCopyToArray, _bytes, [R(_a)])]);
    Assert.That(CppElementCopies.Origin(new IrCollection(IrCollectionOp.ListCopyToArray, _bytes, [whole])), Is.EqualTo(R(_a)));
  }

  [Test]
  public void TheOption_KeepsTheCalls() {
    var module = Module(Sliced(R(_a), I(0), I(int.MaxValue)));
    bool Copies(TargetPassOptions passes) => CppEmitter.Legalize(module, () => throw new AssertionException("no library function is needed"), passes: passes).Functions.All(function => function.Name != "slice");
    Assert.Multiple(() => {
      Assert.That(Copies(TargetPassOptions.Default), Is.True);
      Assert.That(Copies(TargetPassOptions.Default with { Disabled = new System.Collections.Generic.HashSet<string> { "O0010" } }), Is.False);
      Assert.That(Copies(TargetPassOptions.Default with { Level = OptimizationLevel.None }), Is.False);
    });
  }

}
