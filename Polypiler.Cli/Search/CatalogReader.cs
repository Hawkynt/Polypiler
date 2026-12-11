using System;
using System.IO;
using System.Linq;
using Polypiler.Catalog;
using Polypiler.Core;

namespace Polypiler.Cli.Search;

/// <summary>
/// The catalogue a command of <c>polypiler</c> reads (#636, #634): the one <c>--catalog</c> names, else the one
/// <see cref="CatalogLocator"/> finds. A catalogue that is missing or does not load is <c>PLY0018</c>.
/// </summary>
public static class CatalogReader {

  /// <summary><c>PLY0018</c>: the catalogue index cannot be used; the message is <see cref="NotFound"/> or <see cref="NotValid"/>.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor Unusable = new("PLY0018", DiagnosticSeverity.Error, ExitCode.EnvironmentError, "{0}", "catalog.index");

  /// <summary>No index at the path.</summary>
  public const string NotFound = "catalogue index '{0}' not found";

  /// <summary>An index that does not load: the path and the first problems.</summary>
  public const string NotValid = "catalogue index '{0}' is not valid: {1}";

  /// <summary>The path named when neither <c>--catalog</c> nor the locator gives one.</summary>
  public const string DefaultPath = "catalog/index.json";

  /// <summary>Loads the catalogue, or reports <c>PLY0018</c> and returns <see langword="null"/>.</summary>
  /// <param name="path">The directory or index <c>--catalog</c> names, or <see langword="null"/>.</param>
  /// <param name="context">The run, for the working directory and the diagnostics.</param>
  /// <returns>The catalogue.</returns>
  public static Polypiler.Catalog.Catalog? Load(string? path, CliContext context) {
    ArgumentNullException.ThrowIfNull(context);
    var shown = path ?? CatalogLocator.Find(Environment.GetEnvironmentVariable(CatalogLocator.Variable), context.WorkingDirectory, AppContext.BaseDirectory) ?? DefaultPath;
    var full = context.Resolve(shown);
    if (!File.Exists(full) && !File.Exists(Path.Combine(full, CatalogLoader.IndexFile))) {
      context.Report(Diagnostic.Create(Unusable, null, string.Format(System.Globalization.CultureInfo.InvariantCulture, NotFound, shown)));
      return null;
    }

    var loaded = CatalogLoader.Load(full, IndexLicenceRules.Instance);
    if (loaded.Catalog is { } catalog)
      return catalog;

    var problems = string.Join("; ", loaded.Problems.Select(problem => problem.EntryId is null ? problem.Message : $"{problem.EntryId}: {problem.Message}"));
    context.Report(Diagnostic.Create(Unusable, null, string.Format(System.Globalization.CultureInfo.InvariantCulture, NotValid, shown, problems)));
    return null;
  }

}

/// <summary>
/// The licence rules <c>polypiler</c> loads a catalogue with. The licence policy lives in <c>polypiler-tooling</c>, and
/// <c>catalog build</c> (#602) already loaded every entry under it before the index was written; the shipped command reads
/// that index and decides by the redistribution the index records. So every expression stands as allowed and none is
/// taken to need the GPL here: nothing is computed that the index does not say.
/// </summary>
internal sealed class IndexLicenceRules : ILicenceRules {

  public static readonly IndexLicenceRules Instance = new();

  public LicenceStanding Standing(string expression) => LicenceStanding.Allowed;

  public bool RequiresGpl(string expression) => false;

}
