using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.JavaScript;

namespace Polypiler.Tests.Backends.Rust;

/// <summary>
/// A list variable given the list another variable holds, <c>let kmaterial = k;</c> (block/kalyna.js) or one of two,
/// <c>const source = inverse ? a : b;</c> (modes/ffx.js): where the function changes neither and the elements are values,
/// the variable takes a copy, which nobody can tell from the one list .NET has (#2669); otherwise it stays refused.
/// </summary>
[TestFixture]
public sealed class CollectionCopyEmitTests {

  private const string Source = """
    /** @param {BigInt[]} l @returns {BigInt} */
    function sum(l) { let s = 0n; for (let i = 0; i < l.length; i++) s += l[i]; return s; }
    /** @param {int32} k @returns {number} */
    export function f(k) {
      const a = [BigInt(k), 2n];
      const b = [3n, BigInt(k) * 2n];
      let total = 0n;
      for (let r = 0; r < 3; r++) {
        TAKE;
        CHANGE;
        total += sum(c) + sum(a);
      }
      return Number(total);
    }
    """;

  private static string Shape(string take, string change) => Source.Replace("TAKE", take, System.StringComparison.Ordinal).Replace("CHANGE", change, System.StringComparison.Ordinal);

  [TestCase("let c = a; if (r % 2 !== 0) c = b", "total += BigInt(a.length)", Description = "a variable, then another (kalyna)")]
  [TestCase("const c = r % 2 !== 0 ? a : b", "total += BigInt(a.length)", Description = "one of two (ffx)")]
  public void AListNobodyChanges_IsCopied(string take, string change) {
    var module = JavaScriptFrontend.Import("copy.mjs", Shape(take, change)).Module!;
    Assert.That(RustCrates.Check(module), Is.Empty);
    Assert.That(RustCrates.ModuleText(RustCrates.Emit(module)), Does.Contain(".clone()"));
  }

  [TestCase("let c = a; if (r % 2 !== 0) c = b", "c.push(1n)", Description = "the copy changed")]
  [TestCase("let c = a; if (r % 2 !== 0) c = b", "a.push(1n)", Description = "the original changed")]
  [TestCase("const c = r % 2 !== 0 ? a : b", "b[0] = 3n", Description = "one of two changed")]
  public void AListOneOfTheTwoChanges_IsRefused(string take, string change) {
    var module = JavaScriptFrontend.Import("copy.mjs", Shape(take, change)).Module!;
    Assert.That(RustCrates.Check(module).Select(problem => problem.Message), Has.Some.Contain("cannot be expressed in Rust"));
  }

}
