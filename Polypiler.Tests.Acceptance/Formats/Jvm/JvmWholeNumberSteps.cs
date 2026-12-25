using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core.Backends.Jvm;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Acceptance.VolatileAccess;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Formats.Jvm;

/// <summary>The steps of <c>tests/features/formats/fmt-jvm-whole-numbers.feature</c> (#3018): the class read by javap and run by java; the values are those node prints.</summary>
[Binding, Scope(Feature = "Whole-number arithmetic on the JVM")]
public sealed class JvmWholeNumberSteps {

  /// <summary>The instructions on doubles, as javap names them.</summary>
  private static readonly Regex _floating = new(@"^\s*\d+: (?:[ilf]2d|d2[ilf]|d(?:load|store|const|add|sub|mul|div|rem|neg|cmp|return|aload|astore)\w*|ldc2_w\s.*// double.*)", RegexOptions.Multiline | RegexOptions.CultureInvariant);

  private string _source = "";
  private DirectoryInfo? _work;

  [Given("^the JavaScript$")]
  public void JavaScript(string source) => this._source = source;

  [When("^it is translated to JVM bytecode$")]
  public void Translated() {
    new RequiresToolchainAttribute("jdk").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));

    var imported = JavaScriptFrontend.Import("Whole.mjs", this._source);
    Assert.That(imported.Module, Is.Not.Null, string.Join("; ", imported.Diagnostics.Select(diagnostic => diagnostic.Message)));
    var module = JvmEmitter.Legalize(imported.Module! with { Name = "Whole" }, () => PrecomputedImplementations.Module);
    this._work = Directory.CreateTempSubdirectory("polypiler-jvm-whole-");
    foreach (var file in JvmEmitter.Emit(module, JvmProfile.Default, new JvmEmitOptions { PackageFormat = JvmPackageFormat.Class }))
      File.WriteAllBytes(Path.Combine(this._work.FullName, file.Path), file.BinaryContent!);
  }

  [AfterScenario]
  public void Clean() => this._work?.Delete(true);

  private string Succeeds(string tool, params string[] arguments) {
    var (exitCode, output, error) = VolatileSource.Run(tool, arguments, this._work!.FullName);
    Assert.That(exitCode, Is.Zero, error);
    return output.ReplaceLineEndings("\n").Trim();
  }

  private int FloatingInstructions(string method) {
    var code = Succeeds("javap", "-p", "-c", "-cp", ".", "Whole").ReplaceLineEndings("\n").Split("\n\n").Single(part => part.Contains($" {method}(int)", StringComparison.Ordinal));
    Assert.That(code, Does.Contain("return"));
    return _floating.Count(code);
  }

  [Then(@"^the method (\w+) has no floating-point instruction$")]
  public void Integers(string method) => Assert.That(this.FloatingInstructions(method), Is.Zero);

  [Then(@"^the method (\w+) has floating-point instructions$")]
  public void Doubles(string method) => Assert.That(this.FloatingInstructions(method), Is.Positive);

  [Then(@"^java prints ""(.*)"" for (\w+) of (-?\d+) to (-?\d+), as node does$")]
  public void Prints(string printed, string method, int first, int last) {
    File.WriteAllText(Path.Combine(this._work!.FullName, "Harness.java"),
      $"public class Harness {{ public static void main(String[] args) {{ for (int i = {first}; i <= {last}; i++) System.out.println(Whole.{method}(i)); }} }}\n");
    this.Succeeds("javac", "-cp", ".", "Harness.java");
    Assert.That(this.Succeeds("java", "-Xverify:all", "-XX:-UsePerfData", "-cp", ".", "Harness").Split('\n'), Is.EqualTo(printed.Split(' ')));
  }

}
