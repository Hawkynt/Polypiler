using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Polypiler.Core.IR;

namespace Polypiler.Backends.Testing;

/// <summary>
/// The cases of the union of a BigInt and a Number (#3015) every backend that writes it is checked on:
/// a value made of each member, its tag and its payloads, its comparison, and a list and an array of
/// such values of which one element is set to the Number 0, as <c>OpCodes.ClearArray</c> clears an Array of BigInts.
/// Every public function takes and returns <c>i32</c>, <c>f64</c> or <c>bool</c>.
/// </summary>
internal static class BigNumberUnionCases {

  /// <summary><c>union&lt;bigint, f64&gt;</c>.</summary>
  public static readonly IrType BigOrNumber = IrType.Union(IrType.BigInt, IrType.F64);

  /// <summary>The list of such values.</summary>
  public static readonly IrType List = IrType.List(BigOrNumber);

  /// <summary>The tag of the BigInt.</summary>
  public static readonly int Big = BigOrNumber.UnionType!.Members.ToList().IndexOf(IrType.BigInt);

  /// <summary>The tag of the Number.</summary>
  public static readonly int Number = BigOrNumber.UnionType!.Members.ToList().IndexOf(IrType.F64);

  private static readonly BigInteger _wide = BigInteger.One << 70;

  private static IrConst I(int value) => new(IrType.I32, value);

  private static IrConst F(double value) => new(IrType.F64, BitConverter.DoubleToInt64Bits(value));

  private static IrLocalRef R(IrLocal local) => new(local);

  private static IrExpr Is(IrLocal local, int value) => new IrBinary(IrBinaryOp.Equal, R(local), I(value));

  private static IrExpr Less(IrExpr left, IrExpr right) => new IrBinary(IrBinaryOp.Less, left, right);

  private static IrExpr Plus(IrExpr left, IrExpr right) => new IrBinary(IrBinaryOp.Add, left, right);

  private static IrCollection Op(IrCollectionOp op, IrType type, params IrExpr[] arguments) => new(op, type, arguments);

  private static IrFunction Public(string name, IrType returns, IrLocal[] parameters, IrExpr result)
    => new(name, true, returns, parameters, [], new IrBlock([new IrReturn(result)]));

  private static IrCall Made(IrLocal which) => new("Make", BigOrNumber, [R(which)]);

  /// <summary>The BigInt 2^70 shifted back to 1024, as an <c>i32</c>, so that a runner prints it plainly.</summary>
  private static IrExpr High(IrExpr big) => new IrConvert(IrType.I32, new IrBinary(IrBinaryOp.Divide, big, new IrBigConst(BigInteger.One << 60)), IrConversion.Wrap);

  /// <summary>A list of <paramref name="count"/> values of the BigInt 5, whose element <paramref name="cleared"/> is then the Number 0 when the list has one.</summary>
  private static IEnumerable<IrStmt> Filled(IrLocal list, IrLocal index, IrLocal count, IrLocal cleared) => [
    new IrDeclare(list, Op(IrCollectionOp.ListNew, List)),
    new IrDeclare(index, I(0)),
    new IrFor(Less(R(index), R(count)), new IrBlock([new IrExprStmt(Op(IrCollectionOp.ListAdd, IrType.Void, R(list), new IrUnionOf(BigOrNumber, Big, new IrBigConst(5))))]),
      new IrBlock([new IrAssign(index, Plus(R(index), I(1)))])),
    new IrIf(Less(R(cleared), R(count)), new IrBlock([new IrExprStmt(Op(IrCollectionOp.ListSet, IrType.Void, R(list), R(cleared), new IrUnionOf(BigOrNumber, Number, F(0))))]), null)
  ];

  /// <summary>The array of such values, as a JavaScript Array that never grows is; a new one holds the BigInt 0 in every element.</summary>
  public static readonly IrType Array = IrType.Array(BigOrNumber);

  /// <summary>An array of <paramref name="count"/> values of the BigInt 5, whose element <paramref name="cleared"/> is then the Number 0 when the array has one.</summary>
  private static IEnumerable<IrStmt> ArrayFilled(IrLocal array, IrLocal index, IrLocal count, IrLocal cleared) => [
    new IrDeclare(array, new IrNewArray(Array, R(count))),
    new IrDeclare(index, I(0)),
    new IrFor(Less(R(index), R(count)), new IrBlock([new IrStore(R(array), R(index), new IrUnionOf(BigOrNumber, Big, new IrBigConst(5)))]),
      new IrBlock([new IrAssign(index, Plus(R(index), I(1)))])),
    new IrIf(Less(R(cleared), R(count)), new IrBlock([new IrStore(R(array), R(cleared), new IrUnionOf(BigOrNumber, Number, F(0)))]), null)
  ];

  /// <summary>The functions of the cases over an array, rather than a list.</summary>
  private static IEnumerable<IrFunction> ArrayFunctions() {
    var (array, index, count, cleared, sum) = (new IrLocal("a", Array), new IrLocal("i", IrType.I32), new IrLocal("n", IrType.I32), new IrLocal("k", IrType.I32), new IrLocal("s", IrType.I32));
    yield return new IrFunction("ArrayTags", true, IrType.I32, [count, cleared], [array, index, sum], new IrBlock([
      .. ArrayFilled(array, index, count, cleared),
      new IrDeclare(sum, I(0)),
      new IrAssign(index, I(0)),
      new IrFor(Less(R(index), new IrArrayLength(R(array))), new IrBlock([
        new IrAssign(sum, Plus(R(sum), new IrBinary(IrBinaryOp.ShiftLeft, new IrUnionTagOf(new IrArrayLoad(R(array), R(index))), R(index))))
      ]), new IrBlock([new IrAssign(index, Plus(R(index), I(1)))])),
      new IrReturn(R(sum))
    ]));

    var (fresh, length, at) = (new IrLocal("a", Array), new IrLocal("n", IrType.I32), new IrLocal("j", IrType.I32));
    yield return new IrFunction("FreshTag", true, IrType.I32, [length, at], [fresh], new IrBlock([
      new IrDeclare(fresh, new IrNewArray(Array, R(length))),
      new IrReturn(new IrUnionTagOf(new IrArrayLoad(R(fresh), R(at))))
    ]));
    var (fresh2, length2, at2) = (new IrLocal("a", Array), new IrLocal("n", IrType.I32), new IrLocal("j", IrType.I32));
    yield return new IrFunction("FreshBig", true, IrType.I32, [length2, at2], [fresh2], new IrBlock([
      new IrDeclare(fresh2, new IrNewArray(Array, R(length2))),
      new IrReturn(new IrConvert(IrType.I32, new IrUnionValue(new IrArrayLoad(R(fresh2), R(at2)), Big), IrConversion.Wrap))
    ]));

    var (array2, index2, count2, cleared2, read) = (new IrLocal("a", Array), new IrLocal("i", IrType.I32), new IrLocal("n", IrType.I32), new IrLocal("k", IrType.I32), new IrLocal("j", IrType.I32));
    yield return new IrFunction("ArrayBig", true, IrType.I32, [count2, cleared2, read], [array2, index2], new IrBlock([
      .. ArrayFilled(array2, index2, count2, cleared2),
      new IrReturn(new IrConvert(IrType.I32, new IrUnionValue(new IrArrayLoad(R(array2), R(read)), Big), IrConversion.Wrap))
    ]));
  }

  private static IrExpr FromBig(int value) => new IrUnionOf(BigOrNumber, Big, new IrBigConst(value));

  private static IrExpr FromNumber(double value) => new IrUnionOf(BigOrNumber, Number, F(value));

  /// <summary>
  /// The elements as they move: a list literal in which one element is inserted and the first removed, its copy
  /// to an array and the list made of that, looped over; and an array literal, read at an index.
  /// </summary>
  private static IEnumerable<IrFunction> MovedFunctions() {
    var (place, list, copy, again, element, tags) = (new IrLocal("i", IrType.I32), new IrLocal("l", List), new IrLocal("a", Array), new IrLocal("m", List), new IrLocal("e", BigOrNumber), new IrLocal("t", IrType.I32));
    yield return new IrFunction("MovedTags", true, IrType.I32, [place], [list, copy, again, element, tags], new IrBlock([
      new IrDeclare(list, Op(IrCollectionOp.ListOf, List, FromBig(5), FromNumber(0), FromBig(7))),
      new IrExprStmt(Op(IrCollectionOp.ListInsert, IrType.Void, R(list), R(place), FromNumber(2.5))),
      new IrExprStmt(Op(IrCollectionOp.ListRemoveAt, IrType.Void, R(list), I(0))),
      new IrDeclare(copy, Op(IrCollectionOp.ListCopyToArray, Array, R(list))),
      new IrExprStmt(Op(IrCollectionOp.ListClear, IrType.Void, R(list))),
      new IrDeclare(again, Op(IrCollectionOp.ListFromArray, List, R(copy))),
      new IrStore(R(copy), I(0), FromBig(1)),
      new IrDeclare(tags, new IrArrayLength(R(copy))),
      new IrForEachCollection(R(again), EnumerationMode.Live, element, null, new IrBlock([
        new IrAssign(tags, Plus(new IrBinary(IrBinaryOp.Multiply, R(tags), I(10)), new IrUnionTagOf(R(element))))
      ])),
      new IrReturn(R(tags))
    ]));

    var (literal, at) = (new IrLocal("a", Array), new IrLocal("j", IrType.I32));
    yield return new IrFunction("LiteralNumber", true, IrType.F64, [at], [literal], new IrBlock([
      new IrDeclare(literal, new IrIntrinsic(IrIntrinsicOp.ArrayOf, Array, [FromBig(5), FromNumber(0.5)])),
      new IrReturn(new IrUnionValue(new IrArrayLoad(R(literal), R(at)), Number))
    ]));
  }

  /// <summary>The module of the cases.</summary>
  public static IrModule Module() {
    var which = new IrLocal("which", IrType.I32);
    var (a, b) = (new IrLocal("a", IrType.I32), new IrLocal("b", IrType.I32));
    var make = new IrFunction("Make", false, BigOrNumber, [which], [], new IrBlock([
      new IrIf(Is(which, 0), new IrBlock([new IrReturn(new IrUnionOf(BigOrNumber, Big, new IrBigConst(_wide)))]), null),
      new IrReturn(new IrUnionOf(BigOrNumber, Number, F(2.5)))
    ]));

    var (list, index, count, cleared, sum) = (new IrLocal("l", List), new IrLocal("i", IrType.I32), new IrLocal("n", IrType.I32), new IrLocal("k", IrType.I32), new IrLocal("s", IrType.I32));
    var tags = new IrFunction("ClearedTags", true, IrType.I32, [count, cleared], [list, index, sum], new IrBlock([
      .. Filled(list, index, count, cleared),
      new IrDeclare(sum, I(0)),
      new IrAssign(index, I(0)),
      new IrFor(Less(R(index), Op(IrCollectionOp.ListCount, IrType.I32, R(list))), new IrBlock([
        new IrAssign(sum, Plus(R(sum), new IrBinary(IrBinaryOp.ShiftLeft, new IrUnionTagOf(Op(IrCollectionOp.ListGet, BigOrNumber, R(list), R(index))), R(index))))
      ]), new IrBlock([new IrAssign(index, Plus(R(index), I(1)))])),
      new IrReturn(R(sum))
    ]));

    var (list2, index2, count2, cleared2, read) = (new IrLocal("l", List), new IrLocal("i", IrType.I32), new IrLocal("n", IrType.I32), new IrLocal("k", IrType.I32), new IrLocal("j", IrType.I32));
    var element = Op(IrCollectionOp.ListGet, BigOrNumber, R(list2), R(read));
    var readBig = new IrFunction("ClearedBig", true, IrType.I32, [count2, cleared2, read], [list2, index2], new IrBlock([
      .. Filled(list2, index2, count2, cleared2),
      new IrReturn(new IrConvert(IrType.I32, new IrUnionValue(element, Big), IrConversion.Wrap))
    ]));

    var (list3, index3, count3, cleared3, read3) = (new IrLocal("l", List), new IrLocal("i", IrType.I32), new IrLocal("n", IrType.I32), new IrLocal("k", IrType.I32), new IrLocal("j", IrType.I32));
    var readNumber = new IrFunction("ClearedNumber", true, IrType.F64, [count3, cleared3, read3], [list3, index3], new IrBlock([
      .. Filled(list3, index3, count3, cleared3),
      new IrReturn(new IrUnionValue(Op(IrCollectionOp.ListGet, BigOrNumber, R(list3), R(read3)), Number))
    ]));

    return new IrModule("BigUnions", [
      make,
      Public("BigTag", IrType.I32, [which], new IrUnionTagOf(Made(which))),
      Public("BigHigh", IrType.I32, [which], High(new IrUnionValue(Made(which), Big))),
      Public("BigNumber", IrType.F64, [which], new IrUnionValue(Made(which), Number)),
      Public("BigSame", IrType.Bool, [a, b], new IrBinary(IrBinaryOp.Equal, Made(a), Made(b))),
      Public("BigDiffers", IrType.Bool, [a, b], new IrBinary(IrBinaryOp.NotEqual, Made(a), Made(b))),
      tags,
      readBig,
      readNumber,
      .. ArrayFunctions(),
      .. MovedFunctions()
    ]);
  }

  /// <summary>
  /// Every call of the cases: each member of the maker, the comparisons, and the lists of no element,
  /// of one and of eight, cleared at their first, inside, at their last element and past their end; and the elements moved between lists and arrays.
  /// </summary>
  public static IReadOnlyList<(string Function, int[] Arguments)> Calls() {
    var calls = new List<(string, int[])>();
    foreach (var function in new[] { "BigTag", "BigHigh", "BigNumber" })
      calls.AddRange([(function, [0]), (function, [1])]);

    foreach (var function in new[] { "BigSame", "BigDiffers" })
      calls.AddRange([(function, [0, 0]), (function, [0, 1]), (function, [1, 1])]);

    calls.AddRange([("ClearedTags", [0, 0]), ("ClearedTags", [1, 0]), ("ClearedTags", [1, 1]), ("ClearedTags", [8, 0]), ("ClearedTags", [8, 3]), ("ClearedTags", [8, 7]), ("ClearedTags", [8, 8])]);
    calls.AddRange([("ClearedBig", [8, 3, 2]), ("ClearedBig", [8, 3, 3]), ("ClearedBig", [8, 8, 7])]);
    calls.AddRange([("ClearedNumber", [8, 3, 3]), ("ClearedNumber", [8, 3, 2])]);
    calls.AddRange([("ArrayTags", [0, 0]), ("ArrayTags", [1, 0]), ("ArrayTags", [8, 3]), ("ArrayTags", [8, 8])]);
    calls.AddRange([("ArrayBig", [8, 3, 2]), ("ArrayBig", [8, 3, 3])]);
    calls.AddRange([("FreshTag", [1, 0]), ("FreshTag", [8, 7]), ("FreshBig", [8, 0])]);
    calls.AddRange([("MovedTags", [0]), ("MovedTags", [1]), ("MovedTags", [3]), ("LiteralNumber", [0]), ("LiteralNumber", [1])]);
    return calls;
  }

}
