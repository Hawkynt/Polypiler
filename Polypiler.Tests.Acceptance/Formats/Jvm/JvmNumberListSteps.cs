using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core;
using Polypiler.Core.Backends.Jvm;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Acceptance.VolatileAccess;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Formats.Jvm;

/// <summary>The steps of <c>tests/features/formats/fmt-jvm-number-lists.feature</c> (#3054): the classes read by javap and run by java; the values are those node prints.</summary>
[Binding, Scope(Feature = "Lists of numbers on the JVM")]
public sealed class JvmNumberListSteps {

  private Func<(IrModule? Module, IReadOnlyList<Diagnostic> Diagnostics)> _import = () => (null, []);
  private DirectoryInfo? _work;

  [Given("^the JavaScript$")]
  public void JavaScript(string source) => this._import = () => {
    var imported = JavaScriptFrontend.Import("Lists.mjs", source);
    return (imported.Module, imported.Diagnostics);
  };

  [Given("^the C# list method \"(.*)\"$")]
  public void CSharp(string method) => this._import = () => {
    var imported = CSharpFrontend.Import("Lists.cs", $"using System.Collections.Generic; public static class Lists {{ public {method} }}");
    return (imported.Module, imported.Diagnostics);
  };

  [When("^it is translated to JVM bytecode$")]
  public void Translated() {
    new RequiresToolchainAttribute("jdk").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));

    var (module, diagnostics) = this._import();
    Assert.That(module, Is.Not.Null, string.Join("; ", diagnostics.Select(diagnostic => diagnostic.Message)));
    var legal = JvmEmitter.Legalize(module! with { Name = "Lists" }, () => PrecomputedImplementations.Module);
    this._work = Directory.CreateTempSubdirectory("polypiler-jvm-lists-");
    foreach (var file in JvmEmitter.Emit(legal, JvmProfile.Default, new JvmEmitOptions { PackageFormat = JvmPackageFormat.Class }))
      File.WriteAllBytes(Path.Combine(this._work.FullName, file.Path), file.BinaryContent!);
  }

  [AfterScenario]
  public void Clean() => this._work?.Delete(true);

  private IEnumerable<string> Classes => this._work!.EnumerateFiles("*.class").Select(file => file.Name).Order(StringComparer.Ordinal);

  private string Succeeds(string tool, params string[] arguments) {
    var (exitCode, output, error) = VolatileSource.Run(tool, arguments, this._work!.FullName);
    Assert.That(exitCode, Is.Zero, error);
    return output.ReplaceLineEndings("\n").Trim();
  }

  private string[] Called(string method, IEnumerable<string> arguments) {
    var calls = string.Concat(arguments.Select(argument => $"    try {{ System.out.println(Lists.{method}({argument})); }} catch (RuntimeException problem) {{ System.out.println(problem); }}\n"));
    File.WriteAllText(Path.Combine(this._work!.FullName, "Harness.java"), $"public class Harness {{\n  public static void main(String[] args) {{\n{calls}  }}\n}}\n");
    this.Succeeds("javac", "-cp", ".", "Harness.java");
    return this.Succeeds("java", "-Xverify:all", "-XX:-UsePerfData", "-cp", ".", "Harness").Split('\n');
  }

  [Then("^no class of it calls valueOf of a box$")]
  public void NoBox() {
    Assert.That(this.Classes, Does.Contain("Lists$IntList.class").Or.Contain("Lists$DoubleList.class").Or.Contain("Lists$ByteList.class"));
    var code = this.Succeeds("javap", ["-p", "-c", "-cp", ".", .. this.Classes]);
    Assert.That(code, Does.Contain("invokevirtual").And.Not.Match(@"Method java/lang/\w+\.valueOf:"));
  }

  [Then("^the translation has no list class of its own$")]
  public void NoListClass() => Assert.That(this.Classes, Is.EqualTo(new[] { "Lists.class" }));

  [Then(@"^java prints ""(.*)"" for (\w+) of ([\d, and]+?)(?:, as node does)?$")]
  public void Prints(string printed, string method, string arguments)
    => Assert.That(this.Called(method, arguments.Replace("and", ",", StringComparison.Ordinal).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)), Is.EqualTo(printed.Split(' ')));

  [Then(@"^(\w+) of (\d+) throws (\S+) with ""(.*)""$")]
  public void Throws(string method, string argument, string exception, string message)
    => Assert.That(this.Called(method, [argument]), Is.EqualTo(new[] { $"{exception}: {message}" }));

}
