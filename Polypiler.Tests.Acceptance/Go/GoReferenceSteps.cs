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
/// The steps of <c>tests/features/lang/go/be-go-references.feature</c> (#3186): variables, elements and fields passed
/// by reference, vetted, built and run by the pinned go, and compared with the C# compiler's build and with the
/// interpreter.
/// </summary>
[Binding, Scope(Feature = "Go backend: parameters passed by reference")]
public sealed class GoReferenceSteps {

  private IrModule? _module;
  private GoTranslation? _translation;
  private IReadOnlyList<string> _problems = [];
  private List<(PrototypeCall Call, string Value)> _cases = [];

  private string Text => string.Join("\n", this._translation!.Files!.Select(file => file.Content));

  [Given("^the C# functions that pass variables, elements and fields by reference$")]
  public void TheFunctions() {
    this._module = PrototypeFixture.Import("References.cs", GoReferenceCases.Source);
    var compiled = GeneratedCSharp.CompileSource(GoReferenceCases.Source);
    this._cases = [.. GoReferenceCases.Calls.Select(call => (call, PrototypeFixture.InvokedOutcome(compiled.Method(call.Method), call)))];
    Assert.That(GoReferenceCases.Calls.Select(call => $"{call}: {PrototypeFixture.InterpretedOutcome(this._module, call)}"), Is.EqualTo(this._cases.Select(entry => $"{entry.Call}: {entry.Value}")), "the interpreter");
  }

  [Given("^the module of references no C# source gives$")]
  public void TheModule() {
    this._module = GoReferenceCases.Module;
    this._cases = [.. GoReferenceCases.ModuleCalls.Select(call => (call, PrototypeFixture.InterpretedOutcome(this._module, call))), .. GoReferenceCases.HoledCalls];
  }

  [Given("^a module that passes an element of a list by reference$")]
  public void TheList() {
    var list = new IrLocal("l", IrType.List(IrType.I32));
    var reference = new IrLocal("x", IrType.I32) { Mode = IrLocalMode.Ref };
    var element = new IrRef(new IrCollection(IrCollectionOp.ListGet, IrType.I32, [new IrLocalRef(list), new IrConst(IrType.I32, 0)]));
    this._module = new("M", [
      new("Set", false, IrType.Void, [reference], [], new([new IrRefStore(reference, new IrConst(IrType.I32, 1))])),
      new("F", true, IrType.Void, [list], [], new([new IrExprStmt(new IrCall("Set", IrType.Void, [element]))]))
    ]);
  }

  [Given("^the C# source \"(.*)\"$")]
  public void TheSource(string source) => this._module = PrototypeFixture.Import("S.cs", source);

  [When("^(?:they are|it is) translated to Go for \"(.*)\"$")]
  public void Translate(string profile) {
    this._translation = GoFixtures.Translate(this._module!, GoProfile.Parse(profile));
    Assert.That(this._translation.Problems, Is.Empty);
  }

  [When("^it is checked for Go$")]
  public void Check() => this._problems = GoFixtures.Translate(this._module!).Problems;

  [Then("^the package contains \"(.*)\"$")]
  public void Contains(string text) => Assert.That(this.Text, Does.Contain(text));

  [Then("^every call gives what (?:.NET|the interpreter) gives$")]
  public void Gives() {
    new RequiresToolchainAttribute("go").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    var calls = this._cases.Select(entry => entry.Call).ToList();
    Assert.That(GoDriver.Outcomes(this._translation!.Files!, this._translation.Names!, calls).Zip(calls, (outcome, call) => $"{call}: {outcome}"),
      Is.EqualTo(this._cases.Select(entry => $"{entry.Call}: {entry.Value}")), this.Text);
  }

  [Then("^it is refused with \"(.*)\"$")]
  public void Refused(string text) => Assert.That(this._problems, Has.Some.Contains(text));

}
