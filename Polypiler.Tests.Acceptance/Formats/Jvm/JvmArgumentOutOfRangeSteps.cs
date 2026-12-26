using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core;
using Polypiler.Core.Backends.Jvm;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Acceptance.VolatileAccess;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Formats.Jvm;

/// <summary>The steps of <c>tests/features/formats/fmt-jvm-argument-out-of-range.feature</c> (#3086): the values are those .NET 10 and Kotlin give.</summary>
[Binding, Scope(Feature = "Handlers of an index outside a list on the JVM")]
public sealed class JvmArgumentOutOfRangeSteps {

  private (IrModule? Module, IReadOnlyList<Diagnostic> Diagnostics) _imported = (null, []);
  private DirectoryInfo? _work;

  [Given("^the C# handler method \"(.*)\"$")]
  public void CSharp(string method) {
    var imported = CSharpFrontend.Import("Handlers.cs", $"using System; using System.Collections.Generic; public static class Handlers {{ public {method} }}");
    this._imported = (imported.Module, imported.Diagnostics);
  }

  [Given("^the Kotlin handler function \"(.*)\"$")]
  public void Kotlin(string function) {
    var imported = KotlinFrontend.Import("Handlers.kt", function + "\n");
    this._imported = (imported.Module, imported.Diagnostics);
  }

  [When("^the handlers are translated to JVM bytecode$")]
  public void Translated() {
    new RequiresToolchainAttribute("jdk").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));

    var (module, diagnostics) = this._imported;
    Assert.That(module, Is.Not.Null, string.Join("; ", diagnostics.Select(diagnostic => diagnostic.Message)));
    var legal = JvmEmitter.Legalize(module! with { Name = "Handlers" }, () => PrecomputedImplementations.Module);
    this._work = Directory.CreateTempSubdirectory("polypiler-jvm-handlers-");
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

  [Then(@"^java gives ""(.*)"" for f of (\d+) and (\d+)(?:, as (?:\.NET|Kotlin) does)?$")]
  public void Gives(string given, int first, int second) {
    var calls = string.Concat(new[] { first, second }
      .Select(argument => $"    try {{ System.out.println(Handlers.f({argument})); }} catch (RuntimeException problem) {{ System.out.println(problem.getClass().getName()); }}\n"));
    File.WriteAllText(Path.Combine(this._work!.FullName, "Harness.java"), $"public class Harness {{\n  public static void main(String[] args) {{\n{calls}  }}\n}}\n");
    this.Succeeds("javac", "-cp", ".", "Harness.java");
    Assert.That(this.Succeeds("java", "-Xverify:all", "-XX:-UsePerfData", "-cp", ".", "Harness").Split('\n'), Is.EqualTo(given.Split(' ')));
  }

}
