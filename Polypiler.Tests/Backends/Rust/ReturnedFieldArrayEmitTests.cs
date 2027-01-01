using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Backends.Rust;

/// <summary>
/// A field's array a method gives back is a copy in Rust, as the field's vector is cloned out (#4086). A write through the call,
/// through a variable given it, or a fill of it, writes the field itself: the call runs, then the field is read where the result
/// was (#4119). A result lent to a function that writes it, or given back by another method first, would miss the field, which
/// JavaScript and .NET share with the caller, so the translation is refused. A result only read, and an array the method makes,
/// stay as they were.
/// </summary>
[TestFixture]
public sealed class ReturnedFieldArrayEmitTests {

  private const string Holder = """
    class C {
      constructor() { this.n = 0; this.keep = [5, 6, 7]; }
      r() { this.n++; return this.keep; }
      /** @returns {int32[]} */
      made() { return this.keep.slice(); }
      wrapped() { return this.r(); }
      keepOf() { return this.keep; }
    }

    """;

  private const string Refusal = "'a field's array returned to a caller that writes it'";

  private static string[] Problems(string user)
    => [.. RustCrates.Check(JavaScriptFrontend.Import("returned.mjs", Holder + user).Module!).Select(problem => problem.Message)];

  [TestCase("/** @param {int32[]} a */\nfunction zero(a) { a[0] = 0; }\n/** @returns {int32} */\nexport function run() { const c = new C(); const d = c; zero(d.r()); return c.keep[0]; }", TestName = "AResultLentToAWriter_IsRefused")]
  [TestCase("/** @returns {int32} */\nexport function run() { const c = new C(); const d = c; d.wrapped()[0] = 1; return c.keep[0]; }", TestName = "AWriteThroughACallerThatGivesItBack_IsRefused")]
  [TestCase("/** @returns {int32} */\nexport function run() { const c = new C(); const d = c; d.r()[d.r().length - 1] = 9; return c.keep[2]; }", TestName = "AWriteWhosePositionCalls_IsRefused")]
  public void AFieldsArrayACallerWritesOtherwise(string user) => Assert.That(Problems(user), Has.Some.Contain(Refusal));

  [TestCase("/** @returns {int32} */\nexport function run() { const c = new C(); const d = c; d.r()[1] = 9; return c.keep[1]; }", TestName = "AWriteThroughTheCall_WritesTheField")]
  [TestCase("/** @returns {int32} */\nexport function run() { const c = new C(); const d = c; const l = d.r(); l[1] = 9; return c.keep[1]; }", TestName = "AWriteThroughAVariableGivenTheCall_WritesTheField")]
  [TestCase("/** @returns {int32} */\nexport function run() { const c = new C(); const d = c; d.r().fill(0); return c.keep[1]; }", TestName = "AFillOfTheResult_FillsTheField")]
  public void AFieldsArrayACallerWritesInPlace(string user) => Assert.That(Problems(user), Is.Empty);

  [TestCase("/** @returns {int32} */\nexport function run() { const c = new C(); const d = c; return d.r()[1] + d.r().length + c.n; }", TestName = "AResultOnlyRead_IsACopy")]
  [TestCase("/** @returns {int32} */\nexport function run() { const c = new C(); const d = c; const l = d.made(); l[1] = 9; return l[1] + c.keep[1]; }", TestName = "AnArrayTheMethodMakes_IsTheCallersOwn")]
  public void AFieldsArrayNoCallerWrites(string user) => Assert.That(Problems(user), Has.None.Contain(Refusal));

  private const string Twins = """
    class P {
      constructor() { this.a = [1, 2]; /** @type {int32[]} */ this.b = TWIN; }
      r() { return this.a; }
    }
    /** @returns {int32} */
    export function run() { const p = new P(); const q = p; q.r()[0] = 9; return p.a[0] * 10 + p.b[0]; }
    """;

  /// <summary>
  /// The write a split call makes of the field's array is a write of that field (#4716): refused where a second field keeps the same array,
  /// whose vector it would miss - node gives 99 - and taken where each field has its own.
  /// </summary>
  [TestCase("this.a", true, TestName = "AWriteOfAnArrayTwoFieldsKeepThroughTheCall_IsRefused")]
  [TestCase("[1, 2]", false, TestName = "AWriteThroughTheCallWhereEachFieldHasItsOwnArray_IsTaken")]
  public void AWriteThroughTheCall_OfAnObjectWithTwoArrays(string twin, bool refused) {
    var problems = RustCrates.Check(JavaScriptFrontend.Import("twins.mjs", Twins.Replace("TWIN", twin)).Module!).Select(problem => problem.Message).ToArray();
    Assert.That(problems, refused ? Has.Some.Contain("'an array two places keep that is written after'") : Is.Empty);
  }

  private const string Typed = """
    class T {
      constructor() { /** @type {uint8[]} */ this.k = new Uint8Array(4); }
      /** @returns {uint8[]} */
      key() { return this.k; }
    }

    """;

  /// <summary>
  /// A copy of a typed array a method gives back only reads it (hash/darkcrypt-md6.js's <c>Array.from(this.state.final())</c>,
  /// modes/siv.js's <c>cipher.key.slice(0, n)</c>): the caller writes its own copy, never the field's array. A view of it the
  /// caller writes through stays refused.
  /// </summary>
  [TestCase("/** @returns {int32} */\nexport function run() { const t = new T(); const d = t.key(); const c = Array.from(d); c[0] = 9; return c[0] + t.k[0]; }", TestName = "ACopyOfTheResultTheCallerWrites_IsTaken")]
  [TestCase("/** @returns {int32} */\nexport function run() { const t = new T(); const s = t.key().slice(0, 2); s[1] = 4; return s[1] + t.k[1]; }", TestName = "APartOfTheResultTheCallerWrites_IsTaken")]
  public void ACopyOfATypedArrayAMethodGivesBack(string user)
    => Assert.That(RustCrates.Check(JavaScriptFrontend.Import("typed.mjs", Typed + user).Module!), Is.Empty);

  [Test]
  public void AViewOfTheResultTheCallerWritesThrough_IsRefused() {
    const string User = "/** @returns {int32} */\nexport function run() { const t = new T(); const u = t.key(); const s = u.subarray(0, 2); s[1] = 4; return t.k[1]; }";
    Assert.That(RustCrates.Check(JavaScriptFrontend.Import("typed.mjs", Typed + User).Module!), Is.Not.Empty);
  }

  private static string Emitted(string user) => RustCrates.ModuleText(RustCrates.Emit(JavaScriptFrontend.Import("returned.mjs", Holder + user).Module!));

  private static string Body(string text, string function) {
    var start = text.IndexOf("pub fn " + function + "(", System.StringComparison.Ordinal);
    return text[start..text.IndexOf("\n}\n", start, System.StringComparison.Ordinal)];
  }

  /// <summary>
  /// The call split from the write runs for its effects alone (#4119): a variant of the method that gives back nothing, so the
  /// field's vector is not cloned to be dropped; a getter that only gives the field back is not called at all.
  /// </summary>
  [Test]
  public void TheSplitCall_RunsForItsEffectsWithoutACopy() {
    var text = Emitted("/** @returns {int32} */\nexport function run() { const c = new C(); const d = c; d.r()[1] = 9; return c.keep[1]; }");
    var body = Body(text, "run");
    Assert.That(body, Does.Not.Contain("d.r()"), body);
    Assert.That(Regex.Count(body, @"r_effects\("), Is.EqualTo(1), body);
    Assert.That(Regex.IsMatch(text, @"fn \w*r_effects\([^)]*\) \{"), Is.True, "the variant gives back nothing");
  }

  [Test]
  public void AGetterThatOnlyGivesTheFieldBack_IsNotCalled() {
    var body = Body(Emitted("/** @returns {int32} */\nexport function run() { const c = new C(); const d = c; d.keepOf()[1] = 9; const l = d.keepOf(); l[0] = 1; return c.keep[1] + c.n; }"), "run");
    Assert.That(body, Does.Not.Contain("keep_of"), body);
    Assert.That(body, Does.Contain("d.keep.borrow_mut()[1] = 9"), body);
  }

  /// <summary>A C# property that gives back its field's array, written by the caller: the field is written, as .NET shares the one array (#4119).</summary>
  [Test]
  public void ACSharpPropertyWhoseArrayACallerWrites_WritesTheField() {
    var module = PrototypeFixture.Import("Key.cs", """
      public sealed class K {
        private readonly int[] _key = { 1, 2 };
        public int[] Key => _key;
        public int First() => _key[0];
      }
      public static class S {
        public static int Run() { var k = new K(); k.Key[0] = 9; return k.First(); }
      }
      """);
    Assert.That(RustCrates.Check(module), Is.Empty);
  }

}
