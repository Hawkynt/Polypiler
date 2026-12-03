using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.Perl.Ast;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Perl.Lowering;

/// <summary>
/// Parameters whose kind their sub's body proves (#1595, ADR 0300: static or shape first, a variant
/// last): a scalar parameter without a contract that the body dereferences as an array -
/// <c>$p-&gt;[i]</c>, <c>@$p</c>, <c>$#$p</c>, <c>$$p[i]</c> - is an array reference, a list, rather
/// than a scalar of any kind, which cannot hold one. Its element type is what the file's callers pass
/// (<see cref="PerlArgumentTypes"/>), and a scalar of any kind where nothing says more.
/// </summary>
internal sealed partial class PerlLowerer {

  /// <summary>The types the callers pass, which the first lowering found; <see langword="null"/> during the first lowering.</summary>
  private PerlArgumentTypes? _callers;

  /// <summary>The array-reference parameters of subs the file calls, whose callers decide their element type.</summary>
  private readonly HashSet<(string Key, int Index)> _pending = [];

  /// <summary>The list types the calls pass to <see cref="_pending"/> parameters, as the lowering meets them.</summary>
  private readonly Dictionary<(string Key, int Index), List<IrType>> _passed = [];

  /// <summary>The parameter each copy of a sub is made for, by the copy's package and name.</summary>
  private readonly Dictionary<(string Package, string Name), (int Index, IrType Type)> _copyParameters = [];

  /// <summary>The sub each copy is made of, by the copy's package and name.</summary>
  private readonly Dictionary<(string Package, string Name), string> _copyOf = [];

  /// <summary>The name of the sub a copy is made of, whose contracts it has; the name itself for any other sub.</summary>
  private string Original(string package, string name) => this._copyOf.GetValueOrDefault((package, name), name);

  /// <summary>The copies of each sub, by its key: the parameter, its type and the copy's key.</summary>
  private readonly Dictionary<string, List<(int Index, IrType Type, string Key)>> _copies = new(StringComparer.Ordinal);

  /// <summary>Registers the copies <see cref="_callers"/> asks of a sub, each under its own name.</summary>
  private void RegisterCopies(string key, string package, string name, PerlSub sub) {
    if (this._callers is null || !this._callers.Copies.TryGetValue(key, out var copies))
      return;
    foreach (var (index, type, suffix) in copies) {
      var copyName = $"{name}__{suffix}";
      var copyKey = package == "main" ? copyName : $"{package}::{copyName}";
      this._subs[copyKey] = (package, copyName, sub, false);
      this._copyParameters[(package, copyName)] = (index, type);
      this._copyOf[(package, copyName)] = name;
      (this._copies.TryGetValue(key, out var list) ? list : this._copies[key] = []).Add((index, type, copyKey));
    }
  }

  /// <summary>
  /// The type of a scalar parameter: <paramref name="resolved"/>, unless that is a scalar of any kind and
  /// the body uses the parameter as an array reference. Then it is a list, nested as deep as the body
  /// indexes it, of the element type its callers pass; of scalars of any kind where no caller says more.
  /// </summary>
  private IrType ProvenParameter(PerlSub sub, string package, string name, int index, PerlLexical? lexical, IrType resolved) {
    if (this._copyParameters.TryGetValue((package, name), out var copy) && copy.Index == index)
      return copy.Type;
    if (!resolved.IsVariant || lexical is null)
      return resolved;
    var depth = ArrayReferenceDepth(sub, lexical);
    if (depth == 0)
      return resolved;
    var type = resolved;
    for (var level = depth; level > 0; --level)
      type = IrType.List(type);
    if (!this.IsCalled(name))
      return type;

    var key = package == "main" ? name : $"{package}::{name}";
    if (this._callers is not null && this._callers.Direct.TryGetValue((key, index), out var passed))
      return passed;
    this._pending.Add((key, index));
    return type;
  }

  /// <summary>
  /// The sub a call goes to: the copy made for the list type the call passes, else the sub itself. A list
  /// passed to an array-reference parameter whose element type the callers decide is recorded.
  /// </summary>
  private string CallTarget(string key, IReadOnlyList<IrExpr> arguments) {
    for (var index = 0; index < arguments.Count; ++index)
      if (this._pending.Contains((key, index)) && arguments[index].Type.IsList)
        (this._passed.TryGetValue((key, index), out var types) ? types : this._passed[(key, index)] = []).Add(arguments[index].Type);
    if (this._copies.TryGetValue(key, out var copies))
      foreach (var (index, type, copyKey) in copies)
        if (index < arguments.Count && arguments[index].Type == type)
          return copyKey;
    return key;
  }

  /// <summary>
  /// How deep a sub's body dereferences a lexical as nested arrays: 1 for <c>$p-&gt;[i]</c> or
  /// <c>@$p</c>, 2 for <c>$p-&gt;[i]-&gt;[j]</c>, and so on; 0 where it never does.
  /// </summary>
  private static int ArrayReferenceDepth(PerlSub sub, PerlLexical lexical) {
    // The array an aggregate names: the reference it dereferences.
    static PerlExpr Array(PerlExpr aggregate) => aggregate is PerlDeref { Sigil: '@' } deref ? deref.Reference : aggregate;

    // How many array levels below the parameter a reference stands: 1 for the parameter, 2 for $p->[i].
    int Level(PerlExpr expression) => expression switch {
      PerlVariable { Sigil: '$' } variable when ReferenceEquals(variable.Lexical, lexical) => 1,
      PerlElement { Hash: false } element when Level(Array(element.Aggregate)) is > 0 and var level => level + 1,
      _ => 0
    };

    // The depth a use asks of the parameter: indexing or flattening the reference at that level.
    int Depth(PerlExpr expression) => expression switch {
      PerlDeref { Sigil: '@' } deref => Level(deref.Reference),
      PerlElement { Hash: false } element => Level(Array(element.Aggregate)),
      _ => 0
    };

    return PerlWalk.Descendants(sub.Body!, intoSubs: false).OfType<PerlExpr>().Select(Depth).DefaultIfEmpty(0).Max();
  }

  /// <summary>Whether the file calls a sub of this name, so that its callers' arguments, not its body alone, give its parameters' element types.</summary>
  private bool IsCalled(string name)
    => PerlWalk.Descendants(this._document).Any(node => node is PerlCall { Builtin: false } call
      && (call.Name == name || call.Name.EndsWith("::" + name, StringComparison.Ordinal)));

}
