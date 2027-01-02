using System.Collections.Generic;
using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.Verification.Runners;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;

namespace Polypiler.Tests.Acceptance.Rust;

/// <summary>
/// A value or a throw where an array, an object, a string or a number is taken (#4462, #4722), built by <c>rustc</c>: each
/// program gives what .NET gives, and what it throws is caught where .NET catches it.
/// </summary>
[TestFixture, Category("Acceptance"), Category("EndToEnd")]
[Layer("rust")]
public sealed class RustThrownChoiceTests {

  private static IEnumerable<string> Programs => RustThrownChoiceCases.Sources.Keys;

  [TestCaseSource(nameof(Programs))]
  public async Task AValueOrAThrow_GivesWhatDotNetGives(string program) {
    var module = CSharpFrontend.Import("thrown.cs", RustThrownChoiceCases.Sources[program]).Module!;
    PrototypeCall[] calls = [new("F", [0]), new("F", [3]), new("F", [7])];
    Assert.That(await RustRun.OutcomesAsync(module, calls, OverflowChecks.Panic), Is.EqualTo(RustThrownChoiceCases.Expected[program]));
  }

}
