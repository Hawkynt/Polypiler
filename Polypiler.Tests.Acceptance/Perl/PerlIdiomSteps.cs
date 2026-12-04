using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Cli;
using Polypiler.Core.Backends.JavaScript;
using Polypiler.Core.Frontends.Perl;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Acceptance.Prototype;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Perl;

/// <summary>The steps of <c>tests/features/lang/pl/fe-pl-idioms.feature</c>.</summary>
[Binding, Scope(Feature = "Perl idioms over scalars of any kind")]
public sealed class PerlIdiomSteps {

  private string _source = "";
  private string _contracts = "";
  private IrModule? _module;
  private IReadOnlyList<string> _codes = [];
  private Func<string, object[], object?>? _call;
  private string? _directory;

  private IrModule Module => this._module ?? throw new AssertionException("no module was translated");

  /// <summary>The subs of the scenario and their contract; the feature writes a line break of the contract as <c>\n</c>.</summary>
  [Given("^the Perl subs? \"(.*)\" with contract \"(.*)\"$")]
  public void Subs(string source, string contracts) => (this._source, this._contracts) = (source + "\n1;\n", contracts.Replace("\\n", "\n", StringComparison.Ordinal) + "\n");

  /// <summary>Imports the subs, which must succeed, and runs their translation by the target's own compiler or runtime.</summary>
  [When("^they are translated to (csharp|javascript)$")]
  public void Translated(string target) {
    this.Imported();
    Assert.That(this._codes, Is.Empty);
    this._call = target == "csharp" ? this.InCSharp() : this.InNode();
  }

  /// <summary>Imports the subs and keeps the codes of the diagnostics.</summary>
  [When("^it is imported$")]
  public void Imported() {
    var result = PerlFrontend.Import("idioms.pl", this._source, new PerlImportOptions { Contracts = this._contracts });
    this._codes = [.. result.Diagnostics.Select(diagnostic => diagnostic.Code)];
    this._module = result.Module;
  }

  private Func<string, object[], object?> InCSharp() {
    var compiled = GeneratedCSharp.CompileSource(LegalizedCSharp.Emit(this.Module)[0].Content);
    return (function, arguments) => compiled.Method(function).Invoke(null, arguments);
  }

  /// <summary>Calls a function in node, which must agree with the IR interpreter; the interpreter's value is the result.</summary>
  private Func<string, object[], object?> InNode() {
    new RequiresToolchainAttribute("node").Check(Environment.GetEnvironmentVariable("POLYPILER_REQUIRE_TOOLCHAINS"));
    var directory = this._directory = Directory.CreateTempSubdirectory("polypiler-idioms-").FullName;
    // As the CLI legalizes it: the float intrinsics of the scalar helpers, IsInteger among them, by their portable implementations.
    var legalized = JavaScriptEmitter.Legalize(this.Module, () => PrecomputedImplementations.Module, JavaScriptProfile.Default, FloatMode.Accurate);
    File.WriteAllText(Path.Combine(directory, "idioms.mjs"), LegalizedJavaScript.Emit(legalized, JavaScriptProfile.Default, FloatMode.Accurate).Single().Content);
    return (function, arguments) => {
      var call = new PrototypeCall(function, arguments) { Returns = typeof(long) };
      Assert.That(Toolchain.NodeOutcomes(directory, "idioms.mjs", [call]).Single(), Is.EqualTo(PrototypeFixture.InterpretedOutcome(this.Module, call)));
      return IrInterpreter.Call(this.Module, function, arguments);
    };
  }

  /// <summary>Removes the directory node ran the translation in.</summary>
  [AfterScenario]
  public void RemoveDirectory() {
    if (this._directory is not null)
      Directory.Delete(this._directory, true);
  }

  /// <summary>Both functions give the stated numbers.</summary>
  [Then("^g\\(\\) gives (-?\\d+) and h\\(\\) gives (-?\\d+)$")]
  public void TwoResults(long g, long h)
    => Assert.That((this._call!("g", []), this._call!("h", [])), Is.EqualTo(((object)g, (object)h)));

  /// <summary>g of no argument gives the stated number.</summary>
  [Then("^g\\(\\) gives (-?\\d+)$")]
  public void OneResult(long g) => Assert.That(this._call!("g", []), Is.EqualTo(g));

  /// <summary>g of a number, a text and a float gives the stated text.</summary>
  [Then("^g\\((\\d+), \"(.*)\", ([\\d.]+)\\) gives \"(.*)\"$")]
  public void Joined(long number, string text, double real, string expected)
    => Assert.That(this._call!("g", [number, text, real]), Is.EqualTo(expected));

  /// <summary>The import reported the code.</summary>
  [Then("^the frontend reports (PLY\\d{4})$")]
  public void Reports(string code) => Assert.That(this._codes, Has.Member(code));

}
