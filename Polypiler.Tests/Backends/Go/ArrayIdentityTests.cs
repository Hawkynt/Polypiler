using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Go;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Backends.Go;

/// <summary>
/// The identity of two arrays in Go (#3001): the addresses of their first elements, and room for one element
/// in every array of a type the module compares, since Go gives arrays without elements one address.
/// <c>be-go-array-identity.feature</c> compares what the packages compute with node.
/// </summary>
[TestFixture]
public sealed class ArrayIdentityTests {

  private static readonly IrType _ints = IrType.Array(IrType.I32);
  private static readonly IrType _bytes = IrType.Array(IrType.U8);
  private static readonly IrLocal _a = new("a", _ints);
  private static readonly IrLocal _b = new("b", _ints);
  private static readonly IrLocal _n = new("n", IrType.I32);
  private static readonly IrLocal _m = new("m", IrType.I32);

  private static IrExpr Read(IrLocal local) => new IrLocalRef(local);

  private static IrExpr Number(int value) => new IrConst(IrType.I32, value);

  private static IrFunction Compares(IrType? type = null) {
    var (a, b) = (new IrLocal("a", type ?? _ints), new IrLocal("b", type ?? _ints));
    return GoIr.Function("same", IrType.Bool, [a, b], new IrReturn(new IrReferenceEquals(Read(a), Read(b))));
  }

  /// <summary>The body of a function that returns an array, in a module that compares arrays of integers.</summary>
  private static string Made(IrExpr array, string? profile = null, params IrLocal[] parameters) {
    var text = GoIr.Emit(new IrModule("M", [GoIr.Function("f", array.Type, parameters, new IrReturn(array)), Compares()]), profile);
    return text.Split("func F(")[1].Split("\n}")[0];
  }

  [Test]
  public void TwoArrays_AreComparedByTheirFirstElements() {
    var text = GoIr.Emit(new IrModule("M", [Compares(), Compares() with { Name = "again" }]));
    Assert.That(text, Does.Contain("return plySameInt32s(a, b)"));
    Assert.That(text.Split("func plySameInt32s"), Has.Length.EqualTo(2), "one comparison for a type");
    Assert.That(text, Does.Contain("""
      func plySameInt32s(a, b []int32) bool {
      	if cap(a) > 0 && cap(b) > 0 {
      		return &a[:1][0] == &b[:1][0]
      	}
      	if cap(a) == 0 && cap(b) == 0 && a != nil && b != nil {
      		panic("identity of two empty arrays")
      	}
      	return a == nil && b == nil
      }
      """.ReplaceLineEndings("\n")));
  }

  [Test]
  public void TheNullTest_ComparesWithNilAndLeavesTheArraysAsTheyAre() {
    var test = GoIr.Function("isNull", IrType.Bool, [_a], new IrReturn(new IrReferenceEquals(Read(_a), new IrNull(_ints))));
    var made = GoIr.Function("f", _ints, [_n], new IrReturn(new IrNewArray(_ints, Read(_n))));
    var text = GoIr.Emit(new IrModule("M", [test, made]));
    Assert.That(text, Does.Contain("return a == nil").And.Contain("return make([]int32, n)").And.Not.Contain("plySame"));
  }

  [Test]
  public void ALength_ThatMayBeZeroLeavesRoomForOneElement() => Assert.Multiple(() => {
    Assert.That(Made(new IrNewArray(_ints, Read(_n)), null, _n), Does.Contain("return make([]int32, n, max(n, 1))"));
    Assert.That(Made(new IrNewArray(_ints, Read(_n)), "go1.20", _n), Does.Contain("return make([]int32, n, plyMaxInt32(n, 1))"));
    Assert.That(Made(new IrNewArray(_ints, Number(0))), Does.Contain("return make([]int32, 0, 1)"));
    Assert.That(Made(new IrNewArray(_ints, Number(1))), Does.Contain("return make([]int32, 1)"));
    Assert.That(Made(new IrNewArray(_bytes, Read(_n)), null, _n), Does.Contain("return make([]uint8, n)"), "arrays of another type");
  });

  [Test]
  public void AComputedLength_IsEvaluatedOnce() {
    var text = Made(new IrNewArray(_ints, new IrBinary(IrBinaryOp.Add, Read(_n), Read(_m))), null, _n, _m);
    Assert.That(text, Does.Match(@"(\w+) := n \+ \w+\n\treturn make\(\[\]int32, \1, max\(\1, 1\)\)"));
  }

  [Test]
  public void ArraysWithoutElements_HaveRoomForOne() {
    Assert.That(Made(new IrIntrinsic(IrIntrinsicOp.ArrayOf, _ints, [])), Does.Contain("return make([]int32, 0, 1)"));
    Assert.That(Made(new IrIntrinsic(IrIntrinsicOp.ArrayOf, _ints, [Number(7)])), Does.Contain("return []int32{7}"));
    Assert.That(Made(new IrIntrinsic(IrIntrinsicOp.ArrayOf, _bytes, [])), Does.Contain("return []uint8{}"), "arrays of another type");
    var tables = GoIr.Emit(new IrModule("M", [Compares()]) { Constants = [new("none", _ints, []), new("few", _ints, [1, 2]), new("bytes", _bytes, [])] });
    Assert.That(tables, Does.Contain("var none = make([]int32, 0, 1)").And.Contain("var bytes = []uint8{}"));
    Assert.That(tables, Does.Match(@"var few = \[\]int32\{\s*1, 2,?\s*\}"));
  }

  [Test]
  public void ACopy_HasRoomForOneElement() {
    var view = new IrLocal("v", IrType.ReadOnlySpan(IrType.I32));
    var list = new IrLocal("l", IrType.List(IrType.I32));
    var copy = new IrCollection(IrCollectionOp.ListCopyToArray, _ints, [Read(list)]);
    Assert.That(Made(new IrIntrinsic(IrIntrinsicOp.ViewToArray, _ints, [Read(view)]), null, view), Does.Contain("return append(make([]int32, 0, 1), v...)"));
    Assert.That(Made(copy, null, list), Does.Contain("return append(make([]int32, 0, 1), *l...)"));
    Assert.That(GoIr.Emit(GoIr.Returning(_ints, [list], copy)), Does.Contain("return slices.Clone(*l)"), "a module that compares none");
  }

  [Test]
  public void ArraysOfElementsWithoutASize_AreRefused() {
    IrStructType Holding(string name, params IrField[] fields) => new(name, fields);
    var empty = Holding("Empty");
    var nested = Holding("Nested", new IrField("Inner", IrType.Struct(empty), false));
    var sized = Holding("Sized", new IrField("Value", IrType.I32, false));
    string[] Of(IrStructType structure) => [.. GoIr.Problems(new IrModule("M", [Compares(IrType.Array(IrType.Struct(structure)))]) { Types = [empty, nested, sized] })];
    Assert.Multiple(() => {
      Assert.That(Of(empty), Has.Some.Contains("identity of two"));
      Assert.That(Of(nested), Has.Some.Contains("identity of two"));
      Assert.That(Of(sized), Is.Empty);
    });
  }

  /// <summary>Two arrays of variants (#4230) are slices of <c>any</c> (#4392), one array where they share their first element.</summary>
  [Test]
  public void ArraysOfVariants_AreSlicesOfAny() {
    var (a, b) = (new IrLocal("a", IrType.Array(IrType.Variant)), new IrLocal("b", IrType.Array(IrType.Variant)));
    var text = GoIr.Emit(GoIr.Returning(IrType.Bool, [a, b], new IrReferenceEquals(new IrLocalRef(a), new IrLocalRef(b))));
    Assert.That(text, Does.Contain("func F(a, b []any) bool {").And.Contain("return plySameVariants(a, b)"));
  }

}
