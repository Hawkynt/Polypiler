using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using Polypiler.Core;
using Polypiler.Tooling.Commands;
using Polypiler.Tooling.Toolchains;

namespace Polypiler.Tooling.Report;

/// <summary>
/// <c>polypiler-tooling report support-matrix [--polypiler &lt;path&gt;] [--check]</c> writes the tables of the
/// README's support matrix from the files of <c>docs/support</c> and the profiles the built
/// <c>polypiler</c> registers. <c>--check</c> writes nothing and compares the files with the executable; it
/// does not compare the README, which only the refresh on the default branch writes, so that no two pull
/// requests change the same row.
/// </summary>
public static class SupportMatrixCommand {

  /// <summary>The report of <see cref="ErrorCatalogueCommand.Verb"/> this command writes.</summary>
  public const string Report = "support-matrix";

  /// <summary>The directory of the files, one per language or format.</summary>
  public const string Directory = "docs/support";

  /// <summary>The document that holds the tables.</summary>
  public const string Document = "README.md";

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

    if (check) {
      output.WriteLine($"{Directory}: {rows.Length} files agree with polypiler");
      return Program.Success;
    }

    var document = Path.Combine(currentDirectory, Document);
    try {
      var before = File.ReadAllText(document);
      var after = before.ReplaceLineEndings("\n");
      foreach (var table in new[] { "languages", "formats" }) {
        if (SupportMatrix.Replace(after, $"support-{table}", SupportMatrix.Table(rows, table, targets, Directory)) is not { } replaced)
          return Fail(error, [$"'{Document}' does not hold the marks of 'support-{table}' once each"]);

        after = replaced;
      }

      if (after != before)
        File.WriteAllText(document, after, new UTF8Encoding(false));
      output.WriteLine($"{Document} {(after == before ? "unchanged" : "written")}: {rows.Length} rows");
      return Program.Success;
    } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
      return Fail(error, [$"'{Document}' cannot be written: {exception.Message}"]);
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
