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
/// A variable a <c>try</c> and its clauses give its first value (#4963), and a value that goes to a variable of an interface or a
/// class its own extends (#4944), built by <c>rustc</c>: each program gives what .NET gives.
/// </summary>
[TestFixture, Category("Acceptance"), Category("EndToEnd")]
[Layer("rust")]
public sealed class RustGivenByTryTests {

  private static IEnumerable<string> Given => RustGivenByTryCases.Given.Keys;

  private static IEnumerable<string> Extended => RustGivenByTryCases.Extended.Keys;

  private static async Task<IReadOnlyList<string>> Outcomes(string source) {
    var module = CSharpFrontend.Import("given.cs", source).Module!;
    PrototypeCall[] calls = [new("F", [0]), new("F", [3]), new("F", [7])];
    return await RustRun.OutcomesAsync(module, calls, OverflowChecks.Panic);
  }

  [TestCaseSource(nameof(Given))]
  public async Task AVariableATryGivesAValue_GivesWhatDotNetGives(string program)
    => Assert.That(await Outcomes(RustGivenByTryCases.Given[program]), Is.EqualTo(RustGivenByTryCases.Expected[program]));

  [TestCaseSource(nameof(Extended))]
  public async Task AValueOfAnExtendedType_GivesWhatDotNetGives(string program)
    => Assert.That(await Outcomes(RustGivenByTryCases.Extended[program]), Is.EqualTo(RustGivenByTryCases.Expected[program]));

}
