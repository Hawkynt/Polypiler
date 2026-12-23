using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.Perl.Ast;

namespace Polypiler.Core.Frontends.Perl.Lowering;

/// <summary>
/// <c>$"</c>, the separator an array interpolated into a string is joined with (#1949, perlvar): a
/// single space, or a constant a <c>local $" = '...'</c> statement gives it until the end of its block.
/// The separator is dynamically scoped, so while one other than the space holds, a call of a sub that
/// may read it - an interpolation of an array, a read of <c>$"</c>, or a call that could reach one - is
/// refused, as is an anonymous sub that may read it: either would see a separator the translation does
/// not know.
/// </summary>
internal sealed partial class PerlLowerer {

  /// <summary>The separator as perl starts.</summary>
  private const string DefaultListSeparator = " ";

  /// <summary>The separator <c>$"</c> holds where the lowering is.</summary>
  private string _listSeparator = DefaultListSeparator;

  /// <summary>Whether a statement is an assignment to <c>$"</c> without a modifier: <c>local $" = EXPR;</c> or <c>$" = EXPR;</c>.</summary>
  private static bool IsSeparatorAssignment(PerlStatement node, out PerlAssign assignment) {
    if (node is PerlExpressionStatement { Modifier: null, Expression: PerlAssign { Operator: "=", Target: PerlLocal { Target: PerlVariable { Sigil: '$', Name: "\"" } } or PerlVariable { Sigil: '$', Name: "\"" } } assign }) {
      assignment = assign;
      return true;
    }
    assignment = null!;
    return false;
  }

  /// <summary><c>local $" = EXPR;</c>: the separator for the rest of the block, where the value is a constant; <c>$" = EXPR;</c>, which outlives the block, is refused.</summary>
  private void LowerSeparatorAssignment(PerlAssign assignment) {
    if (assignment.Target is not PerlLocal)
      throw this.Fail(PerlFrontend.MagicUnsupported, "$\" assigned without local");
    if (this.Fold(assignment.Value) is not { } folded || folded.Text is null && folded.Number is null)
      throw this.Fail(PerlFrontend.MagicUnsupported, "$\" set to a value not known when translating");
    this._listSeparator = folded.AsString();
  }

  /// <summary>Refuses a call the sub of which may read a separator other than the space.</summary>
  private void CheckSeparatorFor(PerlSub? callee, string what) {
    if (this._listSeparator != DefaultListSeparator && (callee is null || this.MayReadSeparator(callee, new HashSet<PerlSub>(ReferenceEqualityComparer.Instance))))
      throw this.Fail(PerlFrontend.MagicUnsupported, $"{what} while $\" is \"{this._listSeparator}\"");
  }

  /// <summary>The sub of the file a call names, or <see langword="null"/> where it names none.</summary>
  private PerlSub? NamedSub(string name) {
    var shortName = ShortName(name);
    var subs = this._subs.Values.Where(entry => entry.Name == shortName).Select(entry => entry.Sub).Distinct().ToList();
    return subs is [var only] ? only : null;
  }

  /// <summary>Whether a sub may read <c>$"</c>: it reads it, or calls a sub that may, or calls what the file does not name.</summary>
  private bool MayReadSeparator(PerlSub sub, HashSet<PerlSub> seen) {
    if (!seen.Add(sub) || sub.Body is null)
      return false;
    return PerlWalk.Descendants(sub.Body).Any(node => node switch {
      PerlVariable { Sigil: '$', Name: "\"" } => true,
      PerlMethodCall or PerlCallReference => true,
      PerlCall { Builtin: false } call => this.NamedSub(call.Name) is not { } callee || this.MayReadSeparator(callee, seen),
      _ => false
    });
  }

}
