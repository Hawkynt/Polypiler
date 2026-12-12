using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using Polypiler.Core;
using Polypiler.Core.Verification.Capabilities;
using Polypiler.Core.Verification.Gates;
using Polypiler.Tooling.Ci;
using Polypiler.Tooling.Commands;
using Polypiler.Tooling.Spec;
using Polypiler.Tooling.Toolchains;

namespace Polypiler.Tooling.Report;

/// <summary>
/// <c>polypiler-tooling report capability-matrix [--report &lt;file&gt;] [--out &lt;file&gt;] [--check]</c>
/// renders the capability report (by default <c>docs/capabilities.json</c>) as the page of
/// <see cref="CapabilityMatrixHtml"/> (by default <c>docs/capabilities/index.html</c>). It reads nothing
/// but the report. A report that claims a state without evidence is <c>PLY0061</c>, any other report
/// the loader refuses <c>PLY0040</c>, a missing one <c>PLY0004</c>; nothing is written then. With
/// <c>--check</c> it writes nothing and compares the page with the file (<c>PLY0091</c>).
/// </summary>
public static class CapabilityMatrixCommand {

  /// <summary>The report of <see cref="ErrorCatalogueCommand.Verb"/> this command writes.</summary>
  public const string Report = "capability-matrix";

  /// <summary>The default capability report, relative to the repository root.</summary>
  public const string DefaultReport = "docs/capabilities.json";

  /// <summary>The default page, relative to the repository root.</summary>
  public const string DefaultOut = "docs/capabilities/index.html";

  /// <summary>Runs the arguments that follow <c>report capability-matrix</c> in the process's current directory.</summary>
  /// <param name="args">The arguments after <see cref="Report"/>.</param>
  /// <param name="output">Receives the summary line.</param>
  /// <param name="error">Receives the diagnostics and the refusal of a command line.</param>
  /// <returns>0 on success, 1 when the report is refused, a file cannot be read or written or the page is out of date, 2 for a command line that cannot be understood.</returns>
  public static int Run(IReadOnlyList<string> args, TextWriter output, TextWriter error)
    => Run(args, output, error, Environment.CurrentDirectory);

  /// <summary>Runs the arguments that follow <c>report capability-matrix</c>, with relative paths taken from a directory of the caller's.</summary>
  /// <param name="args">The arguments after <see cref="Report"/>.</param>
  /// <param name="output">Receives the summary line.</param>
  /// <param name="error">Receives the diagnostics and the refusal of a command line.</param>
  /// <param name="currentDirectory">The directory relative paths and the defaults are taken from.</param>
  /// <returns>0 on success, 1 when the report is refused, a file cannot be read or written or the page is out of date, 2 for a command line that cannot be understood.</returns>
  public static int Run(IReadOnlyList<string> args, TextWriter output, TextWriter error, string currentDirectory) {
    ArgumentNullException.ThrowIfNull(args);
    ArgumentNullException.ThrowIfNull(output);
    ArgumentNullException.ThrowIfNull(error);
    ArgumentNullException.ThrowIfNull(currentDirectory);

    var values = new Dictionary<string, string>(StringComparer.Ordinal);
    var check = false;
    for (var index = 0; index < args.Count; ++index) {
      var option = args[index];
      if (option == "--check") {
        if (check)
          return Usage(error, "option '--check' is given more than once");
        check = true;
        continue;
      }

      if (option is not ("--report" or "--out"))
        return Usage(error, $"unknown option '{option}'");
      if (index + 1 == args.Count)
        return Usage(error, $"option '{option}' requires a value");
      if (!values.TryAdd(option, args[++index]))
        return Usage(error, $"option '{option}' is given more than once");
    }

    var reportShown = values.GetValueOrDefault("--report") ?? DefaultReport;
    var outShown = values.GetValueOrDefault("--out") ?? DefaultOut;
    var reportPath = Path.GetFullPath(Path.Combine(currentDirectory, reportShown));
    var outPath = Path.GetFullPath(Path.Combine(currentDirectory, outShown));

    string text;
    try {
      text = File.ReadAllText(reportPath);
    } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
      return Fail(error, [Diagnostic.Create(ToolchainDiagnostic.UnreadableDescriptor, null, $"'{reportShown}' cannot be read: {Reason(exception)}")]);
    }

    var report = CapabilityReport.Parse(text, out var errors);
    if (report is null)
      return Fail(error, Refusals(reportShown, text, errors));

    var model = CapabilityMatrixModel.Build(report);
    var page = CapabilityMatrixHtml.Render(model);
    var summary = $"{Counted(model.Languages.Count, "language")}, {Counted(model.Cells.Count, "cell")}, {Counted(model.Evidenced.Count(), "pair")} with evidence";
    if (check) {
      var state = !File.Exists(outPath) ? "is missing"
        : File.ReadAllText(outPath).Replace("\r\n", "\n", StringComparison.Ordinal) != page ? "differs"
        : null;
      if (state is not null)
        return Fail(error, [Diagnostic.Create(ErrorCatalogueCommand.OutOfDate, null, $"generated document out of date: '{Portable(outShown)}' {state}")]);

      output.WriteLine($"{Portable(outShown)} up to date: {summary}");
      return Program.Success;
    }

    var temporary = outPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
    try {
      File.WriteAllBytes(temporary, new UTF8Encoding(false).GetBytes(page));
      File.Move(temporary, outPath, true);
    } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
      return Fail(error, [Diagnostic.Create(ErrorCatalogueCommand.NotWritable, null, $"the output '{Portable(outShown)}' cannot be written: {Reason(exception)}")]);
    } finally {
      if (File.Exists(temporary))
        File.Delete(temporary);
    }

    output.WriteLine($"wrote {Portable(outShown)}: {summary}");
    return Program.Success;
  }

  /// <summary>
  /// Why the loader refused a report: a <c>PLY0061</c> for each pair that claims a state without
  /// evidence — a state other than <c>planned</c> with no evidence reference or no fixture — and, when
  /// there is none, a <c>PLY0040</c> for each problem the loader named.
  /// </summary>
  private static List<Diagnostic> Refusals(string shown, string text, IReadOnlyList<string> errors) {
    var unbacked = new List<Diagnostic>();
    try {
      if (JsonNode.Parse(text) is JsonObject root && root["pairs"] is JsonArray pairs)
        foreach (var pair in pairs.OfType<JsonObject>()) {
          var state = Text(pair["state"]);
          if (GateStates.TryParse(state, out var parsed) && parsed != GateState.Planned && (Text(pair["evidence"]) is null || pair["fixtures"] is not JsonValue fixtures || !fixtures.TryGetValue<int>(out var count) || count < 1))
            unbacked.Add(Diagnostic.Create(CapabilityDiagnostics.Unsupported, null, $"{Portable(shown)}: pair {Text(pair["from"])}/{Text(pair["sourceProfile"])} -> {Text(pair["to"])}/{Text(pair["targetProfile"])} claims '{state}' without evidence"));
        }
    } catch (System.Text.Json.JsonException) {
      // The loader's own message names what is wrong with text that is no JSON.
    }

    return unbacked.Count > 0 ? unbacked : [.. errors.Select(problem => Diagnostic.Create(SpecDiagnostics.SchemaViolation, null, Portable(shown), problem))];
  }

  private static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

  private static string Reason(Exception exception) => exception is FileNotFoundException or DirectoryNotFoundException ? "the file does not exist" : exception.Message;

  private static string Portable(string path) => path.Replace('\\', '/');

  private static string Counted(int count, string noun) => count == 1 ? $"1 {noun}" : $"{count} {noun}s";

  private static int Fail(TextWriter error, IEnumerable<Diagnostic> problems) {
    foreach (var problem in problems)
      error.WriteLine(CiDiagnostics.Render(problem));
    return Program.Failure;
  }

  private static int Usage(TextWriter error, string message) {
    error.WriteLine($"{Program.Name}: error {ToolchainsCommand.UsageCode}: {message}");
    return Program.UsageError;
  }

}
