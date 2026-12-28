using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Backends.Rust;

/// <summary>
/// A field's array a method gives back is a copy in Rust, as the field's vector is cloned out (#4086): where a caller writes the
/// result - through the call, through a variable given it, or through a caller that gives it back in turn - the write would miss
/// the field, which JavaScript and .NET share with the caller, so the translation is refused. A result only read, and an array the
/// method makes, stay as they were.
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
    }

    """;

  private const string Refusal = "'a field's array returned to a caller that writes it'";

  private static string[] Problems(string user)
    => [.. RustCrates.Check(JavaScriptFrontend.Import("returned.mjs", Holder + user).Module!).Select(problem => problem.Message)];

  [TestCase("/** @returns {int32} */\nexport function run() { const c = new C(); const d = c; d.r()[1] = 9; return c.keep[1]; }", TestName = "AWriteThroughTheCall_IsRefused")]
  [TestCase("/** @returns {int32} */\nexport function run() { const c = new C(); const d = c; const l = d.r(); l[1] = 9; return c.keep[1]; }", TestName = "AWriteThroughAVariableGivenTheCall_IsRefused")]
  [TestCase("/** @returns {int32} */\nexport function run() { const c = new C(); const d = c; const l = d.r(); l.fill(0); return c.keep[1]; }", TestName = "AFillOfTheResult_IsRefused")]
  [TestCase("/** @returns {int32} */\nexport function run() { const c = new C(); const d = c; d.wrapped()[0] = 1; return c.keep[0]; }", TestName = "AWriteThroughACallerThatGivesItBack_IsRefused")]
  public void AFieldsArrayACallerWrites(string user) => Assert.That(Problems(user), Has.Some.Contain(Refusal));

  [TestCase("/** @returns {int32} */\nexport function run() { const c = new C(); const d = c; return d.r()[1] + d.r().length + c.n; }", TestName = "AResultOnlyRead_IsACopy")]
  [TestCase("/** @returns {int32} */\nexport function run() { const c = new C(); const d = c; const l = d.made(); l[1] = 9; return l[1] + c.keep[1]; }", TestName = "AnArrayTheMethodMakes_IsTheCallersOwn")]
  public void AFieldsArrayNoCallerWrites(string user) => Assert.That(Problems(user), Has.None.Contain(Refusal));

  /// <summary>A C# property that gives back its field's array, written by the caller: refused, as .NET shares the one array.</summary>
  [Test]
  public void ACSharpPropertyWhoseArrayACallerWrites_IsRefused() {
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
    Assert.That(RustCrates.Check(module).Select(problem => problem.Message), Has.Some.Contain(Refusal));
  }

}
