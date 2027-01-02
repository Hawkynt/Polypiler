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
/// Calls that borrow an array, a list, a map or a view of one exclusively and read it in an operand after that (#3599, #4272),
/// built by <c>rustc</c>: each gives what the interpreter gives, the trap of the operand that traps first too.
/// </summary>
[TestFixture, Category("Acceptance"), Category("EndToEnd")]
[Layer("rust")]
public sealed class RustBorrowOrderTests {

  private static IEnumerable<TestCaseData> Runs() {
    foreach (var policy in Enum.GetValues<RustTrapPolicy>()) {
      var profile = RustProfile.Default.WithTrapPolicy(policy);
      yield return new TestCaseData(RustBorrowOrderCases.OfVariables(), profile).SetArgDisplayNames("variables", policy.ToString());
      yield return new TestCaseData(RustBorrowOrderCases.OfAField(), profile).SetArgDisplayNames("a field", policy.ToString());
      yield return new TestCaseData(RustBorrowOrderCases.OfACell(), profile).SetArgDisplayNames("a cell", policy.ToString());
    }

    yield return new TestCaseData(RustBorrowOrderCases.OfACell(), RustProfile.Rust2021).SetArgDisplayNames("a cell", RustProfile.Rust2021.Name);
  }

  [TestCaseSource(nameof(Runs))]
  [RequiresToolchain(RustRunner.Toolchain)]
  public async Task Values_AreWhatTheInterpreterGives(IrModule module, RustProfile profile) {
    var calls = RustBorrowOrderCases.Calls(module);
    Assert.That(calls, Has.Count.GreaterThan(30));
    var outcomes = await RustRun.OutcomesAsync(module, calls, OverflowChecks.Panic, profile);
    Assert.That(calls.Zip(outcomes, (call, outcome) => $"{call}: {outcome}"), Is.EqualTo(calls.Select(call => $"{call}: {PrototypeFixture.InterpretedOutcome(module, call)}")));
  }

  [Test]
  [RequiresToolchain(RustRunner.Toolchain)]
  public async Task TwoViewsOfOneArrayOnlyRead_GiveWhatTheInterpreterGives() {
    var module = RustBorrowOrderCases.Overlapping("return x[0] * 10 + y[0];", "g(b.subarray(1), b)");
    PrototypeCall[] calls = [new("f", [7])];
    Assert.That(PrototypeFixture.InterpretedOutcome(module, calls[0]), Is.EqualTo("27"));
    Assert.That(await RustRun.OutcomesAsync(module, calls, OverflowChecks.Panic), Is.EqualTo(new[] { "27" }));
  }

}
