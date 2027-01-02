using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.PowerBasic;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Runners;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.PowerBasic;

/// <summary>
/// The steps of <c>tests/features/lang/pb/be-pb-span-parameters.feature</c> (#4574): the methods of
/// <c>SpanParameters.cs</c> with span parameters under the pinned PB-Compiler and DOSBox-X.
/// </summary>
[Binding, Scope(Feature = "Spans in PowerBASIC")]
public sealed class PowerBasicSpanParameterSteps : IDisposable {

  private readonly DirectoryInfo _workspace = Directory.CreateTempSubdirectory("polypiler-pbspans-");
  private IrModule? _module;
  private PowerBasicTranslation? _translated;
  private PowerBasicProfile _profile = PowerBasicProfile.Default;

  public void Dispose() => this._workspace.Delete(true);

  private string Outcome(string method, params object[] arguments)
    => PowerBasicDriver.Outcomes(PowerBasicRunnerCaseTests.Runner(this._workspace.FullName), this._translated!.Files!, this._translated.Module!, this._translated.Names!, [new PrototypeCall(method, arguments)], this._profile.Name).Single();

  [Given("^the C# class SpanParameters with methods over ReadOnlySpan<byte>$")]
  public void TheFixture() => this._module = SpanParameterCalls.Imported();

  [Given("^a C# method that reads MemoryMarshal.Cast<byte, uint> of a span$")]
  public void AReinterpretedSpan()
    => this._module = PrototypeFixture.Import("Cast.cs", "using System; using System.Runtime.InteropServices; public static class Cast { public static uint First(ReadOnlySpan<byte> data) => MemoryMarshal.Cast<byte, uint>(data)[0]; }");

  [When("^it is translated to PowerBASIC for \"(.*)\"$")]
  public void Translated(string profile) {
    this._profile = PowerBasicProfile.Parse(profile);
    this._translated = PowerBasicFixtures.Translate(this._module!, this._profile);
  }

  [Then("^\"Sum\" of the bytes 1, 2, 3 is (\\d+)$")]
  public void SumIs(string expected) => Assert.That(this.Outcome("Sum", new byte[] { 1, 2, 3 }), Does.StartWith(expected + " |"));

  [Then("^\"Adler\" of the text \"(.*)\" is (\\d+)$")]
  public void AdlerIs(string text, string expected) => Assert.That(this.Outcome("Adler", System.Text.Encoding.ASCII.GetBytes(text)), Does.StartWith(expected + " |"));

  [Then("^element (\\d+) of the (\\d+) bytes from (\\d+) on of a longer array is the trap of an index outside the array$")]
  public void OutsideThePart(int index, int length, int start)
    => Assert.That(this.Outcome("Beside", new byte[] { 10, 20, 30, 40 }, start, length, index), Is.EqualTo(PrototypeFixture.Trap(IrTrap.IndexOutOfRange)));

  [Then("^it is refused with \"(.*)\" or \"(.*)\"$")]
  public void Refused(string first, string second)
    => Assert.That(this._translated!.Problems, Is.Not.Empty.And.All.Matches<string>(problem => problem.Contains(first, StringComparison.Ordinal) || problem.Contains(second, StringComparison.Ordinal)));

}
