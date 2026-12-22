using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.BigInt;

/// <summary>
/// <c>++</c> and <c>--</c> of a field of BigInts (#2678), as <c>random/chacha.js</c> steps its block counter: the field adds or
/// subtracts 1n. What the interpreter computes and what C# compiles and runs; the expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptBigIntFieldStepTests {

  private const string Counter = """
    class C {
      constructor() { this.n = 0n; }
      up() { this.n++; this.n++; this.n--; }
      down() { this.n--; }
    }
    /** @param {number} r @param {number} d @returns {string} */
    export function f(r, d) { const c = new C(); for (let i = 0; i < r; i++) c.up(); for (let i = 0; i < d; i++) c.down(); c.n = c.n * (1n << 70n) + 1n; c.up(); return c.n.toString(); }
    """;

  /// <summary>Happy path, boundaries and equivalence classes: steps up, down below zero, and beyond 64 bits.</summary>
  [TestCase(3.0, 0.0, "3541774862152233910274")]
  [TestCase(0.0, 2.0, "-2361183241434822606846")]
  [TestCase(1.0, 1.0, "2")]
  public void AFieldOfBigInts_IsSteppedBy1n(double r, double d, string node) {
    var imported = JavaScriptFrontend.Import("counter.mjs", Counter, null);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    var module = imported.Module!;
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    Assert.That(IrInterpreter.Call(module, "f", [r, d]), Is.EqualTo(node));
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content, false);
    Assert.That(compiled.Method("f").Invoke(null, [r, d]), Is.EqualTo(node));
  }

  /// <summary>Error path: a step of a field of strings stays refused by name.</summary>
  [Test]
  public void AStepOfAStringField_StaysRefused()
    => Assert.That(JavaScriptFrontend.Import("counter.mjs", "class S { constructor() { this.t = 'a'; } go() { this.t++; } }\n/** @returns {number} */\nexport function g() { const s = new S(); s.go(); return 1; }\n", null)
      .Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains("++ of the field t of the type"));
}
