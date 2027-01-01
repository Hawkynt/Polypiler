using System.Collections.Generic;
using System.Linq;
using Acornima;
using Acornima.Ast;
using Polypiler.Core.Frontends.JavaScript.Inference;
using Polypiler.Core.Frontends.JavaScript.Semantics;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.JavaScript;

/// <summary>
/// Numbers and truth values to text and back by the rules of ECMA-262: the constructs
/// <see cref="JavaScriptNumberTextApi"/> lists. A number joined to text, a template hole,
/// <c>String(x)</c> and <c>x.toString()</c> are <c>Number::toString</c>; <c>toString(radix)</c> of a
/// proven integer writes its digits with a minus sign; <c>toFixed</c> rounds the exact value, a tie
/// up; <c>Number(s)</c>, <c>+s</c>, <c>parseFloat</c> and <c>parseInt</c> parse as ECMA-262 does. What
/// depends on the locale or a format of its own - <c>toPrecision</c>, <c>toExponential</c>,
/// <c>toLocaleString</c> - is refused by name.
/// </summary>
internal sealed partial class Lowering {

  /// <summary>Whether a call is of a global function of a name that no local, constant or function of the file hides.</summary>
  private bool IsGlobal(CallExpression call, string name)
    => call.Callee is Identifier identifier && identifier.Name == name && !this._model.Bindings.ContainsKey(identifier) && types.Names.Callee(identifier) is null;

  /// <summary>
  /// A value as the text JavaScript makes of it: a string as it is, a number or a <c>BigInt</c> by
  /// <c>Number::toString</c> - an integer the program proves as that integer - and a truth value as
  /// <c>true</c> or <c>false</c>, and an absent value as <c>null</c> or <c>undefined</c> (#1370).
  /// </summary>
  private IrExpr Written(Node node, string role) => this.Written(this.Evaluate(node), node, role);

  private IrExpr Written(Typed value, Node node, string role) {
    // A variant is written as ToString writes the value it holds (#1593).
    if (value.Expr.Type == IrType.Variant)
      return this.Helper(JsHelpers.ToString, _str, value.Expr);

    if (value.Type.IsAbsent) {
      if (HoldsBoth(value.Expr.Type)) {
        // An optional of both missing values is written as the one it holds (#2029).
        var (once, test) = this.Bound(value.Expr);
        return new IrConditional(IsNull(once), new IrStrConst("null"),
          new IrConditional(new IrIsNone(test), new IrStrConst("undefined"), this.Written(new Typed(new IrUnwrap(test) { IsTested = true }, value.Type.Present), node, role)));
      }

      if (value.Type.MayBeNull && value.Type.MayBeUndefined)
        throw this.Unsupported(node, $"{value.Type.Describe()} as {role}, which JavaScript writes as either");

      var absent = new IrStrConst(value.Type.MayBeNull ? "null" : "undefined");
      if (value.Type.Kind == JsKind.Null)
        return absent;

      var (first, again) = this.Bound(value.Expr);
      var held = new Typed(again.Type.IsOptional ? new IrUnwrap(again) { IsTested = true } : again, value.Type.Present);
      return new IrConditional(again.Type.IsOptional ? new IrIsNone(first) : new IrIsNull(first), absent, this.Written(held, node, role));
    }

    // A BigInt or a Number is written as the member it holds is (#3015).
    if (value.Expr.Type.IsUnion)
      return this.Split(value, member => this.Written(member, node, role));

    switch (value.Type.Kind) {
      case JsKind.String:
        return value.Expr;
      case JsKind.Boolean:
        return new IrIntrinsic(IrIntrinsicOp.FormatBoolEcma, _str, [value.Expr]);
      // A BigInt of no bound is written in decimal digit by digit (#2489).
      case JsKind.BigInt when value.Expr.Type.IsBigInt:
        return this.BigIntRadix(value.Expr, 10);
      case JsKind.Number or JsKind.BigInt:
        return new IrIntrinsic(IrIntrinsicOp.FormatEcma, _str, [value.Expr.Type.IsInteger ? value.Expr : this.Float(value, node)]);
      case JsKind.Object when TypeInference.IsError(value.Type):
        return this.ErrorText(value.Expr, value.Type.Class!, node);
      default:
        throw this.Unsupported(node, $"{value.Type.Describe()} as {role}");
    }
  }

  /// <summary>
  /// The text of an error as Error.prototype.toString writes it (ECMA-262 §20.5.3.4, #3703): the name, a colon and a
  /// space, and the message; the name alone where the message is empty, the message alone where the name is.
  /// </summary>
  private IrExpr ErrorText(IrExpr error, ClassModel owner, Node node) {
    var message = owner.Field("message")!.Ir!;
    IrExpr Empty(IrExpr text) => new IrBinary(IrBinaryOp.Equal, new IrIntrinsic(IrIntrinsicOp.StrLength, IrType.I32, [text]), new IrConst(IrType.I32, 0));
    IrExpr Joined(IrExpr name, IrExpr text) => new IrIntrinsic(IrIntrinsicOp.StrConcat, _str, [new IrIntrinsic(IrIntrinsicOp.StrConcat, _str, [name, new IrStrConst(": ")]), text]);
    if (this.NamedBelow(owner).Count == 0) {
      // The name of an error that may be of any native class is a choice, written once (#4717).
      if (IsAnyError(owner)) {
        var (tested, kept) = this.Bound(error);
        var read = new IrFieldLoad(kept, message);
        return new IrIntrinsic(IrIntrinsicOp.StrConcat, _str, [this.ErrorName(tested, kept, owner, node), new IrConditional(Empty(read), new IrStrConst(""), new IrIntrinsic(IrIntrinsicOp.StrConcat, _str, [new IrStrConst(": "), read]))]);
      }

      var native = this.ErrorName(error, error, owner, node);
      var (said, again) = this.Bound(new IrFieldLoad(error, message));
      return new IrConditional(Empty(said), native, Joined(native, again));
    }

    var (first, held) = this.Bound(error);
    var (named, name) = this.Bound(this.ErrorName(first, held, owner, node));
    var (text, content) = this.Bound(new IrFieldLoad(held, message));
    return new IrConditional(Empty(named), new IrFieldLoad(held, message), new IrConditional(Empty(text), name, Joined(name, content)));
  }

  /// <summary>
  /// The name of an error (#3703): the field a store of it makes - of the class, or by a type test of each class below
  /// that has one - and otherwise the native class's own: the class the error is known to be of, or by a type test the one
  /// it is of (#4717). <paramref name="first"/> is the object
  /// where it is read first, <paramref name="again"/> where it is read again.
  /// </summary>
  private IrExpr ErrorName(IrExpr first, IrExpr again, ClassModel owner, Node node) {
    if (owner.Field("name") is { Ir: { } field })
      return new IrFieldLoad(first, field);

    var below = this.NamedBelow(owner);
    IrExpr name = IsAnyError(owner) ? this.NativeName(below.Count == 0 ? first : again, again, node) : new IrStrConst(owner.Lineage.First(ancestor => ancestor.IsLibrary).Name);
    for (var index = below.Count - 1; index >= 0; --index) {
      var type = IrType.Object(below[index].Ir);
      name = new IrConditional(new IrTypeTest(index == 0 ? first : again, type), new IrFieldLoad(new IrCast(type, again), below[index].OwnField("name")!.Ir!), name);
    }

    return name;
  }

  /// <summary>The classes below one, or the class itself, that hold the name of an error as a field of their own.</summary>
  private List<ClassModel> NamedBelow(ClassModel owner)
    => [.. types.Classes.Values.Distinct().Where(type => type.OwnField("name") is { Ir: not null } && type.Lineage.Contains(owner) && type.Lineage.Any(ancestor => ancestor.IsLibrary))];

  /// <summary>A string a parser takes; any other value is refused, which JavaScript would convert to text first.</summary>
  private IrExpr Parsed(Node node, string function) {
    var value = this.Evaluate(node);
    return value.Type.Kind == JsKind.String ? value.Expr : throw this.Unsupported(node, $"{function} of {value.Type.Describe()}");
  }

  /// <summary>The value of a numeric literal argument, or <see langword="null"/> for any other argument.</summary>
  private static double? Literal(Node node) => node is NumericLiteral literal ? literal.Value : null;

  /// <summary>A conversion between a number and text, or <see langword="null"/> for an expression that is none.</summary>
  private IrExpr? NumberTextExpression(Node node) {
    switch (node) {
      case UnaryExpression { Operator: Operator.UnaryPlus } plus when types.Of(plus.Argument).Kind == JsKind.String:
        return new IrIntrinsic(IrIntrinsicOp.ParseNumberEcma, IrType.F64, [this.Expression(plus.Argument)]);
      case CallExpression call when this.IsGlobal(call, "String"):
        return call.Arguments.Count == 1 ? this.Written(call.Arguments[0], "the argument of String") : throw this.Unsupported(call, $"String with {call.Arguments.Count} arguments");
      // Boolean() is false, Boolean(x) whether x counts as true (ECMA-262 §20.3.1.1, #2656).
      case CallExpression call when this.IsGlobal(call, "Boolean"):
        return call.Arguments.Count switch {
          0 => new IrConst(IrType.Bool, 0),
          1 => this.Condition(call.Arguments[0]),
          _ => throw this.Unsupported(call, $"Boolean with {call.Arguments.Count} arguments")
        };
      case CallExpression call when this.IsGlobal(call, "Number") && call.Arguments.Count == 1 && types.Of(call.Arguments[0]).Kind == JsKind.String:
        return new IrIntrinsic(IrIntrinsicOp.ParseNumberEcma, IrType.F64, [this.Expression(call.Arguments[0])]);
      // Number of a BigInt or a Number is the nearest double of the member it holds (#3015).
      case CallExpression { Arguments: [var either] } call when this.IsGlobal(call, "Number") && types.Of(either).IsBigOrNumber:
        return this.Split(this.Evaluate(either), member => member.Type.Kind == JsKind.BigInt ? new IrConvert(IrType.F64, member.Expr) : this.Float(member, either));
      case CallExpression { Arguments: [var big] } call when this.IsGlobal(call, "Number") && types.Of(big).Kind == JsKind.BigInt:
        return new IrConvert(types.Of(call).Ir!, this.Expression(big));
      case CallExpression call when this.IsGlobal(call, "parseFloat"):
        return call.Arguments.Count == 1
          ? new IrIntrinsic(IrIntrinsicOp.ParseFloatEcma, IrType.F64, [this.Parsed(call.Arguments[0], "parseFloat")])
          : throw this.Unsupported(call, $"parseFloat with {call.Arguments.Count} arguments");
      case CallExpression call when this.IsGlobal(call, "parseInt"):
        return this.ParseInt(call);
      case CallExpression { Callee: MemberExpression { Computed: false, Property: Identifier { Name: var method } } callee } call
        when method is "toString" or "toFixed" or "toPrecision" or "toExponential" or "toLocaleString" && types.Of(callee.Object).Kind is JsKind.Number or JsKind.BigInt or JsKind.Boolean:
        return this.NumberMethod(call, callee, method);
      case CallExpression { Arguments: [], Callee: MemberExpression { Computed: false, Property: Identifier { Name: "toString" } } callee } when TypeInference.IsError(types.Of(callee.Object)):
        return this.Written(callee.Object, "the object of toString");
      default:
        return null;
    }
  }

  /// <summary><c>parseInt(s)</c> and <c>parseInt(s, radix)</c> with a literal radix, which ToInt32 takes as it is.</summary>
  private IrExpr ParseInt(CallExpression call) {
    if (call.Arguments.Count is < 1 or > 2)
      throw this.Unsupported(call, $"parseInt with {call.Arguments.Count} arguments");

    var text = this.Parsed(call.Arguments[0], "parseInt");
    if (call.Arguments.Count == 1)
      return new IrIntrinsic(IrIntrinsicOp.ParseIntEcma, IrType.F64, [text]);

    return Literal(call.Arguments[1]) is { } radix && radix == System.Math.Truncate(radix) && System.Math.Abs(radix) <= int.MaxValue
      ? new IrIntrinsic(IrIntrinsicOp.ParseIntEcma, IrType.F64, [text, I32((int)radix)])
      : throw this.Unsupported(call.Arguments[1], "parseInt with a radix that is no integer literal");
  }

  /// <summary>The function of the module that writes a number in a radix, once it is needed.</summary>
  private string? _radixText;

  /// <summary>
  /// The function of the module that writes a number with a fraction in a radix from 2 to 36 as V8 does
  /// (src/numbers/conversions.cc, DoubleToRadixCString, BSD-3-Clause; #2450): the fraction digit by digit as
  /// long as the digits are within the precision of the double, rounded to even with the carry taken back
  /// into the digits written and the integer, then the integer digit by digit, the digits past 2^53 zeros.
  /// ECMA-262 §21.1.3.6 leaves the digits of a fraction to the implementation; node writes these.
  /// NaN, the infinities and both zeros are written as ToString writes them.
  /// </summary>
  private string RadixText() {
    if (this._radixText is { } known)
      return known;

    var name = this._radixText = "$radix";
    var digits = IrType.List(IrType.I32);
    var (value, radix) = (new IrLocal("v", IrType.F64), new IrLocal("r", IrType.I32));
    var (negative, integer, fraction, delta, power) = (new IrLocal("m", IrType.Bool), new IrLocal("n", IrType.F64), new IrLocal("f", IrType.F64), new IrLocal("d", IrType.F64), new IrLocal("p", IrType.F64));
    var (written, digit, more, carry, count, text, at, rest) = (new IrLocal("w", digits), new IrLocal("g", IrType.I32), new IrLocal("o", IrType.Bool), new IrLocal("c", IrType.Bool),
      new IrLocal("k", IrType.I32), new IrLocal("s", _str), new IrLocal("i", IrType.I32), new IrLocal("q", IrType.F64));
    IrExpr Ref(IrLocal local) => new IrLocalRef(local);
    static IrExpr F(double number) => new IrConst(IrType.F64, IrOperators.Bits(IrType.F64, number));
    IrExpr Base() => new IrConvert(IrType.F64, Ref(radix));
    IrExpr Binary(IrBinaryOp op, IrExpr left, IrExpr right) => new IrBinary(op, left, right);
    IrStmt Set(IrLocal local, IrExpr to) => new IrAssign(local, to);
    IrStmt Return(string constant) => new IrReturn(new IrStrConst(constant));
    // A digit is 0-9, then a-z.
    IrExpr Character(IrExpr number) => Str(IrIntrinsicOp.StrFromCodeUnit, _str, new IrConvert(IrType.U16,
      new IrConditional(Binary(IrBinaryOp.Less, number, I32(10)), Binary(IrBinaryOp.Add, number, I32('0')), Binary(IrBinaryOp.Add, number, I32('a' - 10))), IrConversion.Wrap));
    var body = new System.Collections.Generic.List<IrStmt> {
      new IrIf(Binary(IrBinaryOp.NotEqual, Ref(value), Ref(value)), new IrBlock([Return("NaN")]), null),
      new IrIf(Binary(IrBinaryOp.Equal, Ref(value), F(double.PositiveInfinity)), new IrBlock([Return("Infinity")]), null),
      new IrIf(Binary(IrBinaryOp.Equal, Ref(value), F(double.NegativeInfinity)), new IrBlock([Return("-Infinity")]), null),
      new IrIf(Binary(IrBinaryOp.Equal, Ref(value), F(0)), new IrBlock([Return("0")]), null),
      new IrDeclare(negative, Binary(IrBinaryOp.Less, Ref(value), F(0))),
      new IrIf(Ref(negative), new IrBlock([Set(value, new IrUnary(IrUnaryOp.Negate, Ref(value)))]), null),
      new IrDeclare(integer, new IrIntrinsic(IrIntrinsicOp.Floor, IrType.F64, [Ref(value)])),
      new IrDeclare(fraction, Binary(IrBinaryOp.Subtract, Ref(value), Ref(integer))),
      // Half the distance to the next double: the power of two at or below the value, by halving or doubling, is exact, and the
      // distance 2^-52 of it, at least the smallest double.
      new IrDeclare(power, F(1)),
      new IrWhile(Binary(IrBinaryOp.LessOrEqual, Binary(IrBinaryOp.Multiply, Ref(power), F(2)), Ref(value)), new IrBlock([Set(power, Binary(IrBinaryOp.Multiply, Ref(power), F(2)))])),
      new IrWhile(Binary(IrBinaryOp.Greater, Ref(power), Ref(value)), new IrBlock([Set(power, Binary(IrBinaryOp.Divide, Ref(power), F(2)))])),
      new IrDeclare(delta, new IrIntrinsic(IrIntrinsicOp.Max, IrType.F64, [F(double.Epsilon), Binary(IrBinaryOp.Multiply, F(0.5), Binary(IrBinaryOp.Multiply, Ref(power), F(System.Math.Pow(2, -52))))])),
      new IrDeclare(written, ListOp(IrCollectionOp.ListNew, digits)),
      new IrDeclare(digit, I32(0)),
      new IrDeclare(count, I32(0)),
      new IrDeclare(carry, new IrConst(IrType.Bool, 0)),
      new IrDeclare(more, Binary(IrBinaryOp.GreaterOrEqual, Ref(fraction), Ref(delta))),
      new IrWhile(Ref(more), new IrBlock([
        Set(fraction, Binary(IrBinaryOp.Multiply, Ref(fraction), Base())),
        Set(delta, Binary(IrBinaryOp.Multiply, Ref(delta), Base())),
        Set(digit, new IrConvert(IrType.I32, Ref(fraction), IrConversion.Saturate)),
        new IrExprStmt(ListOp(IrCollectionOp.ListAdd, digits, Ref(written), Ref(digit))),
        Set(fraction, Binary(IrBinaryOp.Subtract, Ref(fraction), new IrConvert(IrType.F64, Ref(digit)))),
        Set(more, Binary(IrBinaryOp.GreaterOrEqual, Ref(fraction), Ref(delta))),
        // Round to even; where the rounding carries, the digits written take it back, the last ones that overflow dropped.
        new IrIf(Binary(IrBinaryOp.LogicalAnd,
          Binary(IrBinaryOp.LogicalOr, Binary(IrBinaryOp.Greater, Ref(fraction), F(0.5)),
            Binary(IrBinaryOp.LogicalAnd, Binary(IrBinaryOp.Equal, Ref(fraction), F(0.5)), Binary(IrBinaryOp.NotEqual, Binary(IrBinaryOp.And, Ref(digit), I32(1)), I32(0)))),
          Binary(IrBinaryOp.Greater, Binary(IrBinaryOp.Add, Ref(fraction), Ref(delta)), F(1))), new IrBlock([
          Set(more, new IrConst(IrType.Bool, 0)),
          Set(carry, new IrConst(IrType.Bool, 1)),
          new IrWhile(Ref(carry), new IrBlock([
            Set(count, ListOp(IrCollectionOp.ListCount, digits, Ref(written))),
            new IrIf(Binary(IrBinaryOp.Equal, Ref(count), I32(0)), new IrBlock([
              Set(integer, Binary(IrBinaryOp.Add, Ref(integer), F(1))),
              Set(carry, new IrConst(IrType.Bool, 0))
            ]), new IrBlock([
              Set(digit, ListOp(IrCollectionOp.ListGet, digits, Ref(written), Binary(IrBinaryOp.Subtract, Ref(count), I32(1)))),
              new IrExprStmt(ListOp(IrCollectionOp.ListRemoveAt, digits, Ref(written), Binary(IrBinaryOp.Subtract, Ref(count), I32(1)))),
              new IrIf(Binary(IrBinaryOp.Less, Binary(IrBinaryOp.Add, Ref(digit), I32(1)), Ref(radix)), new IrBlock([
                new IrExprStmt(ListOp(IrCollectionOp.ListAdd, digits, Ref(written), Binary(IrBinaryOp.Add, Ref(digit), I32(1)))),
                Set(carry, new IrConst(IrType.Bool, 0))
              ]), null)
            ]))
          ]))
        ]), null)
      ])),
      // The digits past the precision of a double are zeros.
      new IrDeclare(text, new IrStrConst("")),
      new IrWhile(Binary(IrBinaryOp.GreaterOrEqual, Binary(IrBinaryOp.Divide, Ref(integer), Base()), F(9007199254740992)), new IrBlock([
        Set(integer, Binary(IrBinaryOp.Divide, Ref(integer), Base())),
        Set(text, Str(IrIntrinsicOp.StrConcat, _str, new IrStrConst("0"), Ref(text)))
      ])),
      new IrDeclare(rest, F(0)),
      new IrDoWhile(new IrBlock([
        Set(rest, Binary(IrBinaryOp.Remainder, Ref(integer), Base())),
        Set(text, Str(IrIntrinsicOp.StrConcat, _str, Character(new IrConvert(IrType.I32, Ref(rest), IrConversion.Saturate)), Ref(text))),
        Set(integer, Binary(IrBinaryOp.Divide, Binary(IrBinaryOp.Subtract, Ref(integer), Ref(rest)), Base()))
      ]), Binary(IrBinaryOp.Greater, Ref(integer), F(0))),
      new IrIf(Ref(negative), new IrBlock([Set(text, Str(IrIntrinsicOp.StrConcat, _str, new IrStrConst("-"), Ref(text)))]), null),
      Set(count, ListOp(IrCollectionOp.ListCount, digits, Ref(written))),
      new IrIf(Binary(IrBinaryOp.Greater, Ref(count), I32(0)), new IrBlock([Set(text, Str(IrIntrinsicOp.StrConcat, _str, Ref(text), new IrStrConst(".")))]), null),
      new IrDeclare(at, I32(0)),
      new IrWhile(Binary(IrBinaryOp.Less, Ref(at), Ref(count)), new IrBlock([
        Set(text, Str(IrIntrinsicOp.StrConcat, _str, Ref(text), Character(ListOp(IrCollectionOp.ListGet, digits, Ref(written), Ref(at))))),
        Set(at, Binary(IrBinaryOp.Add, Ref(at), I32(1)))
      ])),
      new IrReturn(Ref(text))
    };
    this.Callbacks.Add(new IrFunction(name, false, _str, [value, radix], [negative, integer, fraction, power, delta, written, digit, count, carry, more, text, rest, at], new IrBlock(body)));
    return name;
  }

  /// <summary>
  /// The receiver of a method that writes a number or a <c>BigInt</c> as text. One that may be null or undefined is unwrapped where the
  /// method is called (#2996): node throws a TypeError for a method of null or undefined, and the unwrap traps there and nowhere else;
  /// one a test proved present is unwrapped as tested.
  /// </summary>
  private Typed Receiver(Node node) {
    var value = this.Evaluate(node);
    if (value is not { Type: { Kind: JsKind.Number or JsKind.BigInt, IsAbsent: true }, Expr.Type.IsOptional: true })
      return value;

    var tested = value.Expr is IrLocalRef { Local: var local } && this._present.Contains(local);
    return new Typed(new IrUnwrap(value.Expr) { IsTested = tested }, value.Type.Present);
  }

  /// <summary>A method of a number, a <c>BigInt</c> or a truth value that makes text of it.</summary>
  private IrExpr NumberMethod(CallExpression call, MemberExpression callee, string method) {
    var arguments = call.Arguments;
    var kind = types.Of(callee.Object).Kind;
    switch (method) {
      case "toString" when arguments.Count == 0 || (arguments.Count == 1 && Literal(arguments[0]) == 10):
        return this.Written(this.Receiver(callee.Object), callee.Object, "the receiver of toString");
      case "toString" when arguments.Count == 1 && kind != JsKind.Boolean:
        if (Literal(arguments[0]) is not { } radix || radix != System.Math.Truncate(radix) || radix is < 2 or > 36)
          throw this.Unsupported(arguments[0], "Number.prototype.toString with a radix that is no integer literal from 2 to 36");

        var value = this.Receiver(callee.Object);
        // A literal integer is the integer it is: (255).toString(16).
        if (value.Expr is IrConst { Type.IsFloat: true } constant && IrOperators.Float(constant.Type, constant.Value) is var number
            && number == System.Math.Truncate(number) && System.Math.Abs(number) <= int.MaxValue)
          value = value with { Expr = I32((int)number) };

        // A BigInt of no bound is written digit by digit (#2489).
        if (value.Expr.Type.IsBigInt)
          return this.BigIntRadix(value.Expr, (int)radix);

        return value.Expr.Type.IsInteger
          ? NumberTextOperations.Radix(value.Expr, (int)radix, 0, false, RadixMode.SignMagnitude)
          : new IrCall(this.RadixText(), _str, [this.Float(value, callee.Object), I32((int)radix)]);
      case "toFixed" when kind == JsKind.Number && arguments.Count <= 1:
        var digits = arguments.Count == 0 ? 0 : Literal(arguments[0]);
        if (digits is not { } count || count != System.Math.Truncate(count) || count is < 0 or > NumberTextOperations.MaxEcmaDigits)
          throw this.Unsupported(arguments[0], $"toFixed with digits that are no integer literal from 0 to {NumberTextOperations.MaxEcmaDigits}");

        return NumberTextOperations.Fixed(IrIntrinsicOp.FixedEcma, this.Float(callee.Object), (int)count);
      default:
        throw this.Unsupported(call, $"{method}{(method is "toPrecision" or "toExponential" or "toLocaleString" ? ", which is a format of its own" : $" with {arguments.Count} arguments")}");
    }
  }

}
