using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Cli;
using Polypiler.Core;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.DataFlow;
using Polypiler.Core.IR;
using Polypiler.DataFlow.Testing;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.DataFlow;

/// <summary>
/// The tree-DIR round trip (#2210): every C# prototype fixture, each function converted into DIR and
/// structured back, behaves as the original in the interpreter, in every backend and profile, and where
/// the differential tiers execute code, executed; a second round trip writes the same IR text. The
/// original tree is the oracle throughout; a function that stays a tree (PLY4107) goes through unchanged.
/// </summary>
[TestFixture, Category("DataFlowRoundTrip")]
public sealed class RoundTripTests {

  public static IEnumerable<string> Files() => DataFlowRoundTrip.Files();

  /// <summary>Row 1: every fixture with call lists has, round-tripped, the original's outcome for every call.</summary>
  [Category("Slow")]
  [TestCaseSource(typeof(PrototypeFixture), nameof(PrototypeFixture.Names))]
  public void EveryCallOfAFixture_HasTheOriginalsOutcome(string fixture) {
    var module = PrototypeFixture.Imported(fixture);
    var diagnostics = new List<Diagnostic>();
    var back = DataFlowRoundTrip.Of(module, diagnostics);
    var calls = PrototypeCases.For(fixture);
    var mismatches = calls
      .Select(call => (call, original: PrototypeFixture.InterpretedOutcome(module, call), round: PrototypeFixture.InterpretedOutcome(back, call)))
      .Where(outcome => outcome.original != outcome.round)
      .Select(outcome => $"{outcome.call}: original {outcome.original}, round trip {outcome.round}")
      .ToList();
    TestContext.Out.WriteLine($"{fixture}: {calls.Count} calls, {mismatches.Count} mismatches; {DataFlowRoundTrip.Described(diagnostics)}");
    Assert.Multiple(() => {
      Assert.That(diagnostics.Where(diagnostic => diagnostic.Code == "PLY4103"), Is.Empty, "no function of a fixture is dispatched");
      Assert.That(mismatches.Take(20), Is.Empty, $"{mismatches.Count} of {calls.Count} calls differ");
    });
  }

  /// <summary>
  /// Row 1: every C# fixture the frontend imports alone has, round-tripped, the original's result, trap,
  /// output and effects on calls of every function of scalar parameters at their boundary values.
  /// </summary>
  [Category("Slow")]
  [TestCaseSource(nameof(Files))]
  public void EveryFunctionOfScalars_HasTheOriginalsOutcome(string file) {
    if (DataFlowRoundTrip.Imported(file) is not { } module) {
      TestContext.Out.WriteLine($"{file}: not imported alone");
      return;
    }

    var diagnostics = new List<Diagnostic>();
    var (mismatches, compared, skipped) = DataFlowRoundTrip.Compare(module, DataFlowRoundTrip.Of(module, diagnostics));
    TestContext.Out.WriteLine($"{file}: {compared} calls compared, {skipped} over the budget of the original; {DataFlowRoundTrip.Described(diagnostics)}");
    Assert.Multiple(() => {
      Assert.That(diagnostics.Where(diagnostic => diagnostic.Code == "PLY4103"), Is.Empty, "no function of a fixture is dispatched");
      Assert.That(mismatches.Take(20), Is.Empty, $"{mismatches.Count} of {compared} calls differ");
    });
  }

  /// <summary>Row 2: a module round-tripped once has the same IR text when round-tripped again.</summary>
  [TestCaseSource(nameof(Files))]
  public void TheRoundTrip_IsIdempotent(string file) {
    if (DataFlowRoundTrip.Imported(file) is not { } module)
      return;

    var once = DataFlowRoundTrip.Of(module, []);
    Assert.That(DataFlowRoundTrip.Text(DataFlowRoundTrip.Of(once, [])), Is.EqualTo(DataFlowRoundTrip.Text(once)));
  }

  /// <summary>Row 3: a function holding an await stays a tree with PLY4107, the very function of the original.</summary>
  [Test]
  public void AFunctionWithAnAwait_IsReportedAndUnchanged() {
    var module = DataFlowRoundTrip.Imported("async/Pipeline.cs")!;
    var diagnostics = new List<Diagnostic>();
    var back = DataFlowRoundTrip.Of(module, diagnostics);
    var awaiting = module.Functions.Where(function => diagnostics.Any(diagnostic => diagnostic.Message == $"'{function.Name}' stays a tree: await has no DIR form yet")).ToList();
    Assert.Multiple(() => {
      Assert.That(awaiting, Is.Not.Empty);
      Assert.That(diagnostics.Where(diagnostic => diagnostic.Code == "PLY4107").Select(diagnostic => diagnostic.Severity), Is.All.EqualTo(DiagnosticSeverity.Warning));
      foreach (var function in awaiting)
        Assert.That(back.Functions.Single(candidate => candidate.Name == function.Name), Is.SameAs(function));
    });
  }

  /// <summary>Row 4: the largest function of the fixtures that converts, by tree nodes, round-trips structured, well inside a second.</summary>
  [Test]
  public void TheLargestFunction_RoundTripsWithinTheWorkBudget() {
    (string file, IrModule module, IrFunction function) = Files()
      .Select(file => (file, module: DataFlowRoundTrip.Imported(file)))
      .Where(item => item.module is not null)
      .SelectMany(item => item.module!.Functions.Select(function => (item.file, module: item.module!, function)))
      .Where(item => TreeToDir.Convert(item.module, item.function, []) is not null)
      .MaxBy(item => Nodes(item.function.Body));
    var watch = Stopwatch.StartNew();
    var diagnostics = new List<Diagnostic>();
    var structured = DirToTree.Structure(TreeToDir.Convert(module, function, diagnostics)!, diagnostics);
    watch.Stop();
    TestContext.Out.WriteLine($"{file}, {function.Name}: {Nodes(function.Body)} nodes, {Nodes(structured.Body)} structured, {watch.ElapsedMilliseconds} ms");
    Assert.Multiple(() => {
      Assert.That(diagnostics, Is.Empty);
      Assert.That(watch.Elapsed, Is.LessThan(TimeSpan.FromSeconds(1)));
    });
  }

  /// <summary>The size of a statement in tree nodes, statements and expressions.</summary>
  private static long Nodes(IrStmt statement)
    => 1 + IrTree.Expressions(statement).Sum(expression => (long)IrTree.Nodes(expression).Count())
      + (statement is IrBlock block ? block.Statements : IrTree.Blocks(statement)).Sum(Nodes);

  private static IEnumerable<(string Backend, string Profile)> Targets()
    => TranslateCommand.SupportedTargets().SelectMany(target => target.Profiles.Select(profile => (target.Backend, profile)));

  private static IEnumerable<TestCaseData> Matrix()
    => Targets().Select(target => new TestCaseData(target.Backend, target.Profile).SetName($"EveryBackend({target.Backend}, {target.Profile})").SetCategory("Slow").SetCategory("Sweep"));

  private static IEnumerable<TestCaseData> MatrixSlice()
    => Targets().Select(target => new TestCaseData(target.Backend, target.Profile).SetName($"EveryBackendSlice({target.Backend}, {target.Profile})").SetCategory("Slow"));

  private static IEnumerable<TestCaseData> FirstProfiles()
    => TranslateCommand.SupportedTargets().Select(target => new TestCaseData(target.Backend, target.Profiles[0]).SetName($"EveryBackendFirst({target.Backend}, {target.Profiles[0]})"));

  /// <summary>
  /// Row 5: every backend, in every profile, accepts each fixture round-tripped that it accepts as written.
  /// The full matrix is a sweep; the first fixtures in every profile stand for it in every other run.
  /// </summary>
  [TestCaseSource(nameof(Matrix))]
  public void EveryBackendAndProfile_AcceptsTheRoundTrip(string backend, string profile) => Accepts(backend, profile, Files());

  /// <summary>Row 5, the slice: the first fixtures in every backend and profile.</summary>
  [TestCaseSource(nameof(MatrixSlice))]
  public void EveryBackendAndProfile_AcceptsTheFirstFixturesRoundTripped(string backend, string profile) => Accepts(backend, profile, First());

  /// <summary>Row 5, fast: the first fixtures in every backend's first profile.</summary>
  [TestCaseSource(nameof(FirstProfiles))]
  public void EveryBackend_AcceptsTheFirstFixturesRoundTripped(string backend, string profile) => Accepts(backend, profile, First());

  private static IEnumerable<string> First() => PrototypeFixture.First.Select(name => name + ".cs");

  private static void Accepts(string backend, string profile, IEnumerable<string> files) {
    var (differing, accepted, refused) = DataFlowRoundTrip.Accepts(backend, profile, files);
    TestContext.Out.WriteLine($"{backend} {profile}: {accepted} fixtures accepted as written, {refused} refused");
    Assert.That(differing.Take(20), Is.Empty, $"{differing.Count} fixtures refused round-tripped");
  }

  private static IEnumerable<TestCaseData> CSharpFixtures()
    => from name in PrototypeFixture.Names
       from profile in CSharpProfile.All
       select new TestCaseData(name, profile.Name).SetCategory("Slow");

  /// <summary>Row 5, executed: every fixture with call lists round-tripped, compiled in every C# profile, computes what the C# compiler's build of the original does.</summary>
  [TestCaseSource(nameof(CSharpFixtures))]
  public void EveryCSharpProfile_ComputesWhatTheOriginalDoes(string fixture, string profile) => Computes(fixture, profile);

  private static void Computes(string fixture, string name) {
    var profile = CSharpProfile.All.Single(candidate => candidate.Name == name);
    var back = DataFlowRoundTrip.Of(PrototypeFixture.Imported(fixture), []);
    var text = LegalizedCSharp.Emit(back, profile).Single().Content;
    Assert.That(GeneratedCSharp.ComplaintsFor(text, profile.Name, profile.LanguageVersionName), Is.Empty, $"{profile}:\n{text}");
    var build = GeneratedCSharp.Compile(text, false);
    var calls = PrototypeCases.For(fixture);
    var mismatches = calls
      .Select(call => (call, expected: PrototypeFixture.CompiledOutcome(fixture, call), actual: build.Outcome(call)))
      .Where(outcome => outcome.expected != outcome.actual)
      .Select(outcome => $"{outcome.call} is {outcome.actual}, not {outcome.expected}")
      .ToList();
    TestContext.Out.WriteLine($"{fixture}, {profile.Name}: {calls.Count} calls, {mismatches.Count} mismatches");
    Assert.That(mismatches.Take(20), Is.Empty, $"{mismatches.Count} outcomes differ");
  }

}
