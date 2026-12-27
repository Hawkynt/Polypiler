using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Backends.Rust;

/// <summary>
/// The array of one of two objects, <c>(c ? a.k : b.k)[0]</c>, as a property sibling classes declare is read too (#3556): the
/// borrow of a field's cell ends with the branch it is made in, so what is done to the array is done in the branches; where the
/// array is lent it is a copy, and a write that a copy would miss is refused by name.
/// </summary>
[TestFixture]
public sealed class ChosenArrayEmitTests {

  private const string Two = """
    class A { constructor() { this.k = [1, 2]; } }
    /** @param {int32[]} x @returns {int32} */
    function first(x) { return x[0]; }
    /** @param {int32[]} x */
    function set(x) { x[0] = 9; }
    /** @param {A} a */
    function nine(a) { a.k[0] = 9; }
    /** @param {A} a @param {A} b @param {A} c @param {int32} n @returns {int32} */
    function h(a, b, c, n) { BODY }
    /** @param {int32} n @returns {int32} */
    export function f(n) { const a = new A(); return h(a, new A(), a, n); }
    """;

  private static IrModule Module(string body) {
    var imported = JavaScriptFrontend.Import("chosen.mjs", Two.Replace("BODY", body, System.StringComparison.Ordinal));
    Assert.That(imported.Module, Is.Not.Null, string.Join("; ", imported.Diagnostics));
    return imported.Module!;
  }

  private static string Emitted(string body) => RustCrates.ModuleText(RustCrates.Emit(Module(body)));

  [Test]
  public void AnElement_IsReadInTheBranches()
    => Assert.That(Emitted("return (n > 0 ? a.k : b.k)[1];"), Does.Contain("if n > 0 {\n        a.k.borrow()[1]\n    } else {\n        b.k.borrow()[1]\n    }"));

  [Test]
  public void TheLength_IsMeasuredInTheBranches()
    => Assert.That(Emitted("return (n > 0 ? a.k : b.k).length;"), Does.Contain("a.k.borrow().len() as i32\n    } else {\n        b.k.borrow().len() as i32"));

  [Test]
  public void AStore_IsAStatementOfEachBranch()
    => Assert.That(Emitted("(n > 0 ? a.k : b.k)[1] = 5; return a.k[1];"), Does.Contain("if n > 0 {\n        a.k.borrow_mut()[1] = 5;\n    } else {\n        b.k.borrow_mut()[1] = 5;\n    }"));

  [Test]
  public void AChoiceInAChoice_ReadsInEveryBranch() {
    var text = Emitted("return (n > 1 ? a.k : n > 0 ? b.k : c.k)[0];");
    Assert.That(new[] { "a", "b", "c" }.Select(name => text.Contains($"{name}.k.borrow()[0]", System.StringComparison.Ordinal)), Is.All.True, text);
  }

  [Test]
  public void AnArrayLentToAReader_IsACopy()
    => Assert.That(Emitted("return first(n > 0 ? a.k : b.k);"), Does.Contain("a.k.borrow().clone()").And.Contain("b.k.borrow().clone()"));

  [Test]
  public void AVariableOfTheChoice_IsACopyWhereNothingWritesTheField()
    => Assert.That(Emitted("const v = n > 0 ? a.k : b.k; return v[0] + v[1] + a.k.length;"), Does.Contain("a.k.borrow().clone()"));

  /// <summary>Error paths: what a copy would miss is refused by name; it was written as a copy without a word, or did not compile.</summary>
  [TestCase("set(n > 0 ? a.k : b.k); return a.k[0];", "an exclusive borrow of a choice between the arrays of two objects")]
  [TestCase("const v = n > 0 ? a.k : b.k; a.k[0] = 9; return v[0];", "a variable given the array of one of two objects, whose elements are written while it lives")]
  [TestCase("const v = n > 0 ? a.k : b.k; nine(a); return v[0];", "a variable given the array of one of two objects, whose elements are written while it lives")]
  [TestCase("let v = b.k; if (n > 2) v = n > 0 ? a.k : c.k; nine(a); return v[0];", "Rust profile")]
  public void AWriteACopyWouldMiss_IsRefused(string body, string named)
    => Assert.That(RustCrates.Check(Module(body)).Select(problem => problem.Message), Has.Some.Contains(named));

}
