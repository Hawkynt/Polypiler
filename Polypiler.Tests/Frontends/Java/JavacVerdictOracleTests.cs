using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Tests.Frontends.Jvm;

namespace Polypiler.Tests.Frontends.Java;

/// <summary>
/// The recorded verdicts against javac itself: where a JDK 21 is installed, the parse-only driver
/// <c>tests/fixtures/java/oracle/JavacSyntax.java</c> decides every fixture again at release 17 and 21,
/// and its table is the recorded one, line for line. Without a JDK 21 there is nothing to compare.
/// </summary>
[TestFixture]
[Category("ExternalInterop")]
public sealed class JavacVerdictOracleTests {

  private static (int ExitCode, string Output, string Error) Run(params string[] arguments) {
    var start = new ProcessStartInfo(JvmTestHarness.FindJdkTool("java")) {
      RedirectStandardOutput = true,
      RedirectStandardError = true,
      UseShellExecute = false,
      WorkingDirectory = JavaFixture.Syntax
    };
    foreach (var argument in arguments)
      start.ArgumentList.Add(argument);

    using var process = Process.Start(start)!;
    var error = process.StandardError.ReadToEndAsync();
    var output = process.StandardOutput.ReadToEnd();
    process.WaitForExit();
    return (process.ExitCode, output, error.Result);
  }

  [TestCase(17)]
  [TestCase(21)]
  public void Javac_StillDecidesAsRecorded(int release) {
    try {
      var version = Run("-version");
      if (!version.Error.Contains("version \"21", StringComparison.Ordinal))
        Assert.Ignore("the verdicts were recorded with javac 21; this runner has another JDK or none");
    } catch (System.ComponentModel.Win32Exception) {
      Assert.Ignore("no JDK on this runner");
    }

    var files = JavaFixture.Verdicts.Where(verdict => verdict.Release == release).Select(verdict => verdict.File == "module-info.java" ? Path.Combine("module", verdict.File) : verdict.File).ToArray();
    var (exitCode, output, error) = Run([Path.Combine("..", "oracle", "JavacSyntax.java"), release.ToString(System.Globalization.CultureInfo.InvariantCulture), .. files]);
    Assert.That(exitCode, Is.Zero, error);
    var recorded = File.ReadAllLines(Path.Combine(JavaFixture.Directory, "javac-verdicts.txt"))
      .Where(line => line.StartsWith(release + " ", StringComparison.Ordinal)).Select(line => line[(line.IndexOf(' ') + 1)..]);
    Assert.That(output.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.RemoveEmptyEntries), Is.EqualTo(recorded));
  }

}
