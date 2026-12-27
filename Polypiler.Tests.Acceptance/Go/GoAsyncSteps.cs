using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.Go;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Go;

/// <summary>
/// The steps of <c>tests/features/lang/go/be-go-async.feature</c> (#3725): async functions of C# and JavaScript,
/// vetted, built and run by the pinned go, and compared with what awaiting the same call gives in .NET and in node.
/// </summary>
[Binding, Scope(Feature = "Go backend: async functions")]
public sealed class GoAsyncSteps {

  private IrModule? _module;
  private GoTranslation? _translation;
  private IReadOnlyList<PrototypeCall> _calls = [];
  private Func<IReadOnlyList<string>> _expected = () => [];

  private string Text => string.Join("\n", this._translation!.Files!.Select(file => file.Content));

  [Given("^the C# async functions$")]
  public void TheCases() {
    this._module = PrototypeFixture.Import("Staged.cs", GoAsyncCases.Source);
    this._calls = GoAsyncCases.Calls;
    this._expected = () => {
      var compiled = GeneratedCSharp.CompileSource(GoAsyncCases.Source);
      return [.. this._calls.Select(call => AsyncFixtures.Awaited(compiled.Method(call.Method).Invoke(null, call.FreshArguments())))];
    };
  }

  [Given("^the C# fixture \"Pipeline.cs\"$")]
  public void TheFixture() {
    this._module = AsyncFixtures.Imported();
    this._calls = [.. AsyncFixtures.Calls()];
    this._expected = () => [.. this._calls.Select(AsyncFixtures.DotNetOutcome)];
  }

  [Given("^the JavaScript fixture \"pipeline.mjs\"$")]
  public void TheScript() {
    this._module = AsyncFixtures.ImportedScript();
    this._calls = [.. AsyncFixtures.ScriptCalls()];
    // Recorded with node v22.24.0, awaiting each call of the fixture: the Go layer has no node.
    this._expected = () => ["0", "1", "22", "7", "[4,9]", "t1 caught boom finally"];
  }

  [Given("^the C# source \"(.*)\"$")]
  public void TheSource(string source) => this._module = PrototypeFixture.Import("S.cs", source);

  [Given("^a WhenAll with an argument that writes a global behind a call that may fault$")]
  public void AWrite() => this.TheSource("using System; using System.Threading.Tasks; public static class S { static int g; static async Task<int> May(int x) { await Task.CompletedTask; if (x < 0) throw new Exception(\"n\"); return x; } public static async Task<int[]> F(int n) => await Task.WhenAll(May(n), May(g++)); }");

  [When("^(?:they are|it is) translated to Go for \"(.*)\"$")]
  public void Translate(string profile) {
    this._translation = GoFixtures.Translate(this._module!, GoProfile.Parse(profile));
    Assert.That(this._translation.Problems, Is.Empty);
  }

  [When("^it is checked for Go$")]
  public void Check() => this._translation = GoFixtures.Translate(this._module!);

  [Then("^the package contains \"(.*)\"$")]
  public void Contains(string text) => Assert.That(this.Text, Does.Contain(text));

  [Then("^the package does not contain \"(.*)\"$")]
  public void Lacks(string text) => Assert.That(this.Text, Does.Not.Contain(text));

  [Then("^every call gives what awaiting it gives in (?:.NET|node)$")]
  public void GivesTheSame() {
    new RequiresToolchainAttribute("go").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    var outcomes = GoDriver.Outcomes(this._translation!.Files!, this._translation.Names!, this._calls);
    Assert.That(this._calls.Zip(outcomes, (call, outcome) => $"{call}: {outcome.Replace("exception: ", "fault: ")}"), Is.EqualTo(this._calls.Zip(this._expected(), (call, outcome) => $"{call}: {outcome}")), this.Text);
  }

  [Then("^it is refused with \"(.*)\"$")]
  public void Refused(string code) => Assert.That(this._translation!.Problems, Has.Some.Contains(code));

}
