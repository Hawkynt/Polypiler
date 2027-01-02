using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Core.IR.Interpreter;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>
/// Loops that write one value to every element of the array made in front of them (#4847): the array alone where that is the zero it
/// holds, else one constructor with the value. A loop that may write less, more or something else stays.
/// </summary>
[TestFixture]
public sealed class CppFilledLoopTests {

  private static readonly IrType _words = IrType.Array(IrType.I32);
  private static readonly IrLocal _n = L("n", IrType.I32), _i = L("i", IrType.I32), _x = L("x", _words), _y = L("y", _words), _d = L("d", IrType.F64), _w = L("w", IrType.I64);

  private static IrConvert To(IrType type, IrExpr value, IrConversion contract = IrConversion.Trap) => type.IsFloat ? new(type, value) : new(type, value, contract);

  private static IrStmt Made(IrExpr length) => new IrDeclare(_x, new IrNewArray(_words, length));

  private static IrStmt Store(IrExpr value, IrExpr? index = null, IrLocal? array = null) => new IrStore(R(array ?? _x), index ?? R(_i), value);

  private static IrStmt Step(IrLocal counter, long by = 1) => new IrAssign(counter, Bin(IrBinaryOp.Add, R(counter), C(counter.Type, by)));

  private static IrStmt Loop(IrExpr end, IrStmt store, IrStmt? step = null, IrBinaryOp test = IrBinaryOp.Less, IrExpr? left = null)
    => new IrFor(Bin(test, left ?? R(_i), end), Block(store), Block(step ?? Step(_i)));

  private static IrStmt Zero(IrLocal counter) => new IrDeclare(counter, C(counter.Type, 0));

  /// <summary>A module whose function makes an array behind two that hold the numbers 1 and 2, runs statements and adds up what is there.</summary>
  private static IrModule Module(IrFunction[] others, params IrStmt[] body) => new("M", [Function("f", IrType.I32, [_n], [
    new IrDeclare(_y, new IrIntrinsic(IrIntrinsicOp.ArrayOf, _words, [I(1), I(2)])), new IrDeclare(_d, To(IrType.F64, R(_n))), new IrDeclare(_w, To(IrType.I64, R(_n))), .. body,
    new IrReturn(Bin(IrBinaryOp.Add, Bin(IrBinaryOp.Multiply, new IrArrayLength(R(_x)), I(100)), new IrConditional(Bin(IrBinaryOp.Greater, new IrArrayLength(R(_x)), I(0)), new IrArrayLoad(R(_x), Bin(IrBinaryOp.Subtract, new IrArrayLength(R(_x)), I(1))), I(5))))
  ]), .. others]);

  private static IrModule Module(params IrStmt[] body) => Module([], body);

  private static string Ran(IrModule module, long n) {
    var ran = IrInterpreter.Run(module, "f", [IrValue.Of(IrType.I32, n)]);
    return ran.Trap is { } trap ? $"{trap}" : $"{ran.Value}";
  }

  /// <summary>What is left: <c>loop</c>, <c>fill</c> for a fill behind the array, <c>zeros</c> for the array alone, <c>filled</c> for one made with the value.</summary>
  private static string Shape(IrModule module) {
    var after = CppFills.Run(module);
    Assert.That(IrVerifier.Verify(module).Concat(IrVerifier.Verify(after)), Is.Empty);
    // The interpreter has no room for the array of a number below zero that wrapped around.
    var wraps = IrTree.Nodes(module.Functions[0].Body).OfType<IrConvert>().Any(convert => convert.Type == IrType.U32 && convert.Contract == IrConversion.Wrap);
    foreach (var n in wraps ? new long[] { 0, 1, 2, 3 } : [-5, -1, 0, 1, 2, 3])
      Assert.That(Ran(after, n), Is.EqualTo(Ran(module, n)), $"f({n})");
    Assert.That(CppFills.Run(after), Is.SameAs(after), "a second run finds nothing");
    if (CppTables.Statements(after.Functions[0].Body).Any(statement => statement is IrFor or IrWhile)) {
      Assert.That(after, Is.SameAs(module));
      return "loop";
    }

    Assert.That(after.Functions[0].Locals, Has.No.Member(_i), "the counter goes with the loop");
    return IrTree.Nodes(after.Functions[0].Body).OfType<IrIntrinsic>().Any(node => node.Op == IrIntrinsicOp.ArrayFill) ? "fill" : CppFills.Written(after).Count == 1 ? "filled" : "zeros";
  }

  private static string Filled(IrExpr length, IrExpr end, long value = 0) => Shape(Module(Made(length), Zero(_i), Loop(end, Store(I(value)))));

  [TestCase(0L, "zeros")]
  [TestCase(-1L, "filled")]
  public void ALoopOverAllElements_IsTheValueOfTheArray(long value, string shape) => Assert.Multiple(() => {
    Assert.That(Filled(R(_n), R(_n), value), Is.EqualTo(shape), "the length it was made with");
    Assert.That(Filled(R(_n), new IrArrayLength(R(_x)), value), Is.EqualTo(shape), "its length");
    Assert.That(Filled(I(2000), I(2000), value), Is.EqualTo(shape), "a constant");
    Assert.That(Filled(Bin(IrBinaryOp.Add, R(_n), I(1)), Bin(IrBinaryOp.Add, R(_n), I(1)), value), Is.EqualTo(shape), "a sum");
    Assert.That(Shape(Module(Made(R(_n)), Zero(_i), Loop(R(_n), Store(Bin(IrBinaryOp.Or, R(_n), I(1)))))), Is.EqualTo("filled"), "a value of variables");
    Assert.That(Filled(new IrArrayLength(R(_y)), new IrArrayLength(R(_y)), value), Is.EqualTo(shape), "the length of another array");
    Assert.That(Shape(Module(Made(R(_n)), Block(Zero(_i), Loop(R(_n), Store(I(value)))))), Is.EqualTo(shape), "a block of its own");
    Assert.That(Shape(Module(Made(R(_n)), Zero(_i), new IrWhile(Bin(IrBinaryOp.Less, R(_i), R(_n)), Block(Store(I(value)), Step(_i))))), Is.EqualTo(shape), "a while");
    Assert.That(Shape(Module(Made(R(_n)), Zero(_i), Loop(To(IrType.F64, R(_n)), Store(I(value)), left: To(IrType.F64, R(_i))))), Is.EqualTo(shape), "compared as floats");
  });

  /// <summary>An array of up to 4096 bytes may stand in the frame: the loop is a fill there.</summary>
  [TestCase(1024, 7L, "fill")]
  [TestCase(1025, 7L, "filled")]
  [TestCase(1024, 0L, "zeros")]
  public void ASmallArray_IsLeftToTheFrame(int length, long value, string shape) => Assert.That(Filled(I(length), I(length), value), Is.EqualTo(shape));

  private static IEnumerable<TestCaseData> Lengths() {
    static TestCaseData Row(string name, IrExpr length, IrExpr end, bool isFilled) => new TestCaseData(length, end, isFilled ? "zeros" : "loop").SetArgDisplayNames(name);
    yield return Row("32 bits that trap", To(IrType.U32, R(_n)), R(_n), true);
    yield return Row("32 bits that wrap around", To(IrType.U32, R(_n), IrConversion.Wrap), R(_n), true);
    yield return Row("a tested float that saturates", To(IrType.U32, new IrCall("whole", IrType.F64, [R(_d)]), IrConversion.Saturate), R(_d), false);
    yield return Row("64 bits that trap", To(IrType.I32, R(_w)), R(_n), false);
    yield return Row("64 bits and the same variable", To(IrType.I32, R(_w)), To(IrType.F64, R(_w)), true);
    yield return Row("64 bits that wrap around", To(IrType.I32, R(_w), IrConversion.Wrap), To(IrType.F64, R(_w)), false);
    yield return Row("by a float", To(IrType.U32, To(IrType.F64, R(_n))), R(_n), true);
    yield return Row("a float that may have a fraction", To(IrType.U32, R(_d)), R(_d), false);
    yield return Row("a float that was tested", To(IrType.U32, new IrCall("whole", IrType.F64, [R(_d)])), R(_d), true);
    yield return Row("a float another function gave", To(IrType.U32, new IrCall("same", IrType.F64, [R(_d)])), R(_d), false);
    yield return Row("the low byte", To(IrType.I32, To(IrType.U8, R(_n), IrConversion.Wrap)), R(_n), false);
    yield return Row("the low byte twice", To(IrType.I32, To(IrType.U8, R(_n), IrConversion.Wrap)), To(IrType.I32, To(IrType.U8, R(_n), IrConversion.Wrap)), true);
  }

  /// <summary>The number of elements and the end of the loop are one number however each is converted, or the loop stays.</summary>
  [TestCaseSource(nameof(Lengths))]
  public void AConvertedLength_IsTheOneOfTheLoop(IrExpr length, IrExpr end, string shape) {
    var v = L("v", IrType.F64);
    var whole = Function("whole", IrType.F64, [v], new IrIf(Bin(IrBinaryOp.NotEqual, new IrIntrinsic(IrIntrinsicOp.Truncate, IrType.F64, [R(v)]), R(v)), Block(new IrThrow(new IrNew(IrType.Object(IrExceptionClass.InvalidOperationException), IrExceptionClass.Constructor(IrExceptionClass.InvalidOperationException, 0), []))), null), new IrReturn(R(v)));
    var same = Function("same", IrType.F64, [v], new IrReturn(R(v)));
    Assert.That(Shape(Module([whole, same], Made(length), Zero(_i), Loop(end, Store(I(0)), left: end.Type == IrType.I32 ? null : To(end.Type, R(_i))))), Is.EqualTo(shape));
  }

  /// <summary>The IR has no fill of truth values: only the value the array holds is left out.</summary>
  [TestCase(false, 0)]
  [TestCase(true, 1)]
  public void TruthValues_AreFilledByTheLoopUnlessFalse(bool value, int loops) {
    var x = L("t", IrType.Array(IrType.Bool));
    var module = new IrModule("M", [Function("f", IrType.Bool, [_n], new IrDeclare(x, new IrNewArray(x.Type, R(_n))), Zero(_i), Loop(R(_n), Store(B(value), array: x)), new IrReturn(new IrArrayLoad(R(x), I(0))))]);
    var after = CppFills.Run(module);
    Assert.That(IrVerifier.Verify(after), Is.Empty);
    Assert.That(CppTables.Statements(after.Functions[0].Body).Count(statement => statement is IrFor), Is.EqualTo(loops));
    Assert.That(Ran(after, 2), Is.EqualTo(Ran(module, 2)));
  }

  // --- lists, which JavaScript makes of a new array ---------------------------------------------------

  private static readonly IrLocal _r = L("r", IrType.List(IrType.I32)), _o = L("o", IrType.List(IrType.I32));

  private static IrCollection ListOf(IrExpr length) => new(IrCollectionOp.ListFromArray, _r.Type, [new IrNewArray(_words, length)]);

  private static IrCollection Count(IrLocal list) => new(IrCollectionOp.ListCount, IrType.I32, [R(list)]);

  private static IrStmt Set(IrExpr value) => new IrExprStmt(new IrCollection(IrCollectionOp.ListSet, IrType.Void, [R(_r), R(_i), value]));

  private static string ShapeOfList(params IrStmt[] body) {
    var module = new IrModule("M", [Function("f", IrType.I32, [_n], [
      new IrDeclare(_o, new IrCollection(IrCollectionOp.ListOf, _o.Type, [I(4), R(_n)])), .. body,
      new IrReturn(Bin(IrBinaryOp.Add, Bin(IrBinaryOp.Multiply, Count(_r), I(100)), new IrConditional(Bin(IrBinaryOp.Greater, Count(_r), I(0)), new IrCollection(IrCollectionOp.ListGet, IrType.I32, [R(_r), Bin(IrBinaryOp.Subtract, Count(_r), I(1))]), I(5))))
    ])]);
    var after = CppFills.Run(module);
    Assert.That(IrVerifier.Verify(module).Concat(IrVerifier.Verify(after)), Is.Empty);
    foreach (var n in new long[] { -1, 0, 1, 3 })
      Assert.That(Ran(after, n), Is.EqualTo(Ran(module, n)), $"f({n})");
    return CppTables.Statements(after.Functions[0].Body).Any(statement => statement is IrFor) ? "loop" : CppFills.Written(after).Count == 1 ? "filled" : "zeros";
  }

  [TestCase(0L, "zeros")]
  [TestCase(-1L, "filled")]
  public void ALoopOverAList_IsTheValueOfItsElements(long value, string shape) => Assert.Multiple(() => {
    Assert.That(ShapeOfList(new IrDeclare(_r, ListOf(R(_n))), Zero(_i), Loop(R(_n), Set(I(value)))), Is.EqualTo(shape), "the length it was made with");
    Assert.That(ShapeOfList(new IrDeclare(_r, ListOf(R(_n))), Zero(_i), Loop(Count(_r), Set(I(value)))), Is.EqualTo(shape), "its length");
    Assert.That(ShapeOfList(new IrDeclare(_r, ListOf(Count(_o))), Zero(_i), Loop(Count(_o), Set(I(value)))), Is.EqualTo(shape), "the length of another list");
    Assert.That(ShapeOfList(new IrDeclare(_r, ListOf(I(4))), Block(Zero(_i), Loop(I(4), Set(I(value))))), Is.EqualTo(shape), "a few elements");
    Assert.That(ShapeOfList(new IrDeclare(_r, R(_o)), new IrAssign(_r, ListOf(R(_n))), Zero(_i), Loop(R(_n), Set(I(value)))), Is.EqualTo(shape), "assigned");
  });

  [Test]
  public void AnotherLoopOverAList_Stays() => Assert.Multiple(() => {
    Assert.That(ShapeOfList(new IrDeclare(_r, ListOf(I(4))), Zero(_i), Loop(I(3), Set(I(7)))), Is.EqualTo("loop"), "one element less");
    Assert.That(ShapeOfList(new IrDeclare(_r, ListOf(I(2))), Zero(_i), Loop(Count(_o), Set(I(7)))), Is.EqualTo("loop"), "the length of another list");
    Assert.That(ShapeOfList(new IrDeclare(_r, R(_o)), Zero(_i), Loop(Count(_r), Set(I(7)))), Is.EqualTo("loop"), "no new list");
    Assert.That(ShapeOfList(new IrDeclare(_r, ListOf(I(2))), Zero(_i), Loop(I(2), new IrExprStmt(new IrCollection(IrCollectionOp.ListAdd, IrType.Void, [R(_r), I(7)])))), Is.EqualTo("loop"), "an append");
  });

  /// <summary>Two loops with counters of one name: the one that is left keeps its own.</summary>
  [Test]
  public void AnotherLoopWithACounterOfTheSameName_KeepsIt() {
    var module = Module(Made(I(3)), Block(Zero(_i), Loop(I(3), Store(I(0)))), Block(Zero(_i), Loop(I(3), Store(R(_i)))));
    var after = CppFills.Run(module);
    Assert.That(IrVerifier.Verify(after), Is.Empty);
    Assert.That(CppTables.Statements(after.Functions[0].Body).Count(statement => statement is IrFor), Is.EqualTo(1));
    Assert.That(Ran(after, 2), Is.EqualTo(Ran(module, 2)).And.EqualTo("302"));
  }

  [Test]
  public void AWideCounter_IsOneToo() {
    var i = L("j", IrType.I64);
    IrStmt Wide(IrLocal counter) => new IrFor(Bin(IrBinaryOp.Less, R(counter), R(_w)), Block(Store(I(0), To(IrType.I32, R(counter)))), Block(Step(counter)));
    Assert.That(Shape(Module(Made(To(IrType.I32, R(_w))), Zero(i), Wide(i))), Is.EqualTo("zeros"));
  }

  /// <summary>One of 8 bits starts again at zero before a long array is full.</summary>
  [Test]
  public void ANarrowCounter_IsNone() {
    var i = L("j", IrType.U8);
    var loop = new IrFor(Bin(IrBinaryOp.Less, To(IrType.I32, R(i)), I(3)), Block(Store(I(0), To(IrType.I32, R(i)))), Block(new IrAssign(i, To(IrType.U8, Bin(IrBinaryOp.Add, To(IrType.I32, R(i)), I(1)), IrConversion.Wrap))));
    Assert.That(Shape(Module(Made(I(3)), Zero(i), loop)), Is.EqualTo("loop"));
  }

  [Test]
  public void AnotherLoop_Stays() => Assert.Multiple(() => {
    var (made, zero) = (Made(I(3)), Zero(_i));
    string Of(IrStmt loop, params IrStmt[] behind) => Shape(Module([made, zero, loop, .. behind]));
    Assert.That(Of(Loop(I(2), Store(I(0)))), Is.EqualTo("loop"), "one element less");
    Assert.That(Of(Loop(I(4), Store(I(0)))), Is.EqualTo("loop"), "one element more, which traps");
    Assert.That(Of(Loop(R(_n), Store(I(0)))), Is.EqualTo("loop"), "another number");
    Assert.That(Of(Loop(I(2), Store(I(0)), test: IrBinaryOp.LessOrEqual)), Is.EqualTo("loop"), "another comparison");
    Assert.That(Of(Loop(I(3), Store(I(0)), Step(_i, 2))), Is.EqualTo("loop"), "every second element");
    Assert.That(Of(Loop(I(3), Store(I(0), I(1)))), Is.EqualTo("loop"), "one element again and again");
    Assert.That(Of(Loop(I(3), Store(I(0), To(IrType.I32, To(IrType.U8, R(_i), IrConversion.Wrap))))), Is.EqualTo("loop"), "the low byte of the counter");
    Assert.That(Of(Loop(I(2), Store(I(0), array: _y))), Is.EqualTo("loop"), "another array");
    Assert.That(Of(Loop(I(3), Store(R(_i)))), Is.EqualTo("loop"), "the counter as the value");
    Assert.That(Of(Loop(I(3), Store(new IrArrayLoad(R(_y), I(0))))), Is.EqualTo("loop"), "a value that is read");
    Assert.That(Of(Loop(I(3), Store(To(IrType.I32, R(_w))))), Is.EqualTo("loop"), "a value that may trap");
    Assert.That(Of(Loop(I(3), Store(I(0)), left: I(0))), Is.EqualTo("loop"), "a constant compared");
    Assert.That(Of(Loop(I(3), Store(I(0))), new IrExprStmt(R(_i))), Is.EqualTo("loop"), "a counter that is read behind it");
    Assert.That(Of(Loop(I(3), Store(I(0))), new IrAssign(_i, I(0))), Is.EqualTo("loop"), "a counter that is used again");
    Assert.That(Of(new IrFor(Bin(IrBinaryOp.Less, R(_i), I(3)), Block(Store(I(0)), new IrExprStmt(I(1))), Block(Step(_i)))), Is.EqualTo("loop"), "another statement in it");
    Assert.That(Shape(Module(made, new IrDeclare(_i, I(1)), Loop(I(3), Store(I(0))))), Is.EqualTo("loop"), "from 1 on");
    Assert.That(Shape(Module(made, new IrAssign(_n, I(1)), zero, Loop(I(3), Store(I(0))))), Is.EqualTo("loop"), "a statement in between");
    Assert.That(Shape(Module(new IrDeclare(_x, R(_y)), zero, Loop(I(2), Store(I(0))))), Is.EqualTo("loop"), "no new array");
    Assert.That(Shape(Module(zero, new IrDeclare(_x, new IrNewArray(_words, I(3))), Loop(I(3), Store(I(0))))), Is.EqualTo("loop"), "a counter in front of the array");
  });

  /// <summary>An array whose length is read from what it replaces: the end of the loop is another number behind it.</summary>
  [Test]
  public void ALengthTheNewArrayReplaces_IsNotTheEnd() {
    var first = new IrArrayLoad(R(_x), I(0));
    Assert.That(Shape(Module(new IrDeclare(_x, new IrIntrinsic(IrIntrinsicOp.ArrayOf, _words, [I(3)])), new IrAssign(_x, new IrNewArray(_words, first)), Zero(_i), Loop(first, Store(I(7))))), Is.EqualTo("loop"));
    Assert.That(Shape(Module(new IrDeclare(_x, R(_y)), new IrAssign(_x, new IrNewArray(_words, Bin(IrBinaryOp.Add, new IrArrayLength(R(_x)), I(1)))), Zero(_i), Loop(Bin(IrBinaryOp.Add, new IrArrayLength(R(_x)), I(1)), Store(I(7))))), Is.EqualTo("loop"));
  }

  private static string Source(IrModule module) => CppEmitter.Emit(Legalize(module, CppProfile.Cpp20), CppProfile.Cpp20).Single(file => file.Path.EndsWith(".cpp", StringComparison.Ordinal)).Content;

  private static IrModule JavaScript(string source) {
    var result = JavaScriptFrontend.Import("loops.js", source);
    Assert.That(result.Diagnostics, Is.Empty, () => string.Join("\n", result.Diagnostics));
    return result.Module!;
  }

  /// <summary>The value a function is given: zero in every call, in one of two, or written before the loop.</summary>
  [TestCase("", "make(n & 7, 0)[0] + make(4, 0)[n & 3]", " r(static_cast<std::int32_t>(length));")]
  [TestCase("", "make(n & 7, 0)[0] + make(4, 3)[n & 3]", " r(static_cast<std::int32_t>(length), v);")]
  [TestCase("v = v + 1; ", "make(n & 7, 0)[0] + make(4, 0)[n & 3]", " r(static_cast<std::int32_t>(length), v")]
  public void AParameterThatIsAlwaysZero_IsTheZeroOfTheArray(string before, string calls, string made) {
    var text = Source(JavaScript($$"""function make(length, v) { {{before}}const r = new Array(length); for (let i = 0; i < length; i++) r[i] = v; return r; } export function f(n) { return {{calls}}; }"""));
    Assert.That(text, Does.Contain(made).And.Not.Contain("for ("));
  }

  /// <summary>Code outside of the module gives the parameter what it likes, whatever the calls in it do.</summary>
  [Test]
  public void AParameterOfAPublicFunction_MayBeAnything()
    => Assert.That(Source(JavaScript("export function last(length, v) { const r = new Array(length | 0); for (let i = 0; i < (length | 0); i++) r[i] = v | 0; return r[(length | 0) - 1] | 0; } export function f(n) { return last(n & 7, 0); }")), Does.Contain("r = ply_filled_array<std::int32_t>(length, v);"));

  /// <summary>Every place a new array is given to, by the source a program has.</summary>
  private const string Loops = """
    using System;
    public sealed class Ring { private int[] _slots; private readonly byte[] _seen; private readonly int _size; public Ring(int n) { _size = n + 4; _slots = new int[_size]; for (var i = 0; i < _size; ++i) _slots[i] = -1; _seen = new byte[8]; for (var i = 0; i < _seen.Length; i++) _seen[i] = 3; } public int Next(int n) { var s = _slots[n] * 10 + _seen[n]; _slots = new int[_slots.Length + 1]; for (var i = 0; i < _slots.Length; ++i) _slots[i] = n; return s * 100 + _slots[n] + _slots.Length; } }
    public static class Loops {
      public static int Declared(int n) { var a = new int[n + 2]; for (var i = 0; i < n + 2; ++i) a[i] = -1; a[n] = 4; var s = 0; foreach (var x in a) s = s * 3 + x; return s; }
      public static int Zeros(int n) { var a = new int[n + 2]; for (var i = 0; i < a.Length; ++i) a[i] = 0; a[n] = 4; var s = 0; foreach (var x in a) s = s * 3 + x; return s; }
      public static int Small(int n) { var a = new int[4]; for (var i = 0; i < 4; ++i) a[i] = n + 7 - n; a[n] = n; var b = new long[4]; for (long i = 0; i < 4; ++i) b[i] = 2; return a[0] * 100 + a[3] * 10 + (int)b[n]; }
      public static int Fields(int n) => new Ring(n).Next(n);
      public static int Truths(int n) { var a = new bool[n + 1]; for (var i = 0; i < n + 1; ++i) a[i] = true; return a[n] ? 1 : 0; }
      public static int Below(int n) { try { var a = new int[n - 2]; for (var i = 0; i < n - 2; ++i) a[i] = 6; return a.Length == 0 ? 0 : a[0]; } catch (OverflowException) { return -5; } }
      public static int Beyond(int n) { var a = new int[2]; try { for (var i = 0; i < n; ++i) a[i] = 6; } catch (IndexOutOfRangeException) { return -a[1]; } return a[0] * 10 + a[1]; }
    }
    """;

  [Test]
  public void EveryPlaceOfAFilledArray_GivesTheValuesOfDotNet([Values] CppStandard standard) => GivesTheValuesOfDotNet(Loops, "loops", """
    Declared: 11 2 -25 -106
    Zeros: 12 12 12 12
    Small: 72 772 772 732
    Fields: -695 -693 -691 -689
    Truths: 1 1 1 1
    Below: -5 -5 0 6
    Beyond: 0 60 66 -6
    """, [0, 1, 2, 3], standard);

}
