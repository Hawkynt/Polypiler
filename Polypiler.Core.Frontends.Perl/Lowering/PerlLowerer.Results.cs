using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.Perl.Ast;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Perl.Lowering;

/// <summary>
/// The results of subs without a contract that return references (#1595): a sub whose every return
/// gives the same array or hash reference returns that type, proven from its body, rather than a
/// scalar of any kind, which cannot hold one.
/// </summary>
internal sealed partial class PerlLowerer {

  /// <summary>The result types proven for subs without a result contract, by package and name.</summary>
  private readonly Dictionary<(string Package, string Name), IrType> _inferredResults = [];

  /// <summary>While a sub's result is being proven, the type of each value it returns; <see langword="null"/> for a return of nothing.</summary>
  private List<IrType?>? _returned;

  /// <summary>A returned value as the sub's result type, or as it stands while that type is being proven.</summary>
  private IrExpr Returned(IrExpr value) {
    if (this._returned is { } returned) {
      returned.Add(value.Type);
      return value;
    }
    return this.ToType(value, this._currentReturnType);
  }

  /// <summary>What a return of nothing gives: <c>undef</c> as the sub's result type.</summary>
  private IrExpr? ReturnedNothing() {
    this._returned?.Add(null);
    return this._currentReturnType == IrType.Void ? null : DefaultExpr(this._currentReturnType);
  }

  /// <summary>
  /// The result type of a sub without a result contract whose returns give a reference: the one type
  /// every returned value has, when that is not a scalar and a return of nothing can be <c>undef</c>
  /// in it - an optional of it where the reference has no <c>null</c>, as a map. <see langword="null"/> where that does not hold, and the sub's result stays a scalar of
  /// any kind. The sub is lowered once to see its returns; what that lowering made is dropped.
  /// </summary>
  private IrType? InferResult(string package, string name, PerlSub sub) {
    if (this._contracts.TryGetType(package, name, "return", out _) || !ReturnsReference(sub))
      return null;

    var returned = this._returned = [];
    var lowered = this.Speculatively(() => this.LowerSubroutine(package, name, sub, false));
    this._returned = null;
    if (!lowered)
      return null;

    var values = returned.OfType<IrType>().Distinct().ToArray();
    if (values is not [var type] || IsScalar(type))
      return null;
    // A return of nothing is undef: null in a reference that may be null, none in an optional of a map (#1756).
    return !returned.Contains(null) || type.IsNullable ? type : type.IsOptionalReference ? IrType.Optional(type) : null;
  }

  /// <summary>
  /// Runs a lowering to see what it gives and drops what it made: the helpers, functions, records, types,
  /// globals, tests and exports it added.
  /// </summary>
  /// <returns>Whether it lowered without a refusal.</returns>
  private bool Speculatively(System.Action lowering) {
    var generated = this._generated.Keys.ToHashSet();
    var lowered = this._loweredFunctions.Keys.ToHashSet();
    var records = this._recordTypes.Keys.ToHashSet();
    var (types, globals, tests, exports) = (this._types.Count, this._globals.Count, this._testFunctions.Count, this._exports.Count);
    try {
      lowering();
      return true;
    } catch (Refusal) {
      return false;
    } finally {
      foreach (var key in this._generated.Keys.Except(generated).ToArray())
        this._generated.Remove(key);
      foreach (var key in this._loweredFunctions.Keys.Except(lowered).ToArray())
        this._loweredFunctions.Remove(key);
      foreach (var key in this._recordTypes.Keys.Except(records).ToArray())
        this._recordTypes.Remove(key);
      this._types.RemoveRange(types, this._types.Count - types);
      this._globals.RemoveRange(globals, this._globals.Count - globals);
      this._testFunctions.RemoveRange(tests, this._testFunctions.Count - tests);
      this._exports.RemoveRange(exports, this._exports.Count - exports);
    }
  }

  /// <summary>Whether a sub returns an anonymous array or hash or a reference taken with <c>\</c>, explicitly or as its last statement.</summary>
  private static bool ReturnsReference(PerlSub sub) {
    static bool IsReference(PerlExpr? value)
      => (value is PerlList { Parenthesized: false, Items: [var first, ..] } ? first : value) is PerlAnonArray or PerlAnonHash or PerlUnary { Operator: "\\" };
    return sub.Body!.Statements is [.., PerlExpressionStatement { Modifier: null, Expression: var last }] && IsReference(last)
      || PerlWalk.Descendants(sub.Body!, intoSubs: false).Any(node => node is PerlJump { Keyword: "return", Value: var value } && IsReference(value));
  }

}
