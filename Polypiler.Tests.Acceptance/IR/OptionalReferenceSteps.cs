using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.IR;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.IR;

/// <summary>The steps of <c>tests/features/ir/ir-optional-references.feature</c>.</summary>
[Binding, Scope(Feature = "Optional references")]
public sealed class OptionalReferenceSteps {

  private IrModule? _module;
  private IReadOnlyList<string> _problems = [];
  private (object? Some, object? None) _outcomes;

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

  /// <summary>One of the problems ends with the message.</summary>
  [Then("^the verifier reports \"(.*)\"$")]
  public void Reports(string message) => Assert.That(this._problems, Has.Some.EndsWith(": " + message));

}
