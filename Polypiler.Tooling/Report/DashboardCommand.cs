using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Polypiler.Core;
using Polypiler.Core.Verification.Capabilities;
using Polypiler.Tooling.Ci;
using Polypiler.Tooling.Commands;
using Polypiler.Tooling.Spec;
using Polypiler.Tooling.Toolchains;

namespace Polypiler.Tooling.Report;

/// <summary>
/// <c>polypiler-tooling report dashboard --runs &lt;dir&gt; --commit &lt;sha&gt; --capabilities &lt;file&gt; --out &lt;dir&gt;</c>
/// builds the compatibility dashboard (#637) of a run tree with <see cref="DashboardAggregator"/> and
/// writes <c>dashboard.json</c> and <c>index.html</c> into the output directory. It has no option that
/// sets, raises or hides a state, and reads no clock. On any diagnostic nothing is written.
/// </summary>
public static partial class DashboardCommand {

  /// <summary>The report of <see cref="ErrorCatalogueCommand.Verb"/> this command writes.</summary>
  public const string Report = "dashboard";

  private static readonly string[] _options = ["--runs", "--commit", "--capabilities", "--out"];

  /// <summary>Runs the arguments that follow <c>report dashboard</c> in the process's current directory.</summary>
  /// <param name="args">The arguments after <see cref="Report"/>.</param>
  /// <param name="output">Receives the summary line.</param>
  /// <param name="error">Receives the diagnostics and the refusal of a command line.</param>
  /// <returns>0 on success, 1 when the evidence is refused or a file cannot be read or written, 2 for a command line that cannot be understood.</returns>
  public static int Run(IReadOnlyList<string> args, TextWriter output, TextWriter error)
    => Run(args, output, error, Environment.CurrentDirectory);

  /// <summary>Runs the arguments that follow <c>report dashboard</c>, with relative paths taken from a directory of the caller's.</summary>
  /// <param name="args">The arguments after <see cref="Report"/>.</param>
  /// <param name="output">Receives the summary line.</param>
  /// <param name="error">Receives the diagnostics and the refusal of a command line.</param>
  /// <param name="currentDirectory">The directory relative paths are taken from.</param>
  /// <returns>0 on success, 1 when the evidence is refused or a file cannot be read or written, 2 for a command line that cannot be understood.</returns>
  public static int Run(IReadOnlyList<string> args, TextWriter output, TextWriter error, string currentDirectory) {
    ArgumentNullException.ThrowIfNull(args);
    ArgumentNullException.ThrowIfNull(output);
    ArgumentNullException.ThrowIfNull(error);
    ArgumentNullException.ThrowIfNull(currentDirectory);

    var values = new Dictionary<string, string>(StringComparer.Ordinal);
    for (var index = 0; index < args.Count; ++index) {
      var option = args[index];
      if (!_options.Contains(option))
        return Usage(error, $"unknown option '{option}'");
      if (index + 1 == args.Count)
        return Usage(error, $"option '{option}' requires a value");
      if (!values.TryAdd(option, args[++index]))
        return Usage(error, $"option '{option}' is given more than once");
    }

    if (_options.FirstOrDefault(option => !values.ContainsKey(option)) is { } missing)
      return Usage(error, $"option '{missing}' is required");

    var commit = values["--commit"];
    if (!Commit40().IsMatch(commit))
      return Usage(error, $"'--commit' needs 40 lower-case hexadecimal digits, not '{commit}'");

    var (runs, capabilities, outDirectory) = (values["--runs"], values["--capabilities"], values["--out"]);
    var runsPath = Path.GetFullPath(Path.Combine(currentDirectory, runs));
    var capabilitiesPath = Path.GetFullPath(Path.Combine(currentDirectory, capabilities));
    var outPath = Path.GetFullPath(Path.Combine(currentDirectory, outDirectory));
    if (!Directory.Exists(runsPath))
      return Fail(error, [Diagnostic.Create(ToolchainDiagnostic.UnreadableDescriptor, null, $"'{Portable(runs)}' cannot be read: the run tree does not exist")]);
    if (!File.Exists(capabilitiesPath))
      return Fail(error, [Diagnostic.Create(ToolchainDiagnostic.UnreadableDescriptor, null, $"'{Portable(capabilities)}' cannot be read: the capability report does not exist")]);

    var report = CapabilityReport.Parse(File.ReadAllText(capabilitiesPath), out var errors);
    if (report is null)
      return Fail(error, errors.Select(problem => Diagnostic.Create(SpecDiagnostics.SchemaViolation, null, Portable(capabilities), problem)));

    var problems = new DiagnosticBag();
    var model = DashboardAggregator.Aggregate(runsPath, Portable(runs), commit, report, problems);
    if (model is null)
      return Fail(error, problems.Items);

    var files = new[] { (DashboardModel.JsonFile, model.ToJson()), (DashboardHtml.HtmlFile, DashboardHtml.Render(model)) };
    var temporaries = new List<string>();
    try {
      Directory.CreateDirectory(outPath);
      var staged = new List<(string Temporary, string Target)>();
      foreach (var (name, content) in files) {
        var temporary = Path.Combine(outPath, $".{name}.{Guid.NewGuid():N}.tmp");
        temporaries.Add(temporary);
        File.WriteAllBytes(temporary, new UTF8Encoding(false).GetBytes(content));
        staged.Add((temporary, Path.Combine(outPath, name)));
      }

      foreach (var (temporary, target) in staged)
        File.Move(temporary, target, true);
    } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
      return Fail(error, [Diagnostic.Create(ErrorCatalogueCommand.NotWritable, null, $"the output directory '{Portable(outDirectory)}' cannot be written: {exception.Message}")]);
    } finally {
      foreach (var temporary in temporaries.Where(File.Exists))
        File.Delete(temporary);
    }

    var shown = Portable(outDirectory).TrimEnd('/');
    output.WriteLine($"wrote {shown}/{DashboardModel.JsonFile} and {shown}/{DashboardHtml.HtmlFile}: {Counted(model.Pairs.Count, "pair")} on {Counted(model.Legs.Count, "leg")} at {commit}");
    return Program.Success;
  }

  private static string Portable(string path) => path.Replace('\\', '/');

  private static string Counted(int count, string noun) => count == 1 ? $"1 {noun}" : $"{count} {noun}s";

  private static int Fail(TextWriter error, IEnumerable<Diagnostic> problems) {
    foreach (var problem in problems)
      error.WriteLine(problem.Source is null ? CiDiagnostics.Render(problem) : DiagnosticRenderer.ToText(problem));
    return Program.Failure;
  }

  private static int Usage(TextWriter error, string message) {
    error.WriteLine($"{Program.Name}: error {ToolchainsCommand.UsageCode}: {message}");
    return Program.UsageError;
  }

  [GeneratedRegex("^[0-9a-f]{40}\\z", RegexOptions.CultureInvariant)]
  private static partial Regex Commit40();

}
