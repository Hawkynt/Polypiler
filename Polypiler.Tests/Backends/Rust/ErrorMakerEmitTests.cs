using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.JavaScript;

namespace Polypiler.Tests.Backends.Rust;

/// <summary>
/// A function that only makes an exception of the library, thrown wherever it is called (#3798,
/// asymmetric/diffie-hellman.js's <c>throw unknownGroup(selector)</c>): each throw is the throw of the construction, and
/// the function is not written. A maker named anywhere else, or called with an argument that may do something, keeps the
/// refusal of an exception returned as a value.
/// </summary>
[TestFixture]
public sealed class ErrorMakerEmitTests {

  private const string Refused = "an exception returned as a value";

  private static string[] Problems(string source)
    => [.. RustCrates.Check(JavaScriptFrontend.Import("maker.mjs", source).Module!).Select(problem => problem.Message)];

  private static string Emitted(string source) {
    var module = JavaScriptFrontend.Import("maker.mjs", source).Module!;
    Assert.That(RustCrates.Check(module).Select(problem => problem.Message), Is.Empty);
    return RustCrates.ModuleText(RustCrates.Emit(module));
  }

  /// <summary>The shape of diffie-hellman.js: two callers, one passing a variable and one the text of a number.</summary>
  [Test]
  public void AMakerThrownByTwoCallers_IsTheThrowOfItsConstruction() {
    var text = Emitted("""
      const NAMES = ['a', 'b'];
      /** @param {string} selector @returns {Error} */
      function unknownGroup(selector) { return new Error('Unknown group: ' + selector + '. Use one of ' + NAMES.join(', ')); }
      /** @param {string} s @returns {number} */
      export function resolve(s) { if (s === 'a') { return 1; } throw unknownGroup(s); }
      /** @param {number} bits @returns {number} */
      export function bySize(bits) { if (bits === 2048) { return 2; } throw unknownGroup('' + bits); }
      """);
    Assert.That(text, Does.Not.Contain("fn unknown_group"));
    Assert.That(text, Does.Contain("panic!(\"Exception\")"));
  }

  [TestCase("Error")]
  [TestCase("TypeError")]
  [TestCase("RangeError")]
  public void EachExceptionClassOfTheLibrary_IsMadeInPlace(string type)
    => Assert.That(Problems($$"""
      /** @param {string} s @returns {Error} */
      function bad(s) { return new {{type}}('bad ' + s); }
      /** @param {number} n @returns {number} */
      export function f(n) { for (let i = 0; i < n; i++) { if (i > 3) throw bad('x'); } return n; }
      """), Is.Empty);

  [TestCase("function bad() { return new Error('bad'); }", "throw bad();")]
  [TestCase("function bad(s) { return new Error(s + s); }", "throw bad('x' + n);")]
  [TestCase("function bad(s) { return new Error('bad'); }", "throw bad(n);")]
  public void AMakerOfNoParameter_OrOfOneReadTwiceOrNever_IsMadeInPlace(string maker, string thrown)
    => Assert.That(Problems($$"""
      {{maker}}
      /** @param {number} n @returns {number} */
      export function f(n) { if (n < 0) { {{thrown}} } return n; }
      """), Is.Empty);

  [TestCase("const e = bad('x'); throw e;")]
  [TestCase("throw bad(name(n));")]
  [TestCase("return bad('x').message.length;")]
  public void AMakerNamedOutsideAThrow_OrWithAnArgumentThatCalls_StaysRefused(string use)
    => Assert.That(Problems($$"""
      /** @param {string} s @returns {Error} */
      function bad(s) { return new Error('bad ' + s); }
      /** @param {number} n @returns {string} */
      function name(n) { return 'n' + n; }
      /** @param {number} n @returns {number} */
      export function f(n) { if (n < 0) { {{use}} } return n + name(n).length; }
      """), Has.Some.Contains(Refused));

  [Test]
  public void AMakerAGlobalIsMadeWith_StaysRefused()
    => Assert.That(Problems("""
      /** @param {string} s @returns {Error} */
      function bad(s) { return new Error('bad ' + s); }
      const FIRST = bad('first');
      /** @param {number} n @returns {number} */
      export function f(n) { if (n < 0) { throw bad('x'); } return n + FIRST.message.length; }
      """), Is.Not.Empty);

  /// <summary>An exported maker goes as well, since no Rust signature gives an exception out; the crate's header names it, so the export is not lost without a word.</summary>
  [Test]
  public void AnExportedMaker_IsMadeInPlace_AndNamedAsACaveat() {
    var module = JavaScriptFrontend.Import("maker.mjs", """
      /** @param {string} s @returns {Error} */
      export function bad(s) { return new Error('bad ' + s); }
      /** @param {number} n @returns {number} */
      export function f(n) { if (n < 0) { throw bad('x'); } return n; }
      """).Module!;
    Assert.That(RustCrates.Check(module).Select(problem => problem.Message), Is.Empty);
    var files = RustCrates.Emit(module);
    Assert.That(RustCrates.ModuleText(files), Does.Not.Contain("fn bad"));
    Assert.That(RustCrates.Text(files, "src/lib.rs"), Does.Contain("Caveat: the exported function 'bad' is not written"));
  }

  /// <summary>A maker the module keeps to itself goes without a caveat: no export is lost.</summary>
  [Test]
  public void APrivateMaker_IsNoCaveat() {
    var module = JavaScriptFrontend.Import("maker.mjs", """
      /** @param {string} s @returns {Error} */
      function bad(s) { return new Error('bad ' + s); }
      /** @param {number} n @returns {number} */
      export function f(n) { if (n < 0) { throw bad('x'); } return n; }
      """).Module!;
    Assert.That(RustCrates.Text(RustCrates.Emit(module), "src/lib.rs"), Does.Not.Contain("Caveat: the exported function"));
  }

}
