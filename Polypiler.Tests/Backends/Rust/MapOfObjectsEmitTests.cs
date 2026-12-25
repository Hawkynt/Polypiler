using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Backends.Rust;

/// <summary>
/// A module-level map of objects used as a cache by a string key, <c>KEY_PAIR_CACHE.get(key)</c> and
/// <c>KEY_PAIR_CACHE.set(key, new RabinKeyPair(..))</c> (asymmetric/rabin.js, lwe-signature.js, mayo.js, #3188): the map holds
/// the objects' <c>Rc</c>s, a lookup gives the <c>Option</c> of a clone, absent as null.
/// </summary>
[TestFixture]
public sealed class MapOfObjectsEmitTests {

  private static string Source(string extra) => """
    class Pair {
      /** @param {int32} a @param {int32} b */
      constructor(a, b) {
        /** @type {int32} */
        this.a = a;
        /** @type {int32} */
        this.b = b;
      }
    }
    const CACHE = new Map();
    /** @param {int32} n @returns {Pair} */
    function make(n) {
      const key = "k" + n;
      const cached = CACHE.get(key);
      if (cached) return cached;
      const made = new Pair(n, n * 2);
      CACHE.set(key, made);
      EXTRA
      return made;
    }
    /** @param {int32} n @returns {int32} */
    export function f(n) { const p = make(n); const q = make(n); const r = make(n + 1); return p.a + q.b * 10 + r.a * 100 + (p === q ? 1000 : 0); }
    """.Replace("EXTRA", extra, System.StringComparison.Ordinal);

  [TestCase("", TestName = "AMapOfObjectsUsedAsACache_HoldsTheirRcs")]
  [TestCase("CACHE.delete(\"none\");", TestName = "AMapOfObjectsAKeyIsDeletedFrom_HoldsTheirRcs")]
  public void Cache(string extra) {
    var module = JavaScriptFrontend.Import("cache.mjs", Source(extra)).Module!;
    Assert.That(RustCrates.Check(module), Is.Empty);
    var text = RustCrates.ModuleText(RustCrates.Emit(module));
    Assert.That(text, Does.Contain("Vec<Result<(Vec<u16>, Rc<Pair>), u32>>"));
    Assert.That(text, Does.Contain("ply_map_get("));
  }

  [Test]
  public void AMapOfObjectsThatHoldsNull_FlattensItsLookup() {
    var module = JavaScriptFrontend.Import("cache.mjs", Source("CACHE.set(\"none\", null);")).Module!;
    Assert.That(RustCrates.Check(module), Is.Empty);
    Assert.That(RustCrates.ModuleText(RustCrates.Emit(module)), Does.Contain(".flatten()"));
  }

  private static string Tried(string extra) => $$"""
    #nullable disable
    using System.Collections.Generic;
    namespace Demo;
    public sealed class Item {
      public int Value;
      public Item(int value) { this.Value = value; }
    }
    public static class Snippet {
      public static int F(int key) {
        var map = new Dictionary<long, Item>();
        map.Add(1, new Item(4));
        {{extra}}
        if (!map.TryGetValue(key, out var item))
          return -1;
        return item == null ? -2 : item.Value;
      }
    }
    """;

  [Test]
  public void AnObjectTryGetValueFindsInAMapThatHoldsNoNull_IsTheSomeOfItsRc() {
    var module = PrototypeFixture.Import("Snippet.cs", Tried(""));
    Assert.That(RustCrates.Check(module), Is.Empty);
    Assert.That(RustCrates.ModuleText(RustCrates.Emit(module)), Does.Contain("item = Some(ply_map_get(&map, &t1).expect(\"KeyNotFound\"));"));
  }

  [Test]
  public void AnObjectTryGetValueFindsInAMapThatHoldsNull_IsTheOptionTheMapHolds() {
    var module = PrototypeFixture.Import("Snippet.cs", Tried("map.Add(2, null);"));
    Assert.That(RustCrates.Check(module), Is.Empty);
    Assert.That(RustCrates.ModuleText(RustCrates.Emit(module)), Does.Contain("item = ply_map_get(&map, &t1).expect(\"KeyNotFound\");"));
  }

  [Test]
  public void AMapKeyedByObjects_IsRefused() {
    var source = """
      class Pair { constructor() { /** @type {int32} */ this.a = 1; } }
      const CACHE = new Map();
      /** @param {int32} n @returns {int32} */
      export function f(n) { const p = new Pair(); CACHE.set(p, n); return CACHE.get(p); }
      """;
    // Either the frontend keeps such a map from the IR or the Rust backend names it.
    var imported = JavaScriptFrontend.Import("cache.mjs", source);
    var problems = imported.Module is { } module ? RustCrates.Check(module).Select(problem => problem.Message).ToArray() : [.. imported.Diagnostics.Select(diagnostic => diagnostic.Message)];
    Assert.That(problems, Is.Not.Empty);
  }

}
