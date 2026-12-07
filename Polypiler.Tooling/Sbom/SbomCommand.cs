using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Polypiler.Core;
using Polypiler.Core.Verification.Manifests;
using Polypiler.Tooling.Corpus;
using Polypiler.Tooling.Licensing;

namespace Polypiler.Tooling.Sbom;

/// <summary>
/// <c>polypiler-tooling sbom generate (--manifest &lt;file&gt; | --inventory &lt;file&gt;) --out &lt;dir&gt; [--policy &lt;file&gt;]</c>
/// writes <c>sbom.cdx.json</c>, <c>THIRD_PARTY_NOTICES.md</c> and <c>PROVENANCE.md</c> for a generated
/// package (#46), from an inventory file or from the package's <c>polypiler.manifest.json</c>. From a
/// manifest, an input pinned in the corpus has the corpus's licence and any other the licence the
/// scanner detects for it; the package is named after the manifest's folder. The policy and the licence
/// texts are those of the repository - the nearest directory, from the current one upwards, that holds
/// <c>tooling/licensing/policy.yaml</c> - unless <c>--policy</c> names another, whose folder holds the texts.
/// </summary>
/// <param name="currentDirectory">Where relative paths start and the search for the repository begins.</param>
public sealed class SbomCommand(string currentDirectory) {

  /// <summary>The verb the command is invoked by.</summary>
  public const string Verb = "sbom";

  /// <summary>Creates the command for this process.</summary>
  public SbomCommand()
    : this(Environment.CurrentDirectory) { }

  /// <summary>Runs the arguments that follow the verb and returns the exit code.</summary>
  public int Run(IReadOnlyList<string> args, TextWriter output, TextWriter error) {
    ArgumentNullException.ThrowIfNull(args);
    ArgumentNullException.ThrowIfNull(output);
    ArgumentNullException.ThrowIfNull(error);
    if (args.Count == 0 || args[0] != "generate")
      return Usage(error, args.Count == 0 ? "sbom needs 'generate'" : $"unknown sbom command '{args[0]}'");

    var values = new Dictionary<string, string>(StringComparer.Ordinal);
    for (var index = 1; index < args.Count; index += 2) {
      var name = args[index];
      if (name is not ("--manifest" or "--inventory" or "--out" or "--policy"))
        return Usage(error, $"unknown option '{name}'");
      if (index + 1 == args.Count)
        return Usage(error, $"option '{name}' requires a value");
      if (!values.TryAdd(name, args[index + 1]))
        return Usage(error, $"option '{name}' is given more than once");
    }

    if (values.ContainsKey("--manifest") && values.ContainsKey("--inventory"))
      return Report(error, [Diagnostic.Create(SbomDiagnostics.Exclusive, null, "--manifest", "--inventory")]);
    if (!values.ContainsKey("--manifest") && !values.ContainsKey("--inventory"))
      return Usage(error, "sbom generate needs '--manifest <file>' or '--inventory <file>'");
    if (!values.TryGetValue("--out", out var outName))
      return Usage(error, "sbom generate needs '--out <dir>'");

    var root = LicencesRoot(currentDirectory);
    var policyFile = values.TryGetValue("--policy", out var named) ? Path.GetFullPath(named, currentDirectory) : Path.Combine(root, LicencePolicy.RepositoryPath.Replace('/', Path.DirectorySeparatorChar));
    try {
      var policy = LicencePolicy.Load(policyFile);
      var bag = new DiagnosticBag();
      var inventory = values.TryGetValue("--inventory", out var inventoryName)
        ? this.Inventory(inventoryName, bag)
        : this.FromManifest(values["--manifest"], root, policy, Path.Combine(Path.GetDirectoryName(policyFile)!, LicencePolicy.TextsFolder), bag);
      if (inventory is null)
        return Report(error, bag.Items);

      var writer = new SbomWriter(policy, SbomWriter.Texts(Path.Combine(Path.GetDirectoryName(policyFile)!, LicencePolicy.TextsFolder)));
      var directory = Path.GetFullPath(outName, currentDirectory);
      var diagnostics = writer.Write(inventory, directory);
      if (diagnostics.Count > 0)
        return Report(error, diagnostics);

      output.WriteLine($"{inventory.Components.Count} components of '{inventory.Subject.Name}' written to {SbomWriter.SbomFile}, {SbomWriter.NoticesFile} and {SbomWriter.ProvenanceFile} in {directory}");
      return Program.Success;
    } catch (CorpusException exception) {
      return Report(error, exception.Diagnostics);
    }
  }

  private ComponentInventory? Inventory(string name, DiagnosticBag bag) {
    var path = Path.GetFullPath(name, currentDirectory);
    try {
      return ComponentInventory.Load(path);
    } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException) {
      bag.Report(CorpusDiagnostics.Path($"inventory '{name}' cannot be read", exception.Message));
      return null;
    }
  }

  private ComponentInventory? FromManifest(string name, string root, LicencePolicy policy, string texts, DiagnosticBag bag) {
    var path = Path.GetFullPath(name, currentDirectory);
    if (ManifestReader.Read(path, bag) is not { } manifest)
      return null;

    var package = Path.GetDirectoryName(path)!;
    var corpusFile = Path.Combine(root, CorpusManifest.RepositoryPath.Replace('/', Path.DirectorySeparatorChar));
    var corpus = File.Exists(corpusFile) ? CorpusManifest.Load(corpusFile) : null;
    var scanner = new LicenceScanner(policy, LicenceTexts.Load(texts));
    var inventory = ComponentInventory.FromManifest(manifest, Path.GetFileName(package), input => scanner.InputLicence(package, input, corpus, bag) ?? "");
    return bag.Items.Count > 0 ? null : inventory;
  }

  /// <summary>The nearest directory, from a folder upwards, that holds the licence policy; the folder itself when none does.</summary>
  private static string LicencesRoot(string start) {
    for (var folder = Path.GetFullPath(start); folder is not null; folder = Path.GetDirectoryName(folder))
      if (File.Exists(Path.Combine(folder, LicencePolicy.RepositoryPath.Replace('/', Path.DirectorySeparatorChar))))
        return folder;
    return Path.GetFullPath(start);
  }

  private static int Report(TextWriter error, IEnumerable<Diagnostic> diagnostics) {
    var all = diagnostics.ToList();
    foreach (var diagnostic in all)
      error.WriteLine(DiagnosticRenderer.ToText(diagnostic));
    return all.Max(diagnostic => (int)(diagnostic.ExitCode ?? ExitCode.EnvironmentError));
  }

  private static int Usage(TextWriter error, string message) {
    error.WriteLine($"{Program.Name}: {message}");
    error.WriteLine($"usage: {Program.Name} {Verb} generate (--manifest <file> | --inventory <file>) --out <dir> [--policy <file>]");
    return Program.UsageError;
  }

}
