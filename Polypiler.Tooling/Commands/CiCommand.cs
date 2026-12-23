using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Polypiler.Core;
using Polypiler.Tooling.Ci;
using Polypiler.Tooling.Toolchains;

namespace Polypiler.Tooling.Commands;

/// <summary>
/// <c>polypiler-tooling ci audit|matrix|explain|env|coverage</c>, the commands of the CI layers. Each reads the
/// repository at <c>--root</c>, the current directory by default.
/// <list type="bullet">
/// <item><c>ci audit</c> runs <see cref="CiAudit"/>: one line per layer, then
/// <c>&lt;n&gt; categories, &lt;m&gt; problems</c> on standard output, every problem and every notice on standard error.</item>
/// <item><c>ci matrix --changed &lt;file&gt;</c> prints, as a JSON array sorted by name, the layers the
/// changed paths of the file (one per line) select, the <c>always</c> layers included; <c>--all</c>
/// prints every layer. <c>--tier push</c> prints the layers the push tier of <c>smoke.yml</c> runs
/// instead (<see cref="CiLayer.SelectsOnPush"/>), which may be none.</item>
/// <item><c>ci explain --changed &lt;file&gt;</c> prints a Markdown table of the layers each changed path
/// selects in either tier (<see cref="CiMatrix.Explain"/>), for a pull request's description.</item>
/// <item><c>ci env --layer &lt;name&gt;</c> prints <c>&lt;key&gt;=&lt;version&gt;</c> for every toolchain of
/// the layer, in key order, for <c>$GITHUB_OUTPUT</c>.</item>
/// <item><c>ci coverage --reports &lt;dir&gt;</c> merges the coverlet JSON reports below the directory
/// (<see cref="CoverageMerge"/>), prints the line and the branch coverage, and fails below
/// <c>--min-line</c> or <c>--min-branch</c> (95 % each by default) or when <c>--shards &lt;n&gt;</c>
/// is given and the directory holds another number of reports.</item>
/// </list>
/// </summary>
public static class CiCommand {

  /// <summary>The verb the command is invoked by.</summary>
  public const string Verb = "ci";

  /// <summary>Runs the arguments that follow the verb in the process's current directory.</summary>
  /// <param name="args">The arguments after <see cref="Verb"/>.</param>
  /// <param name="output">Receives what the command prints.</param>
  /// <param name="error">Receives the problems and the refusal of a command line.</param>
  /// <returns>0 without problems, 1 with, 2 for a command line that cannot be understood.</returns>
  public static int Run(IReadOnlyList<string> args, TextWriter output, TextWriter error) => Run(args, output, error, Environment.CurrentDirectory);

  /// <summary>Runs the arguments that follow the verb.</summary>
  /// <param name="args">The arguments after <see cref="Verb"/>.</param>
  /// <param name="output">Receives what the command prints.</param>
  /// <param name="error">Receives the problems and the refusal of a command line.</param>
  /// <param name="currentDirectory">The directory relative paths are resolved against.</param>
  /// <returns>0 without problems, 1 with, 2 for a command line that cannot be understood.</returns>
  public static int Run(IReadOnlyList<string> args, TextWriter output, TextWriter error, string currentDirectory) {
    ArgumentNullException.ThrowIfNull(args);
    ArgumentNullException.ThrowIfNull(output);
    ArgumentNullException.ThrowIfNull(error);
    if (args.Count == 0 || args[0] is not ("audit" or "matrix" or "explain" or "env" or "coverage"))
      return Usage(error, args.Count == 0 ? "ci needs 'audit', 'matrix', 'explain', 'env' or 'coverage'" : $"unknown ci command '{args[0]}'");

    string[] allowed = args[0] switch {
      "audit" => ["--root"],
      "matrix" => ["--root", "--changed", "--all", "--tier"],
      "explain" => ["--root", "--changed"],
      "coverage" => ["--reports", "--shards", "--min-line", "--min-branch"],
      _ => ["--root", "--layer"]
    };
    var options = new Dictionary<string, string>(StringComparer.Ordinal);
    for (var index = 1; index < args.Count; ++index) {
      var name = args[index];
      if (!allowed.Contains(name))
        return Usage(error, $"unknown option '{name}'");
      if (name == "--all") {
        if (!options.TryAdd(name, ""))
          return Usage(error, $"option '{name}' is given more than once");
        continue;
      }

      if (index + 1 == args.Count)
        return Usage(error, $"option '{name}' requires a value");
      if (!options.TryAdd(name, args[++index]))
        return Usage(error, $"option '{name}' is given more than once");
    }

    var root = Path.GetFullPath(Path.Combine(currentDirectory, options.GetValueOrDefault("--root", ".")));
    try {
      return args[0] switch {
        "audit" => Audit(root, output, error),
        "matrix" => Matrix(root, options, currentDirectory, output, error),
        "explain" => Explain(root, options, currentDirectory, output, error),
        "coverage" => Coverage(options, currentDirectory, output, error),
        _ => Env(root, options, output, error)
      };
    } catch (CiEnvironmentException exception) {
      error.WriteLine(CiDiagnostics.Render(exception.Diagnostic));
      return Program.Failure;
    }
  }

  private static int Audit(string root, TextWriter output, TextWriter error) {
    var result = CiAudit.Run(root);
    foreach (var line in result.Layers)
      output.WriteLine(line);
    output.WriteLine($"{result.Categories} categories, {result.Problems.Count} problems");
    // A notice is no problem: it goes beside them on standard error and does not change the exit code.
    foreach (var notice in result.Notices)
      error.WriteLine($"{Program.Name}: notice: {notice}");
    return Report(result.Problems, error);
  }

  private static int Matrix(string root, Dictionary<string, string> options, string currentDirectory, TextWriter output, TextWriter error) {
    var all = options.ContainsKey("--all");
    if (all == options.ContainsKey("--changed"))
      return Usage(error, "ci matrix needs either '--changed <file>' or '--all'");

    var tier = options.GetValueOrDefault("--tier", "full") switch {
      "full" => (CiTier?)CiTier.Full,
      "push" => CiTier.Push,
      _ => (CiTier?)null
    };
    if (tier is null)
      return Usage(error, $"unknown tier '{options["--tier"]}': 'full' or 'push'");

    var (layers, problems) = CiLayer.LoadAll(root);
    if (problems.Count > 0)
      return Report(problems, error);

    var changed = all ? [] : ChangedPaths(options["--changed"], currentDirectory);
    output.WriteLine(CiMatrix.Json(CiMatrix.Select(layers, changed, all, tier.Value)));
    return Program.Success;
  }

  private static int Explain(string root, Dictionary<string, string> options, string currentDirectory, TextWriter output, TextWriter error) {
    if (!options.TryGetValue("--changed", out var file))
      return Usage(error, "ci explain needs '--changed <file>'");

    var (layers, problems) = CiLayer.LoadAll(root);
    if (problems.Count > 0)
      return Report(problems, error);

    output.Write(CiMatrix.Explain(layers, ChangedPaths(file, currentDirectory)));
    return Program.Success;
  }

  private static string[] ChangedPaths(string file, string currentDirectory) {
    var path = Path.Combine(currentDirectory, file);
    if (!File.Exists(path))
      throw new CiEnvironmentException(CiDiagnostics.Unreadable(file, "the file does not exist"));

    return File.ReadAllLines(path);
  }

  private static int Env(string root, Dictionary<string, string> options, TextWriter output, TextWriter error) {
    if (!options.TryGetValue("--layer", out var name))
      return Usage(error, "ci env needs '--layer <name>'");

    var (layers, problems) = CiLayer.LoadAll(root);
    if (layers.FirstOrDefault(layer => layer.Name == name) is not { } selected)
      return Report([.. problems, CiDiagnostics.InconsistentWith($"unknown layer '{name}'")], error);

    ToolchainLock toolchains;
    try {
      toolchains = ToolchainLock.Load(Path.Combine(root, ToolchainLock.RepositoryPath));
    } catch (ToolchainLockException exception) {
      throw new CiEnvironmentException(CiDiagnostics.Unreadable(ToolchainLock.RepositoryPath, exception.Diagnostics[0].Message));
    }

    var unknown = selected.Toolchains.Where(key => !toolchains.TryGet(key, out _)).ToArray();
    if (unknown.Length > 0)
      return Report([.. unknown.Select(key => CiDiagnostics.InconsistentWith($"layer '{name}' names unknown toolchain '{key}'"))], error);

    foreach (var key in selected.Toolchains.Order(StringComparer.Ordinal))
      output.Write($"{key}={toolchains[key].Version}\n");
    return Program.Success;
  }

  private static int Coverage(Dictionary<string, string> options, string currentDirectory, TextWriter output, TextWriter error) {
    if (!options.TryGetValue("--reports", out var reports))
      return Usage(error, "ci coverage needs '--reports <dir>'");
    if (!Percentage(options, "--min-line", out var minLine) || !Percentage(options, "--min-branch", out var minBranch))
      return Usage(error, "'--min-line' and '--min-branch' take a percentage from 0 to 100");

    int? shards = null;
    if (options.TryGetValue("--shards", out var count)) {
      if (!int.TryParse(count, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var number) || number < 1)
        return Usage(error, "'--shards' takes a count of at least 1");
      shards = number;
    }

    var directory = Path.Combine(currentDirectory, reports);
    var files = CoverageMerge.Find(directory);
    if (files.Length == 0)
      throw new CiEnvironmentException(CiDiagnostics.Unreadable(reports, $"no {CoverageMerge.ReportName} below it"));
    if (shards is { } expected && files.Length != expected)
      return Report([CiDiagnostics.InconsistentWith($"expected {expected} coverage reports below '{reports}', found {files.Length}: a shard did not report")], error);

    var totals = CoverageMerge.Merge(files.Select(file => (Path.GetRelativePath(currentDirectory, file).Replace('\\', '/'), File.ReadAllText(file))));
    output.WriteLine($"{files.Length} reports merged");
    var passed = Gate("lines", totals.LinesCovered, totals.LinesValid, minLine, output);
    passed &= Gate("branches", totals.BranchesCovered, totals.BranchesValid, minBranch, output);
    return passed ? Program.Success : Program.Failure;
  }

  private static bool Percentage(Dictionary<string, string> options, string name, out decimal value) {
    value = 95m;
    if (!options.TryGetValue(name, out var text))
      return true;

    return decimal.TryParse(text, System.Globalization.NumberStyles.AllowDecimalPoint, System.Globalization.CultureInfo.InvariantCulture, out value) && value <= 100m;
  }

  private static bool Gate(string kind, int covered, int valid, decimal minimum, TextWriter output) {
    var rate = CoverageTotals.Percent(covered, valid);
    var shown = minimum.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
    output.WriteLine($"{kind}: {covered}/{valid} = {rate} % (minimum {shown} %)");
    if (CoverageTotals.Reaches(covered, valid, minimum))
      return true;

    output.WriteLine($"::error::{kind} coverage {rate} % is below {shown} %");
    return false;
  }

  private static int Report(IEnumerable<Diagnostic> problems, TextWriter error) {
    var failed = false;
    foreach (var problem in problems) {
      error.WriteLine(CiDiagnostics.Render(problem));
      failed = true;
    }

    return failed ? Program.Failure : Program.Success;
  }

  private static int Usage(TextWriter error, string message) {
    error.WriteLine($"{Program.Name}: error {ToolchainsCommand.UsageCode}: {message}");
    return Program.UsageError;
  }

}
