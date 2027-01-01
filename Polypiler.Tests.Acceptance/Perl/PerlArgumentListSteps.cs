using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.Perl;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Perl;

/// <summary>The steps of <c>tests/features/lang/pl/fe-pl-argument-list.feature</c>.</summary>
[Binding, Scope(Feature = "A Perl sub that reads its @_ as a list")]
public sealed class PerlArgumentListSteps {

  private IrModule? _module;
  private GeneratedCSharp? _compiled;

  /// <summary>The module of the subs, which the Perl frontend imports with the contract and without a diagnostic.</summary>
  [Given("^the Perl subs \"(.*)\" with contract \"(.*)\"$")]
  public void PerlSubs(string subs, string contract) {
    var result = PerlFrontend.Import("t.pl", subs + "\n1;\n", new PerlImportOptions { Contracts = contract + "\n" });
    Assert.That(result.Diagnostics, Is.Empty, string.Join("\n", result.Diagnostics));
    Assert.That(IrVerifier.Verify(result.Module!), Is.Empty);
    this._module = result.Module;
  }

  /// <summary>The C# of the module, compiled by Roslyn.</summary>
  [When("^they are translated to csharp and compiled$")]
  public void Compile() => this._compiled = GeneratedCSharp.CompileSource(LegalizedCSharp.Emit(this._module!)[0].Content);

  /// <summary>The one parameter of the sub, its @_ list, and f's result in the compiled C#.</summary>
  [Then("^the @_ of (\\w+) is a \"(.*)\" and f\\(\\) returns (-?\\d+)$")]
  public void Returns(string sub, string list, int result) {
    var function = this._module!.Functions.Single(candidate => candidate.Name == sub);
    Assert.That(function.Parameters.Select(parameter => parameter.Type.ToString()), Is.EqualTo(new[] { list }));
    Assert.That(this._compiled!.Method("f").Invoke(null, []), Is.EqualTo(result));
  }

}
