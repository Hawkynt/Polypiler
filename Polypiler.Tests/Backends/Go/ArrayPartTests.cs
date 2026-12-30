using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Go;
using Polypiler.Core.Backends.Go.Passes;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize;
using Polypiler.Core.Optimize.Target;
using static Polypiler.Tests.Backends.Go.GoIr;

namespace Polypiler.Tests.Backends.Go;

/// <summary>
/// A part of an array whose positions lie in it is a slice expression of Go (#4066). The packages are built and run in
/// <c>tests/features/lang/go/be-go-float-counters.feature</c>; here the interpreter says where the positions are.
/// </summary>
[TestFixture]
public sealed class ArrayPartTests {

  private static readonly IrType _bytes = IrType.Array(IrType.U8), _view = IrType.Span(IrType.U8);

  private static readonly IrLocal _a = L("a", _bytes), _b = L("b", _bytes), _v = L("v", _view), _i = L("i", IrType.I32), _k = L("k", IrType.I32), _x = L("x", IrType.F64);

  private static readonly IrLocal[] _all = [_a, _b, _i, _k, _x];

  private static readonly IrExpr _length = new IrArrayLength(R(_a));

  private static IrIntrinsic Op(IrIntrinsicOp op, IrType type, params IrExpr[] arguments) => new(op, type, arguments);

  private static IrIntrinsic Min(IrExpr left, IrExpr right) => Op(IrIntrinsicOp.Min, left.Type, left, right);

  private static IrIntrinsic Max(IrExpr left, IrExpr right) => Op(IrIntrinsicOp.Max, left.Type, left, right);

  private static IrBinary Plus(IrExpr left, IrExpr right) => Bin(IrBinaryOp.Add, left, right);

  private static IrBinary Minus(IrExpr left, IrExpr right) => Bin(IrBinaryOp.Subtract, left, right);

  private static IrConvert Float(IrExpr value) => new(IrType.F64, value);

  private static IrConvert Cut(IrExpr value) => new(IrType.I32, value, IrConversion.Saturate);

  /// <summary>A position as JavaScript counts it: from the end where it is negative, and never outside.</summary>
  private static IrConditional Clamped(IrExpr position) => position.Type.IsFloat
    ? new(Bin(IrBinaryOp.Less, position, F64(0)), Max(Plus(Float(_length), position), F64(0)), Min(position, Float(_length)))
    : new(Bin(IrBinaryOp.Less, position, I(0)), Max(Plus(_length, position), I(0)), Min(position, _length));

  private static IrExpr Part(IrExpr start, IrExpr? count = null) => Op(IrIntrinsicOp.ViewOf, _view, [R(_a), start, .. new[] { count }.OfType<IrExpr>()]);

  /// <summary>The part JavaScript's <c>slice(start, end)</c> takes.</summary>
  private static IrExpr Between(IrExpr start, IrExpr end) => Part(start, Max(Minus(end, start), I(0)));

  /// <summary>The expression that is returned for a part copied into an array.</summary>
  private static string Written(IrExpr part, string? profile = null, TargetPassOptions? passes = null, params IrLocal[] parameters) {
    var module = Returning(_bytes, parameters.Length > 0 ? parameters : _all, Op(IrIntrinsicOp.ViewToArray, _bytes, part));
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var text = GoEmitter.Emit(module, GoProfile.Parse(profile), FloatMode.Accurate, null, passes ?? TargetPassOptions.Default).Files.Single(file => file.Path == "m.go").Content;
    var start = text.IndexOf("append([]uint8{}, ", StringComparison.Ordinal) + "append([]uint8{}, ".Length;
    return text[start..text.IndexOf("...)", start, StringComparison.Ordinal)];
  }

  // ---- Texts ----------------------------------------------------------------------------------

  private static IEnumerable<TestCaseData> Inside() {
    TestCaseData Case(IrExpr part, string text) => new TestCaseData(part, text).SetArgDisplayNames(text);
    yield return Case(Between(Min(I(0), _length), Min(I(6), _length)), "a[:min(6, len(a))]");
    yield return Case(Part(Min(I(6), _length)), "a[min(6, len(a)):]");
    yield return Case(Between(Min(I(8), _length), Min(I(16), _length)), "a[min(8, len(a)):min(16, len(a))]");
    yield return Case(Between(Min(_length, I(8)), Min(_length, I(16))), "a[min(len(a), 8):min(len(a), 16)]");
    yield return Case(Part(Min(I(0), _length)), "a");
    yield return Case(Part(I(0), _length), "a");
    yield return Case(Between(Min(I(8), _length), _length), "a[min(8, len(a)):]");
    yield return Case(Between(Min(I(16), _length), Min(I(8), _length)), "a[min(16, len(a)):max(min(8, len(a)), min(16, len(a)))]");
    yield return Case(Part(Max(Plus(_length, I(-4)), I(0))), "a[max(len(a)-4, 0):]");
    yield return Case(Part(Max(Minus(_length, I(4)), I(0))), "a[max(len(a)-4, 0):]");
    yield return Case(Between(Max(Plus(_length, I(-4)), I(0)), Max(Plus(_length, I(-2)), I(0))), "a[max(len(a)-4, 0):max(len(a)-2, 0)]");
    yield return Case(Between(Max(Plus(_length, I(-2)), I(0)), Max(Plus(_length, I(-4)), I(0))), "a[max(len(a)-2, 0):max(max(len(a)-4, 0), max(len(a)-2, 0))]");
    yield return Case(Between(Min(I(0), _length), Clamped(R(_i))), "a[:t]");
    yield return Case(Between(Clamped(R(_k)), Clamped(R(_i))), "a[t:max(t2, t)]");
    yield return Case(Part(Cut(Clamped(Op(IrIntrinsicOp.Truncate, IrType.F64, R(_x))))), "a[plyFloatToInt32Sat(t):]");
    yield return Case(Part(Clamped(Bin(IrBinaryOp.And, R(_i), I(7)))), "a[min(i&7, int32(len(a))):]");
    yield return Case(Part(new IrConditional(Bin(IrBinaryOp.Less, R(_i), R(_k)), _length, I(0))), "a[t:]");
  }

  [TestCaseSource(nameof(Inside))]
  public void APartInTheArray_IsASliceExpression(IrExpr part, string text) => Assert.That(Written(GoSingle(part)), Is.EqualTo(text));

  /// <summary>A part as the emitter gets it, with the clamps whose answer is known left out.</summary>
  private static IrExpr GoSingle(IrExpr part) {
    var module = GoKnownBounds.Run(Returning(_view, _all, part));
    return ((IrReturn)module.Functions[0].Body.Statements[0]).Value!;
  }

  private static IEnumerable<TestCaseData> Outside() {
    TestCaseData Case(string name, IrExpr part, string text) => new TestCaseData(part, text).SetArgDisplayNames(name);
    var other = new IrArrayLength(R(_b));
    yield return Case("an open start", Part(R(_i)), "plySliceFromUint8(a, int(i))");
    yield return Case("an open count", Part(I(0), R(_i)), "plySliceUint8(a, 0, int(i))");
    yield return Case("a constant", Part(I(4)), "plySliceFromUint8(a, 4)");
    yield return Case("the length of another array", Part(other), "plySliceFromUint8(a, len(b))");
    yield return Case("clamped by another array", Part(Min(I(6), other)), "plySliceFromUint8(a, min(6, len(b)))");
    yield return Case("may be negative", Part(Min(R(_i), _length)), "plySliceFromUint8(a, int(min(i, int32(len(a)))))");
    yield return Case("may lie behind the end", Part(Max(R(_i), I(0))), "plySliceFromUint8(a, int(max(i, 0)))");
    yield return Case("a count from another start", Part(Min(I(4), _length), Max(Minus(_length, I(4)), I(0))), "plySliceUint8(a, min(4, len(a)), max(len(a)-4, 0))");
    yield return Case("an end that may be negative", Part(Min(I(4), _length), Max(Minus(Min(R(_i), _length), Min(I(4), _length)), I(0))), "plySliceUint8(a, min(4, len(a)), int(max(min(i, int32(len(a)))-min(int32(4), int32(len(a))), 0)))");
    yield return Case("an end in front of the start, not clamped", Part(Min(I(4), _length), Minus(Min(I(2), _length), Min(I(4), _length))), "plySliceUint8(a, min(4, len(a)), int(min(int32(2), int32(len(a)))-min(int32(4), int32(len(a)))))");
    yield return Case("the sum of an open number", Part(Max(Plus(_length, R(_i)), I(0))), "plySliceFromUint8(a, int(max(int32(len(a))+i, 0)))");
    yield return Case("a call", Part(Min(new IrCall("g", IrType.I32, []), _length)), "plySliceFromUint8(a, int(min(g(), int32(len(a)))))");
  }

  [TestCaseSource(nameof(Outside))]
  public void APartThatMayLeaveTheArray_IsChecked(IrExpr part, string text) {
    var caller = Function("f", _bytes, _all, new IrReturn(Op(IrIntrinsicOp.ViewToArray, _bytes, part)));
    var module = new IrModule("M", [caller, new IrFunction("g", false, IrType.I32, [], [], Block(new IrReturn(I(1))))]);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    Assert.That(GoEmitter.Emit(module, GoProfile.Default, FloatMode.Accurate, null, TargetPassOptions.Default).Files.Single(file => file.Path == "m.go").Content, Does.Contain("append([]uint8{}, " + text + "...)"));
  }

  [Test]
  public void ThePartOfAView_IsOneToo() => Assert.Multiple(() => {
    var length = Op(IrIntrinsicOp.ViewLength, IrType.I32, R(_v));
    IrExpr Of(IrExpr start) => Op(IrIntrinsicOp.Slice, _view, R(_v), start);
    Assert.That(Written(Of(Min(I(6), length)), null, null, _v), Is.EqualTo("v[min(6, len(v)):]"));
    Assert.That(Written(Of(I(6)), null, null, _v), Is.EqualTo("plySliceFromUint8(v, 6)"));
    // What set(source, offset) of JavaScript writes to.
    IrExpr Nested(IrExpr start) => Op(IrIntrinsicOp.Slice, _view, Op(IrIntrinsicOp.ViewOf, _view, R(_a)), start);
    Assert.That(Written(Nested(I(0))), Is.EqualTo("a"));
    Assert.That(Written(Nested(Min(I(6), _length))), Is.EqualTo("a[min(6, len(a)):]"));
    Assert.That(Written(Nested(Min(I(6), Op(IrIntrinsicOp.ViewLength, IrType.I32, Op(IrIntrinsicOp.ViewOf, _view, R(_a)))))), Is.EqualTo("a[min(6, len(a)):]"));
    Assert.That(Written(Nested(I(4))), Is.EqualTo("plySliceFromUint8(a, 4)"));
  });

  [Test]
  public void ThePartOfAField_OrOfAnArrayThatMayBeAbsent_IsOneToo() => Assert.Multiple(() => {
    var box = new IrClassType("Box");
    var held = new IrField("Held", _bytes, false);
    box.Define([held]);
    box.DefineMembers([], [], [], []);
    var global = new IrGlobal("store", _bytes, new IrNewArray(_bytes, I(8)));
    var (o, n) = (L("o", IrType.Object(box)), L("n", IrType.Optional(_bytes)));
    IrExpr Of(IrExpr whole) => Op(IrIntrinsicOp.ViewOf, _view, whole, Min(I(6), new IrArrayLength(whole)));
    string Text(IrModule module) => GoEmitter.Emit(module, GoProfile.Default, FloatMode.Accurate, null, TargetPassOptions.Default).Files.Single(file => file.Path == "m.go").Content;
    IrModule Copy(IrLocal local, IrExpr whole) => Returning(_bytes, [local], Op(IrIntrinsicOp.ViewToArray, _bytes, Of(whole)));
    Assert.That(Text(Copy(o, new IrFieldLoad(R(o), held)) with { Types = [box] }), Does.Contain("o.Held[min(6, len(o.Held)):]"));
    Assert.That(Text(Copy(_a, new IrGlobalRef(global)) with { Globals = [global] }), Does.Contain("store[min(6, len(store)):]"));
    Assert.That(Text(Copy(n, new IrUnwrap(R(n)))), Does.Match(@"\(?plyNotNil|\*?n\)?\[min\(6, len\(").And.Not.Contain("plySlice"));
    Assert.That(Text(Copy(_a, new IrCall("g", _bytes, [])) is var module ? module with { Functions = [.. module.Functions, new IrFunction("g", false, _bytes, [], [], Block(new IrReturn(new IrNewArray(_bytes, I(1)))))] } : module), Does.Contain("plySliceFromUint8("), "a call for the array");
  });

  /// <summary>Numbers of other types on the way to a position, and numbers that are not JavaScript's clamps.</summary>
  [Test]
  public void ANumberOfAnotherType_KeepsItsPlaceWhereItsValueFits() => Assert.Multiple(() => {
    var (l, u, w, s) = (L("l", IrType.I64), L("u", IrType.U32), L("w", IrType.U8), L("s", IrType.F32));
    int Parts(IrExpr start) => GoKnownBounds.Parts(Returning(_view, [.. _all, l, u, w, s], Part(start))).Count;
    IrConvert To(IrType type, IrExpr value) => new(type, value);
    Assert.That(Parts(Min(To(IrType.I32, R(w)), _length)), Is.EqualTo(1), "u8 fits");
    Assert.That(Parts(Min(To(IrType.I32, R(u)), _length)), Is.Zero, "u32 does not");
    Assert.That(Parts(To(IrType.I32, Min(To(IrType.I64, R(u)), To(IrType.I64, _length)))), Is.EqualTo(1), "the lower of 64 bits fits");
    Assert.That(Parts(To(IrType.I32, Min(R(l), To(IrType.I64, _length)))), Is.Zero, "may be negative");
    Assert.That(Parts(Cut(Min(Max(R(_x), F64(0)), Float(_length)))), Is.EqualTo(1), "f64");
    Assert.That(Parts(Cut(Min(Max(R(_x), F64(double.NaN)), Float(_length)))), Is.EqualTo(1), "NaN is 0");
    Assert.That(Parts(Cut(Min(Max(R(s), F32(0)), To(IrType.F32, _length)))), Is.Zero, "f32 rounds a length up");
    Assert.That(Parts(Cut(Min(Max(To(IrType.F64, R(s)), F64(0)), Float(_length)))), Is.EqualTo(1), "f32 is a f64");
    Assert.That(Parts(To(IrType.I32, Minus(To(IrType.U32, _length), Min(R(u), To(IrType.U32, _length))))), Is.Zero, "an unsigned difference");
    Assert.That(Parts(Min(Max(new IrUnary(IrUnaryOp.Negate, R(_i)), I(0)), _length)), Is.EqualTo(1), "a negation");
    Assert.That(Parts(Min(Max(Op(IrIntrinsicOp.ToInt32, IrType.I32, R(_x)), I(0)), _length)), Is.EqualTo(1), "a conversion of JavaScript");
  });

  [Test]
  public void WithoutThePass_ThePartIsChecked() => Assert.That(Written(Part(Min(I(6), _length)), null, TargetPassOptions.None), Is.EqualTo("plySliceFromUint8(a, min(6, len(a)))"));

  [Test]
  public void BeforeGo121_TheLowerIsAHelper() => Assert.Multiple(() => {
    Assert.That(Written(Part(Min(I(6), _length)), "go1.18"), Is.EqualTo("a[plyMinInt32(6, int32(len(a))):]"));
    Assert.That(Written(Between(Min(I(16), _length), Min(I(8), _length)), "go1.18"), Is.EqualTo("a[plyMinInt32(16, int32(len(a))):plyMaxInt32(plyMinInt32(8, int32(len(a))), plyMinInt32(16, int32(len(a))))]"));
  });

  /// <summary>What a loop knows of its counter counts where the counter is read.</summary>
  [Test]
  public void ACounterInALoop_IsNeverNegative() {
    var body = new IrAssign(_k, Op(IrIntrinsicOp.ViewLength, IrType.I32, Part(Clamped(R(_i)))));
    var module = GoKnownBounds.Run(new("M", [Function("f", IrType.I32, [_a, _k], new IrDeclare(_i, I(0)), new IrFor(Bin(IrBinaryOp.Less, R(_i), _length), Block(body), Block(new IrAssign(_i, Plus(R(_i), I(1))))), new IrReturn(R(_k)))]));
    var part = GoKnownBounds.Parts(module).Single();
    Assert.That(IrTree.Nodes(part.Key).OfType<IrConditional>(), Is.Empty);
    Assert.That(part.Value.Low, Is.InstanceOf<IrIntrinsic>().With.Property("Op").EqualTo(IrIntrinsicOp.Min));
  }

  /// <summary>Every kind of number a start may be made of is recognized again in the count.</summary>
  [Test]
  public void AStart_IsFoundAgainInTheCount() => Assert.Multiple(() => {
    var x = new IrConditional(Bin(IrBinaryOp.Less, new IrArrayLoad(R(_b), I(0)), new IrArrayLoad(new IrConstRef(new IrModuleConst("Table", _bytes, [9])), I(0))), new IrUnary(IrUnaryOp.Negate, R(_i)), Op(IrIntrinsicOp.ToInt32, IrType.I32, R(_x)));
    IrExpr Start(IrExpr number) => Min(Max(number, I(0)), _length);
    int Parts(IrExpr start, IrExpr again) => GoKnownBounds.Parts(Returning(_view, _all, Part(start, Max(Minus(_length, again), I(0))))).Count;
    Assert.That(Parts(Start(x), Start(IrTree.With(x, IrTree.Operands(x)))), Is.EqualTo(1));
    Assert.That(Parts(Start(R(_i)), Start(R(_k))), Is.Zero, "another variable");
    Assert.That(Parts(Start(new IrUnary(IrUnaryOp.Negate, R(_i))), Start(new IrUnary(IrUnaryOp.BitNot, R(_i)))), Is.Zero, "another operator");
    Assert.That(Parts(Start(Cut(R(_x))), Start(Op(IrIntrinsicOp.ToInt32, IrType.I32, R(_x)))), Is.Zero, "another conversion");
  });

  /// <summary>A length that is not of the part, or of an array that may be absent, is read as before.</summary>
  [Test]
  public void ALengthOutsideAPart_IsStillRead() {
    var module = Returning(IrType.I32, _all, Min(I(0), _length));
    Assert.That(GoKnownBounds.Run(module), Is.SameAs(module));
    Assert.That(() => GoKnownBounds.Parts(null!), Throws.ArgumentNullException);
  }

  /// <summary>A node that stands in two places is a part inside only where it is one in both.</summary>
  [Test]
  public void ANodeInTwoPlaces_HoldsWhereBothDo() {
    var part = Part(Min(R(_i), _length));
    IrStmt Read() => new IrAssign(_k, Op(IrIntrinsicOp.ViewLength, IrType.I32, part));
    int Parts(params IrStmt[] body) => GoKnownBounds.Parts(new("M", [Function("f", IrType.I32, _all, [.. body, new IrReturn(R(_k))])])).Count;
    var test = Bin(IrBinaryOp.GreaterOrEqual, R(_i), I(0));
    Assert.That(Parts(new IrIf(test, Block(Read()), null)), Is.EqualTo(1));
    Assert.That(Parts(new IrIf(test, Block(Read(), Read()), null)), Is.EqualTo(1));
    Assert.That(Parts(new IrIf(test, Block(Read()), Block(Read()))), Is.Zero);
  }

  // ---- Values ---------------------------------------------------------------------------------

  private static readonly int[] _integers = [int.MinValue, int.MinValue + 1, -5, -2, -1, 0, 1, 2, 3, 5, int.MaxValue - 1, int.MaxValue];

  private static readonly double[] _floats = [double.NegativeInfinity, -3e9, -2.5, -1, -0.5, -0.0, 0.5, 1, 2.5, 4, 3e9, double.PositiveInfinity, double.NaN];

  /// <summary>A number drawn from what positions are made of, the clamps of JavaScript and others beside them.</summary>
  private static IrExpr Drawn(Random random, bool isFloat, int depth) {
    IrExpr Next() => Drawn(random, isFloat, depth - 1);
    IrExpr One(long value) => isFloat ? F64(value) : I(value);
    IrExpr length = random.Next(8) == 0 ? new IrArrayLength(R(_b)) : _length;
    if (depth == 0 || random.Next(6) == 0)
      return random.Next(4) switch {
        0 => One(random.Next(-3, 5)),
        1 => isFloat ? R(_x) : R(random.Next(2) == 0 ? _i : _k),
        _ => isFloat ? Float(length) : length
      };

    switch (random.Next(9)) {
      case 0:
        return Plus(Next(), Next());
      case 1:
        return Minus(Next(), Next());
      case 2 or 3:
        return Min(Next(), Next());
      case 4:
        return Max(Next(), Next());
      case 5:
        var sign = Next();
        var test = Bin(random.Next(4) switch { 0 => IrBinaryOp.GreaterOrEqual, 1 => IrBinaryOp.LessOrEqual, _ => IrBinaryOp.Less }, sign, One(random.Next(8) == 0 ? 1 : 0));
        return random.Next(2) == 0 ? new IrConditional(test, Max(Plus(isFloat ? Float(_length) : _length, sign), One(0)), Min(sign, isFloat ? Float(_length) : _length)) : new IrConditional(test, Next(), Next());
      case 6:
        return isFloat ? Op(IrIntrinsicOp.Truncate, IrType.F64, Next()) : Cut(Drawn(random, true, depth - 1));
      case 7:
        return isFloat ? Float(Drawn(random, false, depth - 1)) : new IrConvert(IrType.I32, new IrConvert(IrType.I64, Next()));
      default:
        return Clamped(isFloat ? R(_x) : R(_i));
    }
  }

  private static IrExpr DrawnPart(Random random) {
    var start = random.Next(4) == 0 ? I(0) : Drawn(random, false, 3);
    return random.Next(5) switch {
      0 => Part(start),
      1 => Part(start, Drawn(random, false, 3)),
      2 => Part(start, Minus(Drawn(random, false, 3), start)),
      _ => Between(start, Drawn(random, false, 3))
    };
  }

  /// <summary>What a function gives, a number or the trap it ends with.</summary>
  private static object Ran(IrModule module, object[] arguments) {
    try {
      return Convert.ToInt64(IrInterpreter.Call(module, "f", arguments), CultureInfo.InvariantCulture);
    } catch (IrTrapException trap) {
      return trap.Trap;
    }
  }

  private static object Value(IrExpr number, object[] arguments) => Ran(Returning(IrType.I32, _all, number), arguments);

  /// <summary>
  /// Of every drawn part said to lie in its array the positions do, for every value tried, and they are those of the part.
  /// Leaving out clamps changes neither what is read nor whether the part traps.
  /// </summary>
  [Test]
  public void ADrawnPart_IsInsideWhereItIsSaidToBe([Range(1, 6)] int seed) {
    var random = new Random(seed);
    var inside = 0;
    for (var drawn = 0; drawn < 500; ++drawn) {
      var part = DrawnPart(random);
      var module = Returning(IrType.I32, _all, Op(IrIntrinsicOp.ViewLength, IrType.I32, part));
      var lowered = GoKnownBounds.Run(module);
      Assert.That(IrVerifier.Verify(lowered), Is.Empty);
      var written = IrTree.Nodes(lowered.Functions[0].Body).OfType<IrIntrinsic>().Last(node => node.Op == IrIntrinsicOp.ViewOf);
      var found = GoKnownBounds.Parts(lowered).GetValueOrDefault(written);
      inside += found is null ? 0 : 1;
      if (found is null && ReferenceEquals(lowered, module))
        continue;

      for (var tried = 0; tried < 14; ++tried) {
        var length = random.Next(5);
        object[] arguments = [new byte[length], new byte[random.Next(5)], _integers[random.Next(_integers.Length)], _integers[random.Next(_integers.Length)], _floats[random.Next(_floats.Length)]];
        var why = $"{IrText(part)} of {length}, {string.Join(", ", arguments.Skip(2))}";
        var before = Ran(module, arguments);
        Assert.That(Ran(lowered, arguments), Is.EqualTo(before), why);
        if (found is null)
          continue;

        var start = (long)Value(((IrIntrinsic)part).Arguments[1], arguments);
        var low = found.Low is null ? 0 : (long)Value(found.Low, arguments);
        var high = found.High is null ? length : (long)Value(found.High, arguments);
        if (found.MayCross)
          high = Math.Max(high, low);
        Assert.That(low, Is.EqualTo(start), why);
        Assert.That(high, Is.InRange(low, (long)length), why);
        Assert.That(before, Is.EqualTo(high - low), why);
      }
    }

    Assert.That(inside, Is.GreaterThan(60), "the drawn parts say something");
  }

  private static string IrText(IrExpr node) => IrTree.Operands(node) is { Count: > 0 } operands
    ? $"{(node is IrIntrinsic intrinsic ? intrinsic.Op : node is IrBinary binary ? binary.Op : node.GetType().Name)}({string.Join(", ", operands.Select(IrText))})"
    : node is IrLocalRef read ? read.Local.Name : node is IrConst constant ? constant.Value.ToString(CultureInfo.InvariantCulture) : node.GetType().Name;

}
