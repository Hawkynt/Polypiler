using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Polypiler.Core;
using Polypiler.Core.Verification.Manifests;

namespace Polypiler.Cli;

/// <summary>What <c>translate</c> reads (#4569): the files its operands name, and those of the folders among them.</summary>
public sealed partial class TranslateCommand {

  private const string Exclude = "--exclude";
  private const string ImplicitUsingsOption = "--implicit-usings";

  /// <summary>A source file of a translation.</summary>
  /// <param name="Name">
  /// What diagnostics call it: the operand as typed where one operand names the only file, otherwise the
  /// path from the working directory, which is the same however the operands spell it.
  /// </param>
  /// <param name="Path">Its full path.</param>
  /// <param name="Bytes">Its bytes.</param>
  private sealed record SourceInput(string Name, string Path, byte[] Bytes);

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
        files = SourceFolder.Files(context.Resolve(operand), frontend.Extensions, excluded, context.Resolve(options[Output]));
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
