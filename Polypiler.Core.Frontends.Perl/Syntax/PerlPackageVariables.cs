using System;
using System.Collections.Generic;
using Polypiler.Core.Frontends.Perl.Ast;

namespace Polypiler.Core.Frontends.Perl.Syntax;

/// <summary>
/// The package variables of a file (#1945, perlmod "Packages" and "Symbol Tables"): a scalar, an array or a
/// hash that no pad holds is the entry of its package's symbol table - <c>$x</c> in package <c>A</c> is
/// <c>$A::x</c>, <c>$::x</c> is <c>$main::x</c> - one per package, sigil and name, shared by every use.
/// The entry is a lexical of the kind <see cref="PerlDeclarator.Package"/> that no pad lists, so the
/// outline of the pads stays perl's. Both parsers bind names through one of these, so their trees agree.
/// perl's special variables and the arrays the module system reads stay unbound, as before.
/// </summary>
internal sealed class PerlPackageVariables(PerlUnit file) {

  /// <summary>The names perl gives a meaning of its own, or that the module system reads, which are no plain package variables.</summary>
  private static readonly HashSet<string> _special = new(StringComparer.Ordinal) {
    "_", "a", "b", "ENV", "ARGV", "ARGVOUT", "INC", "SIG", "STDIN", "STDOUT", "STDERR", "DATA",
    "ISA", "EXPORT", "EXPORT_OK", "EXPORT_TAGS", "VERSION", "AUTOLOAD"
  };

  private readonly Dictionary<(string Package, char Sigil, string Name), PerlLexical> _entries = [];

  /// <summary>The entry a name no pad holds resolves to, or <see langword="null"/> for a special variable.</summary>
  /// <param name="sigil">The sigil.</param>
  /// <param name="name">The name as written, qualified or not.</param>
  /// <param name="package">The current package.</param>
  public PerlLexical? Entry(char sigil, string name, string package) {
    if (sigil is not ('$' or '@' or '%'))
      return null;
    var at = name.LastIndexOf("::", StringComparison.Ordinal);
    var owner = at < 0 ? package : name[..at];
    var shortName = at < 0 ? name : name[(at + 2)..];
    if (!IsPlainName(shortName) || IsSpecial(shortName))
      return null;
    if (!this._entries.TryGetValue((owner, sigil, shortName), out var entry))
      this._entries[(owner, sigil, shortName)] = entry = new PerlLexical(sigil, shortName, PerlDeclarator.Package, file, owner);
    return entry;
  }

  /// <summary>Whether perl gives a name a meaning of its own, or the module system reads it.</summary>
  public static bool IsSpecial(string name) => _special.Contains(name);

  private static bool IsPlainName(string name)
    => name.Length > 0 && (char.IsLetter(name[0]) || name[0] == '_' && name.Length > 1);

}
