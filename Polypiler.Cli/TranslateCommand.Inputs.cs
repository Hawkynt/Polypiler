using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Polypiler.Core;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.Verification.Manifests;

namespace Polypiler.Cli;

/// <summary>What <c>translate</c> reads (#4569): the files its operands name, and those of the folders among them.</summary>
public sealed partial class TranslateCommand {

  private const string Exclude = "--exclude";
  private const string ImplicitUsingsOption = "--implicit-usings";
  private const string EntryOption = "--entry";

  /// <summary>The extension of a project file, which stands for the files it names (#4570).</summary>
  private const string ProjectExtension = ".csproj";

  /// <summary>A source file of a translation.</summary>
  /// <param name="Name">
  /// What diagnostics call it: the operand as typed where one operand names the only file, otherwise the
  /// path from the working directory, which is the same however the operands spell it.
  /// </param>
  /// <param name="Path">Its full path.</param>
  /// <param name="Bytes">Its bytes.</param>
  private sealed record SourceInput(string Name, string Path, byte[] Bytes);

  /// <summary>Whether an operand is a C# project rather than a source.</summary>
  private static bool IsProject(string operand) => operand.EndsWith(ProjectExtension, StringComparison.OrdinalIgnoreCase);

  /// <summary>What is wrong with a command line that names a project, or <see langword="null"/>: the project says itself what belongs to it.</summary>
  private static string? ProjectMisuse(string[] operands, IReadOnlyDictionary<string, string> options)
    => operands.Length > 1 ? $"a project is translated alone; '{Array.Find(operands, operand => !IsProject(operand)) ?? operands[1]}' is given beside '{Array.Find(operands, IsProject)}'"
      : options.Keys.FirstOrDefault(option => option is Exclude or ImplicitUsingsOption) is { } said ? $"the option '{said}' does not apply to a project, which says so itself"
      : null;

  /// <summary>Reads a project with its files and its project files.</summary>
  /// <returns>The project and both kinds of files, or the exit code after the diagnostic that says why there is none.</returns>
  private static (CSharpProject? Project, IReadOnlyList<SourceInput> Sources, IReadOnlyList<SourceInput> ProjectFiles, int ExitCode) ReadProject(string operand, CliContext context) {
    if (!CliPaths.RequireInput(operand, context))
      return (null, [], [], (int)ExitCode.EnvironmentError);

    try {
      var (project, refusal) = CSharpProject.Read(context.Resolve(operand), NameOf);
      if (project is not null)
        return (project, [.. project.Sources.Select(source => Input(source.Path)).OrderBy(input => input.Name, StringComparer.Ordinal)], [.. project.ProjectFiles.Select(Input)], (int)ExitCode.Success);

      context.Report(refusal!);
      return (null, [], [], (int)refusal!.ExitCode!.Value);
    } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
      context.Report(Diagnostic.Create(CliDiagnostics.Unreadable, null, exception.Message));
      return (null, [], [], (int)ExitCode.EnvironmentError);
    }

    string NameOf(string path) => Path.GetRelativePath(context.WorkingDirectory, path).Replace('\\', '/');

    SourceInput Input(string path) => new(NameOf(path), path, File.ReadAllBytes(path));
  }

  /// <summary>
  /// The files the operands name, each once and in the ordinal order of their names, so that neither the
  /// order nor the spelling of the operands reaches the output.
  /// </summary>
  /// <param name="operands">The operands, at least one.</param>
  /// <param name="frontend">The source language, whose extensions a folder is searched for.</param>
  /// <param name="options">The options of the command line.</param>
  /// <param name="context">The context to report to.</param>
  /// <returns>The files, or <see langword="null"/> after the diagnostic that says why there are none.</returns>
  private static IReadOnlyList<SourceInput>? Inputs(string[] operands, Frontend frontend, IReadOnlyDictionary<string, string> options, CliContext context) {
    string[] excluded = options.TryGetValue(Exclude, out var globs) ? globs.Split(',') : [];
    var paths = new HashSet<string>(StringComparer.Ordinal);
    var folders = false;
    foreach (var operand in operands) {
      if (operand.Length == 0 || !Directory.Exists(Path.Combine(context.WorkingDirectory, operand))) {
        if (!CliPaths.RequireInput(operand, context))
          return null;

        paths.Add(context.Resolve(operand));
        continue;
      }

      folders = true;
      IReadOnlyList<string> files;
      try {
        files = SourceFolder.Files(context.Resolve(operand), frontend.Extensions, excluded, options.TryGetValue(Output, out var output) ? context.Resolve(output) : null);
      } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
        return Unreadable(CliDiagnostics.InputUnreadable, operand);
      }

      if (files.Count == 0)
        return Unreadable(CliDiagnostics.InputFolderEmpty, operand, string.Join(", ", frontend.Extensions));

      paths.UnionWith(files);
    }

    var asTyped = paths.Count == 1 && !folders;
    var inputs = new List<SourceInput>();
    foreach (var path in paths) {
      var name = asTyped ? operands[0] : Path.GetRelativePath(context.WorkingDirectory, path).Replace('\\', '/');
      if (!CliPaths.RequireInput(name, context))
        return null;

      inputs.Add(new(name, path, File.ReadAllBytes(path)));
    }

    return [.. inputs.OrderBy(input => input.Name, StringComparer.Ordinal)];

    IReadOnlyList<SourceInput>? Unreadable(string message, params object[] arguments) {
      context.Report(Diagnostic.Create(CliDiagnostics.Unreadable, null, string.Format(CultureInfo.InvariantCulture, message, arguments)));
      return null;
    }
  }

  /// <summary>The licence the inputs state in their headers, all of them joined by <c>AND</c>; <see langword="null"/> when one of them states none.</summary>
  private static string? LicenceOf(IReadOnlyList<SourceInput> inputs) {
    var headers = inputs.Select(input => OutputLicence.Header(_utf8.GetString(input.Bytes))).Distinct(StringComparer.Ordinal).ToList();
    return headers.Any(string.IsNullOrWhiteSpace) ? null
      : headers.Count == 1 ? headers[0]
      : string.Join(" AND ", headers.Select(header => header!.Contains(" OR ", StringComparison.Ordinal) ? $"({header})" : header));
  }

}
