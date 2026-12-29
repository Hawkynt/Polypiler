using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.VBScript;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Tests.Acceptance.IR;
using static Polypiler.Tests.Backends.VBScript.VBScriptTestHost;

namespace Polypiler.Tests.Backends.VBScript;

/// <summary>
/// An optional of an array in VBScript (#1798). The optional holds the array itself, or <c>Null</c>,
/// and VBScript copies an array when it assigns it, so wrapping, unwrapping and <c>??</c> are checked
/// by the copy rules of a plain array (#1772, #1784). A move, a reading copy, the return of an owned
/// local and a parameter that only reads are written. An array a run could tell from its copy is
/// shared through a <c>ply_Arr</c>, whose array is <c>Null</c> for none (#3434); a place with a form
/// of its own is refused with <c>PLY2650</c>, naming the copy.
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
    Assert.That(Emit(module), Does.Not.Contain("ply_Arr").And.Not.Contain("ply_share"));
  }

  [TestCaseSource(typeof(OptionalArrayModules), nameof(OptionalArrayModules.SharedNames))]
  public void AnArrayARunCouldTellFromItsCopy_IsShared(string program) {
    var (module, result) = OptionalArrayModules.Shared[program];
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    Assert.That(VBScriptEmitter.Check(module), Is.Empty);
    Assert.That(IrInterpreter.Call(module, "F", []), Is.EqualTo(result));
    Assert.That(Emit(module), Does.Contain("ply_share("));
  }

  [TestCaseSource(typeof(OptionalArrayModules), nameof(OptionalArrayModules.SharedNames))]
  [Category("EndToEnd")]
  public void AnArrayARunCouldTellFromItsCopy_RunsAsTheInterpreterComputes(string program) {
    var (module, result) = OptionalArrayModules.Shared[program];
    Assert.That(RunLines(LegalizedEmit(module), "WScript.Echo F()"), Is.EqualTo(new[] { FormatExpected(result) }));
  }

  /// <summary>Test design 6 and 7: a shared none unwrapped untested, and an index outside a shared array, read and stored through.</summary>
  [TestCase(true, 0, false, "5")]
  [TestCase(true, 1, true, "9")]
  [TestCase(true, 2, false, "IndexOutOfRangeException")]
  [TestCase(true, 2, true, "IndexOutOfRangeException")]
  [TestCase(true, -1, false, "IndexOutOfRangeException")]
  [TestCase(false, 0, false, "InvalidOperationException")]
  [TestCase(false, 0, true, "InvalidOperationException")]
  [Category("EndToEnd")]
  public void ASharedOptional_TrapsAsTheUnwrapAndTheArrayDo(bool give, int at, bool store, string printed) {
    var driver = $"On Error Resume Next\nDim r\nr = F({give}, {at}, {store})\nIf Err.Number <> 0 Then WScript.Echo Err.Source Else WScript.Echo r";
    Assert.That(RunLines(LegalizedEmit(OptionalArrayModules.Trapping()), driver), Is.EqualTo(new[] { printed }));
  }

  /// <summary>A test for none asks the holder and copies no array; an untested unwrap is checked once.</summary>
  [Test]
  public void TheFormsOfASharedOptional_CopyNoArray() {
    var script = Emit(OptionalArrayModules.Shared["an array or none, the array"].Module);
    Assert.That(script, Does.Contain("o.IsNone").And.Contain("ply_share(Null)").And.Not.Contain("IsNull(o"));
    Assert.That(Emit(OptionalArrayModules.Trapping()), Does.Contain(" = o.Held()"));
  }

  /// <summary>What JavaScript makes of a field that starts as null (#3434): the class of a cipher in small.</summary>
  [Test]
  [Category("EndToEnd")]
  public void AKeyKeptInAFieldOfJavaScript_IsTheArrayGiven() {
    const string source = """
      class Cipher {
        constructor() { this._key = null; this.size = 0; }
        set key(bytes) {
          if (!bytes) { this._key = null; this.size = 0; return; }
          this._key = bytes; this.size = bytes.length;
        }
        get key() { return this._key; }
        first() { if (!this._key) return -1; const k = this._key; return k[0]; }
      }
      /** @returns {int32} */
      export function run() {
        const c = new Cipher();
        const before = c.first();
        const bytes = new Uint8Array(2);
        c.key = bytes;
        bytes[0] = 7;
        const seen = c.first();
        const k = c.key;
        if (k) k[0] = 9;
        const changed = bytes[0];
        c.key = null;
        return before + seen * 10 + changed * 100 + c.first() * 1000;
      }
      """;
    var imported = JavaScriptFrontend.Import("cipher.js", source);
    Assert.That(imported.Diagnostics, Is.Empty);
    Assert.That(IrInterpreter.Call(imported.Module!, "run", []), Is.EqualTo(-31));
    Assert.That(RunLines(LegalizedEmit(imported.Module!), "WScript.Echo run()"), Is.EqualTo(new[] { "-31" }));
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
