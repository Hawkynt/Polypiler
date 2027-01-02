using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.Rust;
using Polypiler.Core.IR;
using Polypiler.Core.Verification.Runners;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;

namespace Polypiler.Tests.Acceptance.Rust;

/// <summary>
/// Types of the source named as types of Rust's library (#4974), built by <c>rustc</c>: each function gives what the
/// interpreter gives, whichever of the two names the crate writes.
/// </summary>
[TestFixture, Category("Acceptance"), Category("EndToEnd")]
[Layer("rust")]
public sealed class RustLibraryNameTests {

  private static IEnumerable<TestCaseData> Runs() {
    foreach (var name in RustLibraryNameCases.Names)
      yield return new TestCaseData(RustLibraryNameCases.Named(name), RustProfile.Default).SetArgDisplayNames("a class " + name);
    foreach (var name in new[] { "Box", "Cell", "Error", "PlyError" })
      yield return new TestCaseData(RustLibraryNameCases.Named(name), RustProfile.Default.WithTrapPolicy(RustTrapPolicy.Result)).SetArgDisplayNames("a class " + name, nameof(RustTrapPolicy.Result));
    foreach (var policy in Enum.GetValues<RustTrapPolicy>())
      yield return new TestCaseData(RustLibraryNameCases.OfEachKind(policy == RustTrapPolicy.Panic), RustProfile.Default.WithTrapPolicy(policy)).SetArgDisplayNames("each kind of type", policy.ToString());
  }

  [TestCaseSource(nameof(Runs))]
  [RequiresToolchain(RustRunner.Toolchain)]
  public async Task Values_AreWhatTheInterpreterGives(IrModule module, RustProfile profile) {
    var calls = RustLibraryNameCases.Calls(module);
    Assert.That(calls, Has.Count.GreaterThanOrEqualTo(15));
    var outcomes = await RustRun.OutcomesAsync(module, calls, OverflowChecks.Panic, profile);
    Assert.That(calls.Zip(outcomes, (call, outcome) => $"{call}: {outcome}"), Is.EqualTo(calls.Select(call => $"{call}: {PrototypeFixture.InterpretedOutcome(module, call)}")));
  }

}
