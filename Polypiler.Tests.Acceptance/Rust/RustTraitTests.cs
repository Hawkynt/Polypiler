using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.Rust;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Core.Verification.Runners;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;

namespace Polypiler.Tests.Acceptance.Rust;

/// <summary>
/// The methods of traits and the constructors of hierarchies built by <c>rustc</c>: null one implementation gives or takes
/// (#3656), overloads (#3185) and a text a constructor may be given null for (#4202). Each gives what the interpreter gives,
/// the trap of a null that is used too.
/// </summary>
[TestFixture, Category("Acceptance"), Category("EndToEnd")]
[Layer("rust")]
public sealed class RustTraitTests {

  private static async Task Runs(IrModule module, IEnumerable<(string Name, object[] Arguments)> called, RustProfile profile) {
    var calls = called.Select(call => new PrototypeCall(call.Name, call.Arguments)).ToList();
    var outcomes = await RustRun.OutcomesAsync(module, calls, OverflowChecks.Panic, profile);
    Assert.That(calls.Zip(outcomes, (call, outcome) => $"{call}: {outcome}"), Is.EqualTo(calls.Select(call => $"{call}: {PrototypeFixture.InterpretedOutcome(module, call)}")));
  }

  private static IrModule CSharp(string source) => CSharpFrontend.Import("traits.cs", source).Module!;

  private static IEnumerable<RustProfile> Profiles() => [RustProfile.Rust2021, RustProfile.Default];

  private static IEnumerable<(string, object[])> Both(params string[] names) => names.SelectMany(name => new[] { true, false }.Select(flag => (name, new object[] { flag })));

  private static IEnumerable<(string, object[])> BothWith(string[] names, params int[] numbers)
    => names.SelectMany(name => new[] { true, false }.SelectMany(flag => numbers.Select(number => (name, new object[] { flag, number }))));

  private static IEnumerable<(string, object[])> Each(string[] names, params int[] numbers) => names.SelectMany(name => numbers.Select(number => (name, new object[] { number })));

  [TestCaseSource(nameof(Profiles))]
  [RequiresToolchain(RustRunner.Toolchain)]
  public Task NullOfOneImplementation_IsNullThroughTheTrait(RustProfile profile)
    => Runs(CSharp(RustTraitCases.Nulls), [.. Both("Items", "Tested", "Next", "Followed", "Given", "GivenNull"), .. BothWith(["Name", "Length"], 0, 1)], profile);

  [TestCaseSource(nameof(Profiles))]
  [RequiresToolchain(RustRunner.Toolchain)]
  public Task NullOfAnOverride_IsNullThroughTheInterfacesOfItsBase(RustProfile profile)
    => Runs(CSharp(RustTraitCases.Inherited), BothWith(["Read", "Whole"], 0, 4), profile);

  [TestCaseSource(nameof(Profiles))]
  [RequiresToolchain(RustRunner.Toolchain)]
  public Task OverloadsOfATrait_AreMethodsOfTheirOwn(RustProfile profile)
    => Runs(CSharp(RustTraitCases.Overloads), [.. Each(["Sums", "Set"], 0, 1, 300), .. BothWith(["Shapes"], 0, 4)], profile);

  [TestCaseSource(nameof(Profiles))]
  [RequiresToolchain(RustRunner.Toolchain)]
  public Task AConstructorThatMayBeGivenNull_TakesATextThatNeverIs(RustProfile profile)
    => Runs(CSharp(RustTraitCases.Constructors), [("Made", []), ("Empty", []), ("Never", []), .. Each(["Derived", "Inner"], 0, 1)], profile);

  // The driver that hands arguments to a crate needs the 2021 edition: the functions without any.
  [Test]
  [RequiresToolchain(RustRunner.Toolchain)]
  public Task AConstructorThatMayBeGivenNull_BuildsUnderRust2018()
    => Runs(CSharp(RustTraitCases.Constructors), [("Made", []), ("Empty", []), ("Never", [])], RustProfile.Rust2018);

  [Test]
  [RequiresToolchain(RustRunner.Toolchain)]
  public Task TraitsUnderTheTrapPolicyResult_GiveWhatTheInterpreterGives()
    => Runs(CSharp(RustTraitCases.Overloads), [.. Each(["Sums", "Set"], 1, 300), .. BothWith(["Shapes"], 4)], RustProfile.Default.WithTrapPolicy(RustTrapPolicy.Result));

  [TestCaseSource(nameof(Profiles))]
  [RequiresToolchain(RustRunner.Toolchain)]
  public Task AnOptionalTextOfAJavaScriptClass_GivesWhatTheInterpreterGives(RustProfile profile)
    => Runs(JavaScriptFrontend.Import("traits.mjs", RustTraitCases.Optional).Module!, Each(["f"], 0, 1), profile);

}
