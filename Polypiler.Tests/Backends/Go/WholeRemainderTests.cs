using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Cli;
using Polypiler.Core.Backends.Go;
using Polypiler.Core.Backends.Go.Passes;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize.Target;
using Polypiler.Prototype.Testing;
using static Polypiler.Tests.Backends.Go.GoIr;

namespace Polypiler.Tests.Backends.Go;

/// <summary>
/// A remainder of whole numbers compared with one is computed by integers, also where the divisor may be 0 (#4035). The
/// packages are built and run in <c>tests/features/lang/go/be-go-integral-floats.feature</c>.
/// </summary>
[TestFixture]
public sealed class WholeRemainderTests {

  private static readonly IrLocal _a = L("a", IrType.I32);

  private static readonly IrLocal _b = L("b", IrType.I32);

  private static readonly IrLocal _u = L("u", IrType.U32);

  private static readonly IrLocal _w = L("w", IrType.I64);

  private static readonly IrLocal _x = L("x", IrType.F64);

  private static readonly IrLocal _bytes = L("bytes", IrType.Array(IrType.U8));

  private static readonly IrModuleConst _size = new("SIZE", IrType.I32, [16]);

  private static IrExpr F(IrExpr value) => new IrConvert(IrType.F64, value);

  private static IrBinary Rem(IrExpr left, IrExpr right) => Bin(IrBinaryOp.Remainder, left, right);

  private static IrBinary Same(IrExpr left, double right) => Bin(IrBinaryOp.Equal, left, F64(right));

  private static IrBinary Other(IrExpr left, double right) => Bin(IrBinaryOp.NotEqual, left, F64(right));

  private static IrModule Module(params IrStmt[] body) => new("M", [Function("f", IrType.Bool, [_a, _b, _u, _w, _x, _bytes], body)]) { Constants = [_size] };

  private static IrModule Whole(IrModule module) {
    Assert.That(IrVerifier.Verify(module), Is.Empty, "before");
    var whole = GoWholeRemainders.Run(module);
    Assert.That(IrVerifier.Verify(whole), Is.Empty, "after");
    return whole;
  }

  private static IrExpr Value(IrExpr value) => ((IrReturn)Whole(Module(new IrReturn(value))).Functions[0].Body.Statements.Single()).Value!;

  private static bool IsFloat(IrModule module) => module.Functions.SelectMany(function => IrTree.Nodes(function.Body)).Any(node => node is IrBinary { Op: IrBinaryOp.Remainder, Type.Kind: IrTypeKind.F64 });

  private static readonly int[] _numbers = [int.MinValue, int.MinValue + 1, -17, -16, -1, 0, 1, 15, 16, 17, int.MaxValue];

  private static readonly TestCaseData[] _comparisons = [
    new TestCaseData(Other(Rem(F(R(_a)), F(R(_b))), 0)).SetArgDisplayNames("a % b != 0"),
    new TestCaseData(Same(Rem(F(R(_a)), F(R(_b))), 0)).SetArgDisplayNames("a % b == 0"),
    new TestCaseData(Same(Rem(F(R(_a)), F(R(_b))), -0.0)).SetArgDisplayNames("a % b == -0"),
    new TestCaseData(Same(Rem(F(R(_a)), F(R(_b))), -1)).SetArgDisplayNames("a % b == -1"),
    new TestCaseData(Other(Rem(F(R(_a)), F(R(_b))), int.MaxValue)).SetArgDisplayNames("a % b != the largest"),
    new TestCaseData(Same(Rem(F(R(_u)), F(R(_b))), 0)).SetArgDisplayNames("u % b == 0"),
    new TestCaseData(Same(Rem(F(R(_a)), F(R(_u))), 0)).SetArgDisplayNames("a % u == 0"),
    new TestCaseData(Other(Rem(Bin(IrBinaryOp.Subtract, F(R(_a)), F(R(_u))), F(R(_b))), 0)).SetArgDisplayNames("(a - u) % b != 0"),
    new TestCaseData(Same(Rem(Bin(IrBinaryOp.Add, F(R(_a)), F64(1)), F(R(_b))), 0)).SetArgDisplayNames("(a + 1) % b == 0"),
    new TestCaseData(Same(Rem(F64(16), F(R(_b))), 0)).SetArgDisplayNames("16 % b == 0")
  ];

  /// <summary>The integers answer as the numbers do, for every pair of the ends of their types, 0 and what is around 16.</summary>
  [TestCaseSource(nameof(_comparisons))]
  public void AComparedRemainder_IsOneOfIntegers(IrExpr comparison) {
    var module = Module(new IrReturn(comparison));
    var whole = Whole(module);
    Assert.That(IsFloat(whole), Is.False);
    foreach (var a in _numbers)
      foreach (var b in _numbers) {
        object[] arguments = [a, b, unchecked((uint)a), 0L, 0.0, Array.Empty<byte>()];
        Assert.That(IrInterpreter.Call(whole, "f", arguments), Is.EqualTo(IrInterpreter.Call(module, "f", arguments)), $"{a}, {b}");
      }
  }

  private static readonly TestCaseData[] _others = [
    new TestCaseData(Same(Rem(F(R(_a)), R(_x)), 0)).SetArgDisplayNames("divisor of f64"),
    new TestCaseData(Same(Rem(R(_x), F(R(_b))), 0)).SetArgDisplayNames("dividend of f64"),
    new TestCaseData(Same(Rem(F(R(_w)), F(R(_b))), 0)).SetArgDisplayNames("dividend of 64 bits"),
    new TestCaseData(Same(Rem(F(R(_a)), F(R(_w))), 0)).SetArgDisplayNames("divisor of 64 bits"),
    new TestCaseData(Same(Rem(F(R(_a)), F(R(_b))), 0.5)).SetArgDisplayNames("compared with a fraction"),
    new TestCaseData(Other(Rem(F(R(_a)), F(R(_b))), double.NaN)).SetArgDisplayNames("compared with NaN"),
    new TestCaseData(Same(Rem(F(R(_a)), F(R(_b))), 2147483648)).SetArgDisplayNames("compared beyond 32 bits"),
    new TestCaseData(Same(Rem(Bin(IrBinaryOp.Add, F(R(_a)), F64(1.5)), F(R(_b))), 0)).SetArgDisplayNames("fraction in the dividend"),
    new TestCaseData(Same(Rem(Bin(IrBinaryOp.Multiply, F(R(_a)), F(R(_a))), F(R(_b))), 0)).SetArgDisplayNames("product"),
    new TestCaseData(Same(Rem(F(R(_a)), F(Bin(IrBinaryOp.Add, R(_b), I(1)))), 0)).SetArgDisplayNames("divisor computed"),
    new TestCaseData(Bin(IrBinaryOp.Less, Rem(F(R(_a)), F(R(_b))), F64(1))).SetArgDisplayNames("order"),
    new TestCaseData(Bin(IrBinaryOp.Equal, Rem(F(R(_a)), F(R(_b))), R(_x))).SetArgDisplayNames("compared with a variable")
  ];

  [TestCaseSource(nameof(_others))]
  public void AnyOtherRemainder_Stays(IrExpr comparison) {
    var module = Module(new IrReturn(comparison));
    Assert.That(Whole(module), Is.SameAs(module));
  }

  /// <summary>A constant that is not 0 is not tested, keeps its name and may stand behind a dividend that may trap.</summary>
  [Test]
  public void AConstantOfTheModule_IsNotTested() => Assert.Multiple(() => {
    var wide = new IrConvert(IrType.I64, new IrConstRef(_size));
    Assert.That(Value(Same(Rem(F(R(_a)), F(new IrConstRef(_size))), 0)), Is.EqualTo(Bin(IrBinaryOp.Equal, Rem(new IrConvert(IrType.I64, R(_a)), wide), C(IrType.I64, 0))));
    Assert.That(Value(Other(Rem(F(_length), F(new IrConstRef(_size))), 0)), Is.EqualTo(Bin(IrBinaryOp.NotEqual, Rem(_length, new IrConstRef(_size)), I(0))));
    var zero = new IrModuleConst("ZERO", IrType.I32, [0]);
    var module = Module(new IrReturn(Same(Rem(F(R(_a)), F(new IrConstRef(zero))), 0))) with { Constants = [zero] };
    Assert.That(Whole(module), Is.SameAs(module), "a constant 0");
  });

  /// <summary>What no comparison asks for goes by the number, so that O0030 sees it is not 0.</summary>
  [Test]
  public void ARemainderByAConstant_IsNumbered() => Assert.Multiple(() => {
    var remainder = Rem(R(_x), F(new IrConstRef(_size)));
    var module = Module(new IrReturn(Bin(IrBinaryOp.Less, remainder, F64(1))));
    Assert.That(((IrReturn)GoWholeRemainders.Numbered(module).Functions[0].Body.Statements[0]).Value, Is.EqualTo(Bin(IrBinaryOp.Less, Rem(R(_x), F64(16)), F64(1))));
    foreach (var other in new IrExpr[] { Rem(R(_x), F(R(_a))), Bin(IrBinaryOp.Divide, R(_x), F(new IrConstRef(_size))), Rem(R(_x), F64(16)) }) {
      var kept = Module(new IrReturn(Bin(IrBinaryOp.Less, other, F64(1))));
      Assert.That(GoWholeRemainders.Numbered(kept), Is.SameAs(kept));
    }
  });

  private static readonly IrExpr _length = new IrArrayLength(R(_bytes));

  /// <summary>The length of an array traps for <c>null</c>, in front of the divisor as before; it is not negative, so 32 bits are enough.</summary>
  [Test]
  public void ADividendThatMayTrap_IsComputedFirst() {
    var comparison = Other(Rem(F(_length), F(R(_b))), 0);
    var length = L("length", IrType.I32);
    var expected = Or(Bin(IrBinaryOp.Equal, R(_b), I(0)), Bin(IrBinaryOp.NotEqual, Rem(R(length), R(_b)), I(0)));
    var end = new IrReturn(C(IrType.Bool, 0));
    var done = L("done", IrType.Bool);
    Assert.Multiple(() => {
      var tested = Whole(Module(new IrIf(comparison, Block(new IrReturn(C(IrType.Bool, 1))), null), end)).Functions[0];
      Assert.That(tested.Body.Statements[0], Is.EqualTo(new IrDeclare(length, _length)));
      Assert.That(((IrIf)tested.Body.Statements[1]).Condition, Is.EqualTo(expected));
      Assert.That(tested.Locals, Is.EqualTo(new[] { length }));
      Assert.That(((IrReturn)Whole(Module(new IrReturn(comparison))).Functions[0].Body.Statements[1]).Value, Is.EqualTo(expected));
      Assert.That(((IrDeclare)Whole(Module(new IrDeclare(done, comparison), new IrReturn(R(done)))).Functions[0].Body.Statements[1]).Initializer, Is.EqualTo(expected));
      Assert.That(((IrAssign)Whole(Module(new IrDeclare(done, null), new IrBlock([new IrAssign(done, comparison)]), new IrReturn(R(done)))).Functions[0].Body.Statements.OfType<IrBlock>().Single().Statements[1]).Value, Is.EqualTo(expected));
    });
  }

  /// <summary>A divisor of fewer bits is one of 32; one that may be above the largest <c>i32</c> takes 64.</summary>
  [Test]
  public void TheTypeOfTheDivisor_GivesThatOfTheRemainder() {
    IrType TypeBy(IrType type) {
      var divisor = L("d", type);
      var module = new IrModule("M", [Function("f", IrType.Bool, [divisor, _bytes], new IrReturn(Other(Rem(F(_length), F(R(divisor))), 0)))]);
      return Whole(module).Functions[0].Locals.Single().Type;
    }

    Assert.That(new[] { IrType.U8, IrType.I16, IrType.U16, IrType.I32, IrType.U32 }.Select(TypeBy), Is.EqualTo(new[] { IrType.I32, IrType.I32, IrType.I32, IrType.I32, IrType.I64 }));
  }

  private static IrBinary Or(IrExpr left, IrExpr right) => Bin(IrBinaryOp.LogicalOr, left, right);

  [Test]
  public void ADividendThatMayTrap_ElsewhereStays() {
    var comparison = Other(Rem(F(_length), F(R(_b))), 0);
    foreach (IrStmt statement in new IrStmt[] {
      new IrWhile(comparison, Block(new IrBreak())), new IrIf(Or(R(L("t", IrType.Bool)), comparison), Block(), null)
    }) {
      var module = new IrModule("M", [Function("f", IrType.Void, [_b, _bytes, L("t", IrType.Bool)], statement)]);
      Assert.That(Whole(module), Is.SameAs(module), statement.GetType().Name);
    }
  }

  /// <summary>The names of the function and of its closures are taken; a second variable has a number.</summary>
  [Test]
  public void TheVariable_HasANameOfItsOwn() {
    var length = L("length", IrType.I32);
    var inner = IrLambda.Of([L("length$2", IrType.I32)], IrType.I32, [], Block(new IrReturn(I(1))));
    var comparison = Other(Rem(F(_length), F(R(length))), 0);
    var product = Same(Rem(F(Bin(IrBinaryOp.Divide, R(_a), R(_b))), F(R(_b))), 0);
    var made = Whole(new IrModule("M", [Function("f", IrType.Bool, [_a, _b, _bytes],
      new IrDeclare(length, new IrInvoke(IrType.I32, inner, [I(1)])), new IrIf(comparison, Block(new IrReturn(product)), null), new IrReturn(comparison))])).Functions[0].Locals;
    Assert.That(made.Select(local => (local.Name, local.Type)), Is.EqualTo(new[] {
      ("length", IrType.I32), ("length$3", IrType.I32), ("dividend", IrType.I64), ("length$4", IrType.I32)
    }));
  }

  private const string Source = """
    const SIZE = 16;
    class Cipher {
      constructor(size) { this.size = size; this.buffer = []; }
      feed(n) { for (let i = 0; i < n; i++) this.buffer.push(i); }
      isWhole() { if (this.buffer.length % this.size !== 0) return false; return true; }
      isBlock() { return this.buffer.length % SIZE === 0; }
    }
    export function f(n) { const c = new Cipher(n & 15); c.feed(48); return (c.isWhole() ? 1 : 0) + (c.isBlock() ? 2 : 0); }
    """;

  private static string Written(TargetPassOptions passes) {
    var module = GoEmitter.Legalize(JavaScriptFrontend.Import("Cipher.mjs", Source).Module!, () => PrecomputedImplementations.Module, GoProfile.Default, FloatMode.Accurate, null, passes);
    return string.Join("\n", GoEmitter.Emit(module, GoProfile.Default, FloatMode.Accurate, null, passes).Files.Select(file => file.Content));
  }

  [Test]
  public void ALengthAndTheSizeOfABlock_AreIntegers_UnlessO0030IsOff() => Assert.Multiple(() => {
    Assert.That(Written(TargetPassOptions.Default), Does.Match(@"ize\) == 0 \|\| (length%|plyRemInt32\(length, )").And.Contain("%sIZE == 0").And.Not.Contain("math.Mod"));
    Assert.That(Written(TargetPassOptions.None), Does.Contain("math.Mod"));
    Assert.That(Written(new TargetPassOptions { Disabled = new HashSet<string> { "O0030" } }), Does.Contain("math.Mod"));
  });

}
