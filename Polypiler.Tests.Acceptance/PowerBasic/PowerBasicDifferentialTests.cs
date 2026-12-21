using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.PowerBasic;
using Polypiler.Core.Verification.Runners;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Acceptance.Runners;

namespace Polypiler.Tests.Acceptance.PowerBasic;

/// <summary>
/// The PowerBASIC backend against the pinned PB-Compiler and DOSBox-X (the basic layer, #2349): every
/// prototype fixture the backend writes builds under <c>pbc</c> in both dialects and has, call for call
/// in the emulator, the outcome the C# compiler's build of it and the IR interpreter have; a fixture
/// outside the subset is refused with a code of the PowerBASIC backend. The fixtures of
/// <see cref="Pb36Defects"/> are the exception, and checked as one.
/// </summary>
[TestFixture, Category("Acceptance"), Category("EndToEnd"), Layer("basic")]
[RequiresToolchain(PowerBasicRunner.Compiler), RequiresToolchain(PowerBasicRunner.Emulator)]
public sealed class PowerBasicDifferentialTests {

  private DirectoryInfo? _workspace;

  [SetUp]
  public void CreateWorkspace() => this._workspace = Directory.CreateTempSubdirectory("polypiler-pbdiff-");

  [TearDown]
  public void DeleteWorkspace() => this._workspace?.Delete(true);

  [TestCaseSource(typeof(PrototypeFixture), nameof(PrototypeFixture.Names))]
  public void PowerBasic35_Interpreter_AndCompiledFixture_Agree(string fixture) => this.Compare(fixture, PowerBasicProfile.Pb35);

  [TestCaseSource(typeof(PrototypeFixture), nameof(PrototypeFixture.Names))]
  public void PowerBasic36_Interpreter_AndCompiledFixture_Agree(string fixture) => this.Compare(fixture, PowerBasicProfile.Pb36);

  /// <summary>
  /// The fixtures PB-Compiler's experimental pb36 dialect (0d73acbe) computes wrongly from the same text
  /// pb35 computes right: it takes a BYTE as the word it is kept in, so <c>AND</c> of two BYTE values and a
  /// comparison with an element of a BYTE array go wrong; and in the driver an element of an empty or
  /// one-element LONG array read at the DWORD index 4294967295 is a value rather than error 9 (Arrays,
  /// not reproduced outside the driver). Each must still differ, so that a PB-Compiler that mends it takes
  /// the fixture off this list.
  /// </summary>
  internal static readonly HashSet<string> Pb36Defects = new(StringComparer.Ordinal) { "Arrays", "Operators", "Statements", "wide/RunLength" };

  /// <summary>The most calls of one procedure the emulator runs; the unit tests and the interpreter cover the rest.</summary>
  internal const int CallsPerProcedure = 12;

  /// <summary>
  /// The calls the emulator runs: every call of a procedure with at most <see cref="CallsPerProcedure"/>,
  /// otherwise that many spread evenly over its calls, the first and the last among them - an emulated
  /// 8086 runs the hundred thousand calls of the operator fixture for longer than a run may take.
  /// </summary>
  internal static List<PrototypeCall> Sample(IEnumerable<PrototypeCall> calls) {
    var sampled = new List<PrototypeCall>();
    foreach (var group in calls.GroupBy(call => call.Method, StringComparer.Ordinal)) {
      var all = group.ToList();
      sampled.AddRange(all.Count <= CallsPerProcedure ? all : Enumerable.Range(0, CallsPerProcedure).Select(index => all[(int)((long)index * (all.Count - 1) / (CallsPerProcedure - 1))]));
    }

    return sampled;
  }

  private void Compare(string fixture, PowerBasicProfile profile) {
    var module = PrototypeFixture.Imported(fixture);
    var calls = PrototypeFixture.Typed(fixture, PrototypeCases.For(fixture));
    var translated = PowerBasicFixtures.Translate(module, profile);
    if (translated.Files is null) {
      Assert.That(translated.Problems, Is.Not.Empty.And.All.Match(@"^error PLY12[5-8][0-9]: "), "a refusal names its construct with a code of the PowerBASIC backend");
      TestContext.Out.WriteLine($"{fixture} is refused: {string.Join("; ", translated.Problems)}");
      return;
    }

    var crossing = Sample(calls.Where(call => PowerBasicDriver.Crosses(translated.Module!, call, translated.Names!)));
    var runner = PowerBasicRunnerCaseTests.Runner(this._workspace!.FullName);
    var outcomes = crossing.Count == 0 ? [] : PowerBasicDriver.Outcomes(runner, translated.Files, translated.Module!, translated.Names!, crossing, profile.Name);
    var mismatches = new List<string>();
    for (var index = 0; index < crossing.Count; ++index) {
      var (oracle, reference) = (PrototypeFixture.CompiledOutcome(fixture, crossing[index]), PrototypeFixture.InterpretedOutcome(module, crossing[index]));
      if (outcomes[index] != oracle || reference != oracle)
        mismatches.Add($"{crossing[index]}: oracle {oracle}, powerbasic {outcomes[index]}, interpreter {reference}");
    }

    TestContext.Out.WriteLine($"{fixture}: {crossing.Count} of {calls.Count} calls, {mismatches.Count} mismatches");
    if (profile == PowerBasicProfile.Pb36 && Pb36Defects.Contains(fixture)) {
      Assert.That(mismatches, Is.Not.Empty, "PB-Compiler's pb36 now computes the fixture right: take it off Pb36Defects");
      return;
    }

    Assert.That(mismatches.Take(20), Is.Empty, $"{mismatches.Count} of {crossing.Count} calls differ\n{string.Join("\n", translated.Files.Select(file => file.Content))}");
  }

}
