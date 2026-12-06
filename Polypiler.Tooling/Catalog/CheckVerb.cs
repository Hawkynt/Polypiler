using System;
using System.Collections.Generic;
using System.IO;
using Polypiler.Catalog;
using Polypiler.Core;
using Polypiler.Tooling.Commands;
using Polypiler.Tooling.Corpus;
using Polypiler.Tooling.Licensing;

namespace Polypiler.Tooling.Catalog;

/// <summary>
/// <c>polypiler-tooling catalog check [--catalog &lt;path&gt;]</c> (#291): loads a catalogue with the repository's licence
/// policy and prints every model problem as <c>PLY0900</c> on standard error. Without <c>--catalog</c> the catalogue is
/// the one <see cref="CatalogLocator"/> finds. The policy is <c>tooling/licensing/policy.yaml</c> of the nearest
/// directory, from the catalogue upwards, that has one.
/// </summary>
/// <param name="currentDirectory">What relative paths are relative to.</param>
/// <param name="locate">Finds the catalogue when none is named.</param>
public sealed class CheckVerb(string currentDirectory, Func<string?> locate) {

  /// <summary>The verb after <c>catalog</c>.</summary>
  public const string Name = "check";

  /// <summary>Creates the verb for this process.</summary>
  public CheckVerb()
    : this(Environment.CurrentDirectory, CatalogLocator.Default) { }

  /// <summary>Runs the arguments that follow <c>catalog check</c> and returns the exit code.</summary>
  /// <param name="args">The arguments.</param>
  /// <param name="output">Receives the summary.</param>
  /// <param name="error">Receives the problems and usage errors.</param>
  /// <returns>0, 1 for a problem, 2 for a usage error.</returns>
  public int Run(IReadOnlyList<string> args, TextWriter output, TextWriter error) {
    ArgumentNullException.ThrowIfNull(args);
    ArgumentNullException.ThrowIfNull(output);
    ArgumentNullException.ThrowIfNull(error);
    string? catalogue = null;
    for (var index = 0; index < args.Count; index += 2) {
      if (args[index] != "--catalog")
        return Usage(error, $"unknown option '{args[index]}'");
      if (index + 1 == args.Count)
        return Usage(error, "option '--catalog' requires a value");
      if (catalogue is not null)
        return Usage(error, "option '--catalog' is given more than once");
      catalogue = args[index + 1];
    }

    var path = catalogue is null ? locate() : Path.GetFullPath(catalogue, currentDirectory);
    if (path is null)
      return Usage(error, $"no catalogue found: name one with '--catalog <path>' or set {CatalogLocator.Variable}");

    LicencePolicy policy;
    try {
      policy = LicencePolicy.Load(PolicyFile(path));
    } catch (CorpusException exception) {
      foreach (var diagnostic in exception.Diagnostics)
        error.WriteLine(DiagnosticRenderer.ToText(diagnostic));
      return (int)ExitCode.EnvironmentError;
    }

    var result = CatalogLoader.Load(path, new PolicyLicenceRules(policy));
    foreach (var problem in result.Problems)
      error.WriteLine(DiagnosticRenderer.ToText(problem.ToDiagnostic(path)));
    if (result.Catalog is not { } loaded)
      return (int)ExitCode.EnvironmentError;

    output.WriteLine($"{loaded.Entries.Length} {(loaded.Entries.Length == 1 ? "entry" : "entries")} checked in {loaded.Root}");
    return Program.Success;
  }

  /// <summary>The policy file of the nearest directory, from the catalogue upwards, that has one; the repository path under the current directory when none does.</summary>
  private string PolicyFile(string catalogue) {
    var relative = LicencePolicy.RepositoryPath.Replace('/', Path.DirectorySeparatorChar);
    for (var directory = new DirectoryInfo(catalogue); directory is not null; directory = directory.Parent)
      if (File.Exists(Path.Combine(directory.FullName, relative)))
        return Path.Combine(directory.FullName, relative);
    return Path.Combine(currentDirectory, relative);
  }

  private static int Usage(TextWriter error, string message) {
    error.WriteLine($"{Program.Name}: error {ToolchainsCommand.UsageCode}: {message}");
    return Program.UsageError;
  }

}
