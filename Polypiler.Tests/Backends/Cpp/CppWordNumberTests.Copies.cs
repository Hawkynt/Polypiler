using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>Copies of arrays, whose elements are numbers of their own (#4351).</summary>
public sealed partial class CppWordNumberTests {

  /// <summary>A map, which keeps the arrays it is given as they are.</summary>
  private static readonly IrLocal _k = L("k", IrType.Map(IrType.I32, IrType.Array(IrType.F64), MapOrder.Insertion));

  private static IrIntrinsic View(IrExpr viewed, params IrExpr[] range) => new(IrIntrinsicOp.ViewOf, IrType.Span(IrType.F64), [viewed, .. range]);

  private static IrIntrinsic Copy(IrExpr view) => new(IrIntrinsicOp.ViewToArray, _array, [view]);

  private static IrExprStmt Kept(IrExpr array) => new(List(IrCollectionOp.MapPut, IrType.Void, R(_k), List(IrCollectionOp.MapCount, IrType.I32, R(_k)), array));

  private static IrStmt Loop(int count, params IrStmt[] body) => Block(new IrDeclare(_i, I(0)), new IrFor(Bin(IrBinaryOp.Less, R(_i), I(count)), Block(body), Block(new IrAssign(_i, Bin(IrBinaryOp.Add, R(_i), I(1))))));

  /// <summary>Works on the words of an array in a loop, so that they are worth a conversion of the array.</summary>
  private static IrStmt Mixed(IrLocal array, IrType? word = null) => Loop(9, new IrStore(R(array), I(1), Float(Word(At(array, I(0))) is var read && word == IrType.U32 ? Unsigned(Xor(read, Word(At(array, I(1))))) : Xor(read, Word(At(array, I(1)))))));

  /// <summary>The variables of <c>f</c> and the functions made for the copies, by their types.</summary>
  private static string Copied(IrModule module) {
    var lowered = Lowered(module);
    return string.Join(", ", lowered.Functions[0].Locals.Where(local => local != _i && local != _k).Select(local => $"{local.Name}:{local.Type}"))
      + string.Concat(lowered.Functions.Where(function => function.Name.StartsWith("$converted", StringComparison.Ordinal)).Select(function => $"; {function.Parameters[0].Type}->{function.ReturnType}"));
  }

  private static string Copied(params IrStmt[] body) => Copied(Module(body));

  /// <summary>A copy others keep holds floats, the array it is made of words: they are converted on the way.</summary>
  [TestCase("i32")]
  [TestCase("u32")]
  public void WhatACopyIsKeptAs_LeavesTheSourceItsWords(string word) => Assert.Multiple(() => {
    var isUnsigned = word == "u32";
    IrStmt[] Of(IrExpr copy) => [new IrDeclare(_k, List(IrCollectionOp.MapNew, _k.Type)), new IrDeclare(_a, ArrayOf(isUnsigned ? Float(Unsigned(R(_n))) : Float(R(_n)), F64(7))), Mixed(_a, isUnsigned ? IrType.U32 : null), Kept(copy), new IrReturn(Word(Half(new IrArrayLoad(List(IrCollectionOp.MapGet, _array, R(_k), I(0)), I(1)))))];
    Assert.That(Copied(Of(Copy(View(R(_a))))), Is.EqualTo($"a:{word}[]; {word}[]->f64[]"));
    // The array itself is one with what is kept, and so is a slice, whose elements nobody converts.
    Assert.That(Copied(Of(R(_a))), Is.EqualTo("a:f64[]"));
    Assert.That(Copied(Of(Copy(View(R(_a), I(0), I(2))))), Is.EqualTo("a:f64[]"));
  });

  /// <summary>The other way round: an array of any numbers, given by a caller, whose copy only words are read of.</summary>
  [Test]
  public void ACopyOfAnyNumbers_IsOneOfWords() => Assert.Multiple(() => {
    var numbers = ArrayOf(R(_y), F64(0.5), F64(double.NaN));
    var fraction = new IrReturn(new IrConditional(Bin(IrBinaryOp.Less, At(_a, I(0)), F64(0.25)), I(3), Word(At(_b, I(1)))));
    Assert.That(Copied(new IrDeclare(_a, numbers), new IrDeclare(_b, Copy(View(R(_a)))), Mixed(_b), fraction), Is.EqualTo("a:f64[], b:i32[]; f64[]->i32[]").Or.EqualTo("a:f64[], b:u32[]; f64[]->u32[]"));
    // Read as what it is, the copy stays one of floats.
    Assert.That(Copied(new IrDeclare(_a, numbers), new IrDeclare(_b, Copy(View(R(_a)))), Mixed(_b), new IrReturn(new IrConditional(Bin(IrBinaryOp.Less, At(_b, I(1)), F64(0.25)), I(3), I(4)))), Is.EqualTo("a:f64[], b:f64[]"));
    // One read of the copy is not worth a conversion of all elements.
    Assert.That(Copied(new IrDeclare(_a, numbers), new IrDeclare(_b, Copy(View(R(_a)))), new IrReturn(Word(At(_b, I(1))))), Is.EqualTo("a:f64[], b:f64[]"));
  });

  /// <summary>Where both hold words, the copy is what it was, and a type both fit is one.</summary>
  [Test]
  public void ACopyOfWords_IsNotConverted() => Assert.Multiple(() => {
    IrStmt[] Of(IrExpr first, IrType? word) => [new IrDeclare(_a, ArrayOf(first, F64(7))), new IrDeclare(_b, Copy(View(R(_a)))), Mixed(_b, word), new IrReturn(Xor(Word(At(_b, I(1))), Word(At(_a, I(0)))))];
    Assert.That(Copied(Of(Float(R(_n)), null)), Is.EqualTo("a:i32[], b:i32[]"));
    Assert.That(Copied(Of(Float(Unsigned(R(_n))), IrType.U32)), Is.EqualTo("a:u32[], b:u32[]"));
    Assert.That(Copied(Of(F64(5), IrType.U32)), Is.EqualTo("a:u32[], b:u32[]"), "5 and 7 are of both types");
  });

  [Test]
  public void AListAndAnArray_AreCopiedToEachOther() => Assert.Multiple(() => {
    var numbers = List(IrCollectionOp.ListNew, _list);
    IrStmt Added(IrExpr value) => new IrExprStmt(List(IrCollectionOp.ListAdd, IrType.Void, R(_l), value));
    var half = new IrReturn(new IrConditional(Bin(IrBinaryOp.Less, List(IrCollectionOp.ListGet, IrType.F64, R(_l), I(0)), F64(0.25)), I(3), Word(At(_a, I(1)))));
    Assert.That(Copied(new IrDeclare(_l, numbers), Added(R(_y)), Added(F64(3)), new IrDeclare(_a, List(IrCollectionOp.ListCopyToArray, _array, R(_l))), Mixed(_a), half), Does.Match(@"^l:list<f64>, a:([iu]32)\[\]; list<f64>->\1\[\]$"));
    IrStmt[] Kept(params IrStmt[] rest) => [new IrDeclare(_a, ArrayOf(Float(R(_n)), F64(3))), Mixed(_a), new IrDeclare(_l, List(IrCollectionOp.ListFromArray, _list, R(_a))), .. rest];
    Assert.That(Copied(Kept(Added(R(_y)), new IrReturn(new IrConditional(Bin(IrBinaryOp.Less, List(IrCollectionOp.ListGet, IrType.F64, R(_l), I(2)), F64(0.25)), I(3), I(4))))), Is.EqualTo("a:i32[], l:list<f64>; i32[]->f64[]"));
  });

  /// <summary>The function a frontend writes to copy bytes into an array of numbers gives each call the array it asks for, and goes where nobody calls it.</summary>
  [TestCase(true, 1)]
  [TestCase(false, 1)]
  [TestCase(true, 3)]
  public void WidenedBytes_AreWhatTheCallIsAskedFor(bool isWhile, int kept) {
    var bytes = L("p", IrType.Array(IrType.U8));
    var condition = Bin(IrBinaryOp.Less, R(_i), new IrArrayLength(R(bytes)));
    IrStmt store = new IrStore(R(_b), R(_i), Float(new IrArrayLoad(R(bytes), R(_i)))), step = new IrAssign(_i, Bin(IrBinaryOp.Add, R(_i), I(1)));
    var widen = Own("$widen0", _array, [bytes], new IrDeclare(_b, new IrNewArray(_array, new IrArrayLength(R(bytes)))), new IrDeclare(_i, I(0)), isWhile ? new IrWhile(condition, Block(store, step)) : new IrFor(condition, Block(store), Block(step)), new IrReturn(R(_b)));
    var given = L("q", bytes.Type);
    IrCall Widened() => Call("$widen0", _array, R(given));
    IrStmt[] Of(params IrStmt[] more) => [new IrDeclare(given, new IrIntrinsic(IrIntrinsicOp.ArrayOf, given.Type, [new IrConvert(IrType.U8, R(_n)), C(IrType.U8, 200)])), new IrDeclare(_k, List(IrCollectionOp.MapNew, _k.Type)), .. more, new IrDeclare(_a, Widened()), Mixed(_a), new IrReturn(Word(At(_a, I(1))))];
    var alone = Lowered(Module(Of(), widen));
    var both = Lowered(Module(Of([.. Enumerable.Range(0, kept).Select(_ => Kept(Widened()))]), widen));
    Assert.Multiple(() => {
      Assert.That(alone.Functions.Skip(1).Select(function => $"{function.Name}:{function.ReturnType}"), Is.EqualTo(new[] { "$converted0:i32[]" }));
      Assert.That(both.Functions.Skip(1).Select(function => $"{function.Name}:{function.ReturnType}"), Is.EqualTo(new[] { "$widen0:f64[]", "$converted0:i32[]" }));
      Assert.That(both.Functions[0].Locals, Does.Contain(L("a", IrType.Array(IrType.I32))));
    });
  }

  /// <summary>Words widened to numbers only words are read of stay the words they are: no function copies them, and one that is made there is not copied at all.</summary>
  [Test]
  public void WidenedWords_AreACopyWithoutAFunction() {
    var words = L("p", IrType.Array(IrType.I32));
    var widen = Own("$widen0", _array, [words], new IrDeclare(_b, new IrNewArray(_array, new IrArrayLength(R(words)))), new IrDeclare(_i, I(0)),
      new IrFor(Bin(IrBinaryOp.Less, R(_i), new IrArrayLength(R(words))), Block(new IrStore(R(_b), R(_i), Float(new IrArrayLoad(R(words), R(_i))))), Block(new IrAssign(_i, Bin(IrBinaryOp.Add, R(_i), I(1))))), new IrReturn(R(_b)));
    var given = L("q", words.Type);
    var made = new IrIntrinsic(IrIntrinsicOp.ArrayOf, words.Type, [R(_n), I(7)]);
    (string Functions, IrExpr? Copy) Of(IrExpr source) {
      var lowered = Lowered(Module([new IrDeclare(given, made), new IrDeclare(_a, Call("$widen0", _array, source)), Mixed(_a), new IrReturn(Word(At(_a, I(1))))], widen));
      return (string.Join(",", lowered.Functions.Select(function => function.Name)), lowered.Functions[0].Body.Statements.OfType<IrDeclare>().Single(declare => declare.Local.Name == "a").Initializer);
    }

    var (functions, copy) = Of(R(given));
    Assert.Multiple(() => {
      Assert.That(functions, Is.EqualTo("f"));
      Assert.That(copy is IrIntrinsic { Op: IrIntrinsicOp.ViewToArray, Arguments: [IrIntrinsic { Op: IrIntrinsicOp.ViewOf, Arguments: [IrLocalRef { Local: var copied }] } view] } whole && copied == given && view.Type.Element == IrType.I32 && whole.Type == words.Type, Is.True);
      Assert.That(Of(made).Copy, Is.SameAs(made));
      Assert.That(Of(new IrNull(words.Type)).Copy, Is.TypeOf<IrIntrinsic>(), "a copy of nothing throws, it is no null");
    });
  }

  /// <summary>Functions that do something else than to copy: the array they return is one for all their callers.</summary>
  [TestCase("another length")]
  [TestCase("another start")]
  [TestCase("another index")]
  [TestCase("another step")]
  [TestCase("another result")]
  [TestCase("a computed element")]
  [TestCase("a constant")]
  [TestCase("reaches its end")]
  [TestCase("more statements")]
  [TestCase("two parameters")]
  [TestCase("public")]
  public void AFunctionThatDoesMore_IsNoCopy(string what) {
    var (bytes, other) = (L("p", IrType.Array(IrType.U8)), L("o", IrType.I32));
    var length = new IrArrayLength(R(bytes));
    var read = new IrArrayLoad(R(bytes), what == "another index" ? Bin(IrBinaryOp.And, R(_i), I(1)) : R(_i));
    IrExpr value = what switch { "a computed element" => Float(Xor(new IrConvert(IrType.I32, read), I(1))), "a constant" => F64(4), _ => Float(read) };
    IrStmt store = new IrStore(R(_b), R(_i), value);
    var copy = Own("g", _array, what == "two parameters" ? [bytes, other] : [bytes],
      new IrDeclare(_b, new IrNewArray(_array, what == "another length" ? I(2) : length)), new IrDeclare(_i, I(what == "another start" ? 1 : 0)),
      new IrFor(Bin(what == "reaches its end" ? IrBinaryOp.LessOrEqual : IrBinaryOp.Less, R(_i), what == "reaches its end" ? Bin(IrBinaryOp.Subtract, length, I(1)) : length), what == "more statements" ? Block(store, store) : Block(store), Block(new IrAssign(_i, Bin(IrBinaryOp.Add, R(_i), I(what == "another step" ? 2 : 1))))),
      new IrReturn(what == "another result" ? ArrayOf(F64(1), F64(2)) : R(_b))) with { IsPublic = what == "public" };
    var bits = new IrIntrinsic(IrIntrinsicOp.ArrayOf, bytes.Type, [new IrConvert(IrType.U8, R(_n)), C(IrType.U8, 200)]);
    var call = Call("g", _array, what == "two parameters" ? [bits, I(3)] : [bits]);
    var module = Module([new IrDeclare(_k, List(IrCollectionOp.MapNew, _k.Type)), Kept(call), new IrDeclare(_a, call), Mixed(_a), new IrReturn(Word(At(_a, I(1))))], copy);
    var lowered = Lowered(module);
    Assert.That(lowered.Functions.Select(function => function.Name), Has.None.StartsWith("$converted"));
  }

  /// <summary>What is made to be copied has no other name: there is one type for both and no function between them.</summary>
  [Test]
  public void ACopyOfANewArray_IsThatArray() => Assert.Multiple(() => {
    Assert.That(Copied(new IrDeclare(_l, List(IrCollectionOp.ListFromArray, _list, ArrayOf(Float(R(_n)), F64(4)))), new IrReturn(Word(List(IrCollectionOp.ListGet, IrType.F64, R(_l), I(1))))), Is.EqualTo("l:list<i32>"));
    Assert.That(Copied(new IrDeclare(_a, ArrayOf(Float(R(_n)), F64(4))), new IrDeclare(_l, List(IrCollectionOp.ListFromArray, _list, Copy(View(R(_a))))), new IrReturn(Xor(Word(At(_a, I(0))), Word(List(IrCollectionOp.ListGet, IrType.F64, R(_l), I(0)))))), Is.EqualTo("a:i32[], l:list<i32>"));
  });

  [Test]
  public void ViewsOfAnArray_ShowItsWords() => Assert.Multiple(() => {
    var slice = new IrIntrinsic(IrIntrinsicOp.Slice, IrType.Span(IrType.F64), [View(R(_b)), I(1), I(2)]);
    IrStmt Do(IrIntrinsicOp op, params IrExpr[] arguments) => new IrExprStmt(new IrIntrinsic(op, IrType.Void, arguments));
    IrStmt[] Of(IrStmt first, IrExpr last) => [new IrDeclare(_a, new IrNewArray(_array, I(2))), new IrDeclare(_b, new IrNewArray(_array, I(3))), first, new IrStore(R(_a), I(1), Float(R(_n))), Do(IrIntrinsicOp.ViewCopy, View(R(_a)), slice), new IrReturn(Xor(last, Word(At(_b, I(2)))))];
    Assert.That(Copied(Of(Do(IrIntrinsicOp.ViewFill, View(R(_a)), F64(9)), Word(At(_a, I(0))))), Is.EqualTo("a:i32[], b:i32[]"));
    Assert.That(Copied(Of(Do(IrIntrinsicOp.ViewFill, View(R(_a), I(1)), Float(Word(R(_y)))), Word(new IrArrayLoad(Copy(slice), I(0))))), Is.EqualTo("a:i32[], b:i32[]"));
    // A view that has a name of its own is not followed.
    var named = L("s", IrType.Span(IrType.F64));
    Assert.That(Copied(new IrDeclare(_a, ArrayOf(Float(R(_n)), F64(4))), new IrDeclare(named, View(R(_a))), Do(IrIntrinsicOp.ViewFill, R(named), F64(3)), Mixed(_a), new IrReturn(Word(At(_a, I(0))))), Is.EqualTo("a:f64[], s:span<f64>"));
  });

  [Test]
  public void AnArrayABlockGives_IsOneOfWords() {
    var block = new IrBlockValue(Block(new IrDeclare(_a, ArrayOf(Float(R(_n)), F64(4))), new IrStore(R(_a), I(1), Float(Word(At(_a, I(0)))))), R(_a));
    var module = Module([new IrDeclare(_b, block), new IrReturn(Xor(Word(At(_b, I(0))), Word(At(_b, I(1)))))]);
    Assert.That(Copied(module with { Functions = [module.Functions[0] with { Locals = [_a, _b] }] }), Is.EqualTo("a:i32[], b:i32[]"));
  }

  /// <summary>The name of a function that is there already is left to it, and two copies of one kind share theirs.</summary>
  [Test]
  public void TheFunctionOfACopy_TakesAFreeName() {
    var again = Copy(View(R(_a)));
    var module = Module([new IrDeclare(_k, List(IrCollectionOp.MapNew, _k.Type)), new IrDeclare(_a, ArrayOf(Float(R(_n)), F64(7))), Mixed(_a), Kept(again), Mixed(_a), Kept(again), new IrReturn(Word(At(_a, I(1))))], Own("$converted0", IrType.Void, []));
    Assert.That(Lowered(module).Functions.Select(function => $"{function.Name}:{function.ReturnType}"), Is.EqualTo(new[] { "f:i32", "$converted0:void", "$converted1:f64[]" }));
  }

}
