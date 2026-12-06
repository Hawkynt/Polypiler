using System;
using System.Collections.Generic;
using Polypiler.Core.Frontends.Perl.Ast;
using Polypiler.Core.Frontends.Perl.Semantics;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Perl.Lowering;

/// <summary>
/// The functions of ntheory (Math::Prime::Util) in the Perl call map (#1966): a call of an imported
/// name, or of a name qualified with the module, becomes the call of a helper of
/// <see cref="PerlHelpers"/>. The other functions of the module stay refused by name.
/// </summary>
internal sealed partial class PerlLowerer {

  private static readonly string[] _numberTheoryModules = ["ntheory", "Math::Prime::Util"];

  /// <summary>The names a <c>use ntheory</c> imports, or every name for <c>:all</c>.</summary>
  private readonly HashSet<string> _numberTheoryImports = new(StringComparer.Ordinal);

  private bool _numberTheoryAll;

  private static bool IsNumberTheoryModule(string module) => Array.IndexOf(_numberTheoryModules, module) >= 0;

  private void ImportNumberTheory(PerlUse use) {
    foreach (var name in ConstantStrings(use.Imports))
      if (name == ":all")
        this._numberTheoryAll = true;
      else
        this._numberTheoryImports.Add(name.TrimStart('&'));
  }

  /// <summary>The function of ntheory a call names: qualified with the module, or imported and not a sub of the file's own.</summary>
  private string? NumberTheoryFunction(PerlCall call) {
    if (call.Builtin)
      return null;
    foreach (var module in _numberTheoryModules)
      if (call.Name.StartsWith(module + "::", StringComparison.Ordinal))
        return call.Name[(module.Length + 2)..];
    if (call.Name.Contains("::", StringComparison.Ordinal) || this._subs.ContainsKey(this.QualifiedCallee(call.Name)))
      return null;
    return this._numberTheoryAll || this._numberTheoryImports.Contains(call.Name) ? call.Name : null;
  }

  /// <summary>
  /// A call of <c>is_prime</c>, <c>primes</c>, <c>divisors</c>, <c>factor</c> or <c>divisor_sum</c>, or
  /// <see langword="null"/> for any other call. <c>divisors</c> and <c>factor</c> give the number of their
  /// elements in scalar context; <c>primes</c> gives its array, which a reference to it reads.
  /// </summary>
  private IrExpr? LowerNumberTheoryCall(PerlCall call, PerlWant want) {
    var name = this.NumberTheoryFunction(call);
    if (name is not ("is_prime" or "primes" or "divisors" or "factor" or "divisor_sum"))
      return null;
    var arguments = call.Arguments ?? [];
    if (arguments.Count is 0 || arguments.Count > (name == "primes" ? 2 : 1))
      throw this.Fail(PerlFrontend.ScalarUnsupported, $"{name} of {arguments.Count} arguments");
    var values = new List<IrExpr>();
    foreach (var argument in arguments)
      values.Add(this.NumberTheoryArgument(argument, name != "is_prime"));
    var longs = IrType.List(IrType.I64);
    switch (name) {
      case "is_prime":
        return new IrCall(PerlHelpers.IsPrime, IrType.I32, [values[0]]);
      case "primes":
        return new IrCall(PerlHelpers.Primes, longs, values.Count == 2 ? [values[0], values[1]] : [new IrConst(IrType.I64, 2), values[0]]);
      case "divisor_sum":
        return new IrCall(PerlHelpers.DivisorSum, IrType.I64, [values[0]]);
    }
    var list = new IrCall(name == "factor" ? PerlHelpers.Factor : PerlHelpers.Divisors, longs, [values[0]]);
    return want == PerlWant.Scalar ? new IrCollection(IrCollectionOp.ListCount, IrType.I32, [list]) : list;
  }

  /// <summary>
  /// An argument as ntheory reads it: a signed integer as it is where any will do, everything else -
  /// a float, a string, a scalar of any kind - checked by its text when it runs.
  /// </summary>
  private IrExpr NumberTheoryArgument(PerlExpr argument, bool nonNegative) {
    var value = this.LiftExpr(argument, PerlWant.Scalar);
    if (!nonNegative && value.Type.IsInteger && value.Type.IsSigned)
      return value.Type == IrType.I64 ? value : new IrConvert(IrType.I64, value, IrConversion.Wrap);
    return new IrCall(PerlHelpers.NumberTheoryInteger, IrType.I64, [this.ToType(value, IrType.Variant), new IrConst(IrType.Bool, nonNegative ? 1 : 0)]);
  }

}
