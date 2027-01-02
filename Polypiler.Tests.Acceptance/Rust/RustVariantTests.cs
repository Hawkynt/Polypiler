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
/// The dynamic type in Rust (#4757), built by <c>rustc</c>: every kind made, asked and read as every other, in every place,
/// gives what the interpreter gives, the trap of another kind under both trap policies; the crates are clean under clippy
/// and laid out as rustfmt does.
/// </summary>
[TestFixture, Category("Acceptance"), Category("EndToEnd")]
[Layer("rust")]
public sealed class RustVariantTests {

  private static IEnumerable<TestCaseData> Runs() {
    foreach (var policy in Enum.GetValues<RustTrapPolicy>()) {
      yield return new TestCaseData(RustVariantCases.Kinds(), RustVariantCases.Written.Count, policy).SetArgDisplayNames("every kind", policy.ToString());
      yield return new TestCaseData(RustVariantCases.Places(), 3, policy).SetArgDisplayNames("every place", policy.ToString());
      yield return new TestCaseData(RustVariantCases.Texts(), 2, policy).SetArgDisplayNames("strings that may be null", policy.ToString());
    }
  }

  [TestCaseSource(nameof(Runs))]
  [RequiresToolchain(RustRunner.Toolchain)]
  public async Task Values_AreWhatTheInterpreterGives(IrModule module, int cases, RustTrapPolicy policy) {
    Assert.That(IrVerifier.Verify(module).Select(problem => problem.Message), Is.Empty);
    var calls = RustVariantCases.Calls(module, cases);
    var outcomes = await RustRun.OutcomesAsync(module, calls, OverflowChecks.Panic, RustProfile.Default.WithTrapPolicy(policy));
    Assert.That(calls.Zip(outcomes, (call, outcome) => $"{call}: {outcome}"), Is.EqualTo(calls.Select(call => $"{call}: {PrototypeFixture.InterpretedOutcome(module, call)}")));
  }

  /// <summary>The places need the library's checked positions, whose <c>try_from</c> the 2018 edition does not import.</summary>
  private static IEnumerable<TestCaseData> Crates()
    => from profile in RustProfile.All
       from module in new[] { RustVariantCases.Kinds(), RustVariantCases.Places(), RustVariantCases.Texts() }
       where profile != RustProfile.Rust2018 || module.Name != "Places"
       select new TestCaseData(module, profile).SetArgDisplayNames(module.Name, profile.Name);

  /// <summary>The layout is that of the 2024 style, which writes a short choice on one line.</summary>
  [TestCaseSource(nameof(Crates))]
  [RequiresToolchain(RustRunner.Toolchain)]
  public async Task Crate_IsFormattedAndClippyClean(IrModule module, RustProfile profile) {
    var files = RustCrates.Package(RustCrates.Emit(module, profile));
    var runner = RustRun.Runner(OverflowChecks.Panic);
    if (profile == RustProfile.Rust2024)
      Assert.That(await runner.FormatCheckAsync(files), Is.Empty);
    Assert.That((await runner.ClippyAsync(files)).Select(message => message.ToString()), Is.Empty);
  }

}
