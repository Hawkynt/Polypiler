using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Cli;
using Polypiler.Core.Frontends.Perl;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Perl;

/// <summary>
/// #1904: <c>sprintf</c> and <c>printf</c> with a constant format. Every case of
/// <c>tests/fixtures/perl/sprintf/cases.txt</c> is an argument list of <c>sprintf</c>; perl's text of
/// each, written by <c>record.pl</c> in the same folder, is <c>golden/sprintf.golden</c>. The script
/// that prints every case writes the same lines in the interpreter, in C# and in JavaScript. The cases
/// hold the ties of a float's digits (0.125, 2.5, 1e22, the subnormals), which C's <c>printf</c> rounds
/// half to even on the exact binary value.
/// </summary>
[TestFixture]
public sealed class PerlSprintfTests {

  private static readonly string Fixture = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "perl", "sprintf");

  private static string[] Cases => [.. File.ReadAllLines(Path.Combine(Fixture, "cases.txt")).Where(line => line.Length > 0)];

  private static string Golden => File.ReadAllText(Path.Combine(Fixture, "golden", "sprintf.golden")).ReplaceLineEndings("\n");

  /// <summary>The script that prints every case in brackets, a line each.</summary>
  private static string Script => string.Concat(Cases.Select(line => $"print \"[\", sprintf({line}), \"]\\n\";\n"));

  private static IrModule Import(string source) {
    var result = PerlFrontend.Import("script.pl", source);
    Assert.That(result.Diagnostics, Is.Empty, string.Join("\n", result.Diagnostics));
    Assert.That(IrVerifier.Verify(result.Module!), Is.Empty);
    return result.Module!;
  }

  private static (string Output, string Error) Run(string source) {
    var host = new FixedHost([], new Dictionary<string, string>());
    IrInterpreter.InstantiateHosted(Import(source), host).Call("main");
    return (host.Output, host.Error);
  }

  private static string[] Lines(string text) => text.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n');

  /// <summary>Every case gives perl's text in the interpreter.</summary>
  [Test]
  public void EveryCase_GivesPerlsText()
    => Assert.That(Lines(Run(Script).Output), Is.EqualTo(Lines(Golden)).AsCollection, string.Join("\n", Cases));

  /// <summary>The C# of the script, run, writes perl's text.</summary>
  [Test, NonParallelizable]
  public void TheCSharp_WritesPerlsText() {
    var compiled = GeneratedCSharp.CompileSource(LegalizedCSharp.Emit(Import(Script))[0].Content);
    using var output = new StringWriter(CultureInfo.InvariantCulture) { NewLine = "\n" };
    var previous = Console.Out;
    try {
      Console.SetOut(output);
      compiled.Method("main").Invoke(null, []);
    } finally {
      Console.SetOut(previous);
    }
    Assert.That(Lines(output.ToString()), Is.EqualTo(Lines(Golden)).AsCollection);
  }

  /// <summary>The JavaScript of the script, run by node, writes perl's text.</summary>
  [Test, Category("EndToEnd")]
  public void TheJavaScript_WritesPerlsText() {
    var directory = Directory.CreateTempSubdirectory("polypiler-pl-sprintf-").FullName;
    try {
      var source = Path.Combine(directory, "script.pl");
      File.WriteAllText(source, Script);
      using var printed = new StringWriter();
      using var error = new StringWriter();
      Assert.That(TranslateCommand.Run([source, "--from", "perl", "--to", "javascript", "--module", "cjs", "--output", Path.Combine(directory, "js")], printed, error),
        Is.Zero, error.ToString());
      var driver = Path.Combine(directory, "run.cjs");
      File.WriteAllText(driver, $"require({System.Text.Json.JsonSerializer.Serialize(printed.ToString().Trim())}).main();\n");
      var start = new ProcessStartInfo("node", [driver]) { RedirectStandardOutput = true, RedirectStandardError = true };
      using var process = Process.Start(start)!;
      var output = process.StandardOutput.ReadToEnd();
      var failure = process.StandardError.ReadToEnd();
      process.WaitForExit();
      Assert.That(process.ExitCode, Is.Zero, failure);
      Assert.That(Lines(output), Is.EqualTo(Lines(Golden)).AsCollection);
    } finally {
      Directory.Delete(directory, true);
    }
  }

  /// <summary>perl, run again on the recorder, still writes the sealed recording.</summary>
  [Test, Category("EndToEnd")]
  public void TheRecording_IsWhatPerlWrites() {
    // From its folder: a perl of Git for Windows reads a path with backslashes as one name, and the recorder finds its cases beside itself.
    var start = new ProcessStartInfo("perl", ["record.pl"]) { WorkingDirectory = Fixture, RedirectStandardOutput = true, RedirectStandardError = true };
    using var process = Process.Start(start)!;
    var output = process.StandardOutput.ReadToEnd();
    var error = process.StandardError.ReadToEnd();
    process.WaitForExit();
    Assert.That(process.ExitCode, Is.Zero, error);
    Assert.That(output.ReplaceLineEndings("\n"), Is.EqualTo(Golden));
  }

  /// <summary><c>printf</c> writes <c>sprintf</c>'s text as <c>print</c> writes its items.</summary>
  [TestCase("printf(\"%d-%s\\n\", 1, \"x\");\n", "1-x\n", "", TestName = "A line to standard output")]
  [TestCase("printf('%03d', 7);\nprintf(\"|\\n\");\n", "007|\n", "", TestName = "Two writes, the second a line")]
  [TestCase("printf STDOUT \"%s\\n\", 'a';\n", "a\n", "", TestName = "To STDOUT named")]
  [TestCase("printf STDERR \"%s!\\n\", 'e';\n", "", "e!\n", TestName = "To standard error")]
  [TestCase("printf('%s', '');\n", "", "", TestName = "An empty text")]
  [TestCase("printf(\"\\n\");\n", "\n", "", TestName = "A line end alone")]
  [TestCase("my $x = 2.5;\nprintf(\"%.0f %s\\n\", $x, $x);\n", "2 2.5\n", "", TestName = "A variable read twice")]
  [TestCase("my @a = (1, 2);\nprintf(\"%d\\n\", scalar(@a));\n", "2\n", "", TestName = "A count of an array")]
  [TestCase("sub f { printf(\"%s\\n\", $_[0]); }\nmy $r = f('z');\nprint \"$r\\n\";\n", "z\n1\n", "", TestName = "The last statement of a sub returns 1")]
  public void Printf_WritesSprintfsText(string source, string output, string error)
    => Assert.That(Run(source), Is.EqualTo((output, error)));

  /// <summary>What <c>sprintf</c> and <c>printf</c> do not take is refused at its line.</summary>
  [TestCase("my $f = '%d';\nprint sprintf($f, 1), \"\\n\";\n", "PLY1722", "sprintf with a format that is not a constant", TestName = "A format that is not a constant")]
  [TestCase("print sprintf(), \"\\n\";\n", "PLY1722", "sprintf with a format that is not a constant", TestName = "No format")]
  [TestCase("print sprintf('%vd', '1.2.3'), \"\\n\";\n", "PLY1722", "sprintf '%v'", TestName = "The vector flag")]
  [TestCase("print sprintf('%*vd', ':', '1.2'), \"\\n\";\n", "PLY1722", "sprintf '%v'", TestName = "The vector flag with a joiner")]
  [TestCase("print sprintf('%n'), \"\\n\";\n", "PLY1722", "sprintf '%n'", TestName = "The count of characters")]
  [TestCase("print sprintf('%p', 1), \"\\n\";\n", "PLY1722", "sprintf '%p'", TestName = "An address")]
  [TestCase("print sprintf('%a', 1), \"\\n\";\n", "PLY1722", "sprintf '%a'", TestName = "A hexadecimal float")]
  [TestCase("my @a = (1, 2);\nprint sprintf('%d %d', @a), \"\\n\";\n", "PLY1722", "sprintf with an array or a list as an argument", TestName = "An array as the arguments")]
  [TestCase("sub f { return 1; }\nsub g { return 2; }\nprint sprintf('%2$s %1$s', f(), g()), \"\\n\";\n", "PLY1722", "sprintf with arguments read out of their order",
    TestName = "Calls read out of their order")]
  [TestCase("sub f { return 1; }\nprint sprintf('%*d', f(), f()), \"\\n\";\n", "PLY1722", "sprintf with arguments read out of their order", TestName = "A width read after the value")]
  [TestCase("sub f { return 1; }\nprint sprintf('%d', 1, f()), \"\\n\";\n", "PLY1722", "sprintf with arguments read out of their order", TestName = "A call not read")]
  [TestCase("my $f = '%d';\nprintf($f, 1);\n", "PLY1722", "printf with a format that is not a constant", TestName = "printf of a format that is not a constant")]
  [TestCase("my $r = printf('%d', 1);\nprint \"$r\\n\";\n", "PLY1722", "prtf", TestName = "printf as a value")]
  public void WhatSprintfDoesNotTake_IsRefused(string source, string code, string construct) {
    var diagnostics = PerlFrontend.Import("script.pl", source).Diagnostics;
    Assert.That(diagnostics.Select(diagnostic => diagnostic.Code), Is.EqualTo(new[] { code }));
    Assert.That(diagnostics[0].Message, Does.Contain($"'{construct}'"));
  }

}
