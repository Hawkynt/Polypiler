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

}

/// <summary>One broken model rule.</summary>
/// <param name="Rule">The rule, <c>use-requires-blocked</c>.</param>
/// <param name="Message">What is wrong.</param>
/// <param name="EntryId">The entry's ID as written, or <see langword="null"/> for the catalogue as a whole.</param>
public sealed record CatalogProblem(string Rule, string Message, string? EntryId) {

  /// <summary>The problem as <c>PLY0900</c>.</summary>
  /// <param name="catalogue">The catalogue's path, named when the problem has no entry.</param>
  /// <returns>The diagnostic.</returns>
  public Diagnostic ToDiagnostic(string catalogue)
    => Diagnostic.Create(CatalogDiagnostics.RuleViolated, null, this.EntryId is null ? $"catalogue '{catalogue}'" : $"catalogue entry '{this.EntryId}'", this.Rule, this.Message);

}
