using System;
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
/// The steps of <c>tests/features/lang/go/be-go-digests.feature</c> (#4865): the digests of the host, vetted, built and
/// run by the pinned go, against the vectors of RFC 1321 and FIPS 180-4.
/// </summary>
[Binding, Scope(Feature = "Go backend: digests")]
public sealed class GoDigestSteps {

  private GoTranslation _translation = null!;

  [Given("^the functions that hash$")]
  public void TheFunctions() => Assert.That(GoDigestCases.Vectors, Is.Not.Empty);

  [When("^they are translated to Go for \"(.*)\"$")]
  public void Translate(string profile) {
    this._translation = GoFixtures.Translate(GoDigestCases.Module, GoProfile.Parse(profile));
    Assert.That(this._translation.Problems, Is.Empty);
  }

  [Then("^every hash is the one of the standard, and a range outside the bytes is out of range$")]
  public void IsTheOneOfTheStandard() {
    new RequiresToolchainAttribute("go").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    var rows = GoDigestCases.Vectors;
    var outcomes = GoDriver.Outcomes(this._translation.Files!, this._translation.Names!, [.. rows.Select(row => row.Call)]);
    Assert.That(outcomes.Zip(rows, (outcome, row) => $"{row.Call}: {outcome}"), Is.EqualTo(rows.Select(row => $"{row.Call}: {Written(row.Call, row.Expected)}")));
  }

  /// <summary>A hash in hex as the outcome of the call, a trap as itself.</summary>
  private static string Written(PrototypeCall call, string expected)
    => expected == PrototypeFixture.Trap(IrTrap.IndexOutOfRange) ? expected : PrototypeFixture.Outcome(Convert.FromHexString(expected), call.Arguments);

}
