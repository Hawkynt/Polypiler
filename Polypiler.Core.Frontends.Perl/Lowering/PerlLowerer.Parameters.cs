using System;
using System.Linq;
using Polypiler.Core.Frontends.Perl.Ast;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Perl.Lowering;

/// <summary>
/// Parameters whose kind their sub's body proves (#1595, ADR 0300: static or shape first, a variant
/// last): a scalar parameter without a contract that the body dereferences as an array -
/// <c>$p-&gt;[i]</c>, <c>@$p</c>, <c>$#$p</c>, <c>$$p[i]</c> - is an array reference, a list, rather
/// than a scalar of any kind, which cannot hold one.
/// </summary>
internal sealed partial class PerlLowerer {

  /// <summary>
  /// The type of a scalar parameter: <paramref name="resolved"/>, unless that is a scalar of any kind and
  /// the body uses the parameter as an array reference. Then it is a list, nested as deep as the body
  /// indexes it; its innermost elements are scalars of any kind where no caller in the file says more,
  /// which is the case this lowering proves today.
  /// </summary>
  private IrType ProvenParameter(PerlSub sub, string name, PerlLexical? lexical, IrType resolved) {
    if (!resolved.IsVariant || lexical is null || this.IsCalled(name))
      return resolved;
    var type = resolved;
    for (var level = ArrayReferenceDepth(sub, lexical); level > 0; --level)
      type = IrType.List(type);
    return type;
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

  /// <summary>Whether the file calls a sub of this name, so that its callers' arguments, not its body alone, would give its parameters' element types.</summary>
  private bool IsCalled(string name)
    => PerlWalk.Descendants(this._document).Any(node => node is PerlCall { Builtin: false } call
      && (call.Name == name || call.Name.EndsWith("::" + name, StringComparison.Ordinal)));

}
