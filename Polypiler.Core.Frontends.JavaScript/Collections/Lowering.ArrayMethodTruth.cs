using System.Collections.Generic;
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
  /// Whether an array has the method <c>a.method</c> reads, where <c>a</c> is an array and <c>method</c> a method of an Array or of a
  /// typed array, and the array the read is of where it may be null, which throws a TypeError there as any read of null does;
  /// <see langword="null"/> for any other node.
  /// </summary>
  private (bool Has, Node? Nullable)? ArrayMethodTest(Node node) {
    if (node is UnaryExpression { Operator: Operator.LogicalNot } not)
      return this.ArrayMethodTest(not.Argument) is { } inner ? (!inner.Has, inner.Nullable) : null;

    if (node is not MemberExpression { Computed: false, Object: Identifier or ThisExpression } member || Binder.KeyOf(member) is not { } key
        || types.Of(member.Object) is not { Kind: JsKind.Array } array)
      return null;

    var plain = array.IsPlain || array.IsGrowable;
    bool? has = _both.Contains(key) ? true : _typedOnly.Contains(key) ? !plain : _plainOnly.Contains(key) ? plain : null;
    return has is { } known ? (known, array.IsAbsent ? member.Object : null) : null;
  }

  /// <summary>The truth of <see cref="ArrayMethodTest"/> in the IR, or <see langword="null"/> for any other node.</summary>
  private IrExpr? ArrayMethodTruth(Node node) {
    if (this.ArrayMethodTest(node) is not { } test)
      return null;

    var truth = new IrConst(IrType.Bool, test.Has ? 1 : 0);
    return test.Nullable is { } held ? new IrConditional(new IrIsNull(this.Expression(held)), new IrThrowExpression(IrType.Bool, NullRead(node)), truth) : truth;
  }

  /// <summary>
  /// The branch a test of <see cref="ArrayMethodTest"/> takes, lowered by <paramref name="lower"/>, behind the TypeError of reading
  /// the method of null where the array may be null; <see langword="null"/> for any other test (#3019).
  /// </summary>
  private T? TakenBranch<T>(Node test, System.Func<bool, T> lower, System.Func<IrExpr, IrExpr, T, T> guarded) where T : class {
    if (this.ArrayMethodTest(test) is not { } decided)
      return null;

    var held = decided.Nullable is { } nullable ? this.Expression(nullable) : null;
    var taken = lower(decided.Has);
    return held is null ? taken : guarded(new IrIsNull(held), NullRead(test), taken);
  }

  /// <summary>The TypeError node throws reading the method of null, as the NullReferenceException that stands for it.</summary>
  private static IrNew NullRead(Node node) => new(IrType.Object(IrExceptionClass.NullReferenceException), IrExceptionClass.Constructor(IrExceptionClass.NullReferenceException, 1),
    [new IrStrConst(NullMessage(node))]);

  /// <summary>node's message for reading the method of null.</summary>
  private static string NullMessage(Node node) => node switch {
    UnaryExpression unary => NullMessage(unary.Argument),
    MemberExpression { Property: Identifier { Name: var key } } => $"Cannot read properties of null (reading '{key}')",
    _ => "Cannot read properties of null"
  };

}
