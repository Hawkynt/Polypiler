using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;

namespace Polypiler.Tests.Frontends.C;

/// <summary>
/// The recorded verdicts against clang itself: where a clang 23 is installed, it decides every fixture
/// and every snippet again with <c>-std=c17 -fsyntax-only</c>, and its first error by place - the first reported of
/// those at one place - is the recorded one, line for line. Without clang 23 there is nothing to compare.
/// </summary>
[TestFixture]
[Category("ExternalInterop")]
public sealed partial class ClangVerdictOracleTests {

  [GeneratedRegex(@"^(?<file>.*?):(?<line>\d+):(?<column>\d+): (?:fatal )?error: (?<message>.*)$")]
  private static partial Regex ErrorLine();

  private static (int ExitCode, string Output, string Error) Run(params string[] arguments) {
    var start = new ProcessStartInfo("clang") {
      RedirectStandardOutput = true,
      RedirectStandardError = true,
      UseShellExecute = false,
      WorkingDirectory = CFixture.Syntax
    };
    foreach (var argument in arguments)
      start.ArgumentList.Add(argument);

    using var process = Process.Start(start)!;
    var error = process.StandardError.ReadToEndAsync();
    var output = process.StandardOutput.ReadToEnd();
    process.WaitForExit();
    return (process.ExitCode, output, error.Result);
  }

  private static string Decide(string file) {
    var errors = new List<(int Line, int Column, string Message)>();
    foreach (var line in Run("-std=c17", "-fsyntax-only", "-fno-color-diagnostics", "-fno-caret-diagnostics", "-ferror-limit=0", file).Error.ReplaceLineEndings("\n").Split('\n')) {
      var match = ErrorLine().Match(line);
      if (match.Success)
        errors.Add((int.Parse(match.Groups["line"].Value, CultureInfo.InvariantCulture), int.Parse(match.Groups["column"].Value, CultureInfo.InvariantCulture), match.Groups["message"].Value));
    }

    if (errors.Count == 0)
      return "accepted";

    var first = errors.OrderBy(error => error.Line).ThenBy(error => error.Column).First();
    return $"refused {first.Line}:{first.Column} {first.Message}";
  }

  private static void RequireClang23() {
    try {
      if (!Run("--version").Output.Contains("clang version 23.", StringComparison.Ordinal))
        Assert.Ignore("the verdicts were recorded with clang 23; this runner has another clang");
    } catch (System.ComponentModel.Win32Exception) {
      Assert.Ignore("no clang on this runner");
    }
  }

  [Test]
  public void Clang_StillDecidesTheSnippetsAsRecorded() {
    RequireClang23();
    var directory = Path.Combine(Path.GetTempPath(), "polypiler-c-snippets-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(directory);
    try {
      var verdicts = new List<string>();
      foreach (var (source, _, _) in CFixture.Snippets) {
        var file = Path.Combine(directory, "s.c");
        File.WriteAllText(file, source);
        verdicts.Add(Decide(file));
      }

      Assert.That(verdicts, Is.EqualTo(CFixture.Snippets.Select(snippet => snippet.Verdict)));
    } finally {
      Directory.Delete(directory, true);
    }
  }

  [Test]
  public void Clang_StillDecidesAsRecorded() {
    RequireClang23();
    var recorded = File.ReadAllLines(Path.Combine(CFixture.Directory, "clang-verdicts.txt")).Where(line => line.Length > 0 && line[0] != '#');
    Assert.That(CFixture.Verdicts.Select(verdict => $"{verdict.File} {Decide(verdict.File)}"), Is.EqualTo(recorded));
  }

}
