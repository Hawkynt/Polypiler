using Polypiler.Catalog.Naming;
using Polypiler.Core;

namespace Polypiler.Catalog;

/// <summary>The diagnostics of the catalogue model (#291), in the block <c>PLY0900</c>–<c>PLY0999</c>.</summary>
public static class CatalogDiagnostics {

  /// <summary>
  /// <c>PLY0900</c>: a catalogue that breaks a model rule. Arguments: what breaks it (<c>catalogue entry 'checksum.adler32'</c>
  /// or <c>catalogue '&lt;path&gt;'</c>), the rule, the detail.
  /// </summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor RuleViolated = new("PLY0900", DiagnosticSeverity.Error, ExitCode.EnvironmentError, "{0} violates rule '{1}': {2}", "catalog.model");

  /// <summary>
  /// <c>PLY0901</c>: a catalogue selector that is not one, or that matches no entry (#601). Arguments: the selector as
  /// written, then <c>is not valid: &lt;reason&gt;</c> or <c>matches no catalogue entry</c>. The second exits 1 as declared;
  /// the first is a usage error, and the command that reports it exits 2.
  /// </summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor SelectorRefused = new("PLY0901", DiagnosticSeverity.Error, ExitCode.EnvironmentError, "selector '{0}' {1}", "catalog.naming.selector");

  /// <summary>
  /// <c>PLY0902</c>: an index that is not what the documents of <c>spec/catalog/</c> give, or a store that cannot give
  /// one (#602). Arguments: the index file, the reason.
  /// </summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor IndexStale = new("PLY0902", DiagnosticSeverity.Error, ExitCode.EnvironmentError, "catalogue index '{0}' is stale or inconsistent: {1}", "catalog.store");

  /// <summary>
  /// <c>PLY0903</c>: a vector extraction of <c>catalog import</c> that failed (#600). Arguments: the entry's ID, the reason
  /// (<c>extractor '&lt;name&gt;' exited with &lt;code&gt;</c>, <c>timed out after 60 s</c>, <c>vector is malformed: …</c>, …).
  /// </summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor ImportFailed = new("PLY0903", DiagnosticSeverity.Error, ExitCode.EnvironmentError, "import of '{0}' failed: {1}", "catalog.import.extract");

  /// <summary>
  /// <c>PLY0904</c>: a family descriptor that asks to take more of a file than its licence allows (#600). Arguments: the
  /// entry's ID, the file, its standing (<c>reference-only</c>, <c>denied</c>, <c>undetermined</c>), the licence, what was asked.
  /// </summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor TakeNotPermitted = new("PLY0904", DiagnosticSeverity.Error, ExitCode.LicenseBlocker, "'{0}': '{1}' is {2} under licence '{3}'; taking '{4}' is not permitted", "catalog.import.licence");

  /// <summary>
  /// <c>PLY0905</c>: an imported entry whose ID another family already defines (#600). Arguments: the ID, the other family,
  /// its descriptor or document.
  /// </summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor AlreadyDefined = new("PLY0905", DiagnosticSeverity.Error, ExitCode.EnvironmentError, "'{0}' is already defined by family '{1}' ({2})", "catalog.import.identity");

  /// <summary>
  /// <c>PLY0905</c>, second form: two values for the same export and input (#600). Arguments: the ID, the input in hex,
  /// the value here, the other value, the family that gave it.
  /// </summary>
  public static readonly DiagnosticDescriptor VectorsDisagree = new("PLY0905", DiagnosticSeverity.Error, ExitCode.EnvironmentError, "'{0}': vector for input {1} is {2} here and {3} in family '{4}'", "catalog.import.identity");

  /// <summary>
  /// <c>PLY0908</c>: a catalogue that breaks a naming rule of <see cref="NamingRules"/> (#601). Argument: the conflict,
  /// <c>'&lt;id&gt;' and '&lt;id&gt;' both map to '&lt;name&gt;' for &lt;language&gt;</c> or <c>'&lt;id&gt;' is both an algorithm and a namespace</c>.
  /// </summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor NamingConflict = new("PLY0908", DiagnosticSeverity.Error, ExitCode.EnvironmentError, "{0}", "catalog.naming.collision");

  /// <summary><c>PLY0909</c>: a normative imported entry without a published or independent vector (#600, PRD §11.2). Argument: the ID.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor NoIndependentVector = new("PLY0909", DiagnosticSeverity.Error, ExitCode.EnvironmentError, "'{0}' is normative but has no vector of origin 'published' or 'independent'", "catalog.import.status");

  /// <summary><c>PLY0901</c> for a selector that is not one.</summary>
  /// <param name="selector">The selector as written.</param>
  /// <param name="reason">Why it is not one.</param>
  /// <returns>The diagnostic.</returns>
  public static Diagnostic InvalidSelector(string selector, string reason) => Diagnostic.Create(SelectorRefused, null, selector, $"is not valid: {reason}");

  /// <summary><c>PLY0901</c> for a selector that matches no entry.</summary>
  /// <param name="selector">The selector.</param>
  /// <returns>The diagnostic.</returns>
  public static Diagnostic NoMatch(Selector selector) => Diagnostic.Create(SelectorRefused, null, selector.Text, "matches no catalogue entry");

}

/// <summary>One broken model rule.</summary>
/// <param name="Rule">The rule, <c>use-requires-blocked</c>.</param>
/// <param name="Message">What is wrong.</param>
/// <param name="EntryId">The entry's ID as written, or <see langword="null"/> for the catalogue as a whole.</param>
public sealed record CatalogProblem(string Rule, string Message, string? EntryId) {

  /// <summary>The problem as <c>PLY0908</c> when its rule is a naming rule of <see cref="NamingRules"/>, else as <c>PLY0900</c>.</summary>
  /// <param name="catalogue">The catalogue's path, named when the problem has no entry.</param>
  /// <returns>The diagnostic.</returns>
  public Diagnostic ToDiagnostic(string catalogue)
    => NamingRules.IsNamingRule(this.Rule) ? Diagnostic.Create(CatalogDiagnostics.NamingConflict, null, this.Message)
    : Diagnostic.Create(CatalogDiagnostics.RuleViolated, null, this.EntryId is null ? $"catalogue '{catalogue}'" : $"catalogue entry '{this.EntryId}'", this.Rule, this.Message);

}
