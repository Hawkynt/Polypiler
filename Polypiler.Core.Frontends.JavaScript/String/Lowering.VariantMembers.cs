using System.Collections.Generic;
using System.Linq;
using Acornima.Ast;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.JavaScript;

/// <summary>
/// Members of a variant (#4185), dispatched on its tag as ECMA-262 §13.3.2 reads a property of the value ToObject makes of it: of a
/// string what a string gives, of a Number, a Boolean or a BigInt, whose wrappers have no index and no <c>length</c>, <c>undefined</c>,
/// and a method only a String has the TypeError of a call of <c>undefined</c> (§7.3.13); <c>undefined</c> and <c>null</c> throw the
/// TypeError of every read.
/// </summary>
internal sealed partial class Lowering {

  private readonly Dictionary<(IrType Type, string Message), string> _typeErrors = [];

  /// <summary>
  /// A call of the function of the module that throws a TypeError with a message where a value of a type is expected: it never
  /// returns, so it stands in a conditional as the side that throws.
  /// </summary>
  private IrCall TypeErrorOf(IrType type, string message) {
    if (!this._typeErrors.TryGetValue((type, message), out var name)) {
      name = $"$typeError{this._typeErrors.Count}";
      this._typeErrors[(type, message)] = name;
      this.Callbacks.Add(new IrFunction(name, false, type, [], [], new IrBlock([
        new IrThrow(new IrNew(IrType.Object(IrExceptionClass.NullReferenceException), IrExceptionClass.Constructor(IrExceptionClass.NullReferenceException, 1), [new IrStrConst(message)]))])));
    }

    return new IrCall(name, type, []);
  }

  private static IrExpr HasTag(IrExpr variant, IrVariantTag tag) => new IrBinary(IrBinaryOp.Equal, new IrVariantTagOf(variant), I32((int)tag));

  private static IrExpr IsAbsentTag(IrExpr variant) => new IrBinary(IrBinaryOp.LogicalOr, HasTag(variant, IrVariantTag.Undefined), HasTag(variant, IrVariantTag.Null));

  private static readonly IrVariantOf _undefinedValue = new(IrVariantTag.Undefined, null);

  /// <summary>An indexed read or the length of a variant: a variant, the code unit or the length of a string, else <c>undefined</c>.</summary>
  private IrExpr VariantMember(MemberExpression member) {
    var steps = new List<IrStmt>();
    var held = this.Once(this.Expression(member.Object), steps);
    var text = new IrVariantValue(held, IrVariantTag.String) { IsTested = true };
    IrExpr read;
    if (member.Computed) {
      // The key is evaluated before the read, which throws only then (§13.3.3 EvaluatePropertyAccessWithExpressionKey).
      // A double that is no integer - a fraction, a NaN, 2^32 - names no code unit, so the test reads it before it is made an int32.
      var index = this.Index(member.Property);
      index = index is IrConvert { Contract: IrConversion.Trap, Operand: var number } checking ? checking with { Operand = this.Once(number, steps) } : this.Once(index, steps);
      var (inside, _, at) = this.Guarded(held, index, _ => Str(IrIntrinsicOp.StrLength, IrType.I32, text));
      read = new IrConditional(inside, new IrVariantOf(IrVariantTag.String, Str(IrIntrinsicOp.StrFromCodeUnit, _str, Str(IrIntrinsicOp.StrCodeUnitAt, IrType.U16, text, Signed(at)))), _undefinedValue);
    } else {
      read = new IrVariantOf(IrVariantTag.F64, new IrConvert(IrType.F64, Str(IrIntrinsicOp.StrLength, IrType.I32, text)));
    }

    var value = new IrConditional(HasTag(held, IrVariantTag.String), read,
      new IrConditional(IsAbsentTag(held), this.TypeErrorOf(IrType.Variant, $"Cannot read properties of undefined or null (reading '{types.Text(member.Property)}')"), _undefinedValue));
    return steps.Count == 0 ? value : new IrBlockValue(new IrBlock(steps), value);
  }

  /// <summary>
  /// A method of a variant: <c>toString</c> the text of any kind but the absent ones, a method of a string what it gives on the
  /// string and the TypeError on every other kind. The arguments are evaluated only on the string's side, so one with an effect,
  /// which JavaScript evaluates before it finds the method missing, is refused by name.
  /// </summary>
  private IrExpr VariantMethod(CallExpression call, MemberExpression callee, string method) {
    if (call.Arguments.Any(argument => Contains(argument, part => part is CallExpression or NewExpression or UpdateExpression or AssignmentExpression or AwaitExpression or YieldExpression)))
      throw this.Unsupported(call, "a method of a variant with an argument that has an effect");

    var steps = new List<IrStmt>();
    var held = this.Once(this.Expression(callee.Object), steps);
    IrExpr value;
    if (method == "toString") {
      if (call.Arguments.Count != 0)
        throw this.Unsupported(call, "toString of a variant with a radix");

      value = new IrConditional(IsAbsentTag(held), this.TypeErrorOf(_str, $"Cannot read properties of undefined or null (reading 'toString')"), this.Helper(Semantics.JsHelpers.ToString, _str, held));
    } else {
      this._substitutes[callee.Object] = new IrVariantValue(held, IrVariantTag.String) { IsTested = true };
      IrExpr side;
      try {
        side = this.Method(call, callee, method);
      } finally {
        this._substitutes.Remove(callee.Object);
      }

      value = new IrConditional(HasTag(held, IrVariantTag.String), side, this.TypeErrorOf(side.Type, $"{types.Text(callee)} is not a function"));
    }

    return steps.Count == 0 ? value : new IrBlockValue(new IrBlock(steps), value);
  }

}
