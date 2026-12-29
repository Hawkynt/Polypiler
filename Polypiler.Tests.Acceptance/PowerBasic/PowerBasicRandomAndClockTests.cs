using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core;
using Polypiler.Core.Backends.PowerBasic;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.Verification.Runners;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Acceptance.Runners;

namespace Polypiler.Tests.Acceptance.PowerBasic;

/// <summary>
/// <c>Math.random</c>, <c>performance.now</c> and <c>Date.now</c> under the pinned PB-Compiler and
/// DOSBox-X (#2587): a thousand draws in [0, 1) that are not all one value, two readings of the
/// monotonic clock in order, and the wall clock of <c>DATE$</c> and <c>TIMER</c> - the local time DOS
/// keeps, which DOSBox-X takes from its environment, UTC under the runner - within the run.
/// </summary>
[TestFixture, Category("Acceptance"), Category("EndToEnd"), Layer("basic")]
[RequiresToolchain(PowerBasicRunner.Compiler), RequiresToolchain(PowerBasicRunner.Emulator)]
public sealed class PowerBasicRandomAndClockTests {

  private const string Source = """
    export function inRange() { let ok = 1; for (let i = 0; i < 1000; i++) { const x = Math.random(); if (x < 0 || x >= 1) ok = 0; } return ok; }
    export function differ() { const first = Math.random(); let other = 0; for (let i = 0; i < 16; i++) { if (Math.random() !== first) other = 1; } return other; }
    export function ordered() { const a = performance.now(); const b = performance.now(); return b >= a ? 1 : 0; }
    export function wallSeconds() { return Math.floor(Date.now() / 1000); }
    """;

  private DirectoryInfo? _workspace;

  [SetUp]
  public void CreateWorkspace() => this._workspace = Directory.CreateTempSubdirectory("polypiler-pbrandom-");

  [TearDown]
  public void DeleteWorkspace() => this._workspace?.Delete(true);

  [TestCase("pb35")]
  [TestCase("pb36")]
  public void TheProgram_DrawsAndReadsTheClocks(string dialect) {
    var profile = PowerBasicProfile.Parse(PowerBasicProfile.Prefix + dialect);
    var imported = JavaScriptFrontend.Import("random.mjs", Source);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty);
    var translated = PowerBasicFixtures.Translate(imported.Module!, profile);
    Assert.That(translated.Problems, Is.Empty);
    PrototypeCall[] calls = [new("inRange", []), new("differ", []), new("ordered", []), new("wallSeconds", [])];
    // DOS keeps the local time and knows no zone; the runner starts every step with TZ=UTC, whatever the host's zone.
    var before = Math.Floor((DateTime.UtcNow - DateTime.UnixEpoch).TotalSeconds);
    var outcomes = PowerBasicDriver.Outcomes(PowerBasicRunnerCaseTests.Runner(this._workspace!.FullName), translated.Files!, translated.Module!, translated.Names!, calls, profile.Name);
    var after = Math.Ceiling((DateTime.UtcNow - DateTime.UnixEpoch).TotalSeconds);
    Assert.That(outcomes.Take(3), Is.EqualTo(new[] { "1", "1", "1" }));
    Assert.That(double.Parse(outcomes[3], System.Globalization.CultureInfo.InvariantCulture), Is.InRange(before - 1, after + 1));
  }

}
