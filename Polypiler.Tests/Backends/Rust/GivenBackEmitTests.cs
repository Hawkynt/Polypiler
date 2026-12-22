using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Backends.Rust;

/// <summary>
/// A parameter given a new array where the caller's array is never written (#2535), a collection
/// parameter a function changes and gives back (#2536), and a list a call gives read at a position.
/// </summary>
[TestFixture]
public sealed class GivenBackEmitTests {

  private static string Emitted(string source) => RustCrates.ModuleText(RustCrates.Emit(PrototypeFixture.Import("Snippet.cs", source)));

  private static string[] Problems(string source) => [.. RustCrates.Check(PrototypeFixture.Import("Snippet.cs", source)).Select(diagnostic => diagnostic.Message)];

  private const string Padded = """
    public static class S {
      static int Sum(int[] key) { if (key.Length < 4) { var tmp = new int[4]; for (int i = 0; i < key.Length; i++) tmp[i] = key[i]; key = tmp; } return key[0] + key[3]; }
      static int[] Pick(int[] g, bool c) { if (c) return g; var r = new int[g.Length]; r[0] = 1; return r; }
      public static int F() => Sum(new int[] { 1, 2 }) + Sum(new int[] { 1, 2, 3, 4, 5 }) + Pick(new int[] { 7, 8 }, true)[0] + Pick(new int[] { 7, 8 }, false)[0];
    }
    """;

  [Test]
  public void AParameterGivenAFilledNewArray_IsACopyTheCallerLends() {
    var text = Emitted(Padded);
    Assert.That(text, Does.Contain("fn sum(key: &[i32]) -> i32").And.Contain("let mut key: Vec<i32> = key.to_vec();"), text);
    Assert.That(text, Does.Contain("fn pick(g: &[i32], c: bool) -> Vec<i32>"), text);
  }

  /// <summary>A write through the variable that may still hold the caller's array is a write of it: refused as before.</summary>
  [Test]
  public void AWriteThroughTheParameterAfterward_IsRefused()
    => Assert.That(Problems("""
      public static class S {
        static int Sum(int[] key) { if (key.Length < 4) { var tmp = new int[4]; tmp[0] = 1; key = tmp; } key[1] = 5; return key[0]; }
        public static int F() => Sum(new int[] { 1, 2 });
      }
      """), Has.Some.Contains("the parameter 'key' and a new array in one variable"));

  private const string Changed = """
    using System.Collections.Generic;
    public static class S {
      static List<int> Eta(List<int> s) { if ((s[0] & 1) != 0) s[0] ^= 5; return s; }
      static List<int> Same(List<int> s) { return s; }
      public static int F() { var m = new List<int> { 3 }; var n = new List<int> { 4 }; return Eta(m)[0] + Same(n).Count; }
    }
    """;

  [Test]
  public void ACollectionChangedAndGivenBack_IsTakenAndGivenBack() {
    var text = Emitted(Changed);
    Assert.That(text, Does.Contain("fn eta(s: Vec<i32>) -> Vec<i32>").And.Contain("let mut s = s;"), text);
    Assert.That(text, Does.Contain("fn same(s: Vec<i32>) -> Vec<i32>").And.Not.Contain("let mut s = s;\n    s\n"), text);
    Assert.That(text, Does.Contain("let m: Vec<i32>"), text);
  }

  /// <summary>A list a call gives is made once, and its element read from it.</summary>
  [Test]
  public void AnElementOfAListACallGives_ReadsTheListOnce() {
    var text = Emitted(Changed);
    Assert.That(text, Does.Contain("let list = eta(m);"), text);
  }

  [TestCase("var r = Eta(m); return r[0] + m[0];", TestName = "ACallerThatReadsItsListAfterTheCall_IsRefused")]
  [TestCase("return Either(m, true).Count + m.Count;", TestName = "ACallerThatReadsItsListAfterAFunctionThatGivesItBackOnOnePath_IsRefused")]
  [TestCase("return Mixed(m, true).Count;", TestName = "AFunctionThatGivesItBackWithinAnotherValue_IsRefused")]
  public void AListHeldByTwoVariables_IsRefused(string body)
    => Assert.That(Problems($$"""
      using System.Collections.Generic;
      public static class S {
        static List<int> Eta(List<int> s) { s[0] = 1; return s; }
        static List<int> Either(List<int> s, bool c) { if (c) return s; return new List<int>(); }
        static List<int> Mixed(List<int> s, bool c) { if (c) return s; return c ? s : new List<int>(); }
        public static int F() { var m = new List<int> { 3 }; {{body}} }
      }
      """), Has.Some.Contains("a collection held by two variables"));

  /// <summary>
  /// A list given back on one path and another made on the other, <c>if (data.length === 0) return data;</c>
  /// (compression/delta.js): the function takes the vector, and the caller, which never names its list again, moves it in.
  /// </summary>
  [Test]
  public void AFunctionThatGivesItBackOnOnePath_TakesTheListTheCallerMovesIn() {
    var text = Emitted("""
      using System.Collections.Generic;
      public static class S {
        static List<int> Either(List<int> s, bool c) { if (c) return s; var r = new List<int>(); r.Add(s.Count); return r; }
        public static int F(bool c) { var m = new List<int> { 3, 4 }; return Either(m, c).Count; }
      }
      """);
    Assert.That(text, Does.Contain("fn either(s: Vec<i32>, c: bool) -> Vec<i32>").And.Contain("either(m, c)"), text);
  }

  private static string EmittedScript(string source) => RustCrates.ModuleText(RustCrates.Emit(JavaScriptFrontend.Import("runs.mjs", source).Module!));

  private static string[] ScriptProblems(string source) => [.. RustCrates.Check(JavaScriptFrontend.Import("runs.mjs", source).Module!).Select(problem => problem.Message)];

  private const string Methods = """
    class R {
      constructor() { /** @type {int32} */ this.k = 1; }
      /** @param {int32[]} data @returns {int32[]} */
      runs(data) {
        if (data.length === 0) return data;
        /** @type {int32[]} */
        const r = [];
        r.push(data[0] + this.k);
        return r;
      }
      /** @returns {int32} */
      count() {
        /** @type {int32[]} */
        const d = [];
        d.push(5);
        return this.runs(d)[0];
      }
    }
    OVERRIDE
    /** @returns {int32} */
    export function run() { return new R().count(); }
    """;

  /// <summary>A method only ever called directly takes the list as a function does (compression/delta.js, <c>_applyRLE</c>).</summary>
  [Test]
  public void AMethodCalledDirectly_TakesTheListTheCallerMovesIn() {
    var text = EmittedScript(Methods.Replace("OVERRIDE", ""));
    Assert.That(text, Does.Contain("pub fn runs(&self, data: Vec<").And.Contain("self.runs(d)"), text);
  }

  /// <summary>A method of a slot keeps the signature every override shares: the list is held by two variables, refused as before.</summary>
  [Test]
  public void AnOverriddenMethod_IsRefusedAsBefore()
    => Assert.That(ScriptProblems(Methods.Replace("OVERRIDE", """
      class Q extends R {
        /** @param {int32[]} data @returns {int32[]} */
        runs(data) { return data; }
      }
      """)), Has.Some.Contains("a collection held by two variables"));

}
