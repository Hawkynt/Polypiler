using System;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Polypiler.Core.Analysis.Range;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Perl;

public static partial class PerlEmitter {

  private sealed partial class Writer {

    public string EmitExpr(IrExpr expression) {
      if (!this.CheckType(expression.Type, this._currentFunction?.Name ?? this._module.Name, false))
        return "0";

      var text = this.EmitValue(expression);
      return this._held.Contains(expression) ? this.EmitHeld(expression, text) : text;
    }

    private string EmitValue(IrExpr expression)
      => expression switch {
        IrConst constant => FormatScalarConstant(constant.Type, constant.Value),
        IrBigConst big => BigConstant(big),
        IrStrConst str => PerlNaming.StringLiteral(str.Value),
        IrConstRef constRef => "$" + this._constNames[constRef.Constant],
        IrLocalRef localRef => this.LocalName(localRef.Local),
        IrGlobalRef globalRef => "$" + this._globalNames[globalRef.Global],
        IrUnary unary => this.EmitUnary(unary),
        IrBinary { Left.Type.UnionType: { } union } compared => this.UnionEquals(compared, union),
        IrBinary binary => this.EmitBinary(binary),
        IrConvert convert => this.EmitConvert(convert),
        IrConditional cond => $"({this.EmitExpr(cond.Condition)} ? {this.EmitExpr(cond.WhenTrue)} : {this.EmitExpr(cond.WhenFalse)})",
        IrCall call => this.EmitCall(call),
        IrStep step => this.EmitStep(step),
        IrBind bind => $"do {{ {this.LocalName(bind.Local)} = {this.EmitExpr(bind.Value)}; {this.LocalName(bind.Local)} }}",
        IrArrayLoad load => this.EmitArrayLoad(load),
        IrArrayLength length => this.EmitArrayLength(length),
        IrNewArray newArray => this.EmitNewArray(newArray),
        IrIntrinsic intrinsic => this.EmitIntrinsic(intrinsic),
        IrStructNew structNew => this.EmitStructNew(structNew),
        IrStructDefault structDefault => this.DefaultValue(structDefault.Type),
        IrFieldLoad fieldLoad => this.EmitFieldLoad(fieldLoad),
        IrStructEquals structEquals => this.EmitStructEquals(structEquals),
        IrNew objNew => this.EmitObjectNew(objNew),
        IrNull => "undef",
        IrMethodCall methodCall => this.EmitMethodCall(methodCall),
        IrReferenceEquals refEq => this.EmitReferenceEquals(refEq),
        IrNone => "undef",
        IrSome some => this.EmitExpr(some.Value),
        IrIsNone isNone => $"(!defined({this.EmitExpr(isNone.Value)}) ? 1 : 0)",
        IrUnwrap unwrap => this.EmitUnwrap(unwrap),
        IrCoalesce coalesce => this.EmitCoalesce(coalesce),
        IrIsNull isNull => $"(!defined({this.EmitExpr(isNull.Value)}) ? 1 : 0)",
        IrCollection collection => this.EmitCollection(collection),
        IrLambda lambda => this.EmitLambda(lambda),
        IrFunctionRef funcRef => "\\&" + this.EmitQualifyCall(funcRef.Function),
        IrBoundMethod bound => this.EmitBoundMethod(bound),
        IrInvoke invoke => this.EmitInvoke(invoke),
        IrThrowExpression throwExpr => $"do {{ die {this.EmitExpr(throwExpr.Exception)}; }}",
        IrTypeTest typeTest => this.EmitTypeTest(typeTest),
        IrCast cast => this.EmitCast(cast),
        IrAsCast asCast => this.EmitAsCast(asCast),
        IrGenericEquals genEq => this.EmitGenericEquals(genEq),
        IrGenericCompare genCmp => this.EmitGenericCompare(genCmp),
        IrAwait awaited => $"{this.HelperCall(PerlHelpers.TaskAwait)}({this.EmitExpr(awaited.Operand)})",
        IrAsync asyncExpr => this.EmitAsyncExpr(asyncExpr),
        IrArraySequence arraySeq => this.EmitArraySequence(arraySeq),
        IrVariantOf made => made.Value is null ? $"[{(int)made.Tag}]" : $"[{(int)made.Tag}, {this.EmitExpr(made.Value)}]",
        IrVariantTagOf tagOf => $"{this.EmitExpr(tagOf.Value)}->[0]",
        IrVariantValue { IsTested: true } payload => $"{this.EmitExpr(payload.Value)}->[1]",
        IrVariantValue payload => this.EmitUntestedPayload(payload),
        IrHost host => this.EmitHost(host),
        IrRef reference => this.EmitReference(reference.Place),
        IrRefLoad load => "$" + this.LocalName(load.Reference),
        _ => this.UnionExpression(expression) ?? this.UnsupportedOp(expression.GetType().Name)
      };

    /// <summary>
    /// The payload of a variant whose tag nothing tested: the value of the dynamic type is the pair
    /// <c>[tag, payload]</c>, as in JavaScript, and another tag dies as an invalid cast.
    /// </summary>
    private string EmitUntestedPayload(IrVariantValue payload) {
      var invalid = new IrNew(IrType.Object(IrExceptionClass.InvalidCastException), IrExceptionClass.Constructor(IrExceptionClass.InvalidCastException, 1), [new IrStrConst("invalid cast")]);
      return $"do {{ my $_v = {this.EmitExpr(payload.Value)}; $_v->[0] == {(int)payload.Tag} ? $_v->[1] : die {this.EmitExpr(invalid)} }}";
    }

    private string EmitAsyncExpr(IrAsync asyncExpr) => asyncExpr.Op switch {
      IrAsyncOp.Completed => "{ done => 1, value => undef }",
      IrAsyncOp.FromResult => $"{this.HelperCall(PerlHelpers.TaskFromResult)}({this.CopyIfStruct(asyncExpr.Arguments[0].Type, this.EmitExpr(asyncExpr.Arguments[0]))})",
      _ => $"{this.HelperCall(PerlHelpers.TaskWhenAll)}({(asyncExpr.Type.Element?.Representation == IrType.Void ? "1" : "0")}{(asyncExpr.Arguments.Count > 0 ? ", " + string.Join(", ", asyncExpr.Arguments.Select(this.EmitExpr)) : "")})"
    };

    private string EmitArraySequence(IrArraySequence arraySeq) {
      var arr = this.EmitExpr(arraySeq.Array);
      if (arraySeq.Array.Type.Element?.Representation == IrType.U8 && this._profile.ByteStorage == PerlByteStorage.String)
        return $"do {{ my $_a = {arr}; sub {{ my ($_yield) = @_; for my $_i (0 .. length($$_a) - 1) {{ return unless $_yield->(ord(substr($$_a, $_i, 1))); }} }} }}";
      return $"do {{ my $_a = {arr}; sub {{ my ($_yield) = @_; for my $_el (@$_a) {{ return unless $_yield->($_el); }} }} }}";
    }

    private string EmitCoalesce(IrCoalesce coalesce) {
      var val = this.EmitExpr(coalesce.Value);
      var fallback = this.EmitExpr(coalesce.Fallback);
      return this._profile.HasDefinedOr
        ? $"({val} // {fallback})"
        : $"do {{ my $_c = {val}; defined($_c) ? $_c : {fallback} }}";
    }

    private string EmitGenericEquals(IrGenericEquals genEq) {
      var l = this.EmitExpr(genEq.Left);
      var r = this.EmitExpr(genEq.Right);
      var t = genEq.Left.Type;
      if (t.IsFloat)
        return $"do {{ my ($_l, $_r) = ({l}, {r}); (($_l != $_l && $_r != $_r) || $_l == $_r) ? 1 : 0 }}";
      if (t.IsStruct)
        return this.EmitStructEquals(new IrStructEquals(genEq.Left, genEq.Right));
      return $"(({l} == {r}) ? 1 : 0)";
    }

    private string EmitGenericCompare(IrGenericCompare genCmp) {
      var l = this.EmitExpr(genCmp.Left);
      var r = this.EmitExpr(genCmp.Right);
      if (genCmp.Left.Type.IsFloat)
        return $"do {{ my ($_l, $_r) = ({l}, {r}); $_l != $_l ? ($_r != $_r ? 0 : -1) : $_r != $_r ? 1 : ($_l <=> $_r) }}";
      return $"({l} <=> {r})";
    }

    private string EmitCall(IrCall call) {
      if (IrExceptionClass.ConstructorOf(call.Function) is { } constructor)
        return this.EmitLibraryConstructorCall(constructor, call.Arguments);

      var target = this.EmitQualifyCall(call.Function);
      var args = string.Join(", ", this.EmitArguments(call));
      return $"{target}({args})";
    }

    private string EmitUnary(IrUnary unary) {
      var operand = this.EmitExpr(unary.Operand);
      if (unary.Type.IsBigInt)
        return this.EmitBigUnary(unary.Op, operand);
      var type = unary.Type.Integral;
      return unary.Op switch {
        IrUnaryOp.LogicalNot => $"(({operand}) ? 0 : 1)",
        IrUnaryOp.BitNot when type.IsSigned => $"(-1 - ({operand}))",
        IrUnaryOp.BitNot => $"(({operand}) ^ {Mask(type)})",
        IrUnaryOp.Negate when type.IsFloat => this.RoundFloat(type, this.EmitFloatNegation(unary, operand)),
        IrUnaryOp.Negate => Wrap(type, this.InInteger($"-({operand})")),
        _ => $"do {{ my $_v = {operand}; $_v == {Minimum(type)} ? die(\"Overflow: negation outside {type}\\n\") : -$_v }}"
      };
    }

    private string EmitBinary(IrBinary binary) {
      if (this.TryEmitWrapped(binary) is { } wrapped)
        return wrapped;

      if (this.IsOneIntegerTwice(binary))
        return "1";

      if (TryComparisonOperator(binary.Op, out var cmp))
        return $"(({this.EmitComparison(binary, cmp)}) ? 1 : 0)";

      var left = this.EmitExpr(binary.Left);
      var right = this.EmitExpr(binary.Right);

      if (binary.Op is IrBinaryOp.LogicalAnd or IrBinaryOp.LogicalOr) {
        var tok = binary.Op == IrBinaryOp.LogicalAnd ? "&&" : "||";
        return $"(({left} {tok} {right}) ? 1 : 0)";
      }

      var type = binary.Type.Integral;
      if (type.IsFloat) {
        var isExact = type.Representation != IrType.F64 || binary.Op is not (IrBinaryOp.Add or IrBinaryOp.Subtract or IrBinaryOp.Multiply) || this.FloatBound(binary) <= ExactIntegers;
        string compute(string one, string other) => this.EmitFloatBinary(binary.Op, type, one, other) is var value && isExact ? value : RoundedOnce(value, one, other);
        return binary.Op == IrBinaryOp.Multiply ? this.EmitFloatProduct(binary, left, right, compute) : compute(left, right);
      }

      if (type.IsBigInt)
        return binary is { Op: IrBinaryOp.Subtract, Right: IrBigConst { Value: var subtrahend } } && subtrahend == TwoTo64
          ? $"{this.HelperCall(PerlHelpers.BigSubtractTwoTo64)}({left}, {right})"
          : this.EmitBigBinary(binary.Op, left, right);

      // An operand whose own operators read their values as unsigned or as floats is computed before the
      // use integer of this operation, which would make them signed and integral.
      if (!this._integerFunction && ((!IsPlain(left) && ReadsUnsignedOrFloat(binary.Left)) || (!IsPlain(right) && ReadsUnsignedOrFloat(binary.Right))))
        return BindBinary(left, right, this.EmitIntegerBinary(binary, type, "$_l", "$_r"));
      return this.EmitIntegerBinary(binary, type, left, right);
    }

    /// <summary>A sum, a difference or a product that perl may compute exactly as an integer beyond 2^53, rounded to a double there.</summary>
    private static string RoundedOnce(string value, string left, string right)
      // Of plain operands the sum is computed again rather than held in a lexical of a do block, which costs more.
      => IsPlainNumber(left) && IsPlainNumber(right)
        ? $"({value} > 9007199254740992 || {value} < -9007199254740992 ? {ToDouble(value)} : {value})"
        : $"do {{ my $_f = {value}; $_f > 9007199254740992 || $_f < -9007199254740992 ? {ToDouble("$_f")} : $_f }}";

    /// <summary>
    /// Whether an equality compares an integer with itself (#3526): the NaN test of a computed index, <c>(int)(t + 1) == t + 1</c>, whose
    /// two sides are the same Perl where the range analysis leaves the wrap out. A side that may trap still runs.
    /// </summary>
    private bool IsOneIntegerTwice(IrBinary binary)
      => binary.Op == IrBinaryOp.Equal && HoldsInteger(binary.Left) && HoldsInteger(binary.Right)
        && IrPurity.IsPure(binary.Left) && IrPurity.IsPure(binary.Right) && this.EmitExpr(binary.Left) == this.EmitExpr(binary.Right);

    /// <summary>Whether a value is an integer, or a double made from one: never NaN.</summary>
    private static bool HoldsInteger(IrExpr value) => value.Type.IsInteger || value is IrConvert { Type.IsFloat: true, Operand.Type.IsInteger: true };

    /// <summary>
    /// Whether an expression holds an operator that <c>use integer</c> would change: one on floats or
    /// BigInts, or a comparison, a division or a shift to the right of unsigned 64-bit integers.
    /// </summary>
    private static bool ReadsUnsignedOrFloat(IrExpr expression)
      => IrTree.Nodes(expression).Any(node => node.Type.IsFloat || node.Type.IsBigInt
        || node is IrBinary {
          Op: IrBinaryOp.Less or IrBinaryOp.LessOrEqual or IrBinaryOp.Greater or IrBinaryOp.GreaterOrEqual
            or IrBinaryOp.Divide or IrBinaryOp.Remainder or IrBinaryOp.ShiftRight or IrBinaryOp.ShiftRightLogical
        } unsigned && unsigned.Left.Type.Representation == IrType.U64);

    private string EmitIntegerBinary(IrBinary binary, IrType type, string left, string right) {
      if (binary.Op is IrBinaryOp.Add or IrBinaryOp.Subtract or IrBinaryOp.Multiply) {
        var tok = binary.Op == IrBinaryOp.Add ? "+" : binary.Op == IrBinaryOp.Subtract ? "-" : "*";
        var plain = $"({left} {tok} {right})";
        if (this.ArithmeticFits(binary))
          return plain;

        if (type.Representation == IrType.I64)
          return this._integerFunction ? plain : $"do {{ use integer; {plain} }}";
        if (type.Representation == IrType.U64)
          return $"((do {{ use integer; {left} {tok} {right} }}) & 18446744073709551615)";

        var expr = this._integerFunction ? plain : this.InInteger(plain);
        return Wrap(type, expr);
      }

      return binary.Op switch {
        IrBinaryOp.Divide or IrBinaryOp.Remainder => this.EmitIntegerDivision(binary.Op, type, left, right),
        IrBinaryOp.AddChecked or IrBinaryOp.SubtractChecked or IrBinaryOp.MultiplyChecked => this.EmitCheckedArithmetic(binary.Op, type, left, right),
        IrBinaryOp.And => this.EmitBitwise(type, left, right, "&"),
        IrBinaryOp.Or => this.EmitBitwise(type, left, right, "|"),
        IrBinaryOp.Xor => this.EmitBitwise(type, left, right, "^"),
        IrBinaryOp.ShiftLeft => this.EmitShiftLeft(type, left, right),
        IrBinaryOp.ShiftRight when type.IsSigned => this.EmitArithmeticShiftRight(type, left, right),
        IrBinaryOp.ShiftRight or IrBinaryOp.ShiftRightLogical => this.EmitLogicalShiftRight(type, left, right),
        _ => this.UnsupportedOp(binary.Op.ToString())
      };
    }

    private string EmitFloatBinary(IrBinaryOp op, IrType type, string left, string right) => op switch {
      IrBinaryOp.Add => this.RoundFloat(type, $"({left} + {right})"),
      IrBinaryOp.Subtract => this.RoundFloat(type, $"({left} - {right})"),
      IrBinaryOp.Multiply => this.RoundFloat(type, $"({left} * {right})"),
      IrBinaryOp.Divide => this.EmitFloatDivide(type, left, right),
      _ => this.EmitFloatRemainder(type, left, right)
    };

    private string EmitFloatDivide(IrType type, string left, string right) {
      var helper = this._profile.HasC99Posix ? PerlHelpers.FloatDivide : PerlHelpers.FloatDivide56;
      return this.RoundFloat(type, $"{this.HelperCall(helper)}({left}, {right})");
    }

    private string EmitFloatRemainder(IrType type, string left, string right) {
      // By a finite constant other than zero C's fmod is the remainder of IEEE 754 and JavaScript as it
      // stands: a NaN of a NaN or an infinity, the dividend's sign on a zero - no call of the helper needed.
      if (this._profile.HasC99Posix && IsPlainNumber(right) && !right.StartsWith('$') && double.Parse(right, CultureInfo.InvariantCulture) != 0) {
        this._usesPosix = true;
        return this.RoundFloat(type, $"POSIX::fmod({left}, {right})");
      }

      var helper = this._profile.HasC99Posix ? PerlHelpers.FloatRemainder : PerlHelpers.FloatRemainder56;
      return this.RoundFloat(type, $"{this.HelperCall(helper)}({left}, {right})");
    }

    /// <summary>2^53: up to it every integer is a double, and perl's exact integer arithmetic agrees with IEEE 754's.</summary>
    private const double ExactIntegers = 9007199254740992;

    /// <summary>2^64, which <c>BigInt.asIntN(64, x)</c> subtracts from an <c>x</c> at or above 2^63 (#4027).</summary>
    private static readonly BigInteger TwoTo64 = BigInteger.One << 64;

    /// <summary>
    /// A number as a double: perl computes with integers wherever both operands are integers - an
    /// <c>NV</c> without a fraction among them - so a sum or a product beyond 2^53 is exact where
    /// IEEE 754 rounds, and converting it through <c>pack</c> rounds it once, as JavaScript and C# do.
    /// </summary>
    private static string ToDouble(string expression) => $"unpack('d', pack('d', {expression}))";

    /// <summary>
    /// A bound of the magnitude of a number, <see cref="double.PositiveInfinity"/> where none is known:
    /// constants, integers converted - their range where the analysis knows it - and the sums,
    /// differences, products and roundings of those. The arithmetic of <c>f64</c> is checked for 2^53
    /// only beyond <see cref="ExactIntegers"/>.
    /// </summary>
    private double FloatBound(IrExpr expression) => expression switch {
      IrConst { Type.IsFloat: true } constant => Math.Abs(IrOperators.Float(constant.Type, constant.Value)),
      IrConvert { Operand.Type.IsInteger: true } convert => this.IntegerBound(convert.Operand),
      IrBinary { Op: IrBinaryOp.Add or IrBinaryOp.Subtract } sum when sum.Type.IsFloat => this.FloatBound(sum.Left) + this.FloatBound(sum.Right),
      IrBinary { Op: IrBinaryOp.Multiply } product when product.Type.IsFloat => this.FloatBound(product.Left) * this.FloatBound(product.Right),
      IrIntrinsic { Op: IrIntrinsicOp.Abs or IrIntrinsicOp.Floor or IrIntrinsicOp.Ceiling or IrIntrinsicOp.Truncate or IrIntrinsicOp.RoundEven or IrIntrinsicOp.RoundAway or IrIntrinsicOp.RoundHalfUp } rounded
        => this.FloatBound(rounded.Arguments[0]),
      IrIntrinsic { Op: IrIntrinsicOp.Min or IrIntrinsicOp.Max } chosen => Math.Max(this.FloatBound(chosen.Arguments[0]), this.FloatBound(chosen.Arguments[1])),
      IrConditional choice => Math.Max(this.FloatBound(choice.WhenTrue), this.FloatBound(choice.WhenFalse)),
      _ => double.PositiveInfinity
    };

    /// <summary>Whether the Perl text of a number reads a variable or is a non-negative constant, which an expression repeats as cheaply as it reads a lexical.</summary>
    private static bool IsPlainNumber(string text) => PlainNumber().IsMatch(text);

    [System.Text.RegularExpressions.GeneratedRegex(@"^(\$\$?\w+|\d+(\.\d+)?)$")]
    private static partial System.Text.RegularExpressions.Regex PlainNumber();

    /// <summary>The largest magnitude of an integer: its range where the analysis knows it, else its type's.</summary>
    private double IntegerBound(IrExpr expression) {
      var range = this.RangeAt(expression, ValueRange.Of(expression.Type.Integral));
      return range.IsEmpty ? 0 : Math.Max(Math.Abs((double)range.Min), Math.Abs((double)range.Max));
    }

    /// <summary>
    /// The range of a value at the current statement, met with the range it is known to stay in; that
    /// range alone where there is no analysis or where the value holds a function - statements lowered
    /// into an expression, whose own variables the statement does not define.
    /// </summary>
    private ValueRange RangeAt(IrExpr value, ValueRange known)
      => this._ranges is null || IrTree.Nodes(value).Any(node => node is IrLambda)
        ? known
        : RangeDomain.Instance.Meet(this._ranges.At(value, this._point), known);

    private string RoundFloat(IrType type, string expr) {
      if (type.Representation != IrType.F32)
        return expr;
      return $"{this.HelperCall(PerlHelpers.RoundF32)}({expr})";
    }

    private bool ArithmeticFits(IrBinary binary) {
      var type = binary.Type.Integral;
      // perl adds, subtracts and multiplies exactly up to 2^53 whether its operands are integers or doubles, so an i64 within that
      // needs no use integer either (#3526); an unsigned 64-bit integer does, perl's IV being signed.
      if (type.Representation == IrType.U64 || this._ranges is null)
        return false;

      var target = type.IsLong ? new ValueRange(-(Int128)ExactIntegers, (Int128)ExactIntegers) : ValueRange.Of(type);
      var left = this.RangeAt(binary.Left, ValueRange.Of(type));
      var right = this.RangeAt(binary.Right, ValueRange.Of(type));
      if (left.IsEmpty || right.IsEmpty)
        return false;

      var result = binary.Op switch {
        IrBinaryOp.Add => new ValueRange(left.Min + right.Min, left.Max + right.Max),
        IrBinaryOp.Subtract => new ValueRange(left.Min - right.Max, left.Max - right.Min),
        _ => ProductRange(left, right)
      };
      return target.Covers(result);
    }

    private static ValueRange ProductRange(ValueRange left, ValueRange right) {
      var ll = left.Min * right.Min;
      var lh = left.Min * right.Max;
      var hl = left.Max * right.Min;
      var hh = left.Max * right.Max;
      return new(Int128.Min(Int128.Min(ll, lh), Int128.Min(hl, hh)),
        Int128.Max(Int128.Max(ll, lh), Int128.Max(hl, hh)));
    }

    private string EmitBitwise(IrType type, string left, string right, string tok) {
      if (type.IsSigned && !this._integerFunction)
        return $"do {{ use integer; ({left}) {tok} ({right}) }}";
      return $"({left} {tok} {right})";
    }

    private string EmitIntegerDivision(IrBinaryOp op, IrType type, string left, string right) {
      var isDiv = op == IrBinaryOp.Divide;
      if (type.Representation == IrType.U64)
        return BindBinary(left, right, isDiv ? "($_l - $_l % $_r) / $_r" : "$_l % $_r");

      var body = this._integerFunction
        ? (isDiv ? "($_l / $_r)" : "($_l % $_r)")
        : $"do {{ use integer; $_l {(isDiv ? "/" : "%")} $_r }}";
      // Only -1 divides the least value out of the type: a constant divisor other than -1 needs no test (#3526).
      if (type.IsSigned && !(long.TryParse(right, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var divisor) && divisor != -1))
        body = $"($_l == {Minimum(type)} && $_r == -1 ? die(\"Overflow: quotient outside {type}\\n\") : {body})";
      return BindBinary(left, right, body);
    }

    private string EmitCheckedArithmetic(IrBinaryOp op, IrType type, string left, string right) {
      var min = Minimum(type);
      var max = Maximum(type);
      var (tok, overflows) = op switch {
        IrBinaryOp.AddChecked => ("+", type.IsSigned
          ? $"($_r > 0 && $_l > {max} - $_r) || ($_r < 0 && $_l < {min} - $_r)"
          : $"$_l > {max} - $_r"),
        IrBinaryOp.SubtractChecked => ("-", type.IsSigned
          ? $"($_r < 0 && $_l > {max} + $_r) || ($_r > 0 && $_l < {min} + $_r)"
          : "$_l < $_r"),
        _ => ("*", type.IsSigned
          ? "$_l > 0 ? ($_r > 0 ? $_l > do { use integer; " + max + " / $_r } : $_r < do { use integer; " + min + " / $_l }) : " +
            "$_l < 0 && ($_r > 0 ? $_l < do { use integer; " + min + " / $_r } : $_r < 0 && $_l < do { use integer; " + max + " / $_r })"
          : $"$_r != 0 && $_l > (({max} - {max} % $_r) / $_r)")
      };
      var compute = type.Representation == IrType.U64
        ? $"((do {{ use integer; $_l {tok} $_r }}) & 18446744073709551615)"
        : Wrap(type, $"do {{ use integer; $_l {tok} $_r }}");
      return BindBinary(left, right, $"(({overflows}) ? die(\"Overflow: value outside {type}\\n\") : {compute})");
    }

    private string EmitShiftLeft(IrType type, string left, string right) {
      var mask = (type.Bits - 1).ToString(CultureInfo.InvariantCulture);
      if (type.Representation == IrType.U64)
        return $"(({left}) << (({right}) & {mask}))";
      var shifted = this._integerFunction
        ? $"(({left}) << (({right}) & {mask}))"
        : $"do {{ use integer; ({left}) << (({right}) & {mask}) }}";
      return type.Representation == IrType.I64 ? shifted : Wrap(type, shifted);
    }

    private string EmitArithmeticShiftRight(IrType type, string left, string right) {
      var mask = (type.Bits - 1).ToString(CultureInfo.InvariantCulture);
      return this._integerFunction
        ? $"(({left}) >> (({right}) & {mask}))"
        : $"do {{ use integer; ({left}) >> (({right}) & {mask}) }}";
    }

    private string EmitLogicalShiftRight(IrType type, string left, string right) {
      var mask = (type.Bits - 1).ToString(CultureInfo.InvariantCulture);
      if (!type.IsSigned && !this._integerFunction)
        return $"(({left}) >> (({right}) & {mask}))";

      var unsigned = type.IsLong
        ? (type.IsSigned ? $"unpack('Q', pack('q', {left}))" : left)
        : $"({left} & {Mask(type)})";
      var shift = this._integerFunction
        ? $"do {{ no integer; ({unsigned}) >> (({right}) & {mask}) }}"
        : $"(({unsigned}) >> (({right}) & {mask}))";
      return type.Representation == IrType.U64 ? shift : Wrap(type, shift);
    }

    private string EmitConvert(IrConvert convert) {
      if (this.TryEmitFloatThroughBigInt(convert) is { } direct)
        return direct;
      if (this.TryEmitLowBitsConversion(convert) is { } low)
        return low;

      var operand = this.EmitExpr(convert.Operand);
      var target = convert.Type.Integral;
      var source = convert.Operand.Type.Integral;
      if (target == source)
        return operand;

      if (source.IsBigInt && this.IsMaskedInto(convert.Operand, target))
        return operand;
      if (target.IsBigInt || source.IsBigInt)
        return this.EmitBigConvert(convert.Contract, source, target, operand);

      if (target == IrType.F32 && source.IsLong)
        return $"{this.HelperCall(PerlHelpers.IntToF32)}({operand})";
      // perl holds a binary32 as a double, and a sum with 0.0 would take the sign of a -0 (#4284).
      if (target == IrType.F32)
        return this.RoundFloat(IrType.F32, source.IsFloat ? operand : $"({operand} + 0.0)");
      if (target == IrType.F64 && source.IsFloat)
        return operand;
      if (target == IrType.F64)
        return source.IsLong && this.FloatBound(convert) > ExactIntegers ? ToDouble(operand) : $"({operand} + 0.0)";

      // A double the narrowing made of an integer is that integer (#3526): its conversion compares integers, without int(...). An f32
      // holds only 24 bits, so it may have rounded the integer.
      if (source == IrType.F64 && convert.Operand is IrConvert { Operand: { Type.IsInteger: true } integral } && this.TryEmitIntegerConversion(convert, integral) is { } exact)
        return exact;

      if (source.IsFloat) {
        var upper = target.IsSigned
          ? (target.IsLong ? "9223372036854775808.0" : (1UL << (target.Bits - 1)).ToString(CultureInfo.InvariantCulture) + ".0")
          : target.IsLong ? "18446744073709551616.0" : (1UL << target.Bits).ToString(CultureInfo.InvariantCulture) + ".0";
        var trap = convert.Contract == IrConversion.Trap;
        var fail = $"die(\"Overflow: conversion outside {target}\\n\")";
        // A plain float is read twice rather than held in a do block: a number between the bounds just outside the
        // range truncates into it, and NaN and the infinities fail both comparisons.
        if (trap && !target.IsLong && !this._integerFunction && IsPlainNumber(operand)) {
          var below = (long.Parse(Minimum(target), CultureInfo.InvariantCulture) - 1).ToString(CultureInfo.InvariantCulture);
          var above = (long.Parse(Maximum(target), CultureInfo.InvariantCulture) + 1).ToString(CultureInfo.InvariantCulture);
          return $"({operand} > {below} && {operand} < {above} ? int({operand}) : {fail})";
        }
        var nanVal = trap ? fail : "0";
        var lowVal = trap ? fail : Minimum(target);
        var highVal = trap ? fail : Maximum(target);
        // Past the bounds int has given a plain integer of the target's range, which needs no wrapping below 64 bits.
        var norm = target == IrType.U64 ? "unpack('Q', pack('Q', $_v))" : target.IsLong ? Wrap(target, "$_v") : "$_v";
        return $"do {{ no integer; my $_v = int({operand}); $_v != $_v ? {nanVal} : $_v < {Minimum(target)} ? {lowVal} : $_v >= {upper} ? {highVal} : {norm} }}";
      }

      // A value the range analysis bounds within the target needs no wrap and cannot trap (#3526).
      if (ValueRange.Of(target).Covers(this.RangeAt(convert.Operand, ValueRange.Of(source))))
        return operand;

      if (convert.Contract == IrConversion.Wrap) {
        if (target == IrType.I64 && source == IrType.U64)
          return $"unpack('q', pack('Q', {operand}))";
        if (target == IrType.U64 && source == IrType.I64)
          return $"unpack('Q', pack('q', {operand}))";
        return Wrap(target, operand);
      }

      return $"do {{ my $_v = {operand}; $_v < {Minimum(target)} || $_v > {Maximum(target)} ? die(\"Overflow: conversion outside {target}\\n\") : $_v }}";
    }

    /// <summary>
    /// The conversion of a double that holds an integer, bounded within 2^53, to an integer type of 32 bits or fewer, computed on the integer: that integer
    /// where the range analysis bounds it inside the target, else wrapped, saturated or trapped as the contract says.
    /// </summary>
    private string? TryEmitIntegerConversion(IrConvert convert, IrExpr integral) {
      var target = convert.Type.Integral;
      // The double holds the integer exactly only up to 2^53, and an unsigned 64-bit integer compares as perl's unsigned.
      var held = this.RangeAt(integral, ValueRange.Of(integral.Type.Integral));
      if (target.IsLong || integral.Type.Integral.Representation == IrType.U64 || held.Min < -(Int128)ExactIntegers || held.Max > (Int128)ExactIntegers)
        return null;

      var value = this.EmitExpr(integral);
      if (ValueRange.Of(target).Covers(held))
        return value;

      return convert.Contract switch {
        IrConversion.Wrap => Wrap(target, value),
        IrConversion.Saturate => $"do {{ my $_v = {value}; $_v < {Minimum(target)} ? {Minimum(target)} : $_v > {Maximum(target)} ? {Maximum(target)} : $_v }}",
        _ => $"do {{ my $_v = {value}; $_v < {Minimum(target)} || $_v > {Maximum(target)} ? die(\"Overflow: conversion outside {target}\\n\") : $_v }}"
      };
    }

    private string EmitStep(IrStep step) {
      var type = step.Type.Integral;
      var delta = step.Increment ? "+" : "-";
      var one = type.IsFloat ? "1.0" : "1";
      string nextExpr(string cur) {
        if (type.IsBigInt)
          return $"{this.HelperCall(step.Increment ? PerlHelpers.BigAdd : PerlHelpers.BigSubtract)}({cur}, 1)";
        if (type.IsFloat)
          return this.RoundFloat(type, $"({cur} {delta} {one})");
        if (step.Trap) {
          var limit = step.Increment ? Maximum(type) : Minimum(type);
          return $"({cur} == {limit} ? die(\"Overflow: step outside {type}\\n\") : {Wrap(type, this.InInteger($"({cur} {delta} 1)"))})";
        }
        return Wrap(type, this.InInteger($"({cur} {delta} 1)"));
      }

      // A variable of the function or of the module (#3022) is stepped by its name.
      if (step.Target is not IrArrayLoad load) {
        var name = this.EmitExpr(step.Target);
        return step.Postfix
          ? $"do {{ my $_old = {name}; {name} = {nextExpr("$_old")}; $_old }}"
          : $"do {{ {name} = {nextExpr(name)}; {name} }}";
      }
      var arr = this.EmitExpr(load.Array);
      var idx = this.EmitExpr(load.Index);
      // A view is stepped in its buffer, at its offset (#4275).
      var bound = load.Array.Type.IsView
        ? $"my ($_s, $_i) = ({arr}, {idx}); die \"IndexOutOfRange: index $_i\\n\" if $_i < 0 || $_i >= $_s->[2]; my $_a = $_s->[0]; $_i += $_s->[1];"
        : $"my $_a = {arr}; my $_i = {idx}; die \"IndexOutOfRange: index $_i\\n\" if $_i >= @$_a || $_i < 0;";
      return step.Postfix
        ? $"do {{ {bound} my $_old = $_a->[$_i]; $_a->[$_i] = {nextExpr("$_old")}; $_old }}"
        : $"do {{ {bound} $_a->[$_i] = {nextExpr("$_a->[$_i]")}; $_a->[$_i] }}";
    }

    private string EmitScalarIntrinsic(IrIntrinsic intrinsic) {
      var args = intrinsic.Arguments.Select(this.EmitExpr).ToArray();
      var type = intrinsic.Type.Integral;
      switch (intrinsic.Op) {
        case IrIntrinsicOp.Abs when type.IsFloat:
          return this.RoundFloat(type, $"abs({args[0]})");
        case IrIntrinsicOp.Abs when !type.IsSigned:
          return args[0];
        case IrIntrinsicOp.Abs:
          return $"do {{ my $_v = {args[0]}; $_v == {Minimum(type)} ? die(\"Overflow: abs outside {type}\\n\") : abs($_v) }}";
        case IrIntrinsicOp.Min when !type.IsFloat:
          return BindBinary(args[0], args[1], "($_l < $_r ? $_l : $_r)");
        case IrIntrinsicOp.Max when !type.IsFloat:
          return BindBinary(args[0], args[1], "($_l > $_r ? $_l : $_r)");
        case IrIntrinsicOp.Min:
          if (this._profile.HasC99Posix) {
            this._usesPosix = true;
            return this.RoundFloat(type, BindBinary(args[0], args[1],
              "(POSIX::isnan($_l) ? $_l : POSIX::isnan($_r) ? $_r : $_l < $_r ? $_l : $_r < $_l ? $_r : POSIX::signbit($_l) ? $_l : $_r)"));
          }
          return this.RoundFloat(type, BindBinary(args[0], args[1],
            $"($_l != $_l ? $_l : $_r != $_r ? $_r : $_l < $_r ? $_l : $_r < $_l ? $_r : {this.HelperCall(PerlHelpers.FloatSignBit)}($_l) ? $_l : $_r)"));
        case IrIntrinsicOp.Max:
          if (this._profile.HasC99Posix) {
            this._usesPosix = true;
            return this.RoundFloat(type, BindBinary(args[0], args[1],
              "(POSIX::isnan($_l) ? $_l : POSIX::isnan($_r) ? $_r : $_l > $_r ? $_l : $_r > $_l ? $_r : POSIX::signbit($_r) ? $_l : $_r)"));
          }
          return this.RoundFloat(type, BindBinary(args[0], args[1],
            $"($_l != $_l ? $_l : $_r != $_r ? $_r : $_l > $_r ? $_l : $_r > $_l ? $_r : {this.HelperCall(PerlHelpers.FloatSignBit)}($_r) ? $_l : $_r)"));
        case IrIntrinsicOp.Sign when intrinsic.Arguments[0].Type.IsFloat:
          return $"do {{ my $_v = {args[0]}; die \"ArithmeticException: NaN has no sign\\n\" if $_v != $_v; $_v < 0 ? -1 : $_v > 0 ? 1 : 0 }}";
        case IrIntrinsicOp.Sign:
          return $"do {{ my $_v = {args[0]}; $_v < 0 ? -1 : $_v > 0 ? 1 : 0 }}";
        case IrIntrinsicOp.Sqrt:
          if (this._profile.HasC99Posix) {
            this._usesPosix = true;
            return this.RoundFloat(type, $"do {{ my $_v = {args[0]}; POSIX::isnan($_v) || $_v < 0 ? POSIX::NAN() : sqrt($_v) }}");
          }
          return this.RoundFloat(type, $"do {{ my $_v = {args[0]}; $_v != $_v || $_v < 0 ? unpack('d', pack('Q', 9221120237041090560)) : sqrt($_v) }}");
        case IrIntrinsicOp.Floor:
          this._usesPosix = true;
          return this.RoundFloat(type, $"POSIX::floor({args[0]})");
        case IrIntrinsicOp.Ceiling:
          this._usesPosix = true;
          return this.RoundFloat(type, $"POSIX::ceil({args[0]})");
        case IrIntrinsicOp.Truncate:
          if (this._profile.HasC99Posix) {
            this._usesPosix = true;
            return this.RoundFloat(type, $"POSIX::trunc({args[0]})");
          }
          return this.RoundFloat(type, $"{this.HelperCall(PerlHelpers.FloatTrunc)}({args[0]})");
        case IrIntrinsicOp.RoundEven:
          if (this._profile.HasC99Posix) {
            this._usesPosix = true;
            return this.RoundFloat(type, $"POSIX::rint({args[0]})");
          }
          return this.RoundFloat(type, $"{this.HelperCall(PerlHelpers.FloatRoundEven)}({args[0]})");
        case IrIntrinsicOp.RoundAway:
          if (this._profile.HasC99Posix) {
            this._usesPosix = true;
            return this.RoundFloat(type, $"POSIX::round({args[0]})");
          }
          return this.RoundFloat(type, $"{this.HelperCall(PerlHelpers.FloatRoundAway)}({args[0]})");
        case IrIntrinsicOp.RoundHalfUp:
          return this.RoundFloat(type, $"{this.HelperCall(PerlHelpers.RoundHalfUp)}({args[0]})");
        case IrIntrinsicOp.FloatBits:
          return intrinsic.Arguments[0].Type.Representation == IrType.F32
            ? $"unpack('l', pack('f', {args[0]}))"
            : $"unpack('q', pack('d', {args[0]}))";
        case IrIntrinsicOp.BitsFloat:
          return intrinsic.Arguments[0].Type.Representation == IrType.I32
            ? $"unpack('f', pack('l', {args[0]}))"
            : $"unpack('d', pack('q', {args[0]}))";
        case IrIntrinsicOp.IsNaN:
          if (this._profile.HasC99Posix) {
            this._usesPosix = true;
            return $"(POSIX::isnan({args[0]}) ? 1 : 0)";
          }
          return $"do {{ my $_v = {args[0]}; ($_v != $_v) ? 1 : 0 }}";
        case IrIntrinsicOp.IsInfinity:
          if (this._profile.HasC99Posix) {
            this._usesPosix = true;
            return $"(POSIX::isinf({args[0]}) ? 1 : 0)";
          }
          return $"do {{ my $_v = {args[0]}; ($_v == $_v && ($_v == 9**9**9 || $_v == -9**9**9)) ? 1 : 0 }}";
        case IrIntrinsicOp.IsFinite:
          if (this._profile.HasC99Posix) {
            this._usesPosix = true;
            return $"(POSIX::isfinite({args[0]}) ? 1 : 0)";
          }
          return $"do {{ my $_v = {args[0]}; ($_v == $_v && $_v != 9**9**9 && $_v != -9**9**9) ? 1 : 0 }}";
        case IrIntrinsicOp.IsNegative:
          if (this._profile.HasC99Posix) {
            this._usesPosix = true;
            return $"(POSIX::signbit({args[0]}) ? 1 : 0)";
          }
          return $"{this.HelperCall(PerlHelpers.FloatSignBit)}({args[0]})";
        case IrIntrinsicOp.IsNormal:
          if (this._profile.HasC99Posix) {
            this._usesPosix = true;
            return $"(POSIX::isnormal({args[0]}) ? 1 : 0)";
          }
          return $"{this.HelperCall(PerlHelpers.FloatIsNormal)}({args[0]})";
        case IrIntrinsicOp.IsSubnormal:
          if (this._profile.HasC99Posix) {
            this._usesPosix = true;
            return $"do {{ my $_v = {args[0]}; (POSIX::isfinite($_v) && $_v != 0 && !POSIX::isnormal($_v)) ? 1 : 0 }}";
          }
          return $"do {{ my $_v = {args[0]}; ($_v == $_v && $_v != 9**9**9 && $_v != -9**9**9 && $_v != 0 && !{this.HelperCall(PerlHelpers.FloatIsNormal)}($_v)) ? 1 : 0 }}";
        case IrIntrinsicOp.IsInteger:
          if (this._profile.HasC99Posix) {
            this._usesPosix = true;
            return $"do {{ my $_v = {args[0]}; (POSIX::isfinite($_v) && POSIX::trunc($_v) == $_v) ? 1 : 0 }}";
          }
          return $"do {{ my $_v = {args[0]}; ($_v == $_v && $_v != 9**9**9 && $_v != -9**9**9 && {this.HelperCall(PerlHelpers.FloatTrunc)}($_v) == $_v) ? 1 : 0 }}";
        case IrIntrinsicOp.CopySign:
          if (this._profile.HasC99Posix) {
            this._usesPosix = true;
            return this.RoundFloat(type, $"POSIX::copysign({args[0]}, {args[1]})");
          }
          return this.RoundFloat(type, $"{this.HelperCall(PerlHelpers.FloatCopySign)}({args[0]}, {args[1]})");
        case IrIntrinsicOp.HighWord:
          return $"((unpack('Q', pack('q', {args[0]})) >> 32) & 0xFFFFFFFF)";
        case IrIntrinsicOp.JoinWords:
          return $"unpack('q', pack('Q', ((({args[0]}) & 0xFFFFFFFF) << 32) | (({args[1]}) & 0xFFFFFFFF)))";
        case IrIntrinsicOp.FormatDotNet or IrIntrinsicOp.FormatEcma: {
          var argType = intrinsic.Arguments[0].Type;
          if (argType.IsBigInt)
            return $"{this.HelperCall(PerlHelpers.BigText)}({args[0]})";
          if (argType.IsFloat) {
            var dotnet = intrinsic.Op == IrIntrinsicOp.FormatDotNet ? "1" : "0";
            var isF32 = argType.Representation == IrType.F32 ? "1" : "0";
            return $"{this.HelperCall(PerlHelpers.FormatFloat)}({args[0]}, {dotnet}, {isF32})";
          }
          return argType.Representation == IrType.U64 ? $"sprintf('%u', {args[0]})" : $"sprintf('%d', {args[0]})";
        }
        case IrIntrinsicOp.FixedEcma:
          // The exact value of the double, mantissa times a power of two, scaled by Math::BigInt and rounded with a tie to the larger magnitude.
          return $"{this.HelperCall(PerlHelpers.FixedEcma)}({args[0]}, {NumberTextOperations.DigitsOf(intrinsic)!.Value.ToString(CultureInfo.InvariantCulture)})";
        case IrIntrinsicOp.FormatBoolDotNet:
          return $"(({args[0]}) ? 'True' : 'False')";
        case IrIntrinsicOp.FormatVisualBasic: {
          // %.15G (%.7G of an f32) rounds the exact value half to even, as VarBstrFromR8 does.
          var separator = NumberTextOperations.SeparatorOf(intrinsic)!.Value.ToString();
          return $"{this.HelperCall(PerlHelpers.FormatVisualBasic)}({args[0]}, {(intrinsic.Arguments[0].Type.Representation == IrType.F32 ? 7 : 15)}, {PerlNaming.StringLiteral(separator)})";
        }
        case IrIntrinsicOp.ParseNumberEcma:
          // ECMA-262's StringToNumber: perl's own numification takes other forms ("0 but true", " 12abc").
          return $"{this.HelperCall(PerlHelpers.ParseNumberEcma)}({args[0]})";
        case IrIntrinsicOp.RegexTest: {
          // Each code unit is a character of the Perl string, and the pattern names them all (#1399).
          var (pattern, flags) = RegexOperations.Of(intrinsic);
          return $"(({args[0]}) =~ m/{RegexOperations.ToPerl(pattern, flags)}/ ? 1 : 0)";
        }
        case IrIntrinsicOp.ParseIntEcma:
          return $"{this.HelperCall(PerlHelpers.ParseIntEcma)}({args[0]}, {(args.Length > 1 ? args[1] : "0")})";
        case IrIntrinsicOp.ParseFloatEcma:
          return $"{this.HelperCall(PerlHelpers.ParseFloatEcma)}({args[0]})";
        case IrIntrinsicOp.FormatRadix: {
          var (radix, padding, upper, mode) = NumberTextOperations.RadixOf(intrinsic)!.Value;
          var bits = intrinsic.Arguments[0].Type.Integral.Bits.ToString(CultureInfo.InvariantCulture);
          return $"{this.HelperCall(PerlHelpers.FormatRadix)}({args[0]}, {bits}, {radix.ToString(CultureInfo.InvariantCulture)}, {padding.ToString(CultureInfo.InvariantCulture)}, {(upper ? 1 : 0)}, {(mode == RadixMode.TwoComplement ? 1 : 0)})";
        }
        case IrIntrinsicOp.ToUint32:
          // ECMA-262's ToUint32: NaN and the infinities are 0, the rest is truncated and taken modulo 2^32.
          this._usesPosix = true;
          return $"{this.HelperCall(PerlHelpers.ToUint32)}({args[0]})";
        case IrIntrinsicOp.ToInt32:
          this._usesPosix = true;
          this.UseHelper(PerlHelpers.ToUint32);
          return $"{this.HelperCall(PerlHelpers.ToInt32)}({args[0]})";
        case IrIntrinsicOp.FormatBoolEcma:
          return $"(({args[0]}) ? 'true' : 'false')";
        default:
          return this.UnsupportedOp(intrinsic.Op.ToString());
      }
    }

    /// <summary>
    /// A comparison as a perl condition. A <c>Math::BigInt</c> compared with a plain number through its
    /// overloaded operator makes a <c>Math::BigInt</c> of the number every time, at ten times the cost of
    /// the helper, which compares plain integers natively and a long <c>Math::BigInt</c> by its sign.
    /// </summary>
    private string EmitComparison(IrBinary comparison, string symbol) {
      var left = this.EmitExpr(comparison.Left);
      var right = this.EmitExpr(comparison.Right);
      return comparison.Left.Type.IsBigInt && comparison.Right.Type.IsBigInt
        ? $"{this.HelperCall(PerlHelpers.BigCompare)}({left}, {right}) {symbol} 0"
        : $"{left} {symbol} {right}";
    }

    private static bool TryComparisonOperator(IrBinaryOp op, out string symbol) {
      symbol = op switch {
        IrBinaryOp.Equal => "==",
        IrBinaryOp.NotEqual => "!=",
        IrBinaryOp.Less => "<",
        IrBinaryOp.LessOrEqual => "<=",
        IrBinaryOp.Greater => ">",
        IrBinaryOp.GreaterOrEqual => ">=",
        _ => ""
      };
      return symbol.Length > 0;
    }

    private string InInteger(string expr)
      => this._integerFunction ? expr : $"do {{ use integer; {expr} }}";

    private static string Wrap(IrType type, string expr) {
      if (type.Representation == IrType.I64)
        return expr;
      if (type.Representation == IrType.U64)
        return $"unpack('Q', pack('Q', {expr}))";
      var masked = $"(({expr}) & {Mask(type)})";
      if (!type.IsSigned)
        return masked;
      var sign = $"0x{1UL << (type.Bits - 1):X}";
      return $"(({masked} ^ {sign}) - {sign})";
    }

    private static string FormatScalarConstant(IrType type, long value) {
      type = type.Integral;
      if (type.Representation == IrType.Bool)
        return value != 0 ? "1" : "0";
      if (!type.IsFloat)
        return FormatIntConstant(type, value);

      if (type.Representation == IrType.F32) {
        var bits = unchecked((uint)value);
        var f = BitConverter.UInt32BitsToSingle(bits);
        if (float.IsPositiveInfinity(f)) return "9**9**9";
        if (float.IsNegativeInfinity(f)) return "-9**9**9";
        if (float.IsNaN(f) || (f == 0f && (bits & 0x80000000u) != 0))
          return $"unpack('f', pack('L', {bits.ToString(CultureInfo.InvariantCulture)}))";
        return $"unpack('f', pack('L', {bits.ToString(CultureInfo.InvariantCulture)}))";
      }

      var dbits = unchecked((ulong)value);
      var d = BitConverter.UInt64BitsToDouble(dbits);
      if (double.IsPositiveInfinity(d)) return "9**9**9";
      if (double.IsNegativeInfinity(d)) return "-9**9**9";
      if (double.IsNaN(d) || (d == 0d && (dbits & 0x8000000000000000UL) != 0))
        return $"unpack('d', pack('Q', {dbits.ToString(CultureInfo.InvariantCulture)}))";
      var text = d.ToString("R", CultureInfo.InvariantCulture);
      if (!text.Contains('.') && !text.Contains('E') && !text.Contains('e'))
        text += ".0";
      return text;
    }

    private static string FormatIntConstant(IrType type, long value)
      => type.Representation == IrType.U64
        ? unchecked((ulong)value).ToString(CultureInfo.InvariantCulture)
        : value.ToString(CultureInfo.InvariantCulture);

    private static string Mask(IrType type)
      => type.IsLong ? "18446744073709551615" : $"0x{(1UL << type.Bits) - 1:X}";

    /// <summary>
    /// A float made a BigInt and the BigInt an integer of at most 32 bits that traps outside its range, as
    /// the count of a BigInt shift by <c>BigInt(x)</c> is written: the truncation and the two checks on the
    /// float itself, without the BigInt between them. <see langword="null"/> for any other conversion.
    /// </summary>
    private string? TryEmitFloatThroughBigInt(IrConvert convert) {
      var target = convert.Type.Integral;
      if (convert is not { Contract: IrConversion.Trap, Operand: IrConvert { Type.IsBigInt: true, Operand: { Type.IsFloat: true } value } }
          || !target.IsInteger || target.IsLong)
        return null;
      var operand = this.EmitExpr(value);
      return $"do {{ no integer; my $_v = int({operand}); $_v != $_v || $_v == 9**9**9 || $_v == -9**9**9 ? die(\"Overflow: conversion outside bigint\\n\")"
        + $" : $_v < {Minimum(target)} || $_v > {Maximum(target)} ? die(\"Overflow: conversion outside {target}\\n\") : $_v }}";
    }

    private static string Minimum(IrType type)
      => type.IsSigned
        ? (type.IsLong ? long.MinValue : -(1L << (type.Bits - 1))).ToString(CultureInfo.InvariantCulture)
        : "0";

    private static string Maximum(IrType type)
      => type.IsSigned
        ? (type.IsLong ? long.MaxValue : (1L << (type.Bits - 1)) - 1).ToString(CultureInfo.InvariantCulture)
        : type.IsLong ? "18446744073709551615" : ((1UL << type.Bits) - 1).ToString(CultureInfo.InvariantCulture);

    private static string BindBinary(string left, string right, string body)
      => $"do {{ my ($_l, $_r) = ({left}, {right}); {body} }}";

  }

}
