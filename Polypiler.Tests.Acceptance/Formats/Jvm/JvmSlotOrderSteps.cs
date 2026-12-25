using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core.Backends.Jvm;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Acceptance.VolatileAccess;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Formats.Jvm;

/// <summary>The steps of <c>tests/features/formats/fmt-jvm-slot-order.feature</c> (#3076): the values are those .NET 10 prints.</summary>
[Binding, Scope(Feature = "The slots of a .NET dictionary on the JVM")]
public sealed class JvmSlotOrderSteps {

  private string _method = "";
  private DirectoryInfo? _work;

  [Given("^the C# slot method \"(.*)\"$")]
  public void Method(string method) => this._method = method;

  [When("^its dictionary is translated to JVM bytecode$")]
  public void Translated() {
    new RequiresToolchainAttribute("jdk").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));

    var imported = CSharpFrontend.Import("Slots.cs", $"using System.Collections.Generic; public static class Slots {{ public {this._method} }}");
    Assert.That(imported.Module, Is.Not.Null, string.Join("; ", imported.Diagnostics.Select(diagnostic => diagnostic.Message)));
    var legal = JvmEmitter.Legalize(imported.Module! with { Name = "Slots" }, () => PrecomputedImplementations.Module);
    this._work = Directory.CreateTempSubdirectory("polypiler-jvm-slots-");
    foreach (var file in JvmEmitter.Emit(legal, JvmProfile.Default, new JvmEmitOptions { PackageFormat = JvmPackageFormat.Class }))
      File.WriteAllBytes(Path.Combine(this._work.FullName, file.Path), file.BinaryContent!);
  }

  [AfterScenario]
  public void Clean() => this._work?.Delete(true);

  [Then("^the translation is the class of the module alone$")]
  public void OneClass() => Assert.That(this._work!.EnumerateFiles("*.class").Select(file => file.Name), Is.EqualTo(new[] { "Slots.class" }));

  [Then(@"^java walks ""(.*)"" for f of ([\d, and]+), as \.NET walks$")]
  public void Walks(string walked, string arguments) {
    var calls = string.Concat(arguments.Replace("and", ",", StringComparison.Ordinal).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
      .Select(argument => $"    System.out.println(Slots.f({argument}));\n"));
    File.WriteAllText(Path.Combine(this._work!.FullName, "Harness.java"), $"public class Harness {{\n  public static void main(String[] args) {{\n{calls}  }}\n}}\n");
    this.Succeeds("javac", "-cp", ".", "Harness.java");
    Assert.That(this.Succeeds("java", "-Xverify:all", "-XX:-UsePerfData", "-cp", ".", "Harness").Split('\n'), Is.EqualTo(walked.Split(' ')));
  }

  private string Succeeds(string tool, params string[] arguments) {
    var (exitCode, output, error) = VolatileSource.Run(tool, arguments, this._work!.FullName);
    Assert.That(exitCode, Is.Zero, error);
    return output.ReplaceLineEndings("\n").Trim();
  }

}
