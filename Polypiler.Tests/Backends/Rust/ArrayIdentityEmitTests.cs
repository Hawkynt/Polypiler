using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.JavaScript;

namespace Polypiler.Tests.Backends.Rust;

/// <summary>
/// Rust holds an array and a list by value and clones them where they are copied, so the identity of two of
/// them, which JavaScript's <c>===</c> compares (#2421), is refused by name instead of emitted as <c>Rc::ptr_eq</c>.
/// </summary>
[TestFixture]
public sealed class ArrayIdentityEmitTests {

  /// <summary>Error path and equivalence classes: two Arrays, two lists, two typed arrays.</summary>
  [TestCase("const a = [n, 2]; const b = [n, 2]; const c = n > 1 ? a : b; return c === a ? 1 : 0;")]
  [TestCase("const a = []; const b = []; a.push(n); b.push(n); const c = n > 1 ? a : b; return c !== a ? 1 : 0;")]
  [TestCase("const a = new Uint8Array(4); const b = new Uint8Array(4); return (n > 1 ? a : b) == a ? 1 : 0;")]
  public void IdentityOfTwoArrays_IsRefused(string body) {
    var imported = JavaScriptFrontend.Import("snippet.mjs", $"export function f(n) {{ {body} }}");
    Assert.That(imported.Diagnostics, Is.Empty);
    var problems = RustCrates.Check(imported.Module!).Select(problem => problem.Message);
    Assert.That(problems, Has.Some.Contains("'the identity of an array or a list'"));
  }

  /// <summary>Boundary: an Array compared with null is no identity of two arrays and is not refused for one.</summary>
  [Test]
  public void ArrayAgainstNull_IsNotRefusedForIdentity() {
    var imported = JavaScriptFrontend.Import("snippet.mjs", "export function f(n) { const a = n > 1 ? [n] : null; return a === null ? 1 : 0; }");
    Assert.That(imported.Diagnostics, Is.Empty);
    Assert.That(RustCrates.Check(imported.Module!).Select(problem => problem.Message), Has.None.Contains("identity of an array"));
  }

}
