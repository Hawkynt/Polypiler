using System;
using System.Collections.Generic;
using System.IO;

namespace Polypiler.Tooling.Cost;

/// <summary>
/// <c>polypiler-tooling cost derive --report &lt;json&gt; --profile &lt;language&gt;/&lt;profile&gt; --out &lt;cost.yaml&gt;</c>
/// writes the cost profile <see cref="CostDerivation"/> derives from a report of the cost harness (#2201). The file
/// cites the report by the path given, relative to the current directory, which is the repository root when the
/// command is run as the workflow and the documentation say. A report that cannot be derived writes no file.
/// </summary>
public sealed class CostCommand(string currentDirectory) {

  /// <summary>The verb the command is invoked by.</summary>
  public const string Verb = "cost";

  /// <summary>The sub-verb that derives a cost profile.</summary>
  public const string Derive = "derive";

  /// <summary>Creates the command for the current directory.</summary>
  public CostCommand()
    : this(Environment.CurrentDirectory) { }

  /// <summary>Runs the arguments after <c>cost</c> and returns the exit code.</summary>
  /// <param name="args">The arguments.</param>
  /// <param name="output">Receives the path of the file written.</param>
  /// <param name="error">Receives what went wrong.</param>
  /// <returns><see cref="Program.Success"/>, <see cref="Program.Failure"/> or <see cref="Program.UsageError"/>.</returns>
  public int Run(IReadOnlyList<string> args, TextWriter output, TextWriter error) {
    ArgumentNullException.ThrowIfNull(args);
    ArgumentNullException.ThrowIfNull(output);
    ArgumentNullException.ThrowIfNull(error);
    if (args.Count == 0 || args[0] != Derive)
      return Usage(error, $"unknown sub-verb{(args.Count == 0 ? "" : $" '{args[0]}'")}");

    var options = new Dictionary<string, string>(StringComparer.Ordinal);
    for (var i = 1; i < args.Count; i++) {
      if (args[i] is not ("--report" or "--profile" or "--out"))
        return Usage(error, $"unknown option '{args[i]}'");
      if (i + 1 == args.Count)
        return Usage(error, $"option '{args[i]}' requires a value");
      if (!options.TryAdd(args[i], args[i + 1]))
        return Usage(error, $"option '{args[i]}' is given more than once");
      i++;
    }

    if (!options.TryGetValue("--report", out var report) || !options.TryGetValue("--profile", out var profile) || !options.TryGetValue("--out", out var file))
      return Usage(error, "cost derive needs '--report <json>', '--profile <language>/<profile>' and '--out <cost.yaml>'");

    string text;
    try {
      text = CostDerivation.Derive(File.ReadAllText(Path.GetFullPath(report, currentDirectory)), report.Replace('\\', '/'), profile);
    } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or CostReportException) {
      error.WriteLine($"{Program.Name}: {(exception is CostReportException ? exception.Message : $"report '{report}' cannot be read: {exception.Message}")}");
      return Program.Failure;
    }

    var path = Path.GetFullPath(file, currentDirectory);
    try {
      Directory.CreateDirectory(Path.GetDirectoryName(path)!);
      File.WriteAllText(path, text);
    } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
      error.WriteLine($"{Program.Name}: '{file}' cannot be written: {exception.Message}");
      return Program.Failure;
    }

    output.WriteLine(file);
    return Program.Success;
  }

  private static int Usage(TextWriter error, string problem) {
    error.WriteLine($"{Program.Name}: {problem}.");
    error.WriteLine($"usage: {Program.Name} {Verb} {Derive} --report <json> --profile <language>/<profile> --out <cost.yaml>");
    return Program.UsageError;
  }

}
