using System;
using System.Collections.Generic;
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
/// Numbers that are <c>f64</c> in the IR and words in C++, since nothing but words is read of them or written to them, in
/// arrays and lists as well (#4264). Every module is run by the interpreter before and after. The programs are built and
/// run in <c>tests/features/lang/cpp/be-cpp-word-numbers.feature</c>.
/// </summary>
[TestFixture]
public sealed partial class CppWordNumberTests {

  private static readonly IrType _array = IrType.Array(IrType.F64);
  private static readonly IrType _list = IrType.List(IrType.F64);
  private static readonly IrLocal _n = L("n", IrType.I32);
  private static readonly IrLocal _y = L("y", IrType.F64);
  private static readonly IrLocal _x = L("x", IrType.F64);
  private static readonly IrLocal _v = L("v", IrType.F64);
  private static readonly IrLocal _w = L("w", IrType.F64);
  private static readonly IrLocal _a = L("a", _array);
  private static readonly IrLocal _b = L("b", _array);
  private static readonly IrLocal _l = L("l", _list);
  private static readonly IrLocal _i = L("i", IrType.I32);

  private static IrConvert Float(IrExpr value) => new(IrType.F64, value);

  private static IrConvert Unsigned(IrExpr value) => new(IrType.U32, value);

  private static IrIntrinsic Word(IrExpr value) => new(IrIntrinsicOp.ToInt32, IrType.I32, [value]);

  private static IrIntrinsic UnsignedWord(IrExpr value) => new(IrIntrinsicOp.ToUint32, IrType.U32, [value]);

  private static IrIntrinsic ArrayOf(params IrExpr[] elements) => new(IrIntrinsicOp.ArrayOf, _array, elements);

  private static IrArrayLoad At(IrLocal array, IrExpr index) => new(R(array), index);

  private static IrCollection List(IrCollectionOp op, IrType type, params IrExpr[] arguments) => new(op, type, arguments);

  private static IrBinary Xor(IrExpr left, IrExpr right) => Bin(IrBinaryOp.Xor, left, right);

  private static IrBinary Half(IrExpr value) => Bin(IrBinaryOp.Multiply, value, F64(0.5));

  private static IrCall Call(string name, IrType type, params IrExpr[] arguments) => new(name, type, arguments);

  private static IrFunction Own(string name, IrType type, IrLocal[] parameters, params IrStmt[] body) => Function(name, type, parameters, body) with { IsPublic = false };

  /// <summary>A module of <c>f(n, y)</c> and other functions.</summary>
  private static IrModule Module(IrStmt[] body, params IrFunction[] others) => new("M", [Function("f", IrType.I32, [_n, _y], body), .. others]);

  private static string Ran(IrModule module, int n, double y) {
    var ran = IrInterpreter.Run(module, "f", [IrValue.Of(IrType.I32, n), IrValue.Of(y)]);
    return $"{ran.Outcome} {ran.Value} {ran.Trap}";
  }

  /// <summary>The module with its numbers made words, well typed, with the results of before, and nothing left to do.</summary>
  private static IrModule Lowered(IrModule module) {
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var lowered = CppWordNumbers.Run(module);
    Assert.That(IrVerifier.Verify(lowered), Is.Empty);
    foreach (var n in new[] { int.MinValue, -1, 0, 1, 5, int.MaxValue })
      foreach (var y in new[] { 0.0, -0.0, 2.5, -1.5, 4294967297.5, 1e300, double.NaN, double.PositiveInfinity, double.NegativeInfinity })
        Assert.That(Ran(lowered, n, y), Is.EqualTo(Ran(module, n, y)), $"f({n}, {y})");
    Assert.That(CppWordNumbers.Run(lowered), Is.SameAs(lowered), "a second run finds nothing");
    return lowered;
  }

  /// <summary>The types of the variables of <c>f</c>.</summary>
  private static string Locals(params IrStmt[] body) => Locals(Module(body));

  private static string Locals(IrModule module) => string.Join(", ", Lowered(module).Functions[0].Locals.Select(local => $"{local.Name}:{local.Type}"));

  /// <summary>The functions but <c>f</c>, with their types.</summary>
  private static string Shapes(IrModule module)
    => string.Join("; ", Lowered(module).Functions.Skip(1).Select(function => $"{function.Name}({string.Join(", ", function.Parameters.Where(parameter => !parameter.Type.IsObject).Select(parameter => parameter.Type))}):{function.ReturnType}"));

  private static string Calls(IrModule module, string function = "f")
    => string.Join(", ", IrTree.Nodes(module.Functions.Single(candidate => candidate.Name == function).Body).OfType<IrCall>().Select(call => call.Function));

  // ---- Variables ------------------------------------------------------------------------------

  [Test]
  public void AVariableReadAsAWordAlone_IsOne_WhateverItGets() => Assert.Multiple(() => {
    // Converted once, where it is written, instead of twice.
    Assert.That(Locals(new IrDeclare(_v, R(_y)), new IrReturn(Xor(Word(R(_v)), Word(R(_v))))), Is.EqualTo("v:u32"));
    Assert.That(Locals(new IrDeclare(_v, Float(R(_n))), new IrAssign(_v, new IrConditional(Bin(IrBinaryOp.Less, R(_n), I(0)), R(_y), Float(R(_n)))), new IrReturn(Xor(Word(R(_v)), Bin(IrBinaryOp.Multiply, Word(R(_v)), I(3))))), Is.EqualTo("v:i32"));
    // From one variable to the next, and by a value bound inside an expression.
    Assert.That(Locals(new IrDeclare(_v, Float(R(_n))), new IrDeclare(_w, R(_v)), new IrReturn(Word(R(_w)))), Is.EqualTo("v:i32, w:i32"));
    Assert.That(Locals(new IrDeclare(_v, null), new IrReturn(Xor(Word(new IrBind(_v, Float(R(_n)))), Word(R(_v))))), Is.EqualTo("v:i32"));
  });

  [Test]
  public void AVariableOfWholeNumbers_IsReadAsAnything() => Assert.Multiple(() => {
    var isZero = new IrIf(Bin(IrBinaryOp.Equal, R(_v), F64(0)), Block(new IrReturn(I(9))), null);
    Assert.That(Locals(new IrDeclare(_v, Float(R(_n))), isZero, new IrReturn(Word(R(_v)))), Is.EqualTo("v:i32"));
    // Given a fraction, it is compared as one.
    Assert.That(Locals(new IrDeclare(_v, R(_y)), isZero, new IrReturn(Word(R(_v)))), Is.EqualTo("v:f64"));
    Assert.That(Locals(new IrDeclare(_v, null), new IrAssign(_v, Float(R(_n))), new IrReturn(new IrConvert(IrType.I32, R(_v), IrConversion.Trap))), Is.EqualTo("v:i32"));
  });

  /// <summary>The numbers at the ends of both types; read as a float too, and as words alone.</summary>
  [TestCase(2147483647.0, "i32", "i32")]
  [TestCase(2147483648.0, "u32", "u32")]
  [TestCase(4294967295.0, "u32", "u32")]
  [TestCase(4294967296.0, "f64", "u32")]
  [TestCase(-1.0, "i32", "i32")]
  [TestCase(-2147483648.0, "i32", "i32")]
  [TestCase(-2147483649.0, "f64", "u32")]
  [TestCase(-0.0, "f64", "u32")]
  [TestCase(0.5, "f64", "u32")]
  [TestCase(double.NaN, "f64", "u32")]
  [TestCase(double.NegativeInfinity, "f64", "u32")]
  public void TheEndsOfTheTypes(double value, string any, string words) => Assert.Multiple(() => {
    var narrow = Float(new IrConvert(IrType.U8, R(_n)));
    var read = Bin(IrBinaryOp.LogicalAnd, Bin(IrBinaryOp.Less, R(_v), R(_y)), Bin(IrBinaryOp.Equal, Word(R(_v)), I(0)));
    IrStmt[] given = [new IrDeclare(_v, narrow), new IrIf(Bin(IrBinaryOp.Less, R(_n), I(1)), Block(new IrAssign(_v, F64(value))), null)];
    Assert.That(Locals([.. given, new IrReturn(new IrConditional(read, I(1), Word(R(_v))))]), Is.EqualTo($"v:{any}"));
    Assert.That(Locals([.. given, new IrReturn(Word(R(_v)))]), Is.EqualTo($"v:{words}"));
  });

  [Test]
  public void ValuesOfBothTypes_AreWordsOnly() => Assert.Multiple(() => {
    IrStmt[] given = [new IrDeclare(_v, Float(R(_n))), new IrAssign(_v, new IrConditional(Bin(IrBinaryOp.Less, R(_n), I(0)), R(_v), Float(new IrConvert(IrType.I64, Unsigned(R(_n))))))];
    Assert.That(Locals([.. given, new IrReturn(Word(R(_v)))]), Is.EqualTo("v:u32"));
    Assert.That(Locals([.. given, new IrReturn(new IrConditional(Bin(IrBinaryOp.Less, R(_v), R(_y)), I(1), Word(R(_v))))]), Is.EqualTo("v:f64"));
  });

  /// <summary>Integers of both types that are small, which their operators and the functions that give them show.</summary>
  [Test]
  public void SmallNumbersOfBothTypes_AreOfOne() => Assert.Multiple(() => {
    var p = L("p", IrType.I32);
    var mask = Own("mask", IrType.U32, [p, _i], new IrReturn(Unsigned(Bin(IrBinaryOp.And, R(p), R(_i)))));
    var loops = Own("loops", IrType.I32, [p], new IrReturn(new IrConditional(Bin(IrBinaryOp.Less, R(p), I(0)), I(4), Call("loops", IrType.I32, I(-1)))));
    string Of(IrExpr small) => Locals(Module([new IrDeclare(_v, Float(R(_n))), new IrAssign(_v, Float(small)), new IrReturn(new IrConditional(Bin(IrBinaryOp.Less, R(_v), R(_y)), I(1), Xor(Word(R(_v)), Word(R(_v)))))], mask, loops));
    var word = Unsigned(R(_n));
    Assert.That(Of(word), Is.EqualTo("v:f64"));
    Assert.That(Of(Bin(IrBinaryOp.And, word, C(IrType.U32, int.MaxValue))), Is.EqualTo("v:i32"));
    Assert.That(Of(Bin(IrBinaryOp.And, word, C(IrType.U32, 1L + int.MaxValue))), Is.EqualTo("v:f64"));
    Assert.That(Of(Bin(IrBinaryOp.ShiftRight, word, I(1))), Is.EqualTo("v:i32"));
    Assert.That(Of(Bin(IrBinaryOp.ShiftRight, word, I(32))), Is.EqualTo("v:f64"));
    Assert.That(Of(Unsigned(Bin(IrBinaryOp.ShiftRight, R(_n), I(1)))), Is.EqualTo("v:f64"), "with its sign");
    Assert.That(Of(Unsigned(Bin(IrBinaryOp.ShiftRightLogical, R(_n), I(1)))), Is.EqualTo("v:i32"));
    Assert.That(Of(Bin(IrBinaryOp.Or, Bin(IrBinaryOp.And, word, C(IrType.U32, 7)), new IrConditional(Bin(IrBinaryOp.Less, R(_n), I(2)), C(IrType.U32, 8), Unsigned(new IrConvert(IrType.U16, R(_n)))))), Is.EqualTo("v:i32"));
    Assert.That(Of(Bin(IrBinaryOp.Xor, Bin(IrBinaryOp.And, word, C(IrType.U32, 7)), word)), Is.EqualTo("v:f64"));
    Assert.That(Of(Call("mask", IrType.U32, R(_n), I(255))), Is.EqualTo("v:i32"));
    Assert.That(Of(Call("mask", IrType.U32, R(_n), R(_n))), Is.EqualTo("v:f64"));
    Assert.That(Of(Unsigned(new IrIntrinsic(IrIntrinsicOp.StrLength, IrType.I32, [new IrStrConst("ab")]))), Is.EqualTo("v:i32"));
    Assert.That(Of(new IrConditional(Bin(IrBinaryOp.Less, R(_n), I(2)), word, C(IrType.U32, 8))), Is.EqualTo("v:f64"));
    Assert.That(Of(new IrConvert(IrType.U32, Half(R(_y)), IrConversion.Saturate)), Is.EqualTo("v:f64"));
    Assert.That(Of(Unsigned(Call("loops", IrType.I32, R(_n)))), Is.EqualTo("v:f64"), "it calls itself");
  });

  [Test]
  public void AComparison_IsOneOfIntegers() => Assert.Multiple(() => {
    int Floats(IrExpr value, IrExpr with, IrBinaryOp op = IrBinaryOp.Less) => IrTree.Nodes(Lowered(Module([new IrDeclare(_v, value), new IrReturn(new IrConditional(Bin(op, R(_v), with), Word(R(_v)), Bin(IrBinaryOp.Add, Word(R(_v)), I(1))))])).Functions[0].Body).Count(node => node.Type == IrType.F64);
    Assert.That(Floats(Float(R(_n)), F64(20)), Is.Zero);
    Assert.That(Floats(Float(R(_n)), F64(-20), IrBinaryOp.Equal), Is.Zero);
    Assert.That(Floats(Float(R(_n)), Float(R(_n)), IrBinaryOp.GreaterOrEqual), Is.Zero);
    Assert.That(Floats(Float(Unsigned(R(_n))), F64(4e9)), Is.Zero);
    Assert.That(Floats(Float(R(_n)), F64(double.NaN)), Is.EqualTo(2));
    Assert.That(IrTree.Nodes(Lowered(Module([new IrDeclare(_v, Float(R(_n))), new IrReturn(new IrConditional(Bin(IrBinaryOp.Less, F64(3), R(_v)), Word(R(_v)), I(1)))])).Functions[0].Body).Count(node => node.Type == IrType.F64), Is.Zero, "the constant first");
    Assert.That(Floats(Float(Unsigned(R(_n))), F64(-1)), Is.EqualTo(2), "no number of the type");
    Assert.That(Floats(Float(R(_n)), F64(4e9)), Is.EqualTo(2));
    Assert.That(Floats(Float(R(_n)), F64(0.5)), Is.EqualTo(2));
    Assert.That(Floats(Float(R(_n)), Float(Unsigned(R(_n)))), Is.EqualTo(2), "of two types");
  });

  /// <summary>A copy of a function has to save more the longer it is, and a call in a loop counts as the loop.</summary>
  [Test]
  public void ACopy_HasToBeWorthIt() => Assert.Multiple(() => {
    IrFunction Long(int length) => Own("g", IrType.I32, [_x], [.. Enumerable.Repeat(new IrIf(Bin(IrBinaryOp.Equal, R(_x), F64(3)), Block(new IrReturn(I(4))), null), length), new IrReturn(I(5))]) with { IsPublic = true };
    var call = new IrAssign(_n, Call("g", IrType.I32, Float(R(_n))));
    var loop = new IrFor(Bin(IrBinaryOp.Less, R(_i), I(3)), Block(call), Block(new IrAssign(_i, Bin(IrBinaryOp.Add, R(_i), I(1)))));
    string Of(IrStmt calls, int length) => Shapes(Module([new IrDeclare(_i, I(0)), calls, new IrReturn(R(_n))], Long(length)));
    Assert.That(Of(call, 1), Is.EqualTo("g(f64):i32; g$words(i32):i32"));
    Assert.That(Of(call, 20), Is.EqualTo("g(f64):i32"));
    Assert.That(Of(loop, 20), Is.EqualTo("g(f64):i32; g$words(i32):i32"));
    Assert.That(Of(loop, 40), Is.EqualTo("g(f64):i32"));
    // One conversion in front of the call or one inside: nothing is saved, wherever the call stands.
    var inside = Own("g", IrType.I32, [_x], new IrReturn(new IrConditional(Bin(IrBinaryOp.Less, R(_x), F64(0.5)), I(1), I(2)))) with { IsPublic = true };
    Assert.That(Shapes(Module([new IrDeclare(_i, I(0)), loop, new IrReturn(R(_n))], inside)), Is.EqualTo("g(f64):i32"));
  });

  [Test]
  public void ConversionsThatWouldBecomeMore_AreLeft() => Assert.Multiple(() => {
    IrStmt[] Loop(params IrStmt[] body) => [new IrDeclare(_v, R(_y)), new IrDeclare(_i, I(0)), new IrFor(Bin(IrBinaryOp.Less, R(_i), I(3)), Block(body), Block(new IrAssign(_i, Bin(IrBinaryOp.Add, R(_i), I(1)))))];
    Assert.That(Locals([.. Loop(new IrAssign(_v, Bin(IrBinaryOp.Add, R(_y), Float(R(_i))))), new IrReturn(Word(R(_v)))]), Is.EqualTo("v:f64, i:i32"), "written in the loop, read once");
    Assert.That(Locals([.. Loop(new IrAssign(_n, Xor(R(_n), Word(R(_v))))), new IrReturn(R(_n))]), Is.EqualTo("v:u32, i:i32"), "the other way round");
    Assert.That(Locals(new IrDeclare(_v, R(_y)), new IrReturn(Word(R(_v)))), Is.EqualTo("v:f64"), "as many as before");
  });

  // ---- Arrays and lists -----------------------------------------------------------------------

  [Test]
  public void AnArray_IsOneOfWords() => Assert.Multiple(() => {
    Assert.That(Locals(new IrDeclare(_a, ArrayOf(Float(R(_n)), F64(3), F64(double.NaN))), new IrStore(R(_a), I(1), Float(Xor(Word(At(_a, I(0))), Word(At(_a, I(2)))))), new IrReturn(Word(At(_a, I(1))))), Is.EqualTo("a:i32[]"));
    Assert.That(Locals(new IrDeclare(_a, new IrNewArray(_array, I(4))), new IrStore(R(_a), I(1), Float(Unsigned(R(_n)))), new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.ArrayFill, IrType.Void, [R(_a), Float(Unsigned(R(_n)))])), new IrReturn(Bin(IrBinaryOp.Add, new IrArrayLength(R(_a)), Word(At(_a, I(3)))))), Is.EqualTo("a:u32[]"));
    // Two names of one array, and a copy of elements between two.
    Assert.That(Locals(new IrDeclare(_a, ArrayOf(Float(R(_n)), F64(3))), new IrDeclare(_b, R(_a)), new IrStore(R(_b), I(0), Float(Unsigned(Word(At(_a, I(1)))))), new IrReturn(Word(At(_a, I(0))))), Is.EqualTo("a:u32[], b:u32[]"));
    Assert.That(Locals(new IrDeclare(_a, ArrayOf(Float(R(_n)), F64(3))), new IrDeclare(_b, new IrNewArray(_array, I(2))), new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.ArrayCopy, IrType.Void, [R(_a), I(0), R(_b), I(0), I(2)])), new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.ArrayClear, IrType.Void, [R(_a)])), new IrReturn(Word(At(_b, I(0))))), Is.EqualTo("a:i32[], b:i32[]"));
  });

  [Test]
  public void OneReadAsAFraction_KeepsTheArray() => Assert.Multiple(() => {
    var half = new IrReturn(Word(Half(At(_a, I(0)))));
    Assert.That(Locals(new IrDeclare(_a, ArrayOf(R(_y), F64(3))), new IrStore(R(_a), I(1), Float(Word(At(_a, I(0))))), half), Is.EqualTo("a:f64[]"));
    // Of whole numbers it is an array of integers, where that saves more than the one conversion.
    Assert.That(Locals(new IrDeclare(_a, ArrayOf(Float(R(_n)), F64(3))), new IrStore(R(_a), I(1), Float(Word(At(_a, I(0))))), half), Is.EqualTo("a:i32[]"));
    // Through the other name as well.
    Assert.That(Locals(new IrDeclare(_a, ArrayOf(R(_y), F64(3))), new IrDeclare(_b, new IrConditional(Bin(IrBinaryOp.Less, R(_n), I(0)), R(_a), ArrayOf(F64(1)))), new IrExprStmt(Word(At(_b, I(0)))), half), Is.EqualTo("a:f64[], b:f64[]"));
  });

  [Test]
  public void AList_IsOneOfWords() => Assert.Multiple(() => {
    IrExprStmt Do(IrCollectionOp op, params IrExpr[] arguments) => new(List(op, IrType.Void, [R(_l), .. arguments]));
    var get = List(IrCollectionOp.ListGet, IrType.F64, R(_l), I(0));
    Assert.That(Locals(new IrDeclare(_l, List(IrCollectionOp.ListNew, _list)), Do(IrCollectionOp.ListAdd, Float(R(_n))), Do(IrCollectionOp.ListInsert, I(0), F64(4)), Do(IrCollectionOp.ListSet, I(1), Float(Word(get))), Do(IrCollectionOp.ListRemoveAt, I(1)), new IrReturn(Bin(IrBinaryOp.Add, Word(get), List(IrCollectionOp.ListCount, IrType.I32, R(_l))))), Is.EqualTo("l:list<i32>"));
    Assert.That(Locals(new IrDeclare(_l, List(IrCollectionOp.ListOf, _list, Float(R(_n)), F64(double.PositiveInfinity))), new IrDeclare(_a, List(IrCollectionOp.ListCopyToArray, _array, R(_l))), Do(IrCollectionOp.ListClear), new IrReturn(Word(At(_a, I(1))))), Is.EqualTo("l:list<i32>, a:i32[]"));
    Assert.That(Locals(new IrDeclare(_a, ArrayOf(Float(R(_n)))), new IrDeclare(_l, List(IrCollectionOp.ListFromArray, _list, R(_a))), new IrReturn(Word(get))), Is.EqualTo("a:i32[], l:list<i32>"));
    // Asked for a number.
    Assert.That(Locals(new IrDeclare(_l, List(IrCollectionOp.ListOf, _list, Float(R(_n)))), new IrIf(List(IrCollectionOp.ListContains, IrType.Bool, R(_l), R(_y)), Block(new IrReturn(I(1))), null), new IrReturn(Word(get))), Is.EqualTo("l:list<f64>"));
  });

  [Test]
  public void AnArrayThatMayBeNull_IsOneOfWords()
    => Assert.That(Locals(new IrDeclare(_a, new IrNull(_array)), new IrIf(Bin(IrBinaryOp.Less, R(_n), I(3)), Block(new IrAssign(_a, ArrayOf(Float(R(_n))))), null), new IrIf(new IrIsNull(R(_a)), Block(new IrReturn(I(1))), null), new IrReturn(Word(At(_a, I(0))))), Is.EqualTo("a:i32[]"));

  // ---- Functions ------------------------------------------------------------------------------

  private static IrFunction Mixes(string name = "g") => Own(name, IrType.Void, [_a], new IrStore(R(_a), I(0), Float(Xor(Word(At(_a, I(0))), Word(At(_a, I(1)))))));

  private static readonly IrStmt[] _mixed = [new IrDeclare(_b, ArrayOf(Float(R(_n)), F64(7))), new IrExprStmt(Call("g", IrType.Void, R(_b))), new IrReturn(Word(At(_b, I(0))))];

  [Test]
  public void AnArrayAFunctionWrites_IsOneOfWordsInBoth() => Assert.Multiple(() => {
    Assert.That(Shapes(Module(_mixed, Mixes())), Is.EqualTo("g(i32[]):void"));
    // A public function stays beside its copy, whose name is free.
    var beside = Module(_mixed, Mixes() with { IsPublic = true }, Own("g$words", IrType.Void, []));
    Assert.That(Shapes(beside), Is.EqualTo("g(f64[]):void; g$words2(i32[]):void; g$words():void"));
    Assert.That(Calls(Lowered(beside)), Is.EqualTo("g$words2"));
    Assert.That(Lowered(beside).Functions.Select(function => function.IsPublic), Is.EqualTo(new[] { true, true, false, false }));
    // One nothing calls has no copy, and what a caller of the package gives another public function stays what it is.
    var chain = Own("h", IrType.Void, [_a], new IrExprStmt(Call("g", IrType.Void, R(_a)))) with { IsPublic = true };
    Assert.That(Shapes(Module([new IrReturn(R(_n))], Mixes() with { IsPublic = true }, chain)), Is.EqualTo("g(f64[]):void; h(f64[]):void"));
    var through = Module([_mixed[0], new IrExprStmt(Call("h", IrType.Void, R(_b))), _mixed[2]], Mixes() with { IsPublic = true }, chain);
    Assert.That(Shapes(through), Is.EqualTo("g(f64[]):void; g$words(i32[]):void; h(f64[]):void; h$words(i32[]):void"));
    Assert.That((Calls(Lowered(through), "h"), Calls(Lowered(through), "h$words")), Is.EqualTo(("g", "g$words")));
  });

  /// <summary>A public function that is given an array keeps to the functions of floats, so that its numbers do not get in the way of the copies.</summary>
  [Test]
  public void AFunctionThatStays_CallsWhatStays() {
    var zero = Own("g", IrType.I32, [_x], new IrReturn(new IrConditional(Bin(IrBinaryOp.Equal, R(_x), F64(0)), I(3), Word(R(_x))))) with { IsPublic = true };
    var first = Own("h", IrType.I32, [_a], new IrReturn(Call("g", IrType.I32, At(_a, I(0))))) with { IsPublic = true };
    var module = Module([_mixed[0], new IrReturn(Call("h", IrType.I32, R(_b)))], zero, first);
    Assert.That(Shapes(module), Is.EqualTo("g(f64):i32; g$words(i32):i32; h(f64[]):i32; h$words(i32[]):i32"));
    Assert.That((Calls(Lowered(module), "h"), Calls(Lowered(module), "h$words")), Is.EqualTo(("g", "g$words")));
  }

  [Test]
  public void ParametersAndResults() => Assert.Multiple(() => {
    var twice = Own("g", IrType.I32, [_x], new IrReturn(Xor(Word(R(_x)), Bin(IrBinaryOp.ShiftLeft, Word(R(_x)), I(3)))));
    Assert.That(Shapes(Module([new IrReturn(Call("g", IrType.I32, Float(Unsigned(R(_n)))))], twice)), Is.EqualTo("g(u32):i32"));
    Assert.That(Shapes(Module([new IrReturn(Call("g", IrType.I32, R(_y)))], twice)), Is.EqualTo("g(u32):i32"), "once for twice");
    var pick = Own("g", IrType.F64, [_a], new IrReturn(At(_a, I(1))));
    Assert.That(Shapes(Module([new IrReturn(Word(Call("g", IrType.F64, ArrayOf(F64(1), Float(R(_n))))))], pick)), Is.EqualTo("g(i32[]):i32"));
    var made = Own("g", _array, [_x], new IrReturn(ArrayOf(R(_x), F64(5))));
    Assert.That(Shapes(Module([new IrDeclare(_b, Call("g", _array, Float(R(_n)))), new IrReturn(Word(At(_b, I(0))))], made)), Is.EqualTo("g(i32):i32[]"));
    // Nobody reads it, but the function runs.
    Assert.That(Shapes(Module([new IrExprStmt(Call("g", _array, F64(4))), new IrExprStmt(Call("h", IrType.F64)), new IrReturn(R(_n))], made, Own("h", IrType.F64, [], new IrReturn(F64(2))))), Is.EqualTo("g(f64):f64[]; h():f64"));
  });

  [Test]
  public void WhatElseMayReachAFunction_KeepsIt() => Assert.Multiple(() => {
    var function = IrType.Function(new IrFunctionType([_array], IrType.Void));
    var held = L("held", function);
    Assert.That(Shapes(Module([new IrDeclare(held, new IrFunctionRef(function, "g")), .. _mixed], Mixes())), Is.EqualTo("g(f64[]):void; g$words(i32[]):void"), "a value");
    Assert.That(Shapes(Module(_mixed, Mixes()) with { Implementations = [("g", "Library.G")] }), Is.EqualTo("g(f64[]):void"), "the code of a library");
    var optional = Own("g", IrType.I32, [_x], new IrReturn(Xor(Word(R(_x)), Word(R(_x))))) with { Defaults = [F64(1)] };
    Assert.That(Shapes(Module([new IrReturn(Call("g", IrType.I32, Float(R(_n))))], optional)), Is.EqualTo("g(f64):i32; g$words(i32):i32"), "a parameter a caller may leave out");
  });

  [Test]
  public void WhereAnArrayGoes_KeepsIt() => Assert.Multiple(() => {
    var lists = L("lists", IrType.List(IrType.Map(IrType.I32, _array, MapOrder.Insertion)));
    var map = L("map", lists.Type.Element!);
    IrStmt[] Of(params IrStmt[] use) => [new IrDeclare(_a, ArrayOf(Float(R(_n)), F64(7))), .. use, new IrReturn(Word(At(_a, I(0))))];
    Assert.That(Locals(Of(new IrDeclare(map, List(IrCollectionOp.MapNew, map.Type)), new IrExprStmt(List(IrCollectionOp.MapPut, IrType.Void, R(map), I(0), R(_a))), new IrDeclare(lists, List(IrCollectionOp.ListOf, lists.Type, R(map))))), Does.StartWith("a:f64[], "), "a map in a list");
    var global = new IrGlobal("kept", IrType.F64, F64(0)) { Mutability = IrGlobalMutability.Mutable };
    Assert.That(Locals(Module([new IrDeclare(_v, R(_y)), new IrGlobalAssign(global, R(_v)), new IrReturn(Xor(Word(R(_v)), Word(R(_v))))]) with { Globals = [global] }), Is.EqualTo("v:f64"), "a global");
    Assert.That(Locals(Of(new IrExprStmt(new IrStep(At(_a, I(0)), true, false, false)))), Is.EqualTo("a:f64[]"), "a step of an element");
    Assert.That(Locals(new IrDeclare(_v, Float(R(_n))), new IrExprStmt(new IrStep(R(_v), true, true, false)), new IrReturn(Word(R(_v)))), Is.EqualTo("v:f64"), "a step");
    var closure = L("c", IrType.Function(new IrFunctionType([], IrType.F64)));
    Assert.That(Locals(new IrDeclare(_v, Float(R(_n))), new IrDeclare(closure, new IrLambda(closure.Type, [_v], [], [], Block(new IrReturn(R(_v))))), new IrReturn(Word(R(_v)))), Does.StartWith("v:f64"), "a closure");
    var loop = Module(Of(new IrForEachCollection(List(IrCollectionOp.ListFromArray, _list, R(_a)), EnumerationMode.Live, _v, null, Block())));
    Assert.That(Locals(loop with { Functions = [loop.Functions[0] with { Locals = [_a, _v] }] }), Is.EqualTo("a:f64[], v:f64"), "a loop over the elements");
  });

  /// <summary>Statements in blocks and loops, and blocks that give a value.</summary>
  [Test]
  public void InsideOfBlocks() => Assert.Multiple(() => {
    var twice = Xor(Word(R(_v)), Bin(IrBinaryOp.ShiftLeft, Word(R(_v)), I(1)));
    var step = Float(Bin(IrBinaryOp.ShiftRight, UnsignedWord(R(_v)), I(1)));
    var loop = new IrFor(Bin(IrBinaryOp.NotEqual, Word(R(_v)), I(0)), Block(Block(new IrAssign(_n, Xor(R(_n), Word(R(_v)))))), Block(new IrAssign(_v, step))) { PerIteration = [_v] };
    Assert.That(Locals(Block(new IrDeclare(_v, Float(R(_n))), loop), new IrReturn(R(_n))), Is.EqualTo("v:i32"));
    Assert.That(((IrFor)IrBodies.Statements(Lowered(Module([Block(new IrDeclare(_v, Float(R(_n))), loop), new IrReturn(R(_n))])).Functions[0].Body).Single(statement => statement is IrFor)).PerIteration, Is.EqualTo(new[] { L("v", IrType.I32) }));

    IrBlockValue Value(IrExpr last) => new(Block(new IrAssign(_v, Float(Xor(Word(R(_v)), I(5))))), last);
    Assert.That(Locals(new IrDeclare(_v, Float(R(_n))), new IrReturn(Xor(Word(Value(R(_v))), Value(twice)))), Is.EqualTo("v:i32"));
    var still = new IrBlockValue(Block(new IrAssign(_n, I(4))), R(_n));
    Assert.That(Locals(new IrDeclare(_v, Float(still)), new IrReturn(twice)), Is.EqualTo("v:i32"));

    // Two variables of one name end up with one type.
    var other = L("v", IrType.I32);
    Assert.That(Locals(Block(new IrDeclare(other, I(3)), new IrAssign(_n, Xor(R(_n), R(other)))), Block(new IrDeclare(_v, Float(R(_n))), new IrReturn(twice)), new IrReturn(I(0))), Is.EqualTo("v:i32, v$2:i32"));
  });

  [Test]
  public void WhatIsWidened_IsWhatItWas() => Assert.Multiple(() => {
    IrStmt[] Of(IrExpr value) => [new IrDeclare(_v, Float(value)), new IrReturn(new IrConditional(Bin(IrBinaryOp.Less, R(_v), R(_y)), I(1), Xor(Word(R(_v)), Word(R(_v)))))];
    var wide = new IrConvert(IrType.I64, R(_n));
    Assert.That(Locals(Of(wide)), Is.EqualTo("v:i32"));
    Assert.That(Locals(Of(Bin(IrBinaryOp.Add, wide, C(IrType.I64, 1)))), Is.EqualTo("v:f64"));
    Assert.That(Locals(Of(new IrConvert(IrType.U64, R(_n)))), Is.EqualTo("v:f64"), "a negative number is a large one");
    Assert.That(Locals(Of(new IrConvert(IrType.I64, new IrConvert(IrType.I8, R(_n))))), Is.EqualTo("v:i32"));
    // As it is where the types are the same, converted where they are not.
    Assert.That(Locals([new IrDeclare(_v, Float(new IrConvert(IrType.I64, Unsigned(R(_n))))), new IrAssign(_v, Float(wide)), new IrReturn(Xor(Word(R(_v)), Word(R(_v))))]), Is.EqualTo("v:u32"));
  });

  /// <summary>An array of floats something else gives, and one of a field, a parameter bound to a place, a call through a value.</summary>
  [Test]
  public void WhatTheWalkDoesNotFollow_IsAFloat() => Assert.Multiple(() => {
    var made = Own("made", _array, [], new IrReturn(ArrayOf(F64(1), F64(2))));
    var function = IrType.Function(new IrFunctionType([], _array));
    var held = L("held", function);
    IrStmt[] body = [new IrDeclare(held, new IrFunctionRef(function, "made")), new IrDeclare(_a, new IrInvoke(_array, R(held), [])), new IrDeclare(_v, At(_a, I(1))), new IrReturn(Xor(Word(R(_v)), Word(R(_v))))];
    Assert.That(Locals(Module(body, made)), Is.EqualTo($"held:{function}, a:f64[], v:u32"));
    Assert.That(Shapes(Module(body, made)), Is.EqualTo("made():f64[]"));
    // Closures name functions too.
    var call = L("c", IrType.Function(new IrFunctionType([], IrType.I32)));
    var twice = Own("g", IrType.I32, [_x], new IrReturn(Xor(Word(R(_x)), Word(R(_x)))));
    Assert.That(Shapes(Module([new IrDeclare(call, new IrLambda(call.Type, [], [], [], Block(new IrReturn(Call("g", IrType.I32, F64(0.5)))))), new IrReturn(Call("g", IrType.I32, Float(R(_n))))], twice)), Is.EqualTo("g(f64):i32; g$words(i32):i32"));
    // Elements in the order of an array, one after the other.
    var loop = Module([new IrDeclare(_a, ArrayOf(Float(R(_n)), F64(7))), new IrForEachSequence(_v, new IrArraySequence(R(_a)), Block(new IrAssign(_n, Xor(R(_n), Word(R(_v)))))), new IrReturn(R(_n))]);
    Assert.That(Locals(loop with { Functions = [loop.Functions[0] with { Locals = [_a, _v] }] }), Is.EqualTo("a:f64[], v:f64"));
    // The place of an element.
    var place = L("p", IrType.F64) with { Mode = IrLocalMode.Ref };
    var set = Own("g", IrType.Void, [place], new IrRefStore(place, F64(0.5)));
    var global = new IrGlobal("kept", IrType.F64, F64(0)) { Mutability = IrGlobalMutability.Mutable };
    Assert.That(Locals(Module([new IrDeclare(_a, ArrayOf(Float(R(_n)), F64(7))), new IrExprStmt(Call("g", IrType.Void, new IrRef(At(_a, I(1))))), new IrExprStmt(Call("g", IrType.Void, new IrRef(new IrGlobalRef(global)))), new IrReturn(Word(At(_a, I(1))))], set) with { Globals = [global] }), Is.EqualTo("a:f64[]"));
  });

  [Test]
  public void ByReference_ItStays() {
    var place = L("p", IrType.F64) with { Mode = IrLocalMode.Ref };
    var set = Own("g", IrType.Void, [place], new IrRefStore(place, F64(0.5)));
    var module = Module([new IrDeclare(_v, Float(R(_n))), new IrExprStmt(Call("g", IrType.Void, new IrRef(R(_v)))), new IrReturn(Word(R(_v)))], set);
    Assert.That(Locals(module), Is.EqualTo("v:f64"));
  }

  /// <summary>Methods: one nothing but direct calls reach is changed itself, any other stays.</summary>
  [Test]
  public void Methods() => Assert.Multiple(() => {
    string Of(bool isPublic, IrDispatch dispatch = IrDispatch.Instance) {
      var mix = new IrMethod("mix", "C.mix", false) { Dispatch = dispatch };
      var type = new IrClassType("C") { IsSealed = dispatch != IrDispatch.Virtual };
      type.Define([]);
      type.Inherit(null, []);
      type.DefineMembers([new IrConstructor("C.ctor")], [mix], [], []);
      var (self, o) = (L("self", IrType.Object(type)), L("o", IrType.Object(type)));
      var body = Mixes("C.mix") with { IsPublic = isPublic, Parameters = [self, _a] };
      var call = new IrMethodCall(IrType.Void, mix, R(o), [R(_b)]) { Kind = mix.IsVirtual ? IrMethodCallKind.Virtual : IrMethodCallKind.Direct };
      return Shapes(Module([new IrDeclare(o, new IrNew(o.Type, type.Constructors[0], [F64(1)])), _mixed[0], new IrExprStmt(call), _mixed[2]], body, Own("C.ctor", IrType.Void, [self, _x], new IrDeclare(_i, Xor(Word(R(_x)), Word(R(_x)))))) with { Types = [type] });
    }

    Assert.That(Of(false), Is.EqualTo("C.mix(i32[]):void; C.ctor(f64):void"));
    Assert.That(Of(true), Is.EqualTo("C.mix(f64[]):void; C.ctor(f64):void"));
    Assert.That(Of(false, IrDispatch.Virtual), Is.EqualTo("C.mix(f64[]):void; C.ctor(f64):void"));
  });

  // ---- Fields (#4292) --------------------------------------------------------------------------

  /// <summary>A class with one field, and an object of it.</summary>
  private sealed class Holder {

    public Holder(IrType type, string name = "_v", IrVisibility visibility = IrVisibility.Public, bool isRecord = false, bool isShape = false, bool isProperty = false) {
      this.Class = new("C") { IsSealed = true, IsRecord = isRecord, IsShape = isShape };
      this.Field = new(name, type, false) { Visibility = visibility };
      this.Class.Define([this.Field]);
      this.Class.Inherit(null, []);
      this.Class.DefineMembers([new IrConstructor("C.ctor")], [], isProperty ? [new IrProperty("V", type) { BackingField = this.Field, HasSetter = true }] : [], []);
      this.Object = L("o", IrType.Object(this.Class));
    }

    public IrClassType Class { get; }

    public IrField Field { get; }

    public IrLocal Object { get; }

    public IrFieldLoad Read => new(R(this.Object), this.Field);

    public IrFieldStore Write(IrExpr value) => new(R(this.Object), this.Field, value);

    public IrModule Module(IrStmt[] body, params IrFunction[] others)
      => CppWordNumberTests.Module([new IrDeclare(this.Object, new IrNew(this.Object.Type, this.Class.Constructors[0], [])), .. body], [.. others, Own("C.ctor", IrType.Void, [L("self", this.Object.Type)])]) with { Types = [this.Class] };

    /// <summary>The type of the field in the end, the module run before and after.</summary>
    public string Becomes(IrStmt[] body, params IrFunction[] others) => Becomes(this.Module(body, others));

    public static string Becomes(IrModule module) => Lowered(module).Types.OfType<IrClassType>().Single(type => type.Name == "C").Fields[0].Type.ToString();

  }

  private static IrStmt[] Kept(Holder holder) => [holder.Write(Float(R(_n))), new IrReturn(Xor(Word(holder.Read), Word(holder.Read)))];

  [Test]
  public void AFieldReadAsAWordOrGivenWholeNumbers_IsAnInteger() => Assert.Multiple(() => {
    var holder = new Holder(IrType.F64);
    Assert.That(holder.Becomes(Kept(holder)), Is.EqualTo("i32"));
    Assert.That(holder.Becomes([holder.Write(R(_y)), new IrReturn(Xor(Word(holder.Read), Word(holder.Read)))]), Is.EqualTo("u32"), "fractions");
    Assert.That(holder.Becomes([holder.Write(R(_y)), new IrReturn(new IrConditional(Bin(IrBinaryOp.Less, holder.Read, F64(0.5)), Word(holder.Read), I(1)))]), Is.EqualTo("f64"), "a fraction compared");
    Assert.That(holder.Becomes([new IrReturn(I(0))]), Is.EqualTo("f64"), "nothing reads it");
    // The 0 it begins with, and through a variable.
    Assert.That(holder.Becomes([new IrIf(Bin(IrBinaryOp.Less, R(_n), I(0)), Block(holder.Write(Float(R(_n)))), null), new IrDeclare(_v, holder.Read), new IrReturn(Word(R(_v)))]), Is.EqualTo("i32"));
  });

  [TestCase(4294967295.0, "u32")]
  [TestCase(4294967296.0, "f64")]
  public void AFieldReadAsAFloat_HoldsWhatItsTypeDoes(double value, string expected) {
    var holder = new Holder(IrType.F64);
    var above = new IrIf(Bin(IrBinaryOp.Less, holder.Read, R(_y)), Block(new IrReturn(I(1))), null);
    Assert.That(holder.Becomes([holder.Write(F64(value)), above, new IrReturn(Xor(Word(holder.Read), Word(holder.Read)))]), Is.EqualTo(expected));
  }

  [Test]
  public void AnArrayOrAListInAField_IsOneWithWhatItCameFromAndGoesTo() => Assert.Multiple(() => {
    var array = new Holder(_array);
    IrStmt[] body = [new IrDeclare(_a, ArrayOf(Float(R(_n)), F64(7))), array.Write(R(_a)), new IrDeclare(_b, array.Read),
      new IrStore(array.Read, I(0), Float(Xor(Word(At(_b, I(1))), Word(At(_b, I(0)))))), new IrReturn(Word(new IrArrayLoad(array.Read, I(0))))];
    Assert.That(array.Becomes(body), Is.EqualTo("i32[]"));
    Assert.That(Locals(array.Module(body)), Is.EqualTo("o:C, a:i32[], b:i32[]"));

    var list = new Holder(_list);
    Assert.That(list.Becomes([list.Write(List(IrCollectionOp.ListNew, _list)), new IrExprStmt(List(IrCollectionOp.ListAdd, IrType.Void, list.Read, Float(R(_n)))), new IrReturn(Word(List(IrCollectionOp.ListGet, IrType.F64, list.Read, I(0))))]), Is.EqualTo("list<i32>"));
    // Others may give it an array with a fraction in it.
    Assert.That(array.Becomes(body, Function("take", IrType.Void, [array.Object, _a], array.Write(R(_a)))), Is.EqualTo("f64[]"));
  });

  [TestCase("v", IrVisibility.Private, "i32")]
  [TestCase("v", IrVisibility.Internal, "i32")]
  [TestCase("_v", IrVisibility.Public, "i32")]
  [TestCase("v", IrVisibility.Public, "f64")]
  public void AFieldOthersMayName_Stays(string name, IrVisibility visibility, string expected) {
    var holder = new Holder(IrType.F64, name, visibility);
    Assert.That(holder.Becomes(Kept(holder)), Is.EqualTo(expected));
  }

  [Test]
  public void AFieldSomethingElseDependsOn_Stays() => Assert.Multiple(() => {
    var property = new Holder(IrType.F64, isProperty: true);
    Assert.That(property.Becomes(Kept(property)), Is.EqualTo("f64"), "property");
    var shape = new Holder(IrType.F64, isShape: true);
    Assert.That(shape.Becomes(Kept(shape)), Is.EqualTo("f64"), "shape");

    var record = new Holder(IrType.F64, isRecord: true);
    Assert.That(record.Becomes(Kept(record)), Is.EqualTo("f64"), "record");
    var held = new Holder(IrType.F64);
    var contract = new IrInterfaceType("I");
    contract.DefineMembers([], [new IrProperty("P", held.Object.Type)], []);
    Assert.That(Holder.Becomes(held.Module(Kept(held)) with { Types = [held.Class, contract] }), Is.EqualTo("f64"), "an interface names the class");

    var lent = new Holder(IrType.F64);
    var place = new IrLocal("p", IrType.F64) { Mode = IrLocalMode.Ref };
    var set = Own("set", IrType.Void, [place], new IrRefStore(place, F64(0.5)));
    Assert.That(lent.Becomes([.. Kept(lent)[..^1], new IrExprStmt(Call("set", IrType.Void, new IrRef(lent.Read))), Kept(lent)[^1]], set), Is.EqualTo("f64"), "by reference");
  });

  /// <summary>A closure is not walked: what it reads or writes stays.</summary>
  [TestCase(true)]
  [TestCase(false)]
  public void AFieldOfAClosure_Stays(bool isRead) {
    var holder = new Holder(IrType.F64);
    var lambda = IrLambda.Of([], IrType.I32, [], isRead ? Block(new IrReturn(Word(holder.Read))) : Block(new IrIf(B(true), Block(holder.Write(F64(3))), null), new IrReturn(I(2))));
    Assert.That(holder.Becomes([.. Kept(holder)[..^1], new IrDeclare(_i, new IrInvoke(IrType.I32, lambda, [])), new IrReturn(Xor(R(_i), Word(holder.Read)))]), Is.EqualTo("f64"));
  }

  /// <summary>Functions that pass numbers and arrays to each other at random, with fractions and shared arrays among them, give what they gave.</summary>
  [Test]
  public void RandomModules_KeepTheirResults() {
    var random = new Random(4264);
    var integers = 0;
    for (var number = 0; number < 12; ++number) {
      var count = random.Next(1, 5);
      IrExpr Index() => Bin(IrBinaryOp.And, R(_n), I(random.Next(3)));
      IrExpr Number(int self, int depth) => random.Next(depth == 0 ? 7 : 14) switch {
        0 => F64(new[] { 0.0, -0.0, 0.5, 7, -3, 3e9, 1e10, double.NaN }[random.Next(random.Next(3) == 0 ? 8 : 1)]),
        1 => Float(R(_n)),
        2 => Float(Unsigned(Word(R(_x)))),
        3 => R(_v),
        4 => R(_x),
        5 => At(_a, Index()),
        6 => At(_b, Index()),
        7 => Float(Xor(Integer(self, depth - 1), Integer(self, depth - 1))),
        8 => new IrConditional(Bin(IrBinaryOp.Less, Integer(self, depth - 1), I(2)), Number(self, depth - 1), Number(self, depth - 1)),
        9 => new IrBind(_v, Number(self, depth - 1)),
        10 when self + 1 < count => Call($"g{random.Next(self + 1, count)}", IrType.F64, Integer(self, depth - 1), Number(self, depth - 1), Array(self, depth - 1)),
        13 => new IrConditional(Bin(IrBinaryOp.Greater, Unsigned(new IrArrayLength(R(_a))), Unsigned(R(_n))), At(_a, R(_n)), F64(double.NaN)),
        11 when random.Next(6) == 0 => Half(Number(self, depth - 1)),
        _ => Float(Unsigned(Integer(self, depth - 1)))
      };
      IrExpr Integer(int self, int depth) => depth <= 0 ? R(_n) : random.Next(9) == 0 ? new IrConditional(Bin(IrBinaryOp.Equal, Number(self, depth - 1), F64(random.Next(2))), I(1), R(_n)) : Word(Number(self, depth - 1));
      IrExpr Array(int self, int depth) => random.Next(6) switch {
        0 or 1 => R(_a),
        2 or 3 => R(_b),
        4 when depth > 0 => new IrConditional(Bin(IrBinaryOp.Less, R(_n), I(3)), R(_a), R(_b)),
        _ => ArrayOf(Number(self, 0), Number(self, 0), Number(self, 0))
      };
      IrStmt Statement(int self) => random.Next(6) switch {
        0 => new IrAssign(_v, Number(self, 2)),
        1 => new IrAssign(_x, Number(self, 2)),
        2 => new IrAssign(_b, Array(self, 1)),
        3 => new IrIf(Bin(IrBinaryOp.Less, Integer(self, 2), I(5)), Block(new IrAssign(_n, Integer(self, 2))), Block(new IrStore(R(_b), Index(), Number(self, 1)))),
        _ => new IrStore(R(random.Next(2) == 0 ? _a : _b), Index(), Number(self, 2))
      };
      IrStmt[] Body(int self) => [new IrDeclare(_v, Number(self, 0) is var first && IrTree.Nodes(first).Any(node => node is IrLocalRef { Local: var read } && (read == _v || read == _b)) ? F64(3) : first), new IrDeclare(_b, ArrayOf(Float(R(_n)), F64(2), R(_v))), .. Enumerable.Range(0, random.Next(1, 6)).Select(_ => Statement(self))];
      var others = Enumerable.Range(0, count).Select(self => Function($"g{self}", IrType.F64, [_n, _x, _a], [.. Body(self), new IrReturn(Number(self, 1))]) with { IsPublic = random.Next(3) == 0 }).ToArray();
      IrExpr[] given = [R(_n), R(_y), ArrayOf(F64(1), Float(R(_n)), random.Next(4) == 0 ? R(_y) : F64(9))];
      var kept = L("kept", _array);
      var module = Module([new IrDeclare(kept, given[2]), new IrDeclare(_v, Call("g0", IrType.F64, given[0], random.Next(3) == 0 ? given[1] : given[0] is var whole ? Float(whole) : given[1], R(kept))), new IrReturn(Xor(Word(R(_v)), Bin(IrBinaryOp.Multiply, Word(At(kept, I(1))), I(31))))], others);
      var lowered = Lowered(module);
      integers += lowered.Functions.Count(function => function.Parameters.Any(parameter => parameter.Type.IsArray && parameter.Type != _array));
    }

    Assert.That(integers, Is.GreaterThan(1));
  }

  /// <summary>Methods the object chooses give floats; one called directly is looked into.</summary>
  [TestCase(IrDispatch.Virtual, "f64", "f64[]", "o:C, v:u32, a:f64[]")]
  [TestCase(IrDispatch.Instance, "i32", "i32[]", "o:C, v:i32, a:i32[]")]
  public void WhatAMethodGives(IrDispatch dispatch, string number, string array, string locals) {
    IrMethod Method(string name) => new(name, $"C.{name}", false) { Dispatch = dispatch };
    var (one, many, few) = (Method("one"), Method("many"), Method("few"));
    var type = new IrClassType("C") { IsSealed = dispatch != IrDispatch.Virtual };
    type.Define([]);
    type.Inherit(null, []);
    type.DefineMembers([new IrConstructor("C.ctor")], [one, many, few], [], []);
    var (self, o) = (L("self", IrType.Object(type)), L("o", IrType.Object(type)));
    IrMethodCall On(IrMethod method, IrType result) => new(result, method, R(o), []) { Kind = method.IsVirtual ? IrMethodCallKind.Virtual : IrMethodCallKind.Direct };
    var module = Module([new IrDeclare(o, new IrNew(o.Type, type.Constructors[0], [])), new IrDeclare(_v, On(one, IrType.F64)), new IrAssign(_v, Float(On(few, IrType.U32))), new IrDeclare(_a, On(many, _array)), new IrReturn(Xor(Xor(Word(R(_v)), Word(R(_v))), Word(At(_a, I(0)))))],
      Own("C.one", IrType.F64, [self], new IrReturn(F64(7))), Own("C.many", _array, [self], new IrReturn(ArrayOf(F64(1), Float(I(-2))))), Own("C.few", IrType.U32, [self], new IrReturn(C(IrType.U32, 9))), Own("C.ctor", IrType.Void, [self])) with { Types = [type] };
    Assert.That(Shapes(module), Is.EqualTo($"C.one():{number}; C.many():{array}; C.few():u32; C.ctor():void"));
    Assert.That(Locals(module), Is.EqualTo(locals));
  }

  /// <summary>Only a comparison of numbers becomes one of integers: the test of an index stays unsigned when the elements of its array are words, a negative index is outside.</summary>
  [Test]
  public void TheTestOfAnIndex_StaysUnsigned() => Assert.Multiple(() => {
    IrStmt[] Reading(IrExpr inside) => [new IrDeclare(_a, ArrayOf(R(_y), F64(-3), F64(4294967301))), new IrReturn(new IrConditional(inside, Xor(Word(At(_a, R(_n))), Bin(IrBinaryOp.Multiply, Word(At(_a, R(_n))), I(3))), I(0)))];
    var length = Unsigned(new IrArrayLength(R(_a)));
    Assert.That(Locals(Reading(Bin(IrBinaryOp.Greater, length, Unsigned(R(_n))))), Is.EqualTo("a:i32[]"));
    Assert.That(Locals(Reading(Bin(IrBinaryOp.LogicalAnd, Bin(IrBinaryOp.Equal, length, C(IrType.U32, 3)), Bin(IrBinaryOp.Less, Unsigned(R(_n)), C(IrType.U32, 3))))), Is.EqualTo("a:i32[]"));
  });

  /// <summary>The library has no body to look into: what is given to a constructor of its classes stays as it is.</summary>
  [Test]
  public void AConstructorOfTheLibrary_IsLeft() {
    var (type, message) = (new IrClassType("Lost") { IsSealed = true }, L("m", IrType.String));
    type.Inherit(IrExceptionClass.Exception, []);
    type.Define([]);
    var constructor = new IrConstructor("Lost.ctor");
    type.DefineMembers([constructor], [], [], []);
    var self = L("self", IrType.Object(type));
    var library = IrExceptionClass.Constructor(IrExceptionClass.Exception, 1);
    var module = Module([new IrDeclare(_v, Float(R(_n))), new IrReturn(Word(R(_v)))], Own(constructor.Function, IrType.Void, [self, message], new IrExprStmt(new IrCall(library.Function, IrType.Void, [R(self), R(message)])))) with { Types = [type] };
    Assert.That(Locals(module), Is.EqualTo("v:i32"));
    Assert.That(Calls(module, constructor.Function), Does.Contain(library.Function));
  }

  // ---- What C++ adds ---------------------------------------------------------------------------

  /// <summary>A parameter of a function others call is converted where the function begins, where that is less than before.</summary>
  [Test]
  public void AParameterThatKeepsItsType_IsConvertedOnce() => Assert.Multiple(() => {
    string Entered(params IrStmt[] body) => Lowered(Module(body)).Functions[0] is var function ? $"{string.Join(", ", function.Parameters.Select(parameter => parameter.Type))}; {string.Join(", ", function.Locals.Select(local => $"{local.Name}:{local.Type}"))}" : "";
    Assert.That(Entered(new IrReturn(Word(R(_y)))), Is.EqualTo("i32, f64; "), "once as before");
    Assert.That(Entered(new IrReturn(Xor(Word(R(_y)), Bin(IrBinaryOp.ShiftLeft, Word(R(_y)), I(1))))), Is.EqualTo("i32, f64; y:u32"));
    // Written as well.
    Assert.That(Entered(new IrAssign(_y, Float(Bin(IrBinaryOp.ShiftLeft, Word(R(_y)), I(1)))), new IrReturn(Xor(Word(R(_y)), I(3)))), Is.EqualTo("i32, f64; y:i32"));
    Assert.That(Entered(new IrReturn(new IrConditional(Bin(IrBinaryOp.Less, R(_y), F64(3)), Word(R(_y)), Xor(Word(R(_y)), Word(R(_y)))))), Is.EqualTo("i32, f64; "), "compared as the fraction it may be");
    // One the function is called with by the module too.
    var others = Own("g", IrType.I32, [_x], new IrReturn(Xor(Word(R(_x)), Word(R(_x))))) with { IsPublic = true };
    Assert.That(Shapes(Module([new IrReturn(Call("g", IrType.I32, Float(R(_n))))], others)), Is.EqualTo("g(f64):i32; g$words(i32):i32"));
    // The code of a library begins as it did.
    Assert.That(Lowered(Module([new IrReturn(R(_n))], others) with { Implementations = [("g", "Library.G")] }).Functions[1], Is.EqualTo(others));
  });

  /// <summary>A tree of integers is a whole number by the ranges of its variables.</summary>
  [TestCase(1073741823, 1, "i32")]
  [TestCase(1073741824, -1, "i32")]
  [TestCase(1073741824, 0, "u32")]
  [TestCase(2147483647, 1, "u32")]
  [TestCase(2147483648, 0, "f64")]
  [TestCase(1073741825, -1, "f64")]
  [TestCase(3, 0.5, "f64")]
  public void ATreeOfIntegers_IsWholeByItsRanges(double factor, double plus, string type) {
    // From 0 to 2, times the factor.
    var small = L("small", IrType.I32);
    var tree = Bin(IrBinaryOp.Add, Bin(IrBinaryOp.Multiply, Float(R(small)), F64(factor)), F64(plus));
    IrStmt[] body = [new IrDeclare(small, Bin(IrBinaryOp.Remainder, Bin(IrBinaryOp.And, R(_n), I(255)), I(3))), new IrDeclare(_v, tree), new IrReturn(new IrConditional(Bin(IrBinaryOp.Less, R(_v), R(_y)), I(1), Xor(Word(R(_v)), Word(R(_v)))))];
    Assert.That(Locals(body), Is.EqualTo($"small:i32, v:{type}"));
  }

  [Test]
  public void WhatMayBeNegativeZeroOrTooLarge_IsAFloat() => Assert.Multiple(() => {
    string Of(IrExpr tree) => Locals(new IrDeclare(_v, tree), new IrReturn(new IrConditional(Bin(IrBinaryOp.Less, R(_v), R(_y)), I(1), Xor(Word(R(_v)), Word(R(_v))))));
    var low = Float(Bin(IrBinaryOp.And, R(_n), I(7)));
    Assert.That(Of(Bin(IrBinaryOp.Subtract, low, F64(9))), Is.EqualTo("v:i32"));
    Assert.That(Of(Bin(IrBinaryOp.Multiply, low, F64(-3))), Is.EqualTo("v:f64"), "0 * -3");
    Assert.That(Of(Bin(IrBinaryOp.Add, low, F64(-0.0))), Is.EqualTo("v:f64"), "a constant that is -0");
    Assert.That(Of(Bin(IrBinaryOp.Divide, low, F64(2))), Is.EqualTo("v:f64"));
    Assert.That(Of(Bin(IrBinaryOp.Subtract, Bin(IrBinaryOp.Add, low, F64(9007199254740992)), F64(9007199254740992))), Is.EqualTo("v:f64"), "a double skips integers on the way");
    Assert.That(Of(Bin(IrBinaryOp.Add, low, R(_y))), Is.EqualTo("v:f64"), "a float among them");
  });

  /// <summary>A number of 64 bits a double holds exactly is cut without a detour.</summary>
  [Test]
  public void AWideInteger_IsCutToAWord() {
    var wide = Bin(IrBinaryOp.And, new IrConvert(IrType.I64, R(_n)), C(IrType.I64, 0xFFFFFFFFFFFF));
    var module = Module([new IrDeclare(_v, Float(wide)), new IrReturn(Xor(Word(R(_v)), Word(R(_v))))]);
    Assert.That(IrTree.Nodes(Lowered(module).Functions[0].Body).Any(node => node.Type == IrType.F64), Is.False);
  }

  /// <summary>One conversion that is lost is outweighed by those the numbers before it save.</summary>
  [Test]
  public void ANumber_IsWeighedWithItsNeighbours() {
    var give = Own("g", IrType.F64, [_x], new IrDeclare(_v, Float(Bin(IrBinaryOp.And, Word(R(_x)), I(255)))), new IrReturn(R(_v)));
    var module = Module([new IrReturn(new IrConditional(Bin(IrBinaryOp.Less, Call("g", IrType.F64, Float(R(_n))), R(_y)), I(1), new IrConvert(IrType.I32, Call("g", IrType.F64, F64(7)), IrConversion.Trap)))], give);
    Assert.That(Shapes(module), Is.EqualTo("g(i32):i32"));
  }

  // ---- The backend ----------------------------------------------------------------------------

  [Test]
  public void NothingToDo_IsTheModuleItself() => Assert.Multiple(() => {
    var none = Module([new IrReturn(R(_n))]);
    Assert.That(CppWordNumbers.Run(none), Is.SameAs(none));
    Assert.That(() => CppWordNumbers.Run(null!), Throws.ArgumentNullException);
  });

  [Test]
  public void TheBackend_RunsItWithO0030() => Assert.Multiple(() => {
    var module = Module(_mixed, Mixes() with { IsPublic = true });
    string Emit(TargetPassOptions passes) => string.Concat(CppEmitter.Emit(CppEmitter.Legalize(module, () => throw new InvalidOperationException("no library"), CppProfile.Cpp20, FloatMode.Accurate, passes), CppProfile.Cpp20).Select(file => file.Content));
    var text = Emit(TargetPassOptions.Default);
    Assert.That(text, Does.Contain("static void g_words(std::array<std::int32_t, 2>& a) {").And.Contain("a[0] ^= a[1]").And.Contain("std::array<std::int32_t, 2> b = {n, 7}"));
    Assert.That(Emit(TargetPassOptions.None), Does.Not.Contain("g_words").And.Contain("std::vector<double>"));
  });

  /// <summary>One call that gives a copy an array of the heap does not keep those of the other calls there.</summary>
  [TestCase("words", "std::uint32_t")]
  [TestCase("whole", "std::int32_t")]
  public void ACopy_HasAnotherForTheArraysOfTheFrame(string kind, string number) => Assert.Multiple(() => {
    var bytes = IrType.Array(IrType.U8);
    var (p, q, r) = (L("p", bytes), L("q", bytes), L("r", bytes));
    var g = Own("g", IrType.I32, [p, _x], new IrReturn(Xor(new IrConvert(IrType.I32, At(p, I(0))), Xor(Word(R(_x)), Xor(Bin(IrBinaryOp.ShiftLeft, Word(R(_x)), I(1)), Bin(IrBinaryOp.ShiftLeft, Word(R(_x)), I(2))))))) with { IsPublic = true };
    var (given, argument) = kind == "words" ? (_y, (IrExpr)R(_y)) : (_n, Float(R(_n)));
    var local = Own("f", IrType.I32, [given], new IrDeclare(q, new IrNewArray(bytes, I(4))), new IrStore(R(q), I(0), C(IrType.U8, 5)), new IrReturn(Call("g", IrType.I32, R(q), argument))) with { IsPublic = true };
    var heap = Own("h", IrType.I32, [r, given], new IrReturn(Call("g", IrType.I32, R(r), argument))) with { IsPublic = true };
    string Emit(params IrFunction[] functions) => string.Concat(CppEmitter.Emit(CppEmitter.Legalize(new("M", functions), () => throw new InvalidOperationException("no library"), CppProfile.Cpp20), CppProfile.Cpp20).Select(file => file.Content));
    var (framed, shared) = ($"(const std::array<std::uint8_t, 4>& p, {number} x) {{", $"(const std::vector<std::uint8_t>& p, {number} x) {{");

    // All calls together.
    Assert.That(Emit(g, local), Does.Contain($"g_{kind}{framed}").And.Not.Contain("_frames"));
    // Told apart.
    var both = Emit(g, local, heap);
    Assert.That(both, Does.Contain($"g_{kind}{shared}").And.Contain($"g_{kind}_frames{framed}"));
    Assert.That(both, Does.Contain($"return g_{kind}_frames(q, ").And.Contain($"return g_{kind}(r, "));
    // Only on the heap.
    Assert.That(Emit(g, heap), Does.Contain($"g_{kind}{shared}").And.Not.Contain("_frames"));
  });

}
