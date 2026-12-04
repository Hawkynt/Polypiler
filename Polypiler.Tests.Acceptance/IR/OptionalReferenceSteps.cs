using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.Perl;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Acceptance.Prototype;
using Polypiler.Tests.Acceptance.Python;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.IR;

/// <summary>The steps of <c>tests/features/ir/ir-optional-references.feature</c> and <c>ir-optional-references-python.feature</c>.</summary>
[Binding, Scope(Feature = "Optional references"), Scope(Feature = "Optional references in Python")]
public sealed class OptionalReferenceSteps {

  private IrModule? _module;
  private IReadOnlyList<string> _problems = [];
  private (object? Some, object? None) _outcomes;
  private IReadOnlyList<string> _target = [];

  /// <summary>The calls of <c>g</c> a target runs: f's none and f's hash.</summary>
  private static PrototypeCall[] Calls => [new("g", [-1]) { Returns = typeof(int) }, new("g", [1]) { Returns = typeof(int) }];

  private IrModule Module => this._module ?? throw new AssertionException("no module was given");

  /// <summary>The function of <see cref="OptionalReferenceModules.SomeOrNone"/> for a kind.</summary>
  [Given("^an IR function that returns some of a (\\w+) or none$")]
  public void SomeOrNone(string kind) => this._module = OptionalReferenceModules.SomeOrNone(kind);

  /// <summary>The function of <see cref="OptionalReferenceModules.Aliased"/>.</summary>
  [Given("^a list held as some in an optional$")]
  public void Aliased() => this._module = OptionalReferenceModules.Aliased();

  /// <summary>A local of an optional type that the IR has no optional for, as the IR writes it.</summary>
  [Given("^the IR type \"(.*)\", an optional of (an optional|void)$")]
  public void Type(string text, string inner) {
    var type = inner == "void" ? IrType.Optional(IrType.Void) : IrType.Optional(IrType.Optional(IrType.List(IrType.I32)));
    Assert.That(type.ToString(), Is.EqualTo(text));
    this._module = OptionalReferenceModules.Holding(type);
  }

  /// <summary>Verifies the module and calls F with a reference to give and without.</summary>
  [When("^the module is verified and interpreted$")]
  public void VerifiedAndInterpreted() {
    this.Verified();
    this._outcomes = (IrInterpreter.Call(this.Module, "F", [true]), IrInterpreter.Call(this.Module, "F", [false]));
  }

  /// <summary>Verifies the module and calls F, which changes the list after it was made optional.</summary>
  [When("^the list is changed after it was made optional$")]
  public void Changed() {
    this.Verified();
    this._outcomes = (IrInterpreter.Call(this.Module, "F", []), null);
  }

  /// <summary>Verifies the module.</summary>
  [When("^the module is verified$")]
  public void Verified() => this._problems = [.. IrVerifier.Verify(this.Module).Select(diagnostic => diagnostic.Message)];

  /// <summary>No problem, and F holds a reference when it was given one and none when not.</summary>
  [Then("^the verifier reports nothing, some gives the reference itself and none gives none$")]
  public void SomeAndNone() {
    Assert.That(this._problems, Is.Empty);
    Assert.That(this._outcomes, Is.EqualTo(((object?)false, (object?)true)));
  }

  /// <summary>The unwrapped optional saw the element added after it was made.</summary>
  [Then("^unwrapping the optional sees the change$")]
  public void SeesTheChange() {
    Assert.That(this._problems, Is.Empty);
    Assert.That(this._outcomes.Some, Is.EqualTo(7));
  }

  /// <summary>
  /// A sub of the scenario's, and <c>g(n)</c>, which reads what <c>f(n)</c> gives: -1 where it is
  /// undef, its key <c>a</c> where it is a hash, so a target's outcome of <c>g</c> shows both.
  /// </summary>
  [Given("^the Perl sub \"(.*)\" with contract \"(.*)\"$")]
  public void PerlSub(string sub, string contract) {
    var source = sub + "\nsub g { my ($n) = @_; my $m = f($n); return -1 unless defined $m; return $m->{a}; }\n";
    var result = PerlFrontend.Import("optional.pl", source, new PerlImportOptions { Contracts = contract + "\ng.n: i32\ng.return: i32\n" });
    Assert.That(result.Diagnostics, Is.Empty, string.Join("\n", result.Diagnostics));
    this._module = result.Module;
  }

  /// <summary>The outcomes of <c>g(-1)</c> and <c>g(1)</c> in the target, its own compiler or runtime running the translation.</summary>
  [When("^it is translated to (csharp|javascript|python)$")]
  public void TranslatedTo(string target) {
    var calls = Calls;
    this._target = target switch {
      "csharp" => [.. calls.Select(call => GeneratedCSharp.CompileSource(LegalizedCSharp.Emit(this.Module)[0].Content).Outcome(call))],
      "javascript" => this.InNode(calls),
      _ => InPython(this.Module, calls)
    };
  }

  private IReadOnlyList<string> InNode(PrototypeCall[] calls) {
    Require("node");
    var directory = Directory.CreateTempSubdirectory("polypiler-optional-").FullName;
    try {
      File.WriteAllText(Path.Combine(directory, "optional.mjs"), LegalizedJavaScript.Emit(this.Module).Single().Content);
      return Toolchain.NodeOutcomes(directory, "optional.mjs", calls);
    } finally {
      Directory.Delete(directory, true);
    }
  }

  private static IReadOnlyList<string> InPython(IrModule module, PrototypeCall[] calls) {
    Require("python");
    var translated = PythonFixtures.Translate(module);
    Assert.That(translated.Problems, Is.Empty);
    return PythonDriver.OutcomesAsync(translated.Source!, [.. calls.Select(call => call with { Method = translated.Names![call.Method] })]).GetAwaiter().GetResult();
  }

  /// <summary>Ends the scenario as the attribute ends a test where the toolchain is missing.</summary>
  private static void Require(string toolchain) => new RequiresToolchainAttribute(toolchain).Check(Environment.GetEnvironmentVariable("POLYPILER_REQUIRE_TOOLCHAINS"));

  /// <summary>The result of <c>f</c> in the IR, spelled as the feature spells an optional.</summary>
  [Then("^f's result type is \"(.*)\"$")]
  public void ResultType(string type) {
    var result = this.Module.Functions.Single(function => function.Name == "f").ReturnType;
    Assert.That(result.IsOptional ? $"optional<{result.Underlying}>" : result.ToString(), Is.EqualTo(type));
  }

  /// <summary><c>g(-1)</c> is -1, so <c>f(-1)</c> was none, and <c>g(1)</c> is 1, the key <c>a</c> of <c>f(1)</c>; both as the interpreter computes them.</summary>
  [Then("^f\\(-1\\) gives the target's none and f\\(1\\)->\\{a\\} gives 1$")]
  public void NoneAndKey() {
    Assert.That((IrInterpreter.Call(this.Module, "g", [-1]), IrInterpreter.Call(this.Module, "g", [1])), Is.EqualTo((-1, 1)));
    Assert.That(this._target, Is.EqualTo(Calls.Select(call => PrototypeFixture.InterpretedOutcome(this.Module, call))));
  }

  /// <summary>One of the problems ends with the message.</summary>
  [Then("^the verifier reports \"(.*)\"$")]
  public void Reports(string message) => Assert.That(this._problems, Has.Some.EndsWith(": " + message));

}
