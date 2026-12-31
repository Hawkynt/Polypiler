using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Core.IR.Interpreter;
using Polypiler.Core.Optimize;
using Polypiler.Core.Optimize.Target;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>
/// The clamps of a slice that do nothing and are left out (#4469). Every module is run by the interpreter before and after.
/// The C++ is compiled and run in <c>tests/features/lang/cpp/be-cpp-whole-numbers.feature</c>.
/// </summary>
[TestFixture]
public sealed class CppIdleClampTests {

  private static readonly IrType _bytes = IrType.Array(IrType.U8);
  private static readonly IrLocal _n = L("n", IrType.I32);
  private static readonly IrLocal _a = L("a", _bytes);
  private static readonly IrLocal _b = L("b", _bytes);

  private static IrIntrinsic Min(IrExpr left, IrExpr right) => new(IrIntrinsicOp.Min, left.Type, [left, right]);

  private static IrIntrinsic Max(IrExpr left, IrExpr right) => new(IrIntrinsicOp.Max, left.Type, [left, right]);

  private static IrBinary Less(IrExpr left, IrExpr right) => Bin(IrBinaryOp.Less, left, right);

  private static IrBinary Minus(IrExpr left, IrExpr right) => Bin(IrBinaryOp.Subtract, left, right);

  private static IrExpr Length(IrLocal array) => new IrArrayLength(R(array));

  /// <summary><c>p &lt; 0 ? max(length + p, 0) : min(p, length)</c>, as a slice clamps a position.</summary>
  private static IrConditional Position(IrExpr position) => new(Less(position, I(0)), Max(Bin(IrBinaryOp.Add, Length(_a), position), I(0)), Min(position, Length(_a)));

  /// <summary>A module that gives <paramref name="value"/> for an <c>n</c>, an array <c>a</c> of 5 bytes and an array <c>b</c> of 3.</summary>
  private static IrModule Module(IrExpr value)
    => new("M", [Function("f", IrType.I32, [_n], new IrDeclare(_a, new IrNewArray(_bytes, I(5))), new IrDeclare(_b, new IrNewArray(_bytes, I(3))), new IrReturn(value))]);

  private static string Ran(IrModule module, int argument) {
    var ran = IrInterpreter.Run(module, "f", [IrValue.Of(IrType.I32, argument)]);
    return $"{ran.Outcome} {ran.Value} {ran.Trap}";
  }

  private static void Becomes(IrExpr value, IrExpr expected) {
    var module = Module(value);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var changed = CppClamps.Run(module, CppFillCounts.None);
    Assert.That(IrVerifier.Verify(changed), Is.Empty);
    Assert.That(IrPrinter.Print(changed), Is.EqualTo(IrPrinter.Print(Module(expected))));
    foreach (var argument in new[] { int.MinValue, -6, -1, 0, 1, 4, 5, 6, int.MaxValue })
      Assert.That(Ran(changed, argument), Is.EqualTo(Ran(module, argument)), $"f({argument})");
  }

  private static void Stays(IrExpr value) => Becomes(value, value);

  /// <summary>The length of a view of <c>a</c>.</summary>
  private static IrExpr Viewed(IrExpr start, IrExpr count) => new IrIntrinsic(IrIntrinsicOp.ViewLength, IrType.I32, [new IrIntrinsic(IrIntrinsicOp.ViewOf, IrType.ReadOnlySpan(IrType.U8), [R(_a), start, count])]);

  [Test]
  public void TheLargerOfANumberAndZero_IsTheNumberWhereItIsNotNegative() => Assert.Multiple(() => {
    Becomes(Max(Length(_a), I(0)), Length(_a));
    Becomes(Max(I(0), Length(_a)), Length(_a));
    Becomes(Max(Min(I(4), Length(_a)), I(0)), Min(I(4), Length(_a)));
    Becomes(Max(Max(R(_n), I(1)), I(0)), Max(R(_n), I(1)));
    Becomes(Max(Max(I(1), R(_n)), I(0)), Max(I(1), R(_n)));
    Becomes(Max(Position(R(_n)), I(0)), Position(R(_n)));
    Becomes(Max(I(1), I(0)), I(1));
    Becomes(new IrConvert(IrType.I32, Max(I64(1), I64(0))), new IrConvert(IrType.I32, I64(1)));
  });

  [Test]
  public void ANumberThatMayBeNegative_KeepsItsClamp() => Assert.Multiple(() => {
    Stays(Max(R(_n), I(0)));
    Stays(Max(I(0), R(_n)));
    Stays(Max(I(-1), I(0)));
    Stays(Max(Min(R(_n), Length(_a)), I(0)));
    Stays(Max(Min(Length(_a), R(_n)), I(0)));
    Stays(Min(I(0), R(_n)));
    Stays(Min(R(_n), I(0)));
    Stays(Max(Length(_a), I(1)));
    // The test is of another number.
    Stays(Max(new IrConditional(Less(Bin(IrBinaryOp.Add, R(_n), I(1)), I(0)), I(3), Min(R(_n), Length(_a))), I(0)));
    Stays(Max(new IrConditional(Less(R(_n), I(1)), I(3), Min(R(_n), Length(_a))), I(0)));
    Stays(Max(new IrConditional(Less(R(_n), I(0)), R(_n), Min(R(_n), Length(_a))), I(0)));
  });

  [Test]
  public void WhatIsBehindAClampedPosition_IsNotNegative() => Assert.Multiple(() => {
    Becomes(Max(Minus(Length(_a), Min(I(4), Length(_a))), I(0)), Minus(Length(_a), Min(I(4), Length(_a))));
    Becomes(Max(Minus(Length(_a), Min(Length(_a), I(4))), I(0)), Minus(Length(_a), Min(Length(_a), I(4))));
    // Of another length, and from one that may be below zero.
    Stays(Max(Minus(Length(_b), Min(I(4), Length(_a))), I(0)));
    Stays(Max(Minus(Length(_a), Min(R(_n), Length(_a))), I(0)));
    Stays(Max(Minus(R(_n), Min(I(4), R(_n))), I(0)));
    Becomes(Max(Minus(Min(I(4), Length(_a)), I(0)), I(0)), Min(I(4), Length(_a)));
  });

  [Test]
  public void TheStartOfAView_IsZero() => Assert.Multiple(() => {
    Becomes(Viewed(Min(I(0), Length(_a)), Max(Minus(Min(I(4), Length(_a)), Min(I(0), Length(_a))), I(0))), Viewed(I(0), Min(I(4), Length(_a))));
    Becomes(Viewed(Min(Length(_a), I(0)), I(2)), Viewed(I(0), I(2)));
    Becomes(Viewed(Min(I(0), Min(I(4), Length(_a))), I(2)), Viewed(I(0), I(2)));
    Becomes(Min(I(0), I(4)), I(0));
    // The length of another array may trap by itself, and so may one outside of the view.
    Stays(Viewed(Min(I(0), Length(_b)), I(2)));
    Stays(Min(I(0), Length(_a)));
  });

  [Test]
  public void ABoundThatWrites_LeavesTheLengthItReads() {
    var next = L("next", IrType.I32);
    var value = Viewed(Min(I(0), Length(_a)), new IrBind(next, I(2)));
    var module = Module(value);
    module = module with { Functions = [module.Functions[0] with { Locals = [.. module.Functions[0].Locals, next] }] };
    Assert.That(IrPrinter.Print(CppClamps.Run(module, CppFillCounts.None)), Is.EqualTo(IrPrinter.Print(module)));
  }

  [Test]
  public void AModuleWithoutAClamp_StaysAsItIs() {
    var module = Module(Min(R(_n), Length(_a)));
    Assert.That(CppClamps.Run(module, CppFillCounts.None), Is.SameAs(module));
    var kept = Module(Max(R(_n), I(0)));
    Assert.That(CppClamps.Run(kept, CppFillCounts.None).Functions[0].Name, Is.EqualTo("f"));
  }

  [Test]
  public void ThePass_IsO0001AndCanBeSwitchedOff() {
    var module = Module(Max(Length(_a), I(0)));
    bool Clamps(TargetPassOptions passes) => IrTree.Nodes(CppEmitter.Legalize(module, () => throw new AssertionException("no library is needed"), passes: passes).Functions[0].Body).Any(node => node is IrIntrinsic { Op: IrIntrinsicOp.Max });
    Assert.Multiple(() => {
      Assert.That(CppEmitter.Clamps.Id, Is.EqualTo("O0001"));
      Assert.That(Clamps(TargetPassOptions.Default), Is.False);
      Assert.That(Clamps(TargetPassOptions.Default with { Disabled = new HashSet<string> { "O0001" } }), Is.True);
    });
  }

  /// <summary>Lists, whose length is an operation of its own, and a count, which only the counts of the module say is never negative.</summary>
  [Test]
  public void TheLengthOfAList_IsTheSameWhereverItStands() {
    var list = L("l", IrType.List(IrType.U8));
    IrExpr Count() => new IrCollection(IrCollectionOp.ListCount, IrType.I32, [R(list)]);
    IrModule Of(IrExpr value) => new("M", [Function("f", IrType.I32, [_n], new IrDeclare(list, new IrCollection(IrCollectionOp.ListNew, list.Type, [])), new IrReturn(value))]);
    var changed = CppClamps.Run(Of(Max(Minus(Count(), Min(I(4), Count())), I(0))), CppFillCounts.None);
    Assert.That(IrPrinter.Print(changed), Is.EqualTo(IrPrinter.Print(Of(Minus(Count(), Min(I(4), Count()))))));
    Assert.That(Ran(changed, 1), Is.EqualTo("Returned 0 "));
  }

  /// <summary>A length that is another operation, of another list, or of the same one.</summary>
  [Test]
  public void TwoLengths_AreTheSameOfTheSameList() {
    var (first, second) = (L("l", IrType.List(IrType.U8)), L("m", IrType.List(IrType.U8)));
    IrExpr Count(IrLocal list) => new IrCollection(IrCollectionOp.ListCount, IrType.I32, [R(list)]);
    IrExpr Text(string text) => new IrIntrinsic(IrIntrinsicOp.StrLength, IrType.I32, [new IrStrConst(text)]);
    Assert.Multiple(() => {
      Assert.That(IsClamped(Count(first), Count(first)), Is.False);
      Assert.That(IsClamped(Count(first), Count(second)), Is.True);
      Assert.That(IsClamped(Text("ab"), Text("ab")), Is.False);
      Assert.That(IsClamped(Text("ab"), Text("abc")), Is.True);
      Assert.That(IsClamped(Text("ab"), Count(first)), Is.True);
      Assert.That(IsClamped(Count(first), Text("ab")), Is.True);
      Assert.That(IsClamped(Min(I(4), Length(_a)), Max(I(4), Length(_a))), Is.True);
    });

    // Whether what is left of one behind a position clamped to the other keeps its clamp.
    bool IsClamped(IrExpr whole, IrExpr bound) {
      var value = Max(Minus(whole, Min(bound, I(2))), I(0));
      return IrTree.Nodes(CppClamps.Run(Module(value), CppFillCounts.None).Functions[0].Body).Any(node => node is IrIntrinsic { Op: IrIntrinsicOp.Max, Arguments: [_, IrConst { Value: 0 }] });
    }
  }

  /// <summary>A field that counts what a block holds is never negative; any other may be.</summary>
  [TestCase("this._n = 0;", false)]
  [TestCase("this._n = -1;", true)]
  public void ACount_NeedsNoClamp(string write, bool isClamped) {
    var imported = JavaScriptFrontend.Import("m.js", $$"""
      class A {
        constructor() { this._n = 0; }
        /** @param {uint8[]} data */ add(data) { const take = Math.min(8 - this._n, data.length); this._n += take; }
        reset() { {{write}} }
      }
      /** @param {int32} n */ export function f(n) { const a = new A(); a.add(new Uint8Array(n)); return n; }
      """).Module!;
    var (counted, counts) = CppFillCounts.Run(imported);
    Assert.That(counts.IsEmpty, Is.EqualTo(isClamped));
    var type = counted.Types.OfType<IrClassType>().Single();
    var field = type.Fields.Single(candidate => candidate.Name == "_n");
    var self = L("self", counted.Functions.First(function => function.Name == "A.add").Parameters[0].Type);
    IrExpr load = isClamped ? new IrConvert(IrType.I32, new IrFieldLoad(R(self), field), IrConversion.Trap) : new IrFieldLoad(R(self), field);
    var module = counted with { Functions = [.. counted.Functions, Function("held", IrType.I32, [self], new IrReturn(Max(load, I(0))))] };
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    Assert.That(IrTree.Nodes(CppClamps.Run(module, counts).Functions[^1].Body).Any(node => node is IrIntrinsic { Op: IrIntrinsicOp.Max }), Is.EqualTo(isClamped));
  }

}
