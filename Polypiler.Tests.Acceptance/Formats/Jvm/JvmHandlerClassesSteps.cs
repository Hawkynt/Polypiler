using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core;
using Polypiler.Core.Backends.Jvm;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Acceptance.VolatileAccess;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Formats.Jvm;

/// <summary>The steps of <c>tests/features/formats/fmt-jvm-handler-classes.feature</c> (#3094): the values are those .NET 10 gives.</summary>
[Binding, Scope(Feature = "Handlers of arithmetic, state and format failures on the JVM")]
public sealed class JvmHandlerClassesSteps {

  private (IrModule? Module, IReadOnlyList<Diagnostic> Diagnostics) _imported = (null, []);
  private DirectoryInfo? _work;

  [Given("^the C# method with a handler \"(.*)\"$")]
  public void CSharp(string method) {
    var imported = CSharpFrontend.Import("HandlerClasses.cs", $"using System; using System.Collections.Generic; public static class HandlerClasses {{ public {method} }}");
    this._imported = (imported.Module, imported.Diagnostics);
  }

  [When("^the method and its handler are translated to JVM bytecode$")]
  public void Translated() {
    new RequiresToolchainAttribute("jdk").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));

    var (module, diagnostics) = this._imported;
    Assert.That(module, Is.Not.Null, string.Join("; ", diagnostics.Select(diagnostic => diagnostic.Message)));
    var legal = JvmEmitter.Legalize(module! with { Name = "HandlerClasses" }, () => PrecomputedImplementations.Module);
    this._work = Directory.CreateTempSubdirectory("polypiler-jvm-handler-classes-");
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

  [Then(@"^java returns ""(.*)"" for f of (\d+), (\d+) and (\d+), as \.NET does$")]
  public void Returns(string given, int first, int second, int third) {
    var calls = string.Concat(new[] { first, second, third }
      .Select(argument => $"    try {{ System.out.println(HandlerClasses.f({argument})); }} catch (RuntimeException problem) {{ System.out.println(problem.getClass().getName()); }}\n"));
    File.WriteAllText(Path.Combine(this._work!.FullName, "Harness.java"), $"public class Harness {{\n  public static void main(String[] args) {{\n{calls}  }}\n}}\n");
    this.Succeeds("javac", "-cp", ".", "Harness.java");
    Assert.That(this.Succeeds("java", "-Xverify:all", "-XX:-UsePerfData", "-cp", ".", "Harness").Split('\n'), Is.EqualTo(given.Split(' ')));
  }

}
