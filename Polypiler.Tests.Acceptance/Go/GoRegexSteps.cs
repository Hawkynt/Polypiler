using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.Go;
using Polypiler.Core.IR;
using Polypiler.Kotlin.Testing;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Go;

/// <summary>
/// The steps of <c>tests/features/lang/go/be-go-regex.feature</c> (#4557): matches of regular expressions, vetted,
/// built and run by the pinned go, and compared with the interpreter, which asks .NET's <c>Regex</c>, and with what
/// <c>kotlinc</c> has recorded for the fixture of Kotlin's.
/// </summary>
[Binding, Scope(Feature = "Go backend: matches of a regular expression and their groups")]
public sealed partial class GoRegexSteps {

  private IrModule _module = null!;
  private GoTranslation _translation = null!;

  /// <summary>A line of a recording: a function, its one argument and the value.</summary>
  [GeneratedRegex(@"^(\w+)\((-?\d+)\) => (.*)$")]
  private static partial Regex Recorded();

  [Given("^the patterns of the canonical form with their subjects$")]
  public void ThePatterns() => this._module = GoRegexCases.Module;

  [Given("^the Kotlin fixture \"(.*)\"$")]
  public void TheFixture(string name) => this._module = KotlinFixture.Import(name);

  [Given("^the C# source \"(.*)\"$")]
  public void TheSource(string source) => this._module = PrototypeFixture.Import("S.cs", source);

  [When("^(?:they are|it is) translated to Go for \"(.*)\"$")]
  public void Translate(string profile) {
    this._translation = GoFixtures.Translate(this._module, GoProfile.Parse(profile));
    Assert.That(this._translation.Problems, Is.Empty);
  }

  [Then("^every call gives what the interpreter gives with .NET's Regex$")]
  public void GivesTheInterpreters() {
    var expected = GoRegexCases.Calls.Select(call => $"{call}: {PrototypeFixture.InterpretedOutcome(this._module, call)}");
    Assert.That(this.Outcomes(GoRegexCases.Calls).Zip(GoRegexCases.Calls, (outcome, call) => $"{call}: {outcome}"), Is.EqualTo(expected));
  }

  // emptyParts splits every text between its code units, a surrogate pair too, whose halves no string of Go holds.
  [Then("^every call gives what kotlinc has recorded, but one that cuts a surrogate pair panics$")]
  public void GivesTheRecorded() {
    var recorded = File.ReadAllLines(KotlinFixture.RecordingOf(this._module.Name)).Select(line => Recorded().Match(line)).ToList();
    Assert.That(recorded, Has.Count.GreaterThan(100).And.All.Property("Success").True);
    var calls = recorded.Select(line => new PrototypeCall(line.Groups[1].Value, [int.Parse(line.Groups[2].Value)])).ToList();
    Assert.That(this.Outcomes(calls).Zip(recorded, (outcome, line) => $"{line.Groups[1]}({line.Groups[2]}) => {outcome}"), Is.EqualTo(recorded.Select(line => line.Groups[1].Value == "emptyParts" ? $"emptyParts({line.Groups[2]}) => exception: half of a surrogate pair" : line.Value)));
  }

  [Then("^the spans of \"(.*)\" in \"(.*)\" are \"(.*)\", as node finds them$")]
  public void Gives(string pattern, string subject, string spans)
    => Assert.That(this.Outcomes([new("Spans", [subject, pattern, 0])]), Is.EqualTo(new[] { $"[{spans}]" }));

  [Then("^the pattern \"(.*)\" and the pattern \"(.*)\" are invalid operations$")]
  public void Panics(string first, string second)
    => Assert.That(this.Outcomes([new("Spans", ["a", first, 0]), new("Spans", ["a", second, 0])]), Is.All.EqualTo(PrototypeFixture.Trap(IrTrap.InvalidOperation)));

  [Then("^\"(.*)\" matches (\\d+) repetitions of \"(.*)\" as a whole$")]
  public void MatchesTheWhole(string pattern, int count, string part) {
    var length = count * part.Length;
    var subject = string.Concat(Enumerable.Repeat(part, count));
    Assert.That(this.Outcomes([new("Spans", [subject, pattern, 0])]), Is.EqualTo(new[] { $"[0,{length},{length - part.Length},1]" }));
  }

  [Then("^the package does not contain \"(.*)\"$")]
  public void Lacks(string text) => Assert.That(this._translation.Files!.Select(file => file.Content), Has.None.Contains(text));

  private IReadOnlyList<string> Outcomes(IReadOnlyList<PrototypeCall> calls) {
    new RequiresToolchainAttribute("go").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    return GoDriver.Outcomes(this._translation.Files!, this._translation.Names!, calls);
  }

}
