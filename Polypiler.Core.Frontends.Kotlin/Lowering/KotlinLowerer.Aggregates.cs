using System;
using System.Collections.Generic;
using Polypiler.Core.Frontends.Kotlin.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Kotlin.Lowering;

/// <summary>
/// One value of many: <c>average()</c> of numbers, the searches, the extremes and the sorted lists of arrays,
/// <c>reduce</c> and <c>reduceOrNull</c>, and the element or the value with the least or greatest key. Arrays are
/// read where they are; only the sorted ones become a list, as the library's do.
/// </summary>
internal sealed partial class KotlinLowerer {

  #region Arrays

  /// <summary>The members of an array that give one value of its elements or a sorted list; <see langword="null"/> where the call is none of them.</summary>
  private IrExpr? ArrayAggregate(string name, IrExpr receiver, KCall call) {
    if (call.Trailing is not null)
      return null;

    var type = receiver.Type;
    var element = type.Element!;
    var isChar = this.IsCharArray(receiver);
    switch (name, call.Arguments.Count) {
      case ("average", 0) when element.IsSigned || element.IsFloat:
        return this.Average(receiver);
      // Kotlin has withdrawn the searches of floating-point arrays, whose NaN and zeros they would compare as no one expects.
      case ("indexOf" or "lastIndexOf" or "contains", 1) when !element.IsFloat: {
        var value = this.Coerce(this.Expression(call.Arguments[0], element), element, call.Arguments[0]);
        return name == "contains" ? this.ArrayContains(receiver, value) : new IrCall(this.ArrayIndexOf(type, name == "lastIndexOf"), IrType.I32, [receiver, value]);
      }
      case ("max" or "min" or "maxOrNull" or "minOrNull", 0) when element.IsNumeric && element.EnumType is null: {
        var orNull = name.EndsWith("OrNull", StringComparison.Ordinal);
        IrExpr extreme = new IrCall(this.ArrayExtreme(type, name.StartsWith("max", StringComparison.Ordinal), orNull), orNull ? IrType.Optional(element) : element, [receiver]);
        return isChar ? this.Char(extreme) : extreme;
      }
      case ("sorted" or "sortedDescending" or "max" or "min" or "maxOrNull" or "minOrNull", 0):
        if (isChar)
          this.RequireChars(call, "a list");

        return this.NaturalOrder(name, new IrCollection(IrCollectionOp.ListFromArray, IrType.List(element), [receiver]), call.Arguments, call);
      default:
        return null;
    }
  }

  /// <summary><c>array.contains(x)</c> and <c>x in array</c>.</summary>
  private IrExpr ArrayContains(IrExpr array, IrExpr value)
    => new IrBinary(IrBinaryOp.GreaterOrEqual, new IrCall(this.ArrayIndexOf(array.Type, false), IrType.I32, [array, value]), Integer(0));

  /// <summary>The function of <c>indexOf(x)</c> or <c>lastIndexOf(x)</c> of an array: the first or the last index of an element equal to it, -1 for none.</summary>
  private string ArrayIndexOf(IrType type, bool last) => this.Helper($"{(last ? "lastIndexOf" : "indexOf")} {type}", IrType.I32, [new IrLocal("array", type), new IrLocal("value", type.Element!)], parameters => {
    var (array, value) = (Local(parameters[0]), Local(parameters[1]));
    var index = new IrLocal("index", IrType.I32);
    return [
      new IrDeclare(index, last ? new IrBinary(IrBinaryOp.Subtract, new IrArrayLength(array), Integer(1)) : Integer(0)),
      new IrFor(last ? new IrBinary(IrBinaryOp.GreaterOrEqual, Local(index), Integer(0)) : new IrBinary(IrBinaryOp.Less, Local(index), new IrArrayLength(array)),
        new IrBlock([new IrIf(this.Same(value, new IrArrayLoad(array, Local(index)), type.Element!), new IrBlock([new IrReturn(Local(index))]), null)]),
        new IrBlock([new IrAssign(index, new IrBinary(last ? IrBinaryOp.Subtract : IrBinaryOp.Add, Local(index), Integer(1)))])),
      new IrReturn(Integer(-1))
    ];
  });

  /// <summary>
  /// The function of <c>max()</c>, <c>min()</c>, <c>maxOrNull()</c> or <c>minOrNull()</c> of an array of numbers: of
  /// floating-point ones as <c>Math.max</c> and <c>Math.min</c> fold them, NaN where any element is; an empty array
  /// gives null, or for <c>max</c> and <c>min</c> a <c>NoSuchElementException</c>.
  /// </summary>
  private string ArrayExtreme(IrType type, bool largest, bool orNull) {
    var element = type.Element!;
    var result = orNull ? IrType.Optional(element) : element;
    // The IR compares integers of 32 bits and more, in which a Byte or a Short is the same value.
    var wide = element.IsInteger && element.Bits < 32 ? IrType.I32 : element;
    return this.Helper($"{(largest ? "max" : "min")}{(orNull ? "OrNull" : "")} {type}", result, [new IrLocal("array", type)], parameters => {
      var array = Local(parameters[0]);
      var (best, index) = (new IrLocal("best", element), new IrLocal("index", IrType.I32));
      var next = new IrArrayLoad(array, Local(index));
      IrStmt step = element.IsFloat
        ? new IrAssign(best, Extreme(largest ? IrIntrinsicOp.Max : IrIntrinsicOp.Min, Local(best), next))
        : new IrIf(new IrBinary(largest ? IrBinaryOp.Greater : IrBinaryOp.Less, Widen(next, wide), Widen(Local(best), wide)), new IrBlock([new IrAssign(best, next)]), null);
      return [
        new IrIf(new IrBinary(IrBinaryOp.Equal, new IrArrayLength(array), Integer(0)), new IrBlock([orNull ? new IrReturn(new IrNone(result)) : NoElement()]), null),
        new IrDeclare(best, new IrArrayLoad(array, Integer(0))),
        new IrDeclare(index, Integer(1)),
        new IrFor(new IrBinary(IrBinaryOp.Less, Local(index), new IrArrayLength(array)), new IrBlock([step]),
          new IrBlock([new IrAssign(index, new IrBinary(IrBinaryOp.Add, Local(index), Integer(1)))])),
        new IrReturn(orNull ? new IrSome(Local(best)) : Local(best))
      ];
    });
  }

  /// <summary>The <c>NoSuchElementException</c> without a message that the library throws where there is no element.</summary>
  private static IrStmt NoElement() => new IrThrow(new IrNew(IrType.Object(IrExceptionClass.KeyNotFoundException), IrExceptionClass.Constructor(IrExceptionClass.KeyNotFoundException, 0), []));

  #endregion

  #region Average

  /// <summary><c>average()</c> of an array, a list or a set of numbers: the elements added in their order as <c>Double</c>, divided by their number; NaN for none.</summary>
  private IrExpr Average(IrExpr receiver) {
    var type = receiver.Type;
    var name = this.Helper($"average {type}", IrType.F64, [new IrLocal("numbers", type)], parameters => {
      var numbers = Local(parameters[0]);
      var sum = new IrLocal("sum", IrType.F64);
      var size = type.IsArray ? new IrArrayLength(numbers) : Count(numbers);
      IrStmt Add(IrExpr number) => new IrAssign(sum, new IrBinary(IrBinaryOp.Add, Local(sum), number.Type == IrType.F64 ? number : new IrConvert(IrType.F64, number)));
      var body = new List<IrStmt> {
        new IrIf(new IrBinary(IrBinaryOp.Equal, size, Integer(0)), new IrBlock([new IrReturn(new IrConst(IrType.F64, JavaDoubleNaN))]), null),
        new IrDeclare(sum, new IrConst(IrType.F64, 0))
      };
      if (type.IsArray) {
        var index = new IrLocal("index", IrType.I32);
        body.Add(new IrDeclare(index, Integer(0)));
        body.Add(new IrFor(new IrBinary(IrBinaryOp.Less, Local(index), new IrArrayLength(numbers)), new IrBlock([Add(new IrArrayLoad(numbers, Local(index)))]),
          new IrBlock([new IrAssign(index, new IrBinary(IrBinaryOp.Add, Local(index), Integer(1)))])));
      } else {
        var number = new IrLocal("number", type.Element!);
        body.Add(new IrForEachCollection(numbers, EnumerationMode.Checked, number, null, new IrBlock([Add(Local(number))])));
      }

      body.Add(new IrReturn(new IrBinary(IrBinaryOp.Divide, Local(sum), new IrConvert(IrType.F64, size))));
      return [.. body];
    });
    return new IrCall(name, IrType.F64, [receiver]);
  }

  #endregion

  #region Loops with a lambda

  /// <summary>
  /// <c>reduce { a, b -> … }</c> and <c>reduceOrNull { a, b -> … }</c>: the first element, then the lambda's value of
  /// what came out so far and each later one; an empty receiver gives <c>UnsupportedOperationException</c>, or null.
  /// </summary>
  private IrExpr Reduced(KMember member, KCall call, KLambda lambda, IrType element, bool isChar, List<IrStmt> statements) {
    var name = member.Name;
    if (isChar)
      this.RequireChars(call, name);

    if (!element.IsOptionalUnderlying)
      throw Refuse(KotlinFrontend.Function, call, $"{name} of {this.Spelled(element)} elements is outside the imported subset");

    var type = this.ReducedType(call, lambda, element, isChar);
    var result = IrType.Optional(type);
    // A number starts as 0 beside a flag; anything else has no value to start with but none.
    var flagged = type.IsNumeric && type.EnumType is null || type == IrType.Bool;
    var accumulator = this.NewLocal("accumulator", flagged ? type : result);
    if (isChar)
      this._charLocals.Add(accumulator);

    IrLocal? any = null;
    statements.Add(new IrDeclare(accumulator, flagged ? new IrConst(type, 0) : new IrNone(result)));
    if (flagged) {
      any = this.NewLocal("seen", IrType.Bool);
      statements.Add(new IrDeclare(any, new IrConst(IrType.Bool, 0)));
    }

    IrExpr Empty() => any is null ? new IrIsNone(Local(accumulator)) : Not(Local(any));
    IrExpr Current() => any is null ? new IrUnwrap(Local(accumulator)) { IsTested = true } : Local(accumulator);
    IrStmt Take(IrExpr value) => new IrAssign(accumulator, any is null ? new IrSome(value) : value);
    this.Each(member.Receiver, statements, (value, _, body) => {
      var first = new List<IrStmt> { Take(this.Coerce(value, type, call)) };
      if (any is not null)
        first.Add(new IrAssign(any, new IrConst(IrType.Bool, 1)));

      var later = new List<IrStmt>();
      var next = this.Inline(lambda, name, [Current(), this.Held(value, isChar)], type, later)!;
      later.Add(Take(Local(next)));
      body.Add(new IrIf(Empty(), new IrBlock(first), new IrBlock(later)));
    });
    if (name == "reduceOrNull")
      return any is null ? Local(accumulator) : new IrConditional(Local(any), new IrSome(Local(accumulator)), new IrNone(result));

    var source = this.RangeOf(member.Receiver) is not null ? "collection" : this.ProbedType(member.Receiver) switch { { IsArray: true } => "array", { IsString: true } => "char sequence", _ => "collection" };
    statements.Add(new IrIf(Empty(), new IrBlock([new IrThrow(this.NewException(IrExceptionClass.NotSupportedException, $"Empty {source} can't be reduced."))]), null));
    return Current();
  }

  /// <summary>The type <c>reduce</c> gives: the first of its type arguments, else that of the elements, or the class above it the lambda gives.</summary>
  private IrType ReducedType(KCall call, KLambda lambda, IrType element, bool isChar) {
    var type = call.TypeArguments is [var declared, ..] ? this.TypeOf(declared) : this.InferResult(lambda, [element, element], "reduce", isChar);
    // A throw or a return in the lambda's last place has no type of its own.
    if (type == IrType.Void)
      return element;

    return type == element || type.IsObject && element.IsObject && element.IsAssignableTo(type) ? type
      : throw Refuse(KotlinFrontend.Function, lambda, $"reduce of {this.Spelled(element)} elements to {this.An(type)} is outside the imported subset");
  }

  /// <summary>
  /// <c>maxOf</c>, <c>minOf</c>, <c>maxBy</c>, <c>minBy</c>, <c>maxByOrNull</c> and <c>minByOrNull</c>: the greatest or the
  /// least value of the lambda, or the first element that has it. The values of <c>maxOf</c> and <c>minOf</c> that are
  /// floating-point fold as <c>Math.max</c> and <c>Math.min</c> do, NaN where any is; every other order is that of <c>compareTo</c>,
  /// NaN above every number and -0.0 below 0.0.
  /// </summary>
  private IrExpr Extremes(KMember member, KCall call, KLambda lambda, IrType element, IrType type, bool isChar, List<IrStmt> statements) {
    var name = member.Name;
    // maxBy and minBy give the element itself and throw on an empty receiver, as maxOf does (#4196).
    var orNull = name.EndsWith("OrNull", StringComparison.Ordinal);
    var chooses = orNull || name is "maxBy" or "minBy";
    var greater = name.StartsWith("max", StringComparison.Ordinal);
    var ordinal = type == IrType.Bool || type.EnumType is not null;
    if (ordinal ? !chooses : !type.IsNumeric && !type.IsString)
      throw Refuse(KotlinFrontend.Function, lambda, $"{name} of {this.Spelled(type)} values is outside the imported subset");

    if (chooses && !element.IsOptionalUnderlying)
      throw Refuse(KotlinFrontend.Function, call, $"{name} of {this.Spelled(element)} elements is outside the imported subset");

    var folds = type.IsFloat && !chooses;
    // What the keys are compared as: the integer that orders a floating-point number, a truth value or an enum entry, else the key itself.
    var order = ordinal || type.IsFloat && chooses ? KeyOf(type) : type;
    var best = this.NewLocal("best", order);
    statements.Add(new IrDeclare(best, order.IsString ? new IrStrConst("") : new IrConst(order, 0)));
    var any = this.NewLocal("seen", IrType.Bool);
    statements.Add(new IrDeclare(any, new IrConst(IrType.Bool, 0)));
    // The element chosen so far, none before the first: minBy and maxBy unwrap it once the receiver had one.
    IrLocal? chosen = null;
    if (chooses) {
      chosen = this.NewLocal("chosen", IrType.Optional(element));
      statements.Add(new IrDeclare(chosen, new IrNone(IrType.Optional(element))));
      if (isChar)
        this._charLocals.Add(chosen);
    }

    this.Each(member.Receiver, statements, (value, _, body) => {
      var held = this.Held(value, isChar);
      IrExpr key = Local(this.Inline(lambda, name, [held], type, body)!);
      var seen = new IrAssign(any, new IrConst(IrType.Bool, 1));
      if (folds) {
        body.Add(new IrIf(Local(any), new IrBlock([new IrAssign(best, Extreme(greater ? IrIntrinsicOp.Max : IrIntrinsicOp.Min, Local(best), key))]), new IrBlock([new IrAssign(best, key), seen])));
        return;
      }

      if (order != type) {
        var ordered = this.NewLocal("order", order);
        body.Add(new IrDeclare(ordered, type.IsFloat ? new IrCall(this.FloatOrder(type), order, [key]) : type == IrType.Bool ? new IrConditional(key, Integer(1), Integer(0)) : Ordinal(key)));
        key = Local(ordered);
      }

      var op = greater ? IrBinaryOp.Greater : IrBinaryOp.Less;
      var wide = order.Bits < 32 ? order.IsSigned ? IrType.I32 : IrType.U32 : order;
      var better = order.IsString
        ? new IrBinary(op, new IrIntrinsic(IrIntrinsicOp.StrCompareOrdinal, IrType.I32, [key, Local(best)]), Integer(0))
        : new IrBinary(op, Widen(key, wide), Widen(Local(best), wide));
      var take = new List<IrStmt> { new IrAssign(best, key), seen };
      if (chosen is not null)
        take.Add(new IrAssign(chosen, new IrSome(held)));

      body.Add(new IrIf(new IrBinary(IrBinaryOp.LogicalOr, Not(Local(any)), better), new IrBlock(take), null));
    });
    if (orNull)
      return Local(chosen!);

    statements.Add(new IrIf(Not(Local(any)), new IrBlock([new IrThrow(this.NewException(IrExceptionClass.KeyNotFoundException, "Collection is empty."))]), null));
    return chosen is null ? Local(best) : new IrUnwrap(Local(chosen)) { IsTested = true };
  }

  #endregion

}
