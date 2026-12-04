using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.VBScript;
using Polypiler.Core.IR;
using Polypiler.Tests.Acceptance.IR;
using static Polypiler.Tests.Backends.VBScript.VBScriptTestHost;

namespace Polypiler.Tests.Backends.VBScript;

/// <summary>
/// An optional of an array in VBScript (#1798). The optional holds the array itself, or <c>Null</c>,
/// and VBScript copies an array when it assigns it, so wrapping, unwrapping and <c>??</c> are checked
/// by the copy rules of a plain array (#1772, #1784). An optional is a place of its own that never
/// holds a shared array (#1785). A move, a reading copy, the return of an owned local and a parameter
/// that only reads are written; every other copy is refused with <c>PLY2650</c>, naming the copy.
/// </summary>
[TestFixture]
public sealed class VBScriptOptionalArrayTests {

  [TestCaseSource(typeof(OptionalArrayModules), nameof(OptionalArrayModules.RefusedNames))]
  public void ACopyThroughAnOptional_ARunCouldTellFromSharing_IsRefusedByName(string program) {
    var (module, copy) = OptionalArrayModules.Refused[program];
    var problems = VBScriptEmitter.Check(module);
    Assert.That(problems.Select(problem => problem.Code), Has.All.EqualTo(VBScriptEmitter.UnsupportedConstructCode));
    Assert.That(problems.Select(problem => problem.Message), Has.Some.Contains(copy).And.Some.Contains("which VBScript would copy where the IR shares it"));
  }

  [TestCaseSource(typeof(OptionalArrayModules), nameof(OptionalArrayModules.WrittenNames))]
  public void ACopyThroughAnOptional_NoRunCanTellFromSharing_IsWritten(string program) {
    var (module, result) = OptionalArrayModules.Written[program];
    Assert.That(VBScriptEmitter.Check(module), Is.Empty);
    Assert.That(IrInterpreter.Call(module, "F", []), Is.EqualTo(result));
  }

  [TestCaseSource(typeof(OptionalArrayModules), nameof(OptionalArrayModules.WrittenNames))]
  [Category("EndToEnd")]
  public void ACopyThroughAnOptional_NoRunCanTellFromSharing_RunsAsTheInterpreterComputes(string program) {
    var (module, _) = OptionalArrayModules.Written[program];
    Assert.That(RunLines(LegalizedEmit(module), "WScript.Echo F()"), Is.EqualTo(new[] { FormatExpected(IrInterpreter.Call(module, "F", [])) }));
  }

  /// <summary>The programs that refuse a copy compute it in the IR: a change through one holder reaches the other.</summary>
  [TestCaseSource(typeof(OptionalArrayModules), nameof(OptionalArrayModules.RefusedNames))]
  public void TheRefusedPrograms_AreValidIR(string program)
    => Assert.That(IrVerifier.Verify(OptionalArrayModules.Refused[program].Module), Is.Empty);

  /// <summary>The modules of #1756 that only read an optional array still pass, with no copy refused.</summary>
  [Test]
  public void TheModulesOfOptionalArrays_HaveNoRefusal() {
    Assert.That(VBScriptEmitter.Check(OptionalReferenceModules.Coalesced()), Is.Empty);
    Assert.That(VBScriptEmitter.Check(OptionalReferenceModules.SomeOrNone("array")), Is.Empty);
  }

}
