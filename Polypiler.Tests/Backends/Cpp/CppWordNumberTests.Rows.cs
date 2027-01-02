using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>The numbers of arrays and lists in arrays and lists (#4842).</summary>
public sealed partial class CppWordNumberTests {

  private static readonly IrType _rows = IrType.List(IrType.Array(IrType.F64));
  private static readonly IrType _table2 = IrType.Array(IrType.Array(IrType.F64));
  private static readonly IrLocal _keys = L("k", IrType.List(IrType.Array(IrType.F64)));
  private static readonly IrLocal _grid = L("m", IrType.Array(IrType.Array(IrType.F64)));

  private static IrExprStmt Push(IrExpr list, IrExpr value) => new(List(IrCollectionOp.ListAdd, IrType.Void, list, value));

  private static IrCollection Row(IrExpr rows, int index) => List(IrCollectionOp.ListGet, _array, rows, I(index));

  /// <summary>Reads two numbers of the first row as words.</summary>
  private static IrReturn MixedRow(IrExpr rows) => new(Xor(Word(new IrArrayLoad(Row(rows, 0), I(0))), Word(new IrArrayLoad(Row(rows, 0), I(1)))));

  private static IrDeclare Keys(params IrExpr[] rows) => new(_keys, List(IrCollectionOp.ListOf, _rows, rows));

  [Test]
  public void TheRowsOfAListOrAnArray_HoldIntegers() => Assert.Multiple(() => {
    Assert.That(Locals(Keys(ArrayOf(Float(R(_n)), F64(7))), MixedRow(R(_keys))), Is.EqualTo("k:list<i32[]>"));
    Assert.That(Locals(Keys(ArrayOf(R(_y), F64(7))), MixedRow(R(_keys))), Is.EqualTo("k:list<u32[]>"), "only words are read");
    // Appended, inserted and set; no row at first.
    Assert.That(Locals(Keys(), Push(R(_keys), ArrayOf(Float(R(_n)), F64(7))), new IrExprStmt(List(IrCollectionOp.ListInsert, IrType.Void, R(_keys), I(0), ArrayOf(F64(3), F64(4)))),
      new IrExprStmt(List(IrCollectionOp.ListSet, IrType.Void, R(_keys), I(1), ArrayOf(F64(5), F64(6)))), MixedRow(R(_keys))), Is.EqualTo("k:list<i32[]>"));
    // An array of arrays: a missing row, one stored, one read into a variable and written there.
    Assert.That(Locals(new IrDeclare(_grid, new IrNewArray(_table2, I(3))), new IrStore(R(_grid), I(1), ArrayOf(Float(R(_n)), F64(7))), new IrDeclare(_a, new IrArrayLoad(R(_grid), I(1))),
      new IrStore(R(_a), I(0), Float(Xor(Word(At(_a, I(1))), R(_n)))), new IrReturn(Word(new IrArrayLoad(new IrArrayLoad(R(_grid), I(1)), I(0))))), Is.EqualTo("m:i32[][], a:i32[]"));
    // Three levels.
    var deep = L("d", IrType.List(_rows));
    Assert.That(Locals(new IrDeclare(deep, List(IrCollectionOp.ListOf, deep.Type, List(IrCollectionOp.ListOf, _rows, ArrayOf(Float(R(_n)), F64(7))))), MixedRow(List(IrCollectionOp.ListGet, _rows, R(deep), I(0)))), Is.EqualTo("d:list<list<i32[]>>"));
  });

  [TestCase(2147483647.0, "i32")]
  [TestCase(2147483648.0, "u32")]
  [TestCase(4294967295.0, "u32")]
  [TestCase(4294967296.0, "f64")]
  [TestCase(-1.0, "i32")]
  [TestCase(-0.0, "f64")]
  [TestCase(0.5, "f64")]
  public void OneNumberDecidesForAllRows(double value, string expected) {
    var compared = new IrIf(Bin(IrBinaryOp.Less, new IrArrayLoad(Row(R(_keys), 0), I(0)), R(_y)), Block(new IrReturn(I(1))), null);
    Assert.That(Locals(Keys(ArrayOf(F64(1), F64(7)), ArrayOf(F64(2), F64(value))), compared, MixedRow(R(_keys)), new IrReturn(I(0))), Is.EqualTo($"k:list<{expected}[]>"));
  }

  [Test]
  public void RowsAreOneWithWhatTheyGoTo() => Assert.Multiple(() => {
    // Through a function that reads a row and one that makes one, as round keys are.
    var next = Own("next", _array, [_a, _i], new IrReturn(ArrayOf(Float(Xor(Word(At(_a, I(1))), R(_i))), At(_a, I(0)))));
    var made = Own("made", _rows, [_x], Keys(ArrayOf(R(_x), F64(9))), Push(R(_keys), Call("next", _array, Row(R(_keys), 0), I(3))), new IrReturn(R(_keys))) with { Locals = [_keys] };
    var module = Module([new IrDeclare(_keys, Call("made", _rows, Float(R(_n)))), new IrReturn(Xor(Word(new IrArrayLoad(Row(R(_keys), 1), I(0))), Word(new IrArrayLoad(Row(R(_keys), 0), I(0)))))], made, next);
    Assert.That(Locals(module), Is.EqualTo("k:list<i32[]>"));
    Assert.That(Shapes(module), Is.EqualTo("made(i32):list<i32[]>; next(i32[], i32):i32[]"));

    var holder = new Holder(_rows);
    Assert.That(holder.Becomes([holder.Write(List(IrCollectionOp.ListOf, _rows, ArrayOf(Float(R(_n)), F64(7)))), MixedRow(holder.Read)]), Is.EqualTo("list<i32[]>"));
    var table = new IrGlobal("K", _rows, List(IrCollectionOp.ListOf, _rows, ArrayOf(F64(6), F64(7)), ArrayOf(F64(8), F64(9))));
    Assert.That(Globals(Tabled([table], [MixedRow(new IrGlobalRef(table))])), Is.EqualTo("K:list<i32[]>"));
  });

  [Test]
  public void ACopyOfTheRowsHasThem_AndACopyOfOneIsItsOwn() => Assert.Multiple(() => {
    var copied = L("c", _rows);
    Assert.That(Locals(Keys(ArrayOf(Float(R(_n)), F64(7))), new IrDeclare(_grid, List(IrCollectionOp.ListCopyToArray, _table2, R(_keys))), new IrDeclare(copied, List(IrCollectionOp.ListFromArray, _rows, R(_grid))), MixedRow(R(copied))), Is.EqualTo("k:list<i32[]>, m:i32[][], c:list<i32[]>"));
    Assert.That(Locals(Keys(ArrayOf(F64(0.5), F64(7))), new IrDeclare(copied, List(IrCollectionOp.ListFromArray, _rows, List(IrCollectionOp.ListCopyToArray, _table2, R(_keys)))), new IrIf(Bin(IrBinaryOp.Less, new IrArrayLoad(Row(R(copied), 0), I(0)), R(_y)), Block(new IrReturn(I(1))), null), MixedRow(R(copied))), Is.EqualTo("k:list<f64[]>, c:list<f64[]>"), "a fraction in a shared row");
    // A copy of a row is converted where it is kept as what it was.
    Assert.That(Locals(Keys(ArrayOf(Float(R(_n)), F64(7))), new IrDeclare(_b, Copy(View(Row(R(_keys), 0)))), new IrStore(R(_b), I(0), F64(0.5)), new IrIf(Bin(IrBinaryOp.Less, At(_b, I(0)), R(_y)), Block(new IrReturn(I(1))), null),
      Loop(9, new IrStore(Row(R(_keys), 0), I(1), Float(Xor(Word(new IrArrayLoad(Row(R(_keys), 0), I(0))), Word(new IrArrayLoad(Row(R(_keys), 0), I(1))))))), MixedRow(R(_keys))), Does.StartWith("k:list<i32[]>, b:f64[]"));
  });

  [Test]
  public void RowsSomethingElseSees_Stay() => Assert.Multiple(() => {
    var lambda = IrLambda.Of([], IrType.I32, [], Block(new IrReturn(Word(new IrArrayLoad(Row(R(_keys), 0), I(1))))));
    Assert.That(Locals(Keys(ArrayOf(Float(R(_n)), F64(7))), new IrDeclare(_i, new IrInvoke(IrType.I32, lambda, [])), new IrReturn(Xor(R(_i), Word(new IrArrayLoad(Row(R(_keys), 0), I(0)))))), Is.EqualTo("k:list<f64[]>, i:i32"), "a closure");
    Assert.That(Locals(Keys(ArrayOf(Float(R(_n)), F64(7))), new IrForEachCollection(R(_keys), EnumerationMode.Checked, _a, null, Block(new IrStore(R(_a), I(0), F64(0.5)))), MixedRow(R(_keys))), Does.StartWith("k:list<f64[]>"), "a loop over the rows");
    Assert.That(Locals(Keys(ArrayOf(Float(R(_n)), F64(7))), new IrIf(new IrReferenceEquals(Row(R(_keys), 0), Row(R(_keys), 0)), Block(MixedRow(R(_keys))), null), new IrReturn(I(0))), Is.EqualTo("k:list<f64[]>"), "compared");
  });

}
