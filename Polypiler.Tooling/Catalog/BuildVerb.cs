using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Polypiler.Catalog;
using Polypiler.Core;
using Polypiler.Tooling.Catalog.Store;
using Polypiler.Tooling.Commands;
using Polypiler.Tooling.Corpus;
using Polypiler.Tooling.Licensing;
using Polypiler.Tooling.Spec;

namespace Polypiler.Tooling.Catalog;

/// <summary>
/// <c>polypiler-tooling catalog build [--spec &lt;dir&gt;] [--catalog &lt;dir&gt;] [--check]</c> (#602): builds
/// <c>&lt;catalog&gt;/index.json</c> from the documents of <c>&lt;spec&gt;</c> (defaults <c>spec/catalog</c> and
/// <c>catalog</c>) with <see cref="CatalogIndexBuilder"/>. Without <c>--check</c> it writes the index through a temporary
/// file, so a failed build leaves the old one untouched; with <c>--check</c> it writes nothing and fails with
/// <c>PLY0902</c> when the file on disk is not what it would write. The licence policy is
/// <c>tooling/licensing/policy.yaml</c> of the nearest directory, from the catalogue upwards, that has one.
/// </summary>
/// <param name="currentDirectory">What relative paths are relative to.</param>
public sealed class BuildVerb(string currentDirectory) {

  /// <summary>The verb after <c>catalog</c>.</summary>
  public const string Name = "build";

  /// <summary>Creates the verb for this process.</summary>
  public BuildVerb()
    : this(Environment.CurrentDirectory) { }

  /// <summary>Runs the arguments that follow <c>catalog build</c> and returns the exit code.</summary>
  /// <param name="args">The arguments.</param>
  /// <param name="output">Receives the summary.</param>
  /// <param name="error">Receives the problems and usage errors.</param>
  /// <returns>0, 1 for a problem, 2 for a usage error.</returns>
  public int Run(IReadOnlyList<string> args, TextWriter output, TextWriter error) {
    ArgumentNullException.ThrowIfNull(args);
    ArgumentNullException.ThrowIfNull(output);
    ArgumentNullException.ThrowIfNull(error);
    string? spec = null;
    string? catalogue = null;
    var check = false;
    for (var index = 0; index < args.Count; ++index) {
      var name = args[index];
      if (name == "--check") {
        check = true;
        continue;
      }

      if (name is not ("--spec" or "--catalog"))
        return Usage(error, $"unknown option '{name}'");
      if (index + 1 == args.Count)
        return Usage(error, $"option '{name}' requires a value");
      if ((name == "--spec" ? spec : catalogue) is not null)
        return Usage(error, $"option '{name}' is given more than once");
      if (name == "--spec")
        spec = args[++index];
      else
        catalogue = args[++index];
    }

    spec ??= "spec/catalog";
    catalogue ??= "catalog";
    var specDirectory = Path.GetFullPath(spec, currentDirectory);
    if (Path.GetFileName(Path.TrimEndingDirectorySeparator(specDirectory)) != CatalogIndexBuilder.Family)
      return Usage(error, $"'--spec {spec}' must name the folder '{CatalogIndexBuilder.Family}' of a spec root");
    if (!Directory.Exists(specDirectory))
      return Fail(error, "PLY0004", $"spec directory '{spec}' does not exist");

    var catalogDirectory = Path.GetFullPath(catalogue, currentDirectory);
    var shown = catalogue.Replace('\\', '/').TrimEnd('/') + "/" + CatalogLoader.IndexFile;
    var indexFile = Path.Combine(catalogDirectory, CatalogLoader.IndexFile);
    LicencePolicy policy;
    try {
      policy = LicencePolicy.Load(this.PolicyFile(catalogDirectory));
    } catch (CorpusException exception) {
      foreach (var diagnostic in exception.Diagnostics)
        error.WriteLine(DiagnosticRenderer.ToText(diagnostic));
      return (int)ExitCode.EnvironmentError;
    }

    var result = new CatalogIndexBuilder(new PolicyLicenceRules(policy)).Build(SpecTree.Load(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(specDirectory))!), catalogDirectory);
    foreach (var diagnostic in result.SpecProblems)
      error.WriteLine(DiagnosticRenderer.ToText(diagnostic));
    if (result.IndexJson is not { } text)
      return Report(error, shown, result.Problems);

    var summary = $"{shown}: {result.Entries} {(result.Entries == 1 ? "entry" : "entries")} ({result.Deprecated} deprecated omitted)";
    if (check) {
      var stale = CatalogIndexBuilder.Compare(text, File.Exists(indexFile) ? File.ReadAllBytes(indexFile) : null);
      if (stale.Length > 0)
        return Report(error, shown, stale);
      output.WriteLine(summary);
      output.WriteLine("up to date");
      return Program.Success;
    }

    var temporary = indexFile + ".tmp";
    try {
      Directory.CreateDirectory(catalogDirectory);
      File.WriteAllText(temporary, text, new UTF8Encoding(false));
      File.Move(temporary, indexFile, true);
    } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
      try {
        File.Delete(temporary);
      } catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException) {
        // The temporary file could not be written in the first place; nothing is left to remove.
      }

      return Fail(error, "PLY0005", $"cannot write '{shown}': {exception.Message}");
    }

    output.WriteLine(summary);
    return Program.Success;
  }

  private static int Report(TextWriter error, string index, IEnumerable<CatalogProblem> problems) {
    foreach (var problem in problems)
      error.WriteLine(DiagnosticRenderer.ToText(problem.Rule == CatalogIndexBuilder.StoreRule
        ? Diagnostic.Create(CatalogDiagnostics.IndexStale, null, index, problem.EntryId is null ? problem.Message : $"entry '{problem.EntryId}': {problem.Message}")
        : problem.ToDiagnostic(index)));
    return (int)ExitCode.EnvironmentError;
  }

  /// <summary>The policy file of the nearest directory, from the catalogue upwards, that has one; the repository path under the current directory when none does.</summary>
  private string PolicyFile(string catalogue) {
    var relative = LicencePolicy.RepositoryPath.Replace('/', Path.DirectorySeparatorChar);
    for (var directory = new DirectoryInfo(catalogue); directory is not null; directory = directory.Parent)
      if (File.Exists(Path.Combine(directory.FullName, relative)))
        return Path.Combine(directory.FullName, relative);
    return Path.Combine(currentDirectory, relative);
  }

  private static int Fail(TextWriter error, string code, string message) {
    error.WriteLine($"{Program.Name}: error {code}: {message}");
    return (int)ExitCode.EnvironmentError;
  }

  private static int Usage(TextWriter error, string message) {
    error.WriteLine($"{Program.Name}: error {ToolchainsCommand.UsageCode}: {message}");
    return Program.UsageError;
  }

}
