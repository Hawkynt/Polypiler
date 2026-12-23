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
    var text = Emitted("/** @param {string} s @returns {string} */\nexport function take(s) { let r = ''; let k = 0; for (let i = 0; i < 3; i++) { if (k < s.length) r += s.charAt(k++); } return r + k; }");
    Assert.That(text, Does.Contain("move || {"), text);
    Assert.That(text, Does.Not.Contain("&(if"), text);
  }

}
