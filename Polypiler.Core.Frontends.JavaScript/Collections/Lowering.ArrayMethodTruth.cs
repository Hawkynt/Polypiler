using System.Collections.Generic;
using System.Linq;
using Acornima;
using Acornima.Ast;
using Polypiler.Core.Frontends.JavaScript.Inference;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.JavaScript;

/// <summary>
/// The truth of <c>a.method</c> of an array, as <c>src.subarray ? src.subarray(…) : Uint8Array.from(src.slice(…))</c> asks
/// (#3019): a method of <c>%TypedArray%.prototype</c> (ECMA-262 §23.2.3) or of <c>Array.prototype</c> (§23.1.3) is a function,
/// which counts as true, on the arrays that have it; a key only the other kind has reads undefined, which counts as false. The
/// type of the array decides which it is, so the test is a constant and only the branch it takes is lowered.
/// </summary>
internal sealed partial class Lowering {

  /// <summary>The methods typed arrays and views have and Arrays do not.</summary>
  private static readonly HashSet<string> _typedOnly = ["subarray", "set"];

  /// <summary>The methods Arrays have and typed arrays do not.</summary>
  private static readonly HashSet<string> _plainOnly = ["push", "pop", "shift", "unshift", "splice", "concat", "flat", "flatMap", "toSpliced"];

  /// <summary>The methods both have.</summary>
  private static readonly HashSet<string> _both = [
    "at", "copyWithin", "entries", "every", "fill", "filter", "find", "findIndex", "findLast", "findLastIndex", "forEach", "includes",
    "indexOf", "join", "keys", "lastIndexOf", "map", "reduce", "reduceRight", "reverse", "slice", "some", "sort", "toLocaleString",
    "toReversed", "toSorted", "toString", "values", "with"];

  /// <summary>
  /// A test the types of arrays decide: what it comes out as, and the reads of a method of an array that may be absent it makes on the
  /// way, in their order, each of which throws a TypeError where the array is.
  /// </summary>
  private sealed record FeatureTest(bool Holds, IReadOnlyList<MemberExpression> Reads);

  /// <summary>
  /// What a test of whether arrays have methods comes out as: <c>a.method</c> of an array and a method of an Array or of a typed array,
  /// alone or under <c>!</c>, <c>&amp;&amp;</c> and <c>||</c>, where an operand the one before it rules out may be anything;
  /// <see langword="null"/> for any other test, and for a method only one of the two kinds has where the array may be of either (#2344)
  /// or is a stated <c>uint8[]</c> nothing decided (#1374).
  /// </summary>
  private FeatureTest? ArrayMethodTest(Node node) {
    switch (node) {
      case UnaryExpression { Operator: Operator.LogicalNot } not:
        return this.ArrayMethodTest(not.Argument) is { } inner ? inner with { Holds = !inner.Holds } : null;
      case LogicalExpression { Operator: Operator.LogicalAnd or Operator.LogicalOr } logical:
        var first = this.ArrayMethodTest(logical.Left);
        if (first is null || first.Holds == (logical.Operator == Operator.LogicalOr))
          return first;

        return this.ArrayMethodTest(logical.Right) is { } second ? new(second.Holds, [.. first.Reads, .. second.Reads]) : null;
      case MemberExpression { Computed: false, Object: Identifier or ThisExpression } member when Binder.KeyOf(member) is { } key && types.Of(member.Object) is { Kind: JsKind.Array } array:
        bool? plain = array.IsMixed || array is { IsStated: true, IsPlain: false } ? null : array.IsPlain;
        var has = _both.Contains(key) ? true : _typedOnly.Contains(key) ? !plain : _plainOnly.Contains(key) ? plain : null;
        return has is { } known ? new(known, array.IsAbsent ? [member] : []) : null;
      default:
        return null;
    }
  }

  /// <summary>
  /// The truth of an <see cref="ArrayMethodTest"/> in the IR, and that of <c>&amp;&amp;</c> and <c>||</c> whose left operand is one that
  /// leaves the right to say; <see langword="null"/> for any other node.
  /// </summary>
  private IrExpr? ArrayMethodTruth(Node node) {
    if (this.ArrayMethodTest(node) is { } test)
      return this.Checked(test, new IrConst(IrType.Bool, test.Holds ? 1 : 0));

    return node is LogicalExpression { Operator: Operator.LogicalAnd or Operator.LogicalOr } logical && this.ArrayMethodTest(logical.Left) is { } left
      ? this.Checked(left, this.Condition(logical.Right))
      : null;
  }

  /// <summary>A value behind the TypeErrors of the reads a test makes of an absent array.</summary>
  private IrExpr Checked(FeatureTest test, IrExpr value)
    => test.Reads.Reverse().Aggregate(value, (rest, read) => new IrConditional(new IrIsNull(this.Expression(read.Object)), new IrThrowExpression(rest.Type, this.AbsentRead(read)), rest));

  /// <summary>
  /// The branch of an <c>if</c>, or the arm of a <c>?:</c> whose value is dropped, that an <see cref="ArrayMethodTest"/> takes, behind the
  /// TypeErrors of its reads; <see langword="null"/> for any other test (#3019).
  /// </summary>
  private IrBlock? FeatureBranch(Node test, System.Func<bool, IrBlock> lower)
    => this.ArrayMethodTest(test) is { } decided
      ? new IrBlock([
        .. decided.Reads.Select(read => new IrIf(new IrIsNull(this.Expression(read.Object)), new IrBlock([new IrThrow(this.AbsentRead(read))]), null)),
        .. lower(decided.Holds).Statements
      ])
      : null;

  /// <summary>The TypeError node throws reading a method of null or of undefined, as the NullReferenceException that stands for it.</summary>
  private IrNew AbsentRead(MemberExpression read) => new(IrType.Object(IrExceptionClass.NullReferenceException), IrExceptionClass.Constructor(IrExceptionClass.NullReferenceException, 1),
    [new IrStrConst($"Cannot read properties of {(types.Of(read.Object).MayBeNull ? "null" : "undefined")} (reading '{Binder.KeyOf(read)}')")]);

}
