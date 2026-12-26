using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.Go;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Acceptance.Prototype;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Go;

/// <summary>
/// The steps of <c>tests/features/lang/go/be-go-sequences.feature</c> (#3686): iterator methods and
/// generators, vetted, built and run by the pinned go, and compared with the C# compiler's build of the same source and
/// with node.
/// </summary>
[Binding, Scope(Feature = "Go backend: lazy sequences")]
public sealed class GoSequenceSteps {

  private readonly List<IrModule> _modules = [];
  private readonly List<GoTranslation> _translations = [];
  private readonly List<IReadOnlyList<(PrototypeCall Call, string Value)>> _cases = [];

  private string Text => string.Join("\n", this._translations.SelectMany(translation => translation.Files ?? []).Select(file => file.Content));

  [Given("^the C# fixture of iterator methods$")]
  public void TheIterators() {
    this._modules.Add(SequenceFixtures.Imported());
    this._cases.Add([.. SequenceFixtures.Calls().Select(call => (call, PrototypeFixture.InvokedOutcome(SequenceFixtures.Compiled(call.Method), call)))]);
  }

  [Given("^the C# loops over sequences of every kind$")]
  public void TheLoops() {
    foreach (var (name, source, calls) in new[] { ("Lazy.cs", GoSequenceCases.Source, GoSequenceCases.Calls), ("Lists.cs", GoSequenceCases.ListSource, GoSequenceCases.ListCalls) }) {
      this._modules.Add(PrototypeFixture.Import(name, source));
      var compiled = GeneratedCSharp.CompileSource(source);
      this._cases.Add([.. calls.Select(call => (call, PrototypeFixture.InvokedOutcome(compiled.Method(call.Method), call)))]);
    }
  }

  [Given("^the JavaScript fixture of generators$")]
  public void TheGenerators() => this.Script(SequenceFixtures.SourceOf("iterators.js"), [.. SequenceFixtures.ScriptCalls()]);

  [Given("^the JavaScript generator objects that several loops go on with$")]
  public void TheGeneratorObjects() => this.Script(GoSequenceCases.Script, GoSequenceCases.ScriptCalls);

  private void Script(string source, IReadOnlyList<PrototypeCall> calls) {
    this.TheScript(source);
    var directory = Path.Combine(Path.GetTempPath(), "polypiler-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(directory);
    try {
      File.WriteAllText(Path.Combine(directory, "source.mjs"), source);
      this._cases.Add([.. calls.Zip(Toolchain.NodeOutcomes(directory, "source.mjs", calls, true))]);
    } finally {
      Directory.Delete(directory, true);
    }
  }

  [Given("^the C# source \"(.*)\"$")]
  public void TheSource(string source) => this._modules.Add(PrototypeFixture.Import("S.cs", source));

  [Given("^the JavaScript source \"(.*)\"$")]
  public void TheScript(string source) {
    var imported = JavaScriptFrontend.Import("generators.mjs", source);
    Assert.That(imported.Module, Is.Not.Null, string.Join("\n", imported.Diagnostics));
    this._modules.Add(imported.Module!);
  }

  [When("^(?:they are|it is) translated to Go for \"(.*)\"$")]
  public void Translate(string profile) => this._translations.AddRange(this._modules.Select(module => GoFixtures.Translate(module, GoProfile.Parse(profile))));

  [Then("^the package contains \"(.*)\"$")]
  public void Contains(string text) => Assert.That(this.Text, Does.Contain(text));

  [Then("^the translation is refused with \"(.*)\"$")]
  public void IsRefused(string code) => Assert.That(this._translations.Single().Problems, Is.Not.Empty.And.All.Contain(code));

  [Then("^every call gives what the source gives$")]
  public void GivesTheSources() {
    new RequiresToolchainAttribute("go").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    foreach (var (translation, cases) in this._translations.Zip(this._cases)) {
      Assert.That(translation.Problems, Is.Empty);
      var calls = cases.Select(entry => entry.Call).ToList();
      Assert.That(GoDriver.Outcomes(translation.Files!, translation.Names!, calls).Zip(calls, (outcome, call) => $"{call}: {outcome}"), Is.EqualTo(cases.Select(entry => $"{entry.Call}: {entry.Value}")), this.Text);
    }
  }

}
