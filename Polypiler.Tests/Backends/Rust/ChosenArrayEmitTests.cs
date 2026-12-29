using System.Collections.Generic;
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

  /// <summary>Equivalence class: a choice by anything but the class of an object stays a copy, right where each element is read before it is written (stream/darkcrypt-isaac.js).</summary>
  [Test]
  public void AVariableOfAnotherChoice_StaysACopy()
    => Assert.That(Emitted("const v = n > 0 ? a.k : b.k; const s = v[0]; a.k[0] = 9; return s;"), Does.Contain("a.k.borrow().clone()"));

  [Test]
  public void AnExclusiveBorrow_IsRefused()
    => Assert.That(Problems(Module("set(n > 0 ? a.k : b.k); return a.k[0];")), Has.Some.Contains("an exclusive borrow of a choice between the arrays of two objects"));

  /// <summary>Error path: a write the copy of a sibling's array would miss is refused by name, one of the function's own or of a function it calls.</summary>
  [TestCase("const k = b.k; b.k[0] = 9; return k[0];")]
  [TestCase("const k = b.k; nine(b); return k[0];")]
  [TestCase("let k = b.k; if (n > 2) k = b.k; nine(b); return k[0];")]
  public void AWriteTheCopyOfASiblingsArrayWouldMiss_IsRefused(string body)
    => Assert.That(Problems(Siblings(body)), Has.Some.Contains("a variable given the array of the class its object is, whose elements may be written while it lives"));

  /// <summary>Boundary: a write after the variable is read for the last time, and a function that only reads the field, are written.</summary>
  [TestCase("const k = b.k; const s = k[0]; b.k[0] = 9; return s;")]
  [TestCase("const k = b.k; return k[0] + b.k.length;", false)]
  public void AWriteAfterTheLastRead_IsWritten(string body, bool writes = true)
    => Assert.That(Problems(Siblings(body, writes)), Is.Empty);

  private static IrModule Siblings(string body, bool writes = true) {
    var imported = JavaScriptFrontend.Import("siblings.mjs", $$"""
      class Base { constructor() { this.name = "b"; } }
      class A extends Base { constructor() { super(); this.k = [1]; } }
      class B extends Base { constructor() { super(); this.k = [2, 3]; } }
      {{(writes ? "/** @param {Base} b */ function nine(b) { b.k[0] = 9; }" : "")}}
      /** @param {Base} b @param {int32} n @returns {int32} */
      function g(b, n) { {{body}} }
      /** @param {int32} n @returns {int32} */
      export function f(n) { return n > 0 ? g(new A(), n) : g(new B(), n); }
      """);
    Assert.That(imported.Module, Is.Not.Null, string.Join("; ", imported.Diagnostics));
    return imported.Module!;
  }

  private static IEnumerable<string> Problems(IrModule module) => RustCrates.Check(module).Select(problem => problem.Message);

}
