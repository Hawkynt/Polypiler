using System;
using System.Collections.Generic;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Acceptance.IR;

/// <summary>
/// The modules of optional references (#1756): a function that makes a reference of one kind and
/// returns whether the optional it put it in holds none, and one that keeps a list in an optional.
/// </summary>
public static class OptionalReferenceModules {

  private static readonly IrType Ints = IrType.List(IrType.I32);

  /// <summary>The kinds of reference an optional holds, as the feature names them.</summary>
  public static IReadOnlyList<string> Kinds { get; } = ["map", "list", "array", "object", "string", "function"];

  /// <summary>The type of a kind and an expression that makes a reference of it.</summary>
  /// <param name="kind">One of <see cref="Kinds"/>.</param>
  /// <returns>The type and the expression.</returns>
  public static (IrType Type, IrExpr Made) Reference(string kind) {
    var map = IrType.Map(IrType.String, IrType.I32, MapOrder.Insertion);
    var callee = IrType.Function(IrType.I32, IrType.I32);
    var exception = IrType.Object(IrExceptionClass.Exception);
    return kind switch {
      "map" => (map, new IrCollection(IrCollectionOp.MapNew, map, [])),
      "list" => (Ints, new IrCollection(IrCollectionOp.ListNew, Ints, [])),
      "array" => (IrType.Array(IrType.I32), new IrNewArray(IrType.Array(IrType.I32), new IrConst(IrType.I32, 2))),
      "object" => (exception, new IrNew(exception, IrExceptionClass.Constructor(IrExceptionClass.Exception, 1), [new IrStrConst("held")])),
      "string" => (IrType.String, new IrStrConst("held")),
      "function" => (callee, new IrFunctionRef(callee, "G")),
      _ => throw new ArgumentException($"no reference of the kind '{kind}'", nameof(kind))
    };
  }

  /// <summary>
  /// <c>F(give)</c>, which puts a reference of the kind in an optional when <c>give</c> holds and none
  /// otherwise and returns whether it holds none, and <c>G(x)</c>, the function a function value names.
  /// </summary>
  /// <param name="kind">One of <see cref="Kinds"/>.</param>
  /// <returns>The module.</returns>
  public static IrModule SomeOrNone(string kind) {
    var (type, made) = Reference(kind);
    var optional = IrType.Optional(type);
    var give = new IrLocal("give", IrType.Bool);
    var held = new IrLocal("held", optional);
    var x = new IrLocal("x", IrType.I32);
    return new IrModule("M", [
      new IrFunction("F", true, IrType.Bool, [give], [held], new IrBlock([
        new IrDeclare(held, new IrConditional(new IrLocalRef(give), new IrSome(made), new IrNone(optional))),
        new IrReturn(new IrIsNone(new IrLocalRef(held)))])),
      new IrFunction("G", true, IrType.I32, [x], [], new IrBlock([new IrReturn(new IrLocalRef(x))]))]);
  }

  /// <summary><c>F()</c>: a list made optional, then given 7, and the first element of the unwrapped optional.</summary>
  /// <returns>The module.</returns>
  public static IrModule Aliased() {
    var list = new IrLocal("list", Ints);
    var held = new IrLocal("held", IrType.Optional(Ints));
    return new IrModule("M", [new IrFunction("F", true, IrType.I32, [], [list, held], new IrBlock([
      new IrDeclare(list, new IrCollection(IrCollectionOp.ListNew, Ints, [])),
      new IrDeclare(held, new IrSome(new IrLocalRef(list))),
      new IrExprStmt(new IrCollection(IrCollectionOp.ListAdd, IrType.Void, [new IrLocalRef(list), new IrConst(IrType.I32, 7)])),
      new IrReturn(new IrCollection(IrCollectionOp.ListGet, IrType.I32, [new IrUnwrap(new IrLocalRef(held)), new IrConst(IrType.I32, 0)]))]))]);
  }

  /// <summary>
  /// <c>F()</c>: an array of two made optional, then given 7 at index 0, and element 0 of the unwrapped
  /// optional; the aliasing proof of a backend without lists.
  /// </summary>
  /// <returns>The module.</returns>
  public static IrModule AliasedArray() {
    var ints = IrType.Array(IrType.I32);
    var array = new IrLocal("array", ints);
    var held = new IrLocal("held", IrType.Optional(ints));
    return new IrModule("M", [new IrFunction("F", true, IrType.I32, [], [array, held], new IrBlock([
      new IrDeclare(array, new IrNewArray(ints, new IrConst(IrType.I32, 2))),
      new IrDeclare(held, new IrSome(new IrLocalRef(array))),
      new IrStore(new IrLocalRef(array), new IrConst(IrType.I32, 0), new IrConst(IrType.I32, 7)),
      new IrReturn(new IrArrayLoad(new IrUnwrap(new IrLocalRef(held)), new IrConst(IrType.I32, 0)))]))]);
  }

  /// <summary>
  /// <c>F()</c>: an array of two made optional, then the variable given an array of five, and the length
  /// of the unwrapped optional - 2, because the optional holds the array, not the variable.
  /// </summary>
  /// <returns>The module.</returns>
  public static IrModule Rebound() {
    var ints = IrType.Array(IrType.I32);
    var array = new IrLocal("array", ints);
    var held = new IrLocal("held", IrType.Optional(ints));
    return new IrModule("M", [new IrFunction("F", true, IrType.I32, [], [array, held], new IrBlock([
      new IrDeclare(array, new IrNewArray(ints, new IrConst(IrType.I32, 2))),
      new IrDeclare(held, new IrSome(new IrLocalRef(array))),
      new IrAssign(array, new IrNewArray(ints, new IrConst(IrType.I32, 5))),
      new IrReturn(new IrArrayLength(new IrUnwrap(new IrLocalRef(held))))]))]);
  }

  /// <summary>
  /// <c>Made(give)</c>: an array of the one element 4 in an optional when <c>give</c> holds and none
  /// otherwise; <c>Count(given)</c>, the length of what <c>??</c> gives with an empty array as the
  /// fallback; and <c>Unwrapped(asked)</c>, the length of the unwrapped optional, which traps with
  /// <c>MissingValue</c> for none.
  /// </summary>
  /// <returns>The module.</returns>
  public static IrModule Coalesced() {
    var ints = IrType.Array(IrType.I32);
    var optional = IrType.Optional(ints);
    var give = new IrLocal("give", IrType.Bool);
    var made = new IrFunction("Made", true, optional, [give], [], new IrBlock([new IrReturn(new IrConditional(new IrLocalRef(give),
      new IrSome(new IrIntrinsic(IrIntrinsicOp.ArrayOf, ints, [new IrConst(IrType.I32, 4)])), new IrNone(optional)))]));
    var given = new IrLocal("given", IrType.Bool);
    var count = new IrFunction("Count", true, IrType.I32, [given], [], new IrBlock([
      new IrReturn(new IrArrayLength(new IrCoalesce(new IrCall("Made", optional, [new IrLocalRef(given)]), new IrNewArray(ints, new IrConst(IrType.I32, 0)))))]));
    var asked = new IrLocal("asked", IrType.Bool);
    var unwrapped = new IrFunction("Unwrapped", true, IrType.I32, [asked], [], new IrBlock([
      new IrReturn(new IrArrayLength(new IrUnwrap(new IrCall("Made", optional, [new IrLocalRef(asked)]))))]));
    return new IrModule("M", [made, count, unwrapped]);
  }

  /// <summary>
  /// <see cref="Coalesced"/> of a list: <c>Made(give)</c> a list of the one element 4 or none,
  /// <c>Count(given)</c> the count of <c>Made(given) ?? []</c>, <c>Unwrapped(asked)</c> the count of
  /// the unwrapped optional, and <c>Either(first, second)</c> whether <c>Made(first) ?? Made(second)</c>,
  /// an optional itself, holds none.
  /// </summary>
  /// <returns>The module.</returns>
  public static IrModule CoalescedList() {
    var optional = IrType.Optional(Ints);
    var give = new IrLocal("give", IrType.Bool);
    var list = new IrLocal("list", Ints);
    var made = new IrFunction("Made", true, optional, [give], [list], new IrBlock([
      new IrDeclare(list, new IrCollection(IrCollectionOp.ListNew, Ints, [])),
      new IrExprStmt(new IrCollection(IrCollectionOp.ListAdd, IrType.Void, [new IrLocalRef(list), new IrConst(IrType.I32, 4)])),
      new IrReturn(new IrConditional(new IrLocalRef(give), new IrSome(new IrLocalRef(list)), new IrNone(optional)))]));
    IrExpr Made(IrLocal flag) => new IrCall("Made", optional, [new IrLocalRef(flag)]);
    var given = new IrLocal("given", IrType.Bool);
    var count = new IrFunction("Count", true, IrType.I32, [given], [], new IrBlock([
      new IrReturn(new IrCollection(IrCollectionOp.ListCount, IrType.I32, [new IrCoalesce(Made(given), new IrCollection(IrCollectionOp.ListNew, Ints, []))]))]));
    var asked = new IrLocal("asked", IrType.Bool);
    var unwrapped = new IrFunction("Unwrapped", true, IrType.I32, [asked], [], new IrBlock([
      new IrReturn(new IrCollection(IrCollectionOp.ListCount, IrType.I32, [new IrUnwrap(Made(asked))]))]));
    var first = new IrLocal("first", IrType.Bool);
    var second = new IrLocal("second", IrType.Bool);
    var either = new IrFunction("Either", true, IrType.Bool, [first, second], [], new IrBlock([
      new IrReturn(new IrIsNone(new IrCoalesce(Made(first), Made(second))))]));
    return new IrModule("M", [made, count, unwrapped, either]);
  }

  /// <summary><c>F()</c> with one local of the type, which does nothing else.</summary>
  /// <param name="type">The type of the local.</param>
  /// <returns>The module.</returns>
  public static IrModule Holding(IrType type)
    => new("M", [new IrFunction("F", true, IrType.Void, [], [new IrLocal("x", type)], new IrBlock([new IrReturn(null)]))]);

}
