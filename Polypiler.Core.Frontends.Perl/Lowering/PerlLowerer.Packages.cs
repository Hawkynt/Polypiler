using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.Perl.Ast;
using Polypiler.Core.Frontends.Perl.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Perl.Lowering;

/// <summary>
/// Package variables (#1945, perlmod "Packages" and "Symbol Tables", perlfunc <c>our</c>): a scalar, an
/// array or a hash that no pad holds, a qualified one (<c>$A::x</c>, <c>$::x</c>) and one an <c>our</c>
/// declares are the entry of a package's symbol table, one per package, sigil and name. Each entry is a
/// global of the module, read and written by every function as the state of a script is (#1903): through a
/// local that stands in for it, which a pass replaces with the global. Before any assignment a scalar is
/// <c>undef</c>, an array or a hash empty. A scalar holds a scalar of any kind; an array or a hash, scalars of
/// any kind, as no declaration gives them a type.
/// </summary>
internal sealed partial class PerlLowerer {

  /// <summary>Makes a global of every package variable the file names, and lets every function read it.</summary>
  private void CollectPackageVariables() {
    var entries = new Dictionary<(string Package, char Sigil, string Name), List<PerlLexical>>();
    foreach (var lexical in PerlWalk.Descendants(this._document).OfType<PerlVariable>().Select(variable => variable.Lexical).OfType<PerlLexical>().Distinct(ReferenceEqualityComparer.Instance).Cast<PerlLexical>()) {
      if (lexical.Kind is not (PerlDeclarator.Package or PerlDeclarator.Our) || PerlPackageVariables.IsSpecial(lexical.Name))
        continue;
      var key = (lexical.Package, lexical.Sigil, lexical.Name);
      if (!entries.TryGetValue(key, out var aliases))
        entries[key] = aliases = [];
      aliases.Add(lexical);
    }
    var taken = this._subs.Values.Select(entry => entry.Name).Append(this.ProgramName()).Concat(this._globals.Select(global => global.Name)).ToHashSet();
    foreach (var ((package, sigil, name), aliases) in entries) {
      var type = sigil switch {
        '$' => IrType.Variant,
        '@' => IrType.List(IrType.Variant),
        _ => IrType.Map(IrType.String, IrType.Variant, MapOrder.Insertion)
      };
      var stem = package == "main" ? name : $"{package.Replace("::", "_", System.StringComparison.Ordinal)}_{name}";
      var globalName = stem;
      for (var suffix = 2; !taken.Add(globalName); ++suffix)
        globalName = $"{stem}_{suffix}";
      var global = new IrGlobal(globalName, type, Empty(type));
      this._globals.Add(global);
      var local = new IrLocal(globalName, type);
      foreach (var alias in aliases)
        this._state[alias] = (local, global);
    }
  }

  /// <summary>Whether a variable reads as a lexical does: one a pad holds, or a package variable this module keeps.</summary>
  private bool IsLexicalVariable(PerlLexical lexical) => lexical.Kind is PerlDeclarator.My or PerlDeclarator.State || this._state.ContainsKey(lexical);

}
