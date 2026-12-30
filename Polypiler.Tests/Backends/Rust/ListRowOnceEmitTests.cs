using System.Text.RegularExpressions;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.Rust;
using Polypiler.Core.Frontends.JavaScript;

namespace Polypiler.Tests.Backends.Rust;

/// <summary>
/// A row of a shared list a call gives, read in place (#4120): a test for null of it and a borrow of it lent to a function that
/// reads it evaluate the list once, through <c>ply_list_row(&amp;d.r().borrow(), i)</c>, whose temporaries live for the statement.
/// A row of a list a variable or a field holds is read in place as before.
/// </summary>
[TestFixture]
public sealed class ListRowOnceEmitTests {

  internal const string Source = """
    class C {
      constructor() { this.n = 0; this.rows = [new Uint8Array([1, 2]), null]; }
      r() { this.n++; return this.rows; }
    }
    /** @param {Uint8Array} a @returns {int32} */
    function sum(a) { return a[0] + a[1]; }
    /** @returns {int32} */
    export function isNull() { const c = new C(); const d = c; return (d.r()[1] === null ? 100 : 0) + c.n; }
    /** @returns {int32} */
    export function lent() { const c = new C(); const d = c; return sum(d.r()[0]) * 10 + c.n; }
    /** @returns {int32} */
    export function held() { const c = new C(); const l = c.rows; return (l[1] === null ? 100 : 0) + sum(l[0]); }
    """;

  private static string Body(string function) {
    var text = RustCrates.ModuleText(RustCrates.Emit(JavaScriptFrontend.Import("slot.mjs", Source).Module!));
    var start = text.IndexOf("pub fn " + function + "(", System.StringComparison.Ordinal);
    return text[start..text.IndexOf("\n}\n", start, System.StringComparison.Ordinal)];
  }

  [TestCase("is_null", TestName = "ATestForNullOfARow_CallsOnce")]
  [TestCase("lent", TestName = "ARowLentToAReader_CallsOnce")]
  public void ARowOfASharedListACallGives(string function) {
    var body = Body(function);
    Assert.That(Regex.Count(body, @"\.r\(\)"), Is.EqualTo(1), body);
    Assert.That(body, Does.Contain("ply_list_row(&d.r().borrow(), "));
  }

  /// <summary>Under the result trap policy the helper gives an <c>Option</c> of the row, which the call site turns into the error with <c>ok_or(..)?</c>.</summary>
  [Test]
  public void UnderTheResultTrapPolicy_TheRowIsAnOption() {
    var files = RustCrates.Emit(JavaScriptFrontend.Import("slot.mjs", Source).Module!, RustProfile.Default.WithTrapPolicy(RustTrapPolicy.Result));
    var text = RustCrates.ModuleText(files);
    Assert.That(text, Does.Contain("fn ply_list_row<T>(list: &[T], index: i32) -> Option<&T> {"));
    Assert.That(Regex.Count(text, @"ply_list_row\(&d\.r\(\)\.borrow\(\), \d\)\.ok_or\(Error::ArgumentOutOfRange\)\?"), Is.EqualTo(2), text);
  }

  [Test]
  public void ARowOfAListAVariableHolds_IsReadInPlace() => Assert.That(Body("held"), Does.Not.Contain("ply_list_row("));

}
