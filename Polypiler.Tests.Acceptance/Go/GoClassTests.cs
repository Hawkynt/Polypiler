using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.Go;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;

namespace Polypiler.Tests.Acceptance.Go;

/// <summary>
/// The class and dispatch fixtures in Go (#2898), built and run by the pinned <c>go</c> after
/// <c>go vet</c> and <c>gofmt -l</c>, call for call with the outcomes of the C# compiler's build.
/// </summary>
[TestFixture, Layer("go")]
[Category("EndToEnd")]
public sealed class GoClassTests {

  [TestCase("Counter"), TestCase("null"), TestCase("Adler32")]
  [RequiresToolchain("go")]
  public void AClassFixture_RunsAsNetRunsIt(string file) {
    var calls = ClassFixtures.Calls().Where(entry => entry.File == file).ToList();
    var translated = GoFixtures.Translate(ClassFixtures.Imported(file));
    Assert.That(translated.Problems, Is.Empty);
    Assert.That(GoDriver.Outcomes(translated.Files!, translated.Names!, [.. calls.Select(entry => entry.Call)]),
      Is.EqualTo(calls.Select(entry => PrototypeFixture.InvokedOutcome(ClassFixtures.Compiled(entry.Class, entry.Call.Method), entry.Call))));
  }

  [TestCase("go1.18"), TestCase("go1.27")]
  [RequiresToolchain("go")]
  public void ASlotOfAMiddleClassAndNamesThatMeet_RunAsNetRunsThem(string profile) {
    var compiled = GeneratedCSharp.CompileSource(GoClassCases.Levels);
    var translated = GoFixtures.Translate(PrototypeFixture.Import("Adv.cs", GoClassCases.Levels), GoProfile.Parse(profile));
    Assert.That(translated.Problems, Is.Empty);
    Assert.That(GoDriver.Outcomes(translated.Files!, translated.Names!, GoClassCases.LevelCalls),
      Is.EqualTo(GoClassCases.LevelCalls.Select(call => PrototypeFixture.InvokedOutcome(compiled.Method(call.Method), call))));
  }

  [Test]
  [RequiresToolchain("go")]
  public void ADispatchFixture_RunsAsNetRunsIt() {
    var calls = DispatchFixtures.Calls().Where(entry => entry.File == "Animals").ToList();
    var translated = GoFixtures.Translate(DispatchFixtures.Imported("Animals"));
    Assert.That(translated.Problems, Is.Empty);
    Assert.That(calls, Is.Not.Empty);
    Assert.That(GoDriver.Outcomes(translated.Files!, translated.Names!, [.. calls.Select(entry => entry.Call)]),
      Is.EqualTo(calls.Select(entry => PrototypeFixture.InvokedOutcome(DispatchFixtures.Compiled(entry.Class, entry.Call.Method), entry.Call))));
  }

}
