using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.JavaScript;

namespace Polypiler.Tests.Backends.Rust;

/// <summary>
/// A statement inside an expression that does not run first in its statement (#2481): Rust writes it as C# and
/// JavaScript do, the call of a lambda made where it stands, which runs only where the source evaluates it.
/// </summary>
[TestFixture]
public sealed class BlockValueEmitTests {

  private static string Emitted(string source) {
    var module = JavaScriptFrontend.Import("block.mjs", source).Module!;
    Assert.That(RustCrates.Check(module), Is.Empty);
    return RustCrates.ModuleText(RustCrates.Emit(module));
  }

  [Test]
  public void ACommaUnderAChoice_IsTheCallOfALambdaWhereItStands() {
    var text = Emitted("""
      /** @param {number} n @returns {number} */
      export function g(n) { let i = 0; let s = 0; const a = [5, 6, 7, 8]; while (i < n) { s = s * 10 + (n > 2 ? a[i++] : (i++, 0)); } return s + i; }
      """);
    Assert.That(text, Does.Contain("move || {"));
    Assert.That(text, Does.Contain("i.set(i.get() + 1.0);"));
    Assert.That(text, Does.Contain("})()"));
  }

  [Test]
  public void AStepUnderAnd_StaysAnExpressionOfItsOwn() {
    var text = Emitted("""
      /** @param {number} n @returns {number} */
      export function f(n) { let steps = n; let c = 0; while (c < 10 && steps-- > 0) c += 3; return c * 100 + steps; }
      """);
    Assert.That(text, Does.Contain("let steps_old = steps;"));
    Assert.That(text, Does.Not.Contain("move ||"));
  }

  [Test]
  public void ACommaThatRunsFirst_IsStatementsInFrontOfItsStatement() {
    var text = Emitted("""
      /** @param {number} n @returns {number} */
      export function h(n) { let k = 0; const r = (k = n + 1, k * 2); return r + k; }
      """);
    Assert.That(text, Does.Not.Contain("move ||"));
    Assert.That(text, Does.Contain("k = n + 1.0;"));
  }

}
