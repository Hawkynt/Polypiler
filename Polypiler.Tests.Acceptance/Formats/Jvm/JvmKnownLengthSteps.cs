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
using Polypiler.Tests.Acceptance.Support.Jvm;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Formats.Jvm;

/// <summary>The steps of <c>tests/features/formats/fmt-jvm-known-lengths.feature</c> (#3666): the emitted class listed by javap and run by a Java program.</summary>
[Binding, Scope(Feature = "Known lengths on the JVM")]
public sealed class JvmKnownLengthSteps {

  private const string Copy = """
    export function copy(x) {
      /** @type {int32[]} */
      const r = new Array(16);
      for (let i = 0; i < 16; i++) r[i] = i + (x | 0);
      let sum = 0;
      for (let i = 0; i < r.length; i++) sum = (sum + r[i]) | 0;
      if (sum < 0) r.pop();
      return sum;
    }
    """;

  private const string Grow = """
    export function grow(n) {
      const r = [1, 1, 1, 1];
      for (let i = 0; i <= (n | 0); i++) r[i] = i + 1;
      let sum = 0;
      for (let i = 0; i < r.length; i++) sum = (sum + r[i]) | 0;
      return (sum + r.length - 2) | 0;
    }
    """;

  private const string Ignore = """
    export function ignore(n) {
      const r = new Uint8Array(4);
      for (let i = 0; i <= (n | 0); i++) r[i] = i + 1;
      return (r[0] + r[1] + r[2] + r[3]) | 0;
    }
    """;

  private IrModule? _module;
  private string _work = "";
  private string[] _listing = [];

  [BeforeScenario]
  public void Prepare() => this._work = Directory.CreateTempSubdirectory("polypiler-jvm-lengths-").FullName;

  [AfterScenario]
  public void Remove() => Directory.Delete(this._work, true);

  [Given("^the JavaScript module of a block copied into a new Array of 16$")]
  public void ABlockCopied() => this.Import(Copy);

  [Given("^the JavaScript module of a list of 4 stored to up to index 5$")]
  public void AListStoredTo() => this.Import(Grow);

  [Given("^the JavaScript module of a Uint8Array of 4 stored to up to index 5$")]
  public void ATypedArrayStoredTo() => this.Import(Ignore);

  private void Import(string source) {
    var imported = JavaScriptFrontend.Import("Lengths.mjs", source);
    Assert.That(imported.Module, Is.Not.Null, string.Join('\n', imported.Diagnostics));
    this._module = JvmEmitter.Legalize(imported.Module! with { Name = "Lengths" }, () => PrecomputedImplementations.Module);
  }

  [When("^it is translated to JVM bytecode$")]
  public void Translate() {
    new RequiresToolchainAttribute("jdk").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    foreach (var file in JvmEmitter.Emit(this._module!, JvmProfile.Default, new JvmEmitOptions { PackageFormat = JvmPackageFormat.Class }))
      File.WriteAllBytes(Path.Combine(this._work, file.Path), file.BinaryContent!);

    this._listing = JvmTools.Listing(this._work, ["-p", "-c", "Lengths.class"]).Split('\n');
  }

  /// <summary>Whether the code of a method calls a method of a list.</summary>
  private bool Calls(string caller, string called) {
    var code = this._listing.SkipWhile(line => !Regex.IsMatch(line, $@"^  \S.* {Regex.Escape(caller)}\(.*\);$")).Skip(1).TakeWhile(line => line.Trim().Length > 0).ToList();
    Assert.That(code, Has.Some.Contains("return"), $"the code of {caller}");
    return code.Any(line => line.Contains("invokevirtual", StringComparison.Ordinal) && Regex.IsMatch(line, $@"Method \S*List\.{Regex.Escape(called)}:"));
  }

  [Then("^\"([^\"]+)\" calls \"([^\"]+)\"$")]
  public void DoesCall(string caller, string called) => Assert.That(this.Calls(caller, called), Is.True);

  [Then("^\"([^\"]+)\" never calls \"([^\"]+)\"$")]
  public void DoesNotCall(string caller, string called) => Assert.That(this.Calls(caller, called), Is.False);

  [Then("^java prints (-?[0-9]+) for \"([^\"]+)\" of (-?[0-9]+)$")]
  public void Prints(string expected, string function, int argument) {
    File.WriteAllText(Path.Combine(this._work, "Harness.java"),
      $"public class Harness {{ public static void main(String[] args) {{ System.out.println((int)Lengths.{function}({argument})); }} }}\n");
    Assert.That(JvmTools.Harness(this._work), Is.EqualTo(expected));
  }

}
