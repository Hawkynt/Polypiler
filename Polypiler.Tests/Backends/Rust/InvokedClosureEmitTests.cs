using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.JavaScript;

namespace Polypiler.Tests.Backends.Rust;

/// <summary>
/// A closure the function calls at once, which the JavaScript frontend makes of an operation whose operand has an effect,
/// <c>s.charAt(k++)</c> of classical/bazeries.js (#2813): a string it gives is a vector of its own, never a borrow of a
/// temporary of its body, which rustc refuses (E0515).
/// </summary>
[TestFixture]
public sealed class InvokedClosureEmitTests {

  private static string Emitted(string source) => RustCrates.ModuleText(RustCrates.Emit(JavaScriptFrontend.Import("taken.mjs", source).Module!));

  [Test]
  public void AStringAClosureGives_IsItsOwn() {
    // Under a choice the closure stays; the string it gives is a vector of its own, the choice's value borrowed as a whole.
    var text = Emitted("/** @param {string} s @returns {string} */\nexport function take(s) { let r = ''; let k = 0; for (let i = 0; i < 3; i++) { if (k < s.length) r += i > 0 ? s.charAt(k++) : s.charAt(k++) + '-'; } return r + k; }");
    Assert.That(text, Does.Contain("move || {"), text);
    Assert.That(text, Does.Contain("vec![t3[t4 as usize]]"), text);
    // After the string it is appended to, a temporary holds that string: no closure is made, and k needs no shared cell (#4303).
    var spilled = Emitted("/** @param {string} s @returns {string} */\nexport function take(s) { let r = ''; let k = 0; for (let i = 0; i < 3; i++) { if (k < s.length) r += s.charAt(k++); } return r + k; }");
    Assert.That(spilled, Does.Not.Contain("move || {"), spilled);
    Assert.That(spilled, Does.Contain("let mut k: f64 = 0.0;"), spilled);
  }

  [Test]
  public void AStringItReadsThatIsAssignedElsewhere_IsCopied() {
    var text = Emitted("/** @param {string} s @returns {int32} */\nexport function g(s) { let k = 0; let n = 0; s = s + 'x'; while (k < s.length) n = (n * 3 + s.charCodeAt(k++)) | 0; s = ''; return n + s.length; }");
    Assert.That(text, Does.Contain("let t2: Vec<u16> = s.clone();"), text);
    Assert.That(text, Does.Not.Contain("Rc<Cell<Vec<u16>>>"), text);
  }

  [Test]
  public void ANumberItReadsThatIsAssigned_SharesItsCell() {
    var text = Emitted("/** @param {string} s @returns {int32} */\nexport function g(s) { let k = 0; let n = 0; while (k < s.length) n = (k > 0 ? n * 3 + s.charCodeAt(k++) : s.charCodeAt(k++)) | 0; return n + k; }");
    Assert.That(text, Does.Contain("k.set(old + 1.0);"), text);
  }

  [Test]
  public void AStringItAssigns_IsRefused() {
    var module = JavaScriptFrontend.Import("taken.mjs", "/** @param {string} s @returns {int32} */\nexport function f(s) { let k = 0; let n = 0; n += k > 5 ? 0 : (s = s + 'ab').charCodeAt(k++); s = s + 'c'; return n + s.length + k; }").Module!;
    Assert.That(RustCrates.Check(module).Select(problem => problem.Message), Has.Some.Contain("'a captured variable of the type str that is assigned'"));
  }

}
