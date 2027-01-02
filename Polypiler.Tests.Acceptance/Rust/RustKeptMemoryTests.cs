using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.Verification.Runners;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;

namespace Polypiler.Tests.Acceptance.Rust;

/// <summary>
/// Views kept in fields, variables, parameters and results that nothing writes (#4920), built by <c>rustc</c>: the vectors of
/// their own give what the views give in node, for empty parts, whole ones and ones that end with the array.
/// </summary>
[TestFixture, Category("Acceptance"), Category("EndToEnd")]
[Layer("rust")]
public sealed class RustKeptMemoryTests {

  [Test]
  public async Task AViewNothingWrites_GivesWhatItGivesInNode() {
    var module = JavaScriptFrontend.Import("parts.mjs", RustMemoryCases.Source).Module!;
    PrototypeCall[] calls = [.. RustMemoryCases.Calls.Select(call => new PrototypeCall(call.Function, call.Arguments))];
    var outcomes = await RustRun.OutcomesAsync(module, calls, OverflowChecks.Panic);
    Assert.That(outcomes.Select(Value), Is.EqualTo(RustMemoryCases.Calls.Select(call => call.Expected)));
    Assert.That(calls.Select(call => Value(PrototypeFixture.InterpretedOutcome(module, call))), Is.EqualTo(RustMemoryCases.Calls.Select(call => call.Expected)));
  }

  /// <summary>An outcome, a trap of any kind as <c>panic</c>: node throws its TypeError where the crate and the interpreter name a trap each.</summary>
  private static string Value(string outcome) => double.TryParse(outcome, System.Globalization.CultureInfo.InvariantCulture, out _) ? outcome : "panic";

}
