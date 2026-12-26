using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core;
using Polypiler.Core.Backends.Jvm;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Acceptance.Support.Jvm;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Formats.Jvm;

/// <summary>The steps of <c>tests/features/formats/fmt-jvm-operator-calls.feature</c> (#3652): the emitted class listed by javap and run by a Java program.</summary>
[Binding, Scope(Feature = "Functions that are one operator on the JVM")]
public sealed class JvmOperatorCallSteps {

  private IrModule? _module;
  private string _work = "";
  private string[] _listing = [];

  [BeforeScenario]
  public void Prepare() => this._work = Directory.CreateTempSubdirectory("polypiler-jvm-operators-").FullName;

  [AfterScenario]
  public void Remove() => Directory.Delete(this._work, true);

  [Given("^the JavaScript module \"(.+)\"$")]
  public void Import(string source) {
    var imported = JavaScriptFrontend.Import("Words.mjs", source);
    Assert.That(imported.Diagnostics, Is.Empty);
    this._module = JvmEmitter.Legalize(imported.Module! with { Name = "Words" }, () => PrecomputedImplementations.Module);
  }

  [When("^it is translated to JVM bytecode$")]
  public void Translate() {
    new RequiresToolchainAttribute("jdk").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    foreach (var file in JvmEmitter.Emit(this._module!, JvmProfile.Default, new JvmEmitOptions { PackageFormat = JvmPackageFormat.Class }))
      File.WriteAllBytes(Path.Combine(this._work, file.Path), file.BinaryContent!);

    this._listing = JvmTools.Listing(this._work, ["-p", "-c", "Words.class"]).Split('\n');
  }

  /// <summary>Whether the code of a method calls a method of the class.</summary>
  private bool Calls(string caller, string called) {
    var code = this._listing.SkipWhile(line => !Regex.IsMatch(line, $@"^  \S.* {Regex.Escape(caller)}\(.*\);$")).Skip(1).TakeWhile(line => line.Trim().Length > 0).ToList();
    Assert.That(code, Has.Some.Contains("return"), $"the code of {caller}");
    return code.Any(line => line.Contains("invokestatic", StringComparison.Ordinal) && Regex.IsMatch(line, $@"Method (Words\.)?{Regex.Escape(called)}:"));
  }

  [Then("^\"([^\"]+)\" calls \"([^\"]+)\"$")]
  public void DoesCall(string caller, string called) => Assert.That(this.Calls(caller, called), Is.True);

  [Then("^\"([^\"]+)\" does not call \"([^\"]+)\"$")]
  public void DoesNotCall(string caller, string called) => Assert.That(this.Calls(caller, called), Is.False);

  [Then("^java prints (-?[0-9]+) for \"([^\"]+)\" of (-?[0-9]+)$")]
  public void Prints(string expected, string function, int argument) {
    File.WriteAllText(Path.Combine(this._work, "Harness.java"),
      $"public class Harness {{ public static void main(String[] args) {{ System.out.println(Words.{function}({argument})); }} }}\n");
    Assert.That(JvmTools.Harness(this._work), Is.EqualTo(expected));
  }

}
