using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core.Backends.Jvm;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Acceptance.VolatileAccess;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Formats.Jvm;

/// <summary>The steps of <c>tests/features/formats/fmt-jvm-references.feature</c> (#3104).</summary>
[Binding, Scope(Feature = "Parameters passed by reference on the JVM")]
public sealed class JvmReferenceSteps {

  private static readonly Type _compiled = typeof(Polypiler.Fixtures.Prototype.References.StorageReferences);

  /// <summary>Every call of the fixture: each place, two references to one, out and in, an index inside and outside the array.</summary>
  private static readonly (string Method, int Argument)[] _calls = [
    ("Local", 1), ("Element", 0), ("Element", 2), ("Field", 4), ("Static", 3), ("Aliased", 1), ("Out", 9), ("Out", 8), ("In", 5), ("Outside", 1), ("Outside", 2)
  ];

  private IrModule? _module;
  private DirectoryInfo? _work;
  private string[] _printed = [];

  [Given("^the fixture of the storage references for the JVM$")]
  public void Fixture() => this._module = PrototypeFixture.Imported("references/StorageReferences");

  [Given("^the C# with references \"(.*)\"$")]
  public void CSharp(string members) {
    var imported = CSharpFrontend.Import("Refs.cs", $"public static class Refs {{ {members} }}");
    Assert.That(imported.Module, Is.Not.Null, string.Join("; ", imported.Diagnostics.Select(diagnostic => diagnostic.Message)));
    this._module = imported.Module;
  }

  [When("^java runs its translation$")]
  public void RunsTheFixture() => this.Run(_calls);

  [When(@"^java runs f of (\d+)$")]
  public void Runs(int argument) => this.Run([("f", argument)]);

  private void Run((string Method, int Argument)[] calls) {
    new RequiresToolchainAttribute("jdk").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));

    var legal = JvmEmitter.Legalize(this._module! with { Name = "Refs" }, () => PrecomputedImplementations.Module);
    this._work = Directory.CreateTempSubdirectory("polypiler-jvm-references-");
    foreach (var file in JvmEmitter.Emit(legal, JvmProfile.Default, new JvmEmitOptions { PackageFormat = JvmPackageFormat.Class }))
      File.WriteAllBytes(Path.Combine(this._work.FullName, file.Path), file.BinaryContent!);

    var body = string.Concat(calls.Select(call => $"    try {{ System.out.println(Refs.{call.Method}({call.Argument})); }} catch (RuntimeException problem) {{ System.out.println(problem.getClass().getName()); }}\n"));
    File.WriteAllText(Path.Combine(this._work.FullName, "Harness.java"), $"public class Harness {{\n  public static void main(String[] args) {{\n{body}  }}\n}}\n");
    this.Succeeds("javac", "-cp", ".", "Harness.java");
    this._printed = this.Succeeds("java", "-Xverify:all", "-XX:-UsePerfData", "-cp", ".", "Harness").Split('\n');
  }

  private string Succeeds(string tool, params string[] arguments) {
    var (exitCode, output, error) = VolatileSource.Run(tool, arguments, this._work!.FullName);
    Assert.That(exitCode, Is.Zero, error);
    return output.ReplaceLineEndings("\n").Trim();
  }

  [Then("^every method of it has the outcome of the compiled fixture$")]
  public void AsCompiled() => Assert.That(this._printed, Is.EqualTo(_calls.Select(call => Compiled(call.Method, call.Argument))));

  private static string Compiled(string method, int argument) {
    try {
      return Convert.ToString(_compiled.GetMethod(method)!.Invoke(null, [argument]), CultureInfo.InvariantCulture)!;
    } catch (TargetInvocationException thrown) when (thrown.InnerException is IndexOutOfRangeException) {
      return "java.lang.ArrayIndexOutOfBoundsException";
    }
  }

  [Then("^it prints \"(.*)\", as in .NET$")]
  public void Prints(string printed) => Assert.That(this._printed, Is.EqualTo(new[] { printed }));

  [Then("^javap shows the method \"(.*)\"$")]
  public void Declares(string method) => Assert.That(this.Succeeds("javap", "-p", "-cp", ".", "Refs"), Does.Contain(method));

  [Then("^the translation makes no closure$")]
  public void NoClosure() => Assert.That(this._work!.EnumerateFiles("Refs*.class").Select(file => file.Name), Is.EqualTo(new[] { "Refs.class" }));

  [AfterScenario]
  public void Clean() => this._work?.Delete(true);

}
