using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.Perl.Semantics;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Perl.Lowering;

/// <summary>
/// Perl's scalars as the IR's variants (#1595, ADR 0300): a scalar whose kind the source does not fix -
/// a parameter or a result without a contract, a lexical scalar - is a <c>variant</c>, and an operator
/// on one is the call of a helper of <see cref="PerlHelpers"/>, which the semantics table classifies.
/// The shared de-dynamicization types what it can prove; the rest stays dynamic with perl's meaning.
/// </summary>
internal sealed partial class PerlLowerer {

  /// <summary>Whether a type is one of perl's scalars: a number, a string, a comparison's result, one of them or <c>undef</c>, or a variant.</summary>
  private static bool IsScalar(IrType type)
    => type.IsVariant || type.IsNumeric || type == IrType.Bool || type == IrType.String || type.IsOptional && IsScalar(type.Underlying!);

  /// <summary>Whether an expression may be read twice: a local, a constant.</summary>
  private static bool IsPure(IrExpr expression) => expression is IrLocalRef or IrConst or IrStrConst;

  /// <summary>A scalar as a variant: an IV, a UV, an NV, a string, a comparison's result, <c>undef</c>.</summary>
  private IrExpr Boxed(IrExpr value) {
    var type = value.Type;
    if (type.IsVariant)
      return value;
    if (type == IrType.Bool)
      return new IrVariantOf(IrVariantTag.Bool, value);
    if (type == IrType.String)
      return new IrVariantOf(IrVariantTag.String, value);
    if (type.IsFloat)
      return new IrVariantOf(IrVariantTag.F64, PerlBounds.Promote(value, IrType.F64));
    if (type == IrType.U64) {
      if (value is IrConst constant)
        return unchecked((ulong)constant.Value) <= long.MaxValue
          ? new IrVariantOf(IrVariantTag.I64, new IrConst(IrType.I64, constant.Value))
          : new IrVariantOf(IrVariantTag.U64, value);
      if (!IsPure(value))
        return this.ViaBoxer(value);
      return new IrConditional(new IrBinary(IrBinaryOp.LessOrEqual, value, new IrConst(IrType.U64, long.MaxValue)),
        new IrVariantOf(IrVariantTag.I64, new IrConvert(IrType.I64, value, IrConversion.Wrap)), new IrVariantOf(IrVariantTag.U64, value));
    }
    if (type.IsInteger)
      return new IrVariantOf(IrVariantTag.I64, PerlBounds.Promote(value, IrType.I64));
    if (value is IrNone)
      return Undefined();
    // An object of the file's classes, a blessed reference, as perl holds it in a scalar (#1889).
    if (type.ClassType is { } objectClass && this._classesByIr.ContainsKey(objectClass))
      return new IrVariantOf(IrVariantTag.Object, value);
    if (type.IsOptional && IsScalar(type.Underlying!))
      return IsPure(value) ? new IrConditional(new IrIsNone(value), Undefined(), this.Boxed(new IrUnwrap(value))) : this.ViaBoxer(value);
    throw this.Fail(PerlFrontend.ScalarUnsupported, $"converting {type} to a scalar");
  }

  /// <summary>The private functions the lowering adds to the module, by name, in the order they were made.</summary>
  private readonly Dictionary<string, IrFunction> _generated = new(StringComparer.Ordinal);

  /// <summary>The call of a private function of the module that the lowering makes once, on its first call.</summary>
  private IrCall CallGenerated(string name, Func<IrFunction> build, params IrExpr[] arguments) {
    if (!this._generated.TryGetValue(name, out var function))
      this._generated[name] = function = build();
    return new IrCall(function.Name, function.ReturnType, arguments);
  }

  /// <summary>
  /// A value that boxes by its kind - a UV that may be an IV, an optional that may be <c>undef</c> - and is
  /// no local: the call of a function of the module that takes it as its parameter and boxes that.
  /// </summary>
  private IrExpr ViaBoxer(IrExpr value) {
    var name = "PerlBox_" + new string([.. value.Type.ToString().Select(c => char.IsLetterOrDigit(c) ? c : '_')]);
    return this.CallGenerated(name, () => {
      var parameter = new IrLocal("value", value.Type);
      return new IrFunction(name, false, IrType.Variant, [parameter], [], new IrBlock([new IrReturn(this.Boxed(new IrLocalRef(parameter)))]));
    }, value);
  }

  /// <summary>
  /// List::Util's <c>min</c> or <c>max</c> of two scalars of any kind: the later value where it compares
  /// below (above) the earlier one numerically, else the earlier one - the value itself, not its number.
  /// </summary>
  private IrExpr DynamicMinMax(bool min, IrExpr left, IrExpr right) {
    var name = min ? "PerlMin" : "PerlMax";
    return this.CallGenerated(name, () => {
      var (a, b) = (new IrLocal("a", IrType.Variant), new IrLocal("b", IrType.Variant));
      var replace = new IrCall(PerlHelpers.NumericCompare, IrType.Bool,
        [new IrConst(IrType.I32, _comparisonCodes[min ? IrBinaryOp.Greater : IrBinaryOp.Less]), new IrLocalRef(a), new IrLocalRef(b)]);
      return new IrFunction(name, false, IrType.Variant, [a, b], [],
        new IrBlock([new IrIf(replace, new IrBlock([new IrReturn(new IrLocalRef(b))]), null), new IrReturn(new IrLocalRef(a))]));
    }, this.Boxed(left), this.Boxed(right));
  }

  private static IrExpr Undefined() => new IrVariantOf(IrVariantTag.Undefined, null);

  /// <summary>A variant as a typed value where the source fixes the type: perl's text, number, IV or truth of it.</summary>
  private IrExpr Unboxed(IrExpr value, IrType target) {
    if (target.IsVariant)
      return value;
    if (target == IrType.String)
      return new IrCall(PerlHelpers.ToString, IrType.String, [value]);
    if (target == IrType.Bool)
      return new IrCall(PerlHelpers.Truthy, IrType.Bool, [value]);
    if (target.IsFloat)
      return PerlBounds.Promote(new IrCall(PerlHelpers.NumberValue, IrType.F64, [value]), target);
    if (target.IsInteger) {
      var iv = new IrCall(PerlHelpers.IntegerValue, IrType.I64, [value]);
      return target == IrType.I64 ? iv : new IrConvert(target, iv, IrConversion.Wrap);
    }
    if (target.IsOptional && IsScalar(target.Underlying!) && IsPure(value))
      return new IrConditional(new IrCall(PerlHelpers.Defined, IrType.Bool, [value]), new IrSome(this.Unboxed(value, target.Underlying!)), new IrNone(target));
    throw this.Fail(PerlFrontend.ScalarUnsupported, $"converting a scalar to {target}");
  }

  /// <summary>Whether a binary operator takes the dynamic path: either operand a variant.</summary>
  private static bool Dynamic(IrExpr left, IrExpr right) => left.Type.IsVariant || right.Type.IsVariant;

  /// <summary>The codes of <see cref="PerlHelpers.Arithmetic"/>.</summary>
  private static readonly Dictionary<IrBinaryOp, int> _arithmeticCodes = new() {
    [IrBinaryOp.Add] = 0, [IrBinaryOp.Subtract] = 1, [IrBinaryOp.Multiply] = 2, [IrBinaryOp.Divide] = 3, [IrBinaryOp.Remainder] = 4
  };

  /// <summary>The codes of <see cref="PerlHelpers.NumericCompare"/> and <see cref="PerlHelpers.StringCompare"/>.</summary>
  private static readonly Dictionary<IrBinaryOp, int> _comparisonCodes = new() {
    [IrBinaryOp.Equal] = 0, [IrBinaryOp.NotEqual] = 1, [IrBinaryOp.Less] = 2, [IrBinaryOp.LessOrEqual] = 3, [IrBinaryOp.Greater] = 4, [IrBinaryOp.GreaterOrEqual] = 5
  };

  /// <summary><c>+ - * / %</c> through the helper.</summary>
  private IrExpr DynamicArithmetic(IrBinaryOp op, IrExpr left, IrExpr right)
    => new IrCall(PerlHelpers.Arithmetic, IrType.Variant, [new IrConst(IrType.I32, _arithmeticCodes[op]), this.Boxed(left), this.Boxed(right)]);

  /// <summary><c>**</c> through the helper.</summary>
  private IrExpr DynamicPower(IrExpr left, IrExpr right)
    => new IrCall(PerlHelpers.Arithmetic, IrType.Variant, [new IrConst(IrType.I32, 5), this.Boxed(left), this.Boxed(right)]);

  /// <summary><c>== != &lt; &lt;= &gt; &gt;=</c> through the helper.</summary>
  private IrExpr DynamicComparison(IrBinaryOp op, IrExpr left, IrExpr right)
    => new IrCall(PerlHelpers.NumericCompare, IrType.Bool, [new IrConst(IrType.I32, _comparisonCodes[op]), this.Boxed(left), this.Boxed(right)]);

  /// <summary>The type two scalars share, or the variant where none holds both.</summary>
  private IrType CommonOrVariant(IrExpr left, IrExpr right) {
    if (left.Type == right.Type)
      return left.Type;
    if (left.Type.IsVariant || right.Type.IsVariant)
      return IrType.Variant;
    if (left.Type.IsNumeric && right.Type.IsNumeric && !(left.Type.IsFloat ^ right.Type.IsFloat) && this.TryCommonType(left, right) is { } common)
      return common;
    if (IsScalar(left.Type) && IsScalar(right.Type))
      return IrType.Variant;
    return this._bounds.CommonType(left, right, m => this.Fail(PerlFrontend.ScalarUnsupported, m));
  }

  /// <summary>A value of a type, which only its type is asked of.</summary>
  private static IrExpr Sample(IrType type) => new IrLocalRef(new IrLocal("sample", type));

  /// <summary>An expression the lowering builds, or <see langword="null"/> where it refuses one with an <see cref="InvalidOperationException"/>.</summary>
  private IrExpr? TryExact(Func<IrExpr> build) {
    try {
      return build();
    } catch (InvalidOperationException) {
      return null;
    }
  }

  private IrType? TryCommonType(IrExpr left, IrExpr right) {
    try {
      return this._bounds.CommonType(left, right, message => new InvalidOperationException(message));
    } catch (InvalidOperationException) {
      return null;
    }
  }

  /// <summary>A value of the common type of <see cref="CommonOrVariant"/>.</summary>
  private IrExpr ToCommon(IrExpr value, IrType common) => common.IsVariant ? this.Boxed(value) : PerlBounds.Promote(value, common);

  /// <summary><c>++</c> or <c>--</c> of a scalar lexical as a statement: perl's magic string increment, or one added or taken.</summary>
  private IrStmt DynamicStep(IrLocal local, bool increment)
    => new IrAssign(local, increment
      ? new IrCall(PerlHelpers.AutoIncrement, IrType.Variant, [new IrLocalRef(local)])
      : new IrCall(PerlHelpers.Arithmetic, IrType.Variant, [new IrConst(IrType.I32, 1), new IrLocalRef(local), new IrVariantOf(IrVariantTag.I64, new IrConst(IrType.I64, 1))]));

  /// <summary>perl's names of the string comparisons, in the order of the codes of <see cref="PerlHelpers.StringCompare"/>.</summary>
  private static readonly string[] _stringComparisons = ["seq", "sne", "slt", "sle", "sgt", "sge"];

  /// <summary>The helpers a module calls, with every helper they call, appended to its functions.</summary>
  private static List<IrFunction> WithHelpers(List<IrFunction> functions) {
    var called = functions.SelectMany(function => IrTree.Nodes(function.Body)).OfType<IrCall>().Select(call => call.Function).Where(PerlHelpers.IsHelper).ToHashSet(StringComparer.Ordinal);
    return [.. functions, .. PerlHelpers.Closure(called)];
  }

}
