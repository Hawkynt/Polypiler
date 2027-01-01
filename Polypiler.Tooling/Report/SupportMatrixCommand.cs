using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using Polypiler.Core;
using Polypiler.Core.Verification.Capabilities;
using Polypiler.Tooling.Commands;
using Polypiler.Tooling.Toolchains;

namespace Polypiler.Tooling.Report;

/// <summary>
/// <c>polypiler-tooling report support-matrix [--polypiler &lt;path&gt;] [--check]</c> writes what
/// the README says about support: the tables of the matrix from the files of <c>docs/support</c> and the
/// profiles the built <c>polypiler</c> registers, the status from the capability report and the corpus reports
/// (<see cref="ReadmeStatus"/>), and the output of the quick start, which <c>polypiler</c> translates.
/// <c>--check</c> writes nothing, compares the files with the executable and refuses a README that claims more
/// than its sources give. One that claims less is only behind: the refresh on the default branch writes it, so
/// that no two pull requests change the same row.
/// </summary>
public static class SupportMatrixCommand {

  /// <summary>The report of <see cref="ErrorCatalogueCommand.Verb"/> this command writes.</summary>
  public const string Report = "support-matrix";

  /// <summary>The directory of the files, one per language or format.</summary>
  public const string Directory = "docs/support";

  /// <summary>The document that holds the tables.</summary>
  public const string Document = "README.md";

  /// <summary>The capability report the status is read from.</summary>
  public const string Capabilities = "docs/capabilities.json";

  /// <summary>The source of the quick start, which the README links.</summary>
  public const string Example = "tests/fixtures/prototype/Adler32.cs";

  private const string ExampleBlock = "quick-start-output";

  private static readonly string[] _tables = ["languages", "formats"];

  private static readonly TimeSpan _timeout = TimeSpan.FromSeconds(60);

  /// <summary>Runs the arguments that follow <see cref="Report"/> in the process's current directory.</summary>
  /// <param name="args">The arguments.</param>
  /// <param name="output">Receives the summary line.</param>
  /// <param name="error">Receives the diagnostics and the refusal of a command line.</param>
  /// <returns>0 on success, 1 when something is wrong, 2 for a command line that cannot be understood.</returns>
  public static int Run(IReadOnlyList<string> args, TextWriter output, TextWriter error)
    => Run(args, output, error, Environment.CurrentDirectory, new ProcessRunner());

  /// <summary>Runs the command in a directory of the caller's with its process runner.</summary>
  /// <param name="args">The arguments that follow <see cref="Report"/>.</param>
  /// <param name="output">Receives the summary line.</param>
  /// <param name="error">Receives the diagnostics and the refusal of a command line.</param>
  /// <param name="currentDirectory">The repository.</param>
  /// <param name="runner">Runs <c>polypiler</c>.</param>
  /// <returns>0 on success, 1 when something is wrong, 2 for a command line that cannot be understood.</returns>
  public static int Run(IReadOnlyList<string> args, TextWriter output, TextWriter error, string currentDirectory, IProcessRunner runner) {
    ArgumentNullException.ThrowIfNull(args);
    ArgumentNullException.ThrowIfNull(output);
    ArgumentNullException.ThrowIfNull(error);
    ArgumentNullException.ThrowIfNull(currentDirectory);
    ArgumentNullException.ThrowIfNull(runner);

    var (check, path) = (false, (string?)null);
    for (var index = 0; index < args.Count; ++index)
      switch (args[index]) {
        case "--check" when !check: check = true; break;
        case "--polypiler" when path is null && index + 1 < args.Count: path = args[++index]; break;
        default:
          error.WriteLine($"{Program.Name}: error {ToolchainsCommand.UsageCode}: option '{args[index]}' is unknown, repeated or lacks its value");
          return Program.UsageError;
      }

    var directory = Path.Combine(currentDirectory, Directory);
    if (!System.IO.Directory.Exists(directory))
      return Fail(error, [$"'{Directory}' does not exist"]);
    if (ShowcaseCommand.ResolvePolypiler(currentDirectory, path) is not { } polypiler)
      return Fail(error, ["could not locate the built polypiler executable; build Polypiler.Cli or pass --polypiler <path>"]);

    var problems = new List<string>();
    var rows = System.IO.Directory.GetFiles(directory, "*.md").Order(StringComparer.Ordinal)
      .Select(file => SupportRow.Parse(Path.GetFileNameWithoutExtension(file), $"{Directory}/{Path.GetFileName(file)}", File.ReadAllText(file), problems))
      .OfType<SupportRow>().ToArray();
    IReadOnlyList<ShowcaseTarget> targets;
    IReadOnlyList<string> sources;
    try {
      targets = ShowcaseGenerator.DiscoverTargets(runner, polypiler, includeExternalLinkers: true);
      sources = Sources(runner, polypiler);
    } catch (Exception exception) when (exception is InvalidOperationException or JsonException) {
      return Fail(error, [exception.Message]);
    }

    if (problems.Count == 0)
      problems.AddRange(SupportMatrix.Problems(rows, sources, targets));
    if (problems.Count > 0)
      return Fail(error, problems);

    var document = Path.Combine(currentDirectory, Document);
    try {
      var (report, counts) = Evidence(currentDirectory);
      var before = File.ReadAllText(document);
      var after = before.ReplaceLineEndings("\n");
      if (new[] { ReadmeStatus.Block, ExampleBlock }.Concat(_tables.Select(Block)).FirstOrDefault(block => SupportMatrix.Content(after, block) is null) is { } missing)
        return Fail(error, [$"'{Document}' does not hold the marks of '{missing}' once each"]);

      if (check) {
        var claims = Claims(after, rows, report, counts);
        foreach (var claim in claims)
          error.WriteLine($"{Program.Name}: {Diagnostic.Create(CapabilityDiagnostics.Unsupported, null, $"{Document}: {claim}; '{Program.Name} {ErrorCatalogueCommand.Verb} {Report}' writes what the sources give")}");
        if (claims.Count > 0)
          return Program.Failure;

        output.WriteLine($"{Directory}: {rows.Length} files agree with polypiler, {Document} claims nothing beyond its sources");
        return Program.Success;
      }

      after = SupportMatrix.Replace(after, ReadmeStatus.Block, ReadmeStatus.Table(report, counts))!;
      after = SupportMatrix.Replace(after, ExampleBlock, Translation(runner, polypiler, Path.Combine(currentDirectory, Example)))!;
      foreach (var table in _tables)
        after = SupportMatrix.Replace(after, Block(table), SupportMatrix.Table(rows, table, targets, Directory))!;

      if (after != before)
        File.WriteAllText(document, after, new UTF8Encoding(false));
      output.WriteLine($"{Document} {(after == before ? "unchanged" : "written")}: {rows.Length} rows");
      return Program.Success;
    } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException) {
      return Fail(error, [$"'{Document}' cannot be held against its sources: {exception.Message}"]);
    }
  }

  /// <summary>The capability report and the counts of the corpus reports of a repository.</summary>
  /// <param name="root">The repository.</param>
  /// <exception cref="IOException">A report is not there.</exception>
  /// <exception cref="InvalidDataException">A report cannot be read.</exception>
  public static (CapabilityReport Report, IReadOnlyList<CorpusCount> Counts) Evidence(string root) {
    ArgumentNullException.ThrowIfNull(root);
    using var stream = File.OpenRead(Path.Combine(root, Capabilities));
    var counts = new List<CorpusCount>();
    foreach (var (path, from, name) in ReadmeStatus.Corpora) {
      var found = ReadmeStatus.Counts(path, from, name, File.ReadAllText(Path.Combine(root, path)));
      if (found.Count == 0)
        throw new InvalidDataException($"'{path}' has no summary");

      counts.AddRange(found);
    }

    return (CapabilityReport.Load(stream), counts);
  }

  /// <summary>What the generated tables of a README claim beyond their sources.</summary>
  /// <param name="readme">The text, with line feeds; a block without its marks claims nothing.</param>
  /// <param name="rows">The rows of <c>docs/support</c>.</param>
  /// <param name="report">The capability report.</param>
  /// <param name="counts">The counts of the corpus reports.</param>
  public static IReadOnlyList<string> Claims(string readme, IReadOnlyList<SupportRow> rows, CapabilityReport report, IReadOnlyList<CorpusCount> counts)
    => [.. ReadmeStatus.Claims(SupportMatrix.Content(readme, ReadmeStatus.Block) ?? "", report, counts),
      .. _tables.SelectMany(table => SupportMatrix.Claims(SupportMatrix.Content(readme, Block(table)) ?? "", rows, Directory))];

  private static string Block(string table) => $"support-{table}";

  /// <summary>The Go file <c>polypiler</c> makes of the source of the quick start, as a fenced block.</summary>
  private static string Translation(IProcessRunner runner, IReadOnlyList<string> polypiler, string source) {
    var directory = System.IO.Directory.CreateTempSubdirectory("polypiler-quick-start-").FullName;
    try {
      var result = runner.Run([.. polypiler, "translate", source, "--from", "csharp", "--to", "go", "--output", directory], _timeout);
      if (result.TimedOut || result.ExitCode != 0)
        throw new InvalidOperationException($"polypiler translate {Example} failed (exit {result.ExitCode}): {result.StandardError.Trim()}");

      return $"```go\n{File.ReadAllText(System.IO.Directory.GetFiles(directory, "*.go").Single()).ReplaceLineEndings("\n").TrimEnd('\n')}\n```\n";
    } finally {
      System.IO.Directory.Delete(directory, true);
    }
  }

  private static IReadOnlyList<string> Sources(IProcessRunner runner, IReadOnlyList<string> polypiler) {
    var result = runner.Run([.. polypiler, "targets", "--sources"], _timeout);
    if (result.TimedOut || result.ExitCode != 0)
      throw new InvalidOperationException($"polypiler targets --sources failed (exit {result.ExitCode}): {result.StandardError.Trim()}");

    return JsonSerializer.Deserialize<string[]>(result.StandardOutput) ?? [];
  }

  private static int Fail(TextWriter error, IEnumerable<string> problems) {
    foreach (var problem in problems)
      error.WriteLine($"{Program.Name}: {Diagnostic.Create(ErrorCatalogueCommand.OutOfDate, null, problem)}");
    return Program.Failure;
  }

}
