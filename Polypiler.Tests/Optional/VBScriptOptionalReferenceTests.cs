using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.VBScript;
using Polypiler.Core.IR;
using Polypiler.Tests.Acceptance.IR;
using static Polypiler.Tests.Backends.VBScript.VBScriptTestHost;

namespace Polypiler.Tests.Optional;

/// <summary>
/// Optional references in VBScript (#1756), run by <c>cscript</c>: an optional of an object, a list, a
/// map or a function value is assigned with <c>Set</c> and is <c>Nothing</c> for none; an optional of
/// a string or an array is assigned without it and is <c>Null</c> for none.
/// </summary>
[TestFixture, Category("EndToEnd")]
public sealed class VBScriptOptionalReferenceTests {

  private static string[] Run(IrModule module, params (string Call, string Function, object?[] Arguments)[] calls) {
    var lines = RunLines(LegalizedEmit(module), string.Join("\n", calls.Select(call => $"WScript.Echo test_fmt({call.Call})")));
    Assert.That(lines, Is.EqualTo(calls.Select(call => FormatExpected(IrInterpreter.Call(module, call.Function, call.Arguments!)))), "the interpreter");
    return [.. lines];
  }

  [TestCaseSource(typeof(OptionalReferenceModules), nameof(OptionalReferenceModules.Kinds))]
  public void EveryKind_HoldsSomeAndNone(string kind) {
    var text = LegalizedEmit(OptionalReferenceModules.SomeOrNone(kind));
    var set = kind is not ("string" or "array");
    Assert.That(text, set ? Does.Contain("Is Nothing") : Does.Contain("IsNull("), text);
    Assert.That(Run(OptionalReferenceModules.SomeOrNone(kind), ("F(True)", "F", [true]), ("F(False)", "F", [false])), Is.EqualTo(new[] { "False", "True" }));
  }

  [Test]
  public void TheListMadeOptional_IsTheListChangedAfterwards()
    => Assert.That(Run(OptionalReferenceModules.Aliased(), ("F()", "F", [])), Is.EqualTo(new[] { "7" }));

  /// <summary>
  /// VBScript copies an array on assignment, so the optional of an array variable is checked by the copy
  /// rules (#1798): changed through the variable afterwards it is refused, given up by the variable it
  /// runs.
  /// </summary>
  [Test]
  public void TheOptionalOfAnArrayVariable_IsCheckedAsTheArrayIs() {
    Assert.That(VBScriptEmitter.Check(OptionalReferenceModules.AliasedArray()).Select(problem => problem.Message), Has.Some.Contains("the array array assigned to held, which VBScript would copy"));
    Assert.That(Run(OptionalReferenceModules.Rebound(), ("F()", "F", [])), Is.EqualTo(new[] { "2" }));
  }

  [Test]
  public void Coalesce_RunsAsTheInterpreterDoes() {
    Assert.That(Run(OptionalReferenceModules.Coalesced(), ("Count(True)", "Count", [true]), ("Count(False)", "Count", [false]), ("Unwrapped(True)", "Unwrapped", [true])),
      Is.EqualTo(new[] { "1", "0", "1" }));
    Assert.That(Run(OptionalReferenceModules.CoalescedList(), ("Count(True)", "Count", [true]), ("Count(False)", "Count", [false]), ("Either(False, True)", "Either", [false, true])),
      Is.EqualTo(new[] { "1", "0", "False" }));
  }

}
