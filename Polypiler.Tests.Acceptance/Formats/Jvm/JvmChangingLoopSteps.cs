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

/// <summary>The steps of <c>tests/features/formats/fmt-jvm-changing-loops.feature</c> (#3078, #3077): the values are those node and .NET 10 print.</summary>
[Binding, Scope(Feature = "Loops that change their collection on the JVM")]
public sealed class JvmChangingLoopSteps {

  private Func<(IrModule? Module, IReadOnlyList<Diagnostic> Diagnostics)> _import = () => (null, []);
  private DirectoryInfo? _work;

  [Given("^the JavaScript$")]
  public void JavaScript(string source) => this._import = () => {
    var imported = JavaScriptFrontend.Import("Loops.mjs", source);
    return (imported.Module, imported.Diagnostics);
  };

  [Given("^the C# loop method \"(.*)\"$")]
  public void CSharp(string method) => this._import = () => {
    var imported = CSharpFrontend.Import("Loops.cs", $"using System.Collections.Generic; public static class Loops {{ public {method} }}");
    return (imported.Module, imported.Diagnostics);
  };

  [When("^it is translated to JVM bytecode$")]
  public void Translated() {
    new RequiresToolchainAttribute("jdk").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));

    var (module, diagnostics) = this._import();
    Assert.That(module, Is.Not.Null, string.Join("; ", diagnostics.Select(diagnostic => diagnostic.Message)));
    var legal = JvmEmitter.Legalize(module! with { Name = "Loops" }, () => PrecomputedImplementations.Module);
    this._work = Directory.CreateTempSubdirectory("polypiler-jvm-loops-");
    foreach (var file in JvmEmitter.Emit(legal, JvmProfile.Default, new JvmEmitOptions { PackageFormat = JvmPackageFormat.Class }))
      File.WriteAllBytes(Path.Combine(this._work.FullName, file.Path), file.BinaryContent!);
  }

  [AfterScenario]
  public void Clean() => this._work?.Delete(true);

  private string Succeeds(string tool, params string[] arguments) {
    var (exitCode, output, error) = VolatileSource.Run(tool, arguments, this._work!.FullName);
    Assert.That(exitCode, Is.Zero, error);
    return output.ReplaceLineEndings("\n").Trim();
  }

  [Then("^no class of it calls an iterator$")]
  public void NoIterator()
    => Assert.That(this.Succeeds("javap", "-p", "-c", "-cp", ".", "Loops"), Does.Contain("ArrayList.get").And.Not.Contain("java/util/Iterator"));

  [Then("^the translation has no table class of its own$")]
  public void NoTableClass() => Assert.That(this._work!.EnumerateFiles("*.class").Select(file => file.Name), Is.EqualTo(new[] { "Loops.class" }));

  [Then(@"^java prints ""(.*)"" for f of ([\d, and]+), as (?:node does|\.NET does|\.NET throws)$")]
  public void Prints(string printed, string arguments) {
    var calls = string.Concat(arguments.Replace("and", ",", StringComparison.Ordinal).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
      .Select(argument => $"    try {{ show(Loops.f({argument})); }} catch (RuntimeException problem) {{ System.out.println(problem); }}\n"));
    File.WriteAllText(Path.Combine(this._work!.FullName, "Harness.java"), $"public class Harness {{\n  static void show(Object value) {{ System.out.println(value instanceof Double ? (Object)((Double)value).longValue() : value); }}\n  public static void main(String[] args) {{\n{calls}  }}\n}}\n");
    this.Succeeds("javac", "-cp", ".", "Harness.java");
    Assert.That(this.Succeeds("java", "-Xverify:all", "-XX:-UsePerfData", "-cp", ".", "Harness").Split('\n'), Is.EqualTo(printed.Split(' ')));
  }

}
