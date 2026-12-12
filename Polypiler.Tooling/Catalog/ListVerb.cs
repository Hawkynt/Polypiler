using System;
using System.Collections.Generic;
using System.IO;
using Polypiler.Catalog;
using Polypiler.Catalog.Naming;
using Polypiler.Core;
using Polypiler.Tooling.Commands;
using Polypiler.Tooling.Corpus;
using Polypiler.Tooling.Licensing;

namespace Polypiler.Tooling.Catalog;

/// <summary>
/// <c>polypiler-tooling catalog list [--catalog &lt;path&gt;] [--select &lt;selector&gt;] [--map &lt;language&gt;]
/// [--root-namespace &lt;name&gt;]</c> (#601): prints one line per entry a selector picks (every entry without
/// <c>--select</c>), sorted by ID: the ID, and with <c>--map</c> a space and its name in that language under the root
/// (default <see cref="TargetNameMapper.DefaultRoot"/>; empty for none). The catalogue and its licence policy are found
/// as <see cref="CheckVerb"/> finds them. A selector that is not one is <c>PLY0901</c> with exit 2, one that matches
/// nothing <c>PLY0901</c> with exit 1; an unknown language or root is <c>PLY0003</c>.
/// </summary>
/// <param name="currentDirectory">What relative paths are relative to.</param>
/// <param name="locate">Finds the catalogue when none is named.</param>
public sealed class ListVerb(string currentDirectory, Func<string?> locate) {

  /// <summary>The verb after <c>catalog</c>.</summary>
  public const string Name = "list";

  private static readonly string[] _options = ["--catalog", "--select", "--map", "--root-namespace"];

  /// <summary>Creates the verb for this process.</summary>
  public ListVerb()
    : this(Environment.CurrentDirectory, CatalogLocator.Default) { }

  /// <summary>Runs the arguments that follow <c>catalog list</c> and returns the exit code.</summary>
  /// <param name="args">The arguments.</param>
  /// <param name="output">Receives the lines.</param>
  /// <param name="error">Receives the problems and usage errors.</param>
  /// <returns>0, 1 for a problem, 2 for a usage error.</returns>
  public int Run(IReadOnlyList<string> args, TextWriter output, TextWriter error) {
    ArgumentNullException.ThrowIfNull(args);
    ArgumentNullException.ThrowIfNull(output);
    ArgumentNullException.ThrowIfNull(error);
    var values = new Dictionary<string, string>(StringComparer.Ordinal);
    for (var index = 0; index < args.Count; index += 2) {
      var name = args[index];
      if (Array.IndexOf(_options, name) < 0)
        return Usage(error, $"unknown option '{name}'");
      if (index + 1 == args.Count)
        return Usage(error, $"option '{name}' requires a value");
      if (!values.TryAdd(name, args[index + 1]))
        return Usage(error, $"option '{name}' is given more than once");
    }

    var text = values.GetValueOrDefault("--select", "*");
    if (!Selector.TryParse(text, out var selector, out var reason)) {
      error.WriteLine(DiagnosticRenderer.ToText(CatalogDiagnostics.InvalidSelector(text, reason)));
      return Program.UsageError;
    }

    var language = values.GetValueOrDefault("--map");
    if (language is not null && !TargetNameMapper.IsLanguage(language))
      return Usage(error, $"unknown language '{language}' for '--map': {string.Join(", ", TargetNameMapper.Languages)}");
    var root = values.GetValueOrDefault("--root-namespace", TargetNameMapper.DefaultRoot);
    if (!TargetNameMapper.IsRoot(root))
      return Usage(error, $"'{root}' is no root namespace: empty, or an ASCII letter followed by ASCII letters and digits");

    var path = values.TryGetValue("--catalog", out var catalogue) ? Path.GetFullPath(catalogue, currentDirectory) : locate();
    if (path is null)
      return Usage(error, $"no catalogue found: name one with '--catalog <path>' or set {CatalogLocator.Variable}");

    LicencePolicy policy;
    try {
      policy = LicencePolicy.Load(CatalogPolicy.FileFor(path, currentDirectory));
    } catch (CorpusException exception) {
      foreach (var diagnostic in exception.Diagnostics)
        error.WriteLine(DiagnosticRenderer.ToText(diagnostic));
      return (int)ExitCode.EnvironmentError;
    }

    var loaded = CatalogLoader.Load(path, new PolicyLicenceRules(policy));
    foreach (var problem in loaded.Problems)
      error.WriteLine(DiagnosticRenderer.ToText(problem.ToDiagnostic(path)));
    if (loaded.Catalog is not { } catalog)
      return (int)ExitCode.EnvironmentError;

    var selection = SelectorResolver.Resolve(catalog, selector);
    if (selection.IsEmpty) {
      error.WriteLine(DiagnosticRenderer.ToText(CatalogDiagnostics.NoMatch(selector)));
      return (int)ExitCode.EnvironmentError;
    }

    foreach (var entry in selection.Entries)
      output.WriteLine(language is null ? entry.Id.Value : $"{entry.Id} {TargetNameMapper.Map(entry.Id, language, root).Rendered}");
    return Program.Success;
  }

  private static int Usage(TextWriter error, string message) {
    error.WriteLine($"{Program.Name}: error {ToolchainsCommand.UsageCode}: {message}");
    return Program.UsageError;
  }

}
