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
/// Tables nothing writes as plain statics, tables something writes behind their locks, and choices whose value is dropped
/// (#4935), built by <c>rustc</c>: each gives what the interpreter gives, the trap of an index outside of a table too.
/// </summary>
[TestFixture, Category("Acceptance"), Category("EndToEnd")]
[Layer("rust")]
public sealed class RustConstantTableTests {

  private static async Task Runs(IrModule module, IEnumerable<(string Name, object[] Arguments)> called, RustProfile profile) {
    var calls = called.Select(call => new PrototypeCall(call.Name, call.Arguments)).ToList();
    var outcomes = await RustRun.OutcomesAsync(module, calls, OverflowChecks.Panic, profile);
    Assert.That(calls.Zip(outcomes, (call, outcome) => $"{call}: {outcome}"), Is.EqualTo(calls.Select(call => $"{call}: {PrototypeFixture.InterpretedOutcome(module, call)}")));
  }

  private static IEnumerable<(string, object[])> Each(string[] names, params int[] numbers) => names.SelectMany(name => numbers.Select(number => (name, new object[] { number })));

  private static IrModule CSharp(string source) => CSharpFrontend.Import("tables.cs", source).Module!;

  private static IEnumerable<RustProfile> Profiles() => [RustProfile.Rust2021, RustProfile.Default, RustProfile.Default.WithTrapPolicy(RustTrapPolicy.Result)];

  [TestCaseSource(nameof(Profiles))]
  [RequiresToolchain(RustRunner.Toolchain)]
  public Task TablesOnlyRead_GiveWhatTheInterpreterGives(RustProfile profile) => Runs(CSharp(RustConstantTableCases.Read), RustConstantTableCases.ReadCalls, profile);

  [Test]
  [RequiresToolchain(RustRunner.Toolchain)]
  public Task TablesSomethingWrites_GiveWhatTheInterpreterGives()
    => Runs(CSharp(RustConstantTableCases.Written), Each(["Step", "Store", "Name", "Zero"], 0, 1), RustProfile.Default);

  [Test]
  [RequiresToolchain(RustRunner.Toolchain)]
  public Task ATableAClosureReads_GivesWhatTheInterpreterGives()
    => Runs(CSharp(RustConstantTableCases.Captured), Each(["Sum"], 0, 4), RustProfile.Default);

  [Test]
  [RequiresToolchain(RustRunner.Toolchain)]
  public Task ChoicesWhoseValueIsDropped_CallWhatTheyChoose()
    => Runs(CSharp(RustConstantTableCases.Dropped), Each(["First", "Second", "Both", "Neither"], 2, 3), RustProfile.Default);

  [Test]
  [RequiresToolchain(RustRunner.Toolchain)]
  public Task ATableBesideOneTheStartFills_GivesWhatTheInterpreterGives()
    => Runs(JavaScriptFrontend.Import("tables.mjs", RustConstantTableCases.Started).Module!, Each(["mask", "filled"], 0, 2, 3), RustProfile.Default);

}
