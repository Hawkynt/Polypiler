using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.PowerBasic;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.PowerBasic;

/// <summary>
/// Whole PowerBASIC programs (#2348), imported and run on the IR interpreter: the golden programs of
/// PB-Compiler with the output its runtime prints, and the programs of this repository that go through
/// the language construct by construct.
/// </summary>
[TestFixture]
public sealed class PowerBasicProgramTests {

  private static string Folder(string name) => Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "powerbasic", name);

  private static IEnumerable<TestCaseData> Programs()
    => new[] { "programs", "frontend", "files", "errors", "arrays", "input", "runtime", "strings", "gaps", "lowlevel" }.SelectMany(folder => Directory.GetFiles(Folder(folder), "*.BAS").Order(StringComparer.Ordinal)
      .Select(file => new TestCaseData(folder, Path.GetFileName(file)).SetName($"{folder}/{Path.GetFileName(file)}")));

  [TestCaseSource(nameof(Programs))]
  public void Program_PrintsWhatTheOraclePrints(string folder, string file) {
    var directory = Folder(folder);
    var source = File.ReadAllText(Path.Combine(directory, file));
    var expected = File.ReadAllText(Path.Combine(directory, Path.ChangeExtension(file, ".expected")));
    var input = Path.Combine(directory, Path.ChangeExtension(file, ".IN"));
    var output = PowerBasicRun.Output(file, source, name => File.Exists(Path.Combine(directory, name)) ? File.ReadAllText(Path.Combine(directory, name)) : null,
      File.Exists(input) ? File.ReadAllText(input) : "");
    Assert.That(PowerBasicRun.Normalized(output), Is.EqualTo(PowerBasicRun.Normalized(expected)));
  }

}

/// <summary>Imports PowerBASIC source and runs its <c>Main</c> on the IR interpreter.</summary>
internal static class PowerBasicRun {

  /// <summary>The module of a program that must import without a diagnostic.</summary>
  public static IrModule Module(string file, string source, Func<string, string?>? include = null) {
    var result = PowerBasicFrontend.Import(file, source, new() { Include = include ?? (_ => null) });
    Assert.That(result.Diagnostics, Is.Empty, () => string.Join(Environment.NewLine, result.Diagnostics));
    return result.Module!;
  }

  /// <summary>What a program prints, with a text as its standard input.</summary>
  public static string Output(string file, string source, Func<string, string?>? include = null, string input = "", string program = "/fixed/program") {
    var module = Module(file, source, include);
    var host = new FixedHost([], new Dictionary<string, string>()) { StandardInput = input, Program = program };
    try {
      IrInterpreter.InstantiateHosted(module, host).Call("Main", []);
    } catch (IrExitException) {
      // END in a procedure ends the program.
    }

    return host.Output;
  }

  /// <summary>What a program of lines prints.</summary>
  public static string Run(params string[] lines) => Output("T.BAS", string.Join("\n", lines) + "\n");

  /// <summary>The diagnostics of a program that does not import.</summary>
  public static IReadOnlyList<Polypiler.Core.Diagnostic> Refused(string source, Func<string, string?>? include = null) {
    var result = PowerBasicFrontend.Import("T.BAS", source, new() { Include = include ?? (_ => null) });
    Assert.That(result.Module, Is.Null);
    Assert.That(result.Diagnostics, Is.Not.Empty);
    return result.Diagnostics;
  }

  /// <summary>
  /// Text with LF line ends and no blanks at the ends of its lines. PowerBASIC prints a space after every
  /// number, so a line that ends with a number ends with a blank; PB-Compiler's test script captures the
  /// DOS output with its CR LF line ends and strips the blanks at the end of each line before it writes
  /// the <c>.expected</c> files. Both sides are compared in that same form.
  /// </summary>
  public static string Normalized(string text)
    => string.Join("\n", text.Replace("\r", "").Split('\n').Select(line => line.TrimEnd())).TrimEnd('\n');

}
