using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Acceptance.IR;

namespace Polypiler.Tests.Acceptance.Prototype;

/// <summary>
/// Optional references in JavaScript (#1756), run by <c>node</c>: the convention of optional values
/// holds for every kind - none is <c>null</c>, some the reference itself, <c>x == null</c> the test -
/// so the reference made optional is the one changed afterwards, at the lowest and the highest level.
/// </summary>
[TestFixture, Category("Acceptance"), Category("EndToEnd")]
[Layer("core")]
public sealed class JavaScriptOptionalReferenceTests {

  private static readonly ProfileCase[] _profiles = [new("es5", "cjs", false, null), ProfileCase.Default];

  private string _directory = "";

  [SetUp]
  public void CreateWorkingDirectory() {
    this._directory = Path.Combine(Path.GetTempPath(), "polypiler-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(this._directory);
  }

  [TearDown]
  public void DeleteWorkingDirectory() => Directory.Delete(this._directory, true);

  private void RunsAsTheInterpreterDoes(IrModule module, params PrototypeCall[] calls) {
    foreach (var profile in _profiles) {
      var text = LegalizedJavaScript.Emit(module, profile.Parsed).Single().Content;
      Assert.That(GeneratedJavaScript.Problems(text, profile.Parsed), Is.Empty, text);
      var file = $"{module.Name}{Guid.NewGuid():N}{profile.Parsed.Extension}";
      File.WriteAllText(Path.Combine(this._directory, file), text);
      Assert.That(Toolchain.NodeOutcomes(this._directory, file, calls, false, profile.Mode, profile.Global),
        Is.EqualTo(calls.Select(call => PrototypeFixture.InterpretedOutcome(module, call))), $"{profile}\n{text}");
    }
  }

  private static IEnumerable<string> Kinds() => OptionalReferenceModules.Kinds;

  [TestCaseSource(nameof(Kinds))]
  public void EveryKind_HoldsSomeAndNone(string kind)
    => this.RunsAsTheInterpreterDoes(OptionalReferenceModules.SomeOrNone(kind), new("F", [true]), new("F", [false]));

  [Test]
  public void TheReferenceMadeOptional_IsTheOneChangedAfterwards() {
    this.RunsAsTheInterpreterDoes(OptionalReferenceModules.Aliased(), new PrototypeCall("F", []));
    this.RunsAsTheInterpreterDoes(OptionalReferenceModules.AliasedArray(), new PrototypeCall("F", []));
    this.RunsAsTheInterpreterDoes(OptionalReferenceModules.Rebound(), new PrototypeCall("F", []));
  }

  [Test]
  public void Coalesce_RunsAsTheInterpreterDoes() {
    this.RunsAsTheInterpreterDoes(OptionalReferenceModules.Coalesced(), new("Count", [true]), new("Count", [false]), new("Unwrapped", [true]));
    this.RunsAsTheInterpreterDoes(OptionalReferenceModules.CoalescedList(), new("Count", [true]), new("Count", [false]), new("Either", [false, true]), new("Either", [false, false]));
  }

}
