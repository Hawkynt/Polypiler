using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.Verification.Runners;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;

namespace Polypiler.Tests.Acceptance.Rust;

/// <summary>
/// A field's array a method gives back, written by its caller, built by <c>rustc</c> (#4119): the write reaches the field, which
/// JavaScript and .NET share with the caller, as node gives it.
/// </summary>
[TestFixture, Category("Acceptance"), Category("EndToEnd")]
[Layer("rust")]
public sealed class RustReturnedFieldArrayTests {

  private const string Source = """
    class C {
      constructor() { this.n = 0; this.keep = [5, 6, 7]; }
      r() { this.n++; return this.keep; }
    }
    /** @returns {int32} */
    export function set() { const c = new C(); const d = c; d.r()[1] = 9; return c.keep[1] * 10 + c.n; }
    /** @returns {int32} */
    export function held() { const c = new C(); const d = c; const l = d.r(); l[1] = 9; l[2] = l[1] + 1; return c.keep[1] * 100 + c.keep[2] * 10 + c.n; }
    /** @returns {int32} */
    export function filled() { const c = new C(); const d = c; d.r().fill(4); return c.keep[0] * 100 + c.keep[2] * 10 + c.n; }
    """;

  [Test]
  public async Task AFieldsArrayACallerWrites_IsTheFieldsArray() {
    var module = JavaScriptFrontend.Import("returned.mjs", Source).Module!;
    PrototypeCall[] calls = [new("set", []), new("held", []), new("filled", [])];
    var expected = System.Array.ConvertAll(calls, call => PrototypeFixture.InterpretedOutcome(module, call));
    Assert.That(expected, Is.EqualTo(new[] { "91", "1001", "441" }), "what node gives");
    Assert.That(await RustRun.OutcomesAsync(module, calls, OverflowChecks.Panic), Is.EqualTo(expected));
  }

  private const string Property = """
    public sealed class K {
      private readonly int[] _key = { 1, 2 };
      public int[] Key => _key;
      public int First() => _key[0];
    }
    public static class S {
      public static int Run() { var k = new K(); k.Key[0] = 9; var h = k.Key; h[1] = 7; return k.First() * 10 + h[1]; }
    }
    """;

  /// <summary>A C# property that gives back its field's array, written through the property and through a variable: 97, as .NET gives.</summary>
  [Test]
  public async Task ACSharpPropertyWhoseArrayACallerWrites_IsTheFieldsArray() {
    var module = PrototypeFixture.Import("Key.cs", Property);
    PrototypeCall[] calls = [new("Run", [])];
    var expected = System.Array.ConvertAll(calls, call => PrototypeFixture.InterpretedOutcome(module, call));
    Assert.That(expected, Is.EqualTo(new[] { "97" }), "what .NET gives");
    Assert.That(await RustRun.OutcomesAsync(module, calls, OverflowChecks.Panic), Is.EqualTo(expected));
  }

}
