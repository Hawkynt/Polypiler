using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using Polypiler.Catalog;
using Polypiler.Catalog.Import;
using Polypiler.Core;
using Polypiler.Core.Verification.Running;
using Polypiler.Tooling.Bench;
using Polypiler.Tooling.Commands;
using Polypiler.Tooling.Corpus;
using Polypiler.Tooling.Licensing;
using Polypiler.Tooling.Spec;
using Polypiler.Tooling.Toolchains;

namespace Polypiler.Tooling.Catalog;

/// <summary>
/// <c>polypiler-tooling catalog import --family &lt;file&gt; [--check]</c> (#600): imports a family descriptor with
/// <see cref="FamilyImporter"/> into the tree of the current directory: documents below <c>spec/catalog/</c>, large
/// vectors below <c>catalog/vectors/</c>, the import log as <c>artifacts/catalog/import/&lt;family&gt;.log.json</c>. The
/// corpus is <c>tooling/corpus/corpus.yaml</c> with its imported files under <c>corpus/upstream/</c>, the licence policy
/// <c>tooling/licensing/policy.yaml</c>, and the extractors run through the sandbox of #44 with the toolchains of
/// <c>tooling/toolchains.lock</c>. With <c>--check</c> nothing is written and a file that would change fails with
/// <c>PLY0091</c>.
/// </summary>
/// <param name="currentDirectory">The tree root, and what relative paths are relative to.</param>
/// <param name="runners">Creates the extractor runner of a tree root; called only when an extractor runs.</param>
/// <param name="commitOf">The commit a directory's checkout is at.</param>
public sealed class ImportVerb(string currentDirectory, Func<string, IExtractorRunner> runners, Func<string, string> commitOf) {

  /// <summary>The verb after <c>catalog</c>.</summary>
  public const string Name = "import";

  /// <summary>Creates the verb for this process.</summary>
  public ImportVerb()
    : this(Environment.CurrentDirectory, SandboxedRunner, BenchCommand.GitCommit) { }

  /// <summary>
  /// The runner of a tree: the cross-language runner in the host's sandbox, with the toolchains of the tree's lock, each
  /// of which sees the tree read-only besides its own roots, so the extractor scripts and the corpus can be read in
  /// place and nothing is copied.
  /// </summary>
  /// <param name="root">The tree root.</param>
  /// <returns>The runner.</returns>
  /// <exception cref="ToolchainLockException">The lock cannot be read.</exception>
  public static IExtractorRunner SandboxedRunner(string root) {
    var resolver = new ShowingTree(BenchCommand.LockToolchains(root).Resolver, Path.GetFullPath(root));
    return new SandboxedExtractorRunner(new CrossLanguageRunner(SandboxFactory.ForHost(resolver), resolver));
  }

  /// <summary>Adds the tree root to the read-only roots of every toolchain found.</summary>
  /// <param name="inner">The resolver.</param>
  /// <param name="root">The tree root.</param>
  public sealed class ShowingTree(IToolchainResolver inner, string root) : IToolchainResolver {

    /// <inheritdoc/>
    public ToolchainResolution Resolve(string toolchain) {
      var resolution = inner.Resolve(toolchain);
      return resolution.Executable is { } executable ? ToolchainResolution.Found(executable, [.. resolution.Roots, root]) : resolution;
    }

  }

  /// <summary>Runs the arguments that follow <c>catalog import</c> and returns the exit code.</summary>
  /// <param name="args">The arguments.</param>
  /// <param name="output">Receives the files written and the summary.</param>
  /// <param name="error">Receives the problems and usage errors.</param>
  /// <returns>0; 1 for a problem; 2 for a usage error; 8 when a licence refused an entry.</returns>
  public int Run(IReadOnlyList<string> args, TextWriter output, TextWriter error) {
    ArgumentNullException.ThrowIfNull(args);
    ArgumentNullException.ThrowIfNull(output);
    ArgumentNullException.ThrowIfNull(error);
    string? familyFile = null;
    var check = false;
    for (var index = 0; index < args.Count; ++index) {
      var name = args[index];
      if (name == "--check") {
        check = true;
        continue;
      }

      if (name != "--family")
        return Usage(error, $"unknown option '{name}'");
      if (index + 1 == args.Count)
        return Usage(error, $"option '{name}' requires a value");
      if (familyFile is not null)
        return Usage(error, $"option '{name}' is given more than once");
      familyFile = args[++index];
    }

    if (familyFile is null)
      return Usage(error, "catalog import needs '--family <file>'");

    var shown = familyFile.Replace('\\', '/');
    FamilyDescriptor family;
    try {
      family = FamilyDescriptorLoader.Load(Path.GetFullPath(familyFile, currentDirectory), shown);
    } catch (FamilyDescriptorException exception) {
      return Report(error, [Diagnostic.Create(SpecDiagnostics.SchemaViolation, null, $"{shown}#{exception.Pointer}", exception.Reason)], ExitCode.EnvironmentError);
    } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
      return Fail(error, "PLY0004", $"family descriptor '{shown}' cannot be read: {exception.Message}");
    }

    ImportOptions options;
    try {
      var policyFile = Path.Combine(currentDirectory, LicencePolicy.RepositoryPath.Replace('/', Path.DirectorySeparatorChar));
      var policy = LicencePolicy.Load(policyFile);
      var texts = LicenceTexts.Load(Path.Combine(Path.GetDirectoryName(policyFile)!, LicencePolicy.TextsFolder));
      var manifest = CorpusManifest.Load(Path.Combine(currentDirectory, CorpusManifest.RepositoryPath.Replace('/', Path.DirectorySeparatorChar)));
      var sources = new CorpusSourceFiles(currentDirectory, manifest, new LicenceDetector(policy, texts), commitOf);
      options = new(currentDirectory, Path.Combine(currentDirectory, "spec"), Path.Combine(currentDirectory, "catalog"), sources, new PolicyLicenceRules(policy), new LazyRunner(() => runners(currentDirectory))) {
        Check = check,
        Protocols = ProtocolRegistry.Load(currentDirectory)
      };
    } catch (CorpusException exception) {
      return Report(error, exception.Diagnostics, ExitCode.EnvironmentError);
    } catch (FormatException exception) {
      return Fail(error, "PLY0040", exception.Message);
    }

    var result = new FamilyImporter().Import(family, options);
    var exit = result.ExitCode;
    foreach (var diagnostic in result.Diagnostics)
      error.WriteLine(DiagnosticRenderer.ToText(diagnostic));
    if (check) {
      foreach (var path in result.Changed)
        error.WriteLine($"{Program.Name}: error PLY0091: generated document out of date: '{path}' {(File.Exists(Path.Combine(currentDirectory, path)) ? "differs" : "is missing")}");
      if (result.Changed.Length > 0 && exit == ExitCode.Success)
        exit = ExitCode.EnvironmentError;
    } else {
      foreach (var path in result.Changed)
        output.WriteLine($"wrote {path}");
    }

    var written = result.Log.Count(record => record.Status != "refused");
    output.WriteLine($"family '{family.Family}': {written} of {family.Entries.Length} {(family.Entries.Length == 1 ? "entry" : "entries")} imported"
      + (check ? result.Changed.Length == 0 ? ", up to date" : $", {result.Changed.Length} {(result.Changed.Length == 1 ? "file" : "files")} out of date" : ""));
    return (int)exit;
  }

  private static int Report(TextWriter error, IEnumerable<Diagnostic> diagnostics, ExitCode exit) {
    foreach (var diagnostic in diagnostics)
      error.WriteLine(DiagnosticRenderer.ToText(diagnostic));
    return (int)exit;
  }

  private static int Fail(TextWriter error, string code, string message) {
    error.WriteLine($"{Program.Name}: error {code}: {message}");
    return (int)ExitCode.EnvironmentError;
  }

  private static int Usage(TextWriter error, string message) {
    error.WriteLine($"{Program.Name}: error {ToolchainsCommand.UsageCode}: {message}");
    return Program.UsageError;
  }

  /// <summary>Creates the runner when the first extractor process runs, so a family of published values needs no toolchain lock.</summary>
  private sealed class LazyRunner(Func<IExtractorRunner> create) : IExtractorRunner {

    private IExtractorRunner? _runner;

    public ExtractorRun Run(string toolchain, IReadOnlyList<string> arguments, TimeSpan timeout) {
      try {
        this._runner ??= create();
      } catch (ToolchainLockException exception) {
        return new(ExtractorEnd.Failed, -1, "", "", exception.Message);
      }

      return this._runner.Run(toolchain, arguments, timeout);
    }

  }

}
