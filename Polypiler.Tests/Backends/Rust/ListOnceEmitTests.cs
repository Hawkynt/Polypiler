using System.Text.RegularExpressions;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Backends.Rust;

/// <summary>
/// An element of a shared list a call gives (#4083, asymmetric/dilithium.js's <c>rejBoundedPoly</c> reading <c>xofRead(stream, 1)[0]</c>):
/// the list is bound once, <c>let list = d.r();</c>, and the bounds check and the element read it, so the call runs once. A list a
/// variable or a field holds is read where it stands, as before.
/// </summary>
[TestFixture]
public sealed class ListOnceEmitTests {

  internal const string Source = """
    class C {
      constructor() { this.n = 0; this.keep = []; }
      r() { this.n++; if (this.n > 3) throw new Error('twice'); const out = []; out.push(this.n); out.push(this.n * 7); this.keep = out; return this.n > 9 ? null : out; }
    }
    /** @returns {int32} */
    export function first() { const c = new C(); const d = c; const v = d.r()[0] === 1; return (v ? 100 : 0) + c.n; }
    /** @returns {int32} */
    export function last() { const c = new C(); const d = c; return d.r()[1] * 10 + c.n; }
    /** @returns {int32} */
    export function held() { const c = new C(); const d = c; const l = d.r(); return l[0] + l[1] + c.keep[1] + c.n; }
    """;

  private static string Body(string function) {
    var text = RustCrates.ModuleText(RustCrates.Emit(JavaScriptFrontend.Import("once.mjs", Source).Module!));
    var start = text.IndexOf("pub fn " + function + "(", System.StringComparison.Ordinal);
    var end = text.IndexOf("\n}\n", start, System.StringComparison.Ordinal);
    return text[start..end];
  }

  [TestCase("first", TestName = "AnElementAComparisonReads_CallsOnce")]
  [TestCase("last", TestName = "AnElementAnArithmeticReads_CallsOnce")]
  public void AnElementOfASharedListACallGives_BindsTheListOnce(string function) {
    var body = Body(function);
    Assert.That(Regex.Count(body, @"\.r\(\)"), Is.EqualTo(1), body);
    Assert.That(body, Does.Contain("let list = d.r();"));
  }

  internal const string Changed = """
    using System.Collections.Generic;
    public sealed class C {
      public List<int> Keep = new List<int> { 1, 2 };
      public int N;
      public List<int> R() { N++; return Keep; }
    }
    public static class S {
      public static int Changed() { var c = new C(); c.R().Insert(1, 4); c.R()[1] = 7; c.R().RemoveAt(0); return c.Keep.Count * 100 + c.Keep[0] * 10 + c.N; }
    }
    """;

  /// <summary>An insert, a store and a removal at a position of a shared list a call gives: each binds the list once, then checks and changes it.</summary>
  [Test]
  public void AChangeAtAPositionOfASharedListACallGives_BindsTheListOnce() {
    var text = RustCrates.ModuleText(RustCrates.Emit(PrototypeFixture.Import("Changed.cs", Changed)));
    Assert.That(Regex.Count(text, @"\bc\.r\(\)"), Is.EqualTo(3), text);
    Assert.That(text, Does.Contain("let list = c.r();").And.Contain("let list1 = c.r();").And.Contain("let list2 = c.r();"));
  }

  [Test]
  public void AListAVariableOrAFieldHolds_IsReadWhereItStands() {
    var body = Body("held");
    Assert.That(Regex.Count(body, @"\.r\(\)"), Is.EqualTo(1), body);
    Assert.That(body, Does.Not.Contain("let list"));
  }

}
