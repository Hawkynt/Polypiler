using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.JavaScript;

/// <summary>
/// The absent elements of a list of objects (#3372): JavaScript reads <c>undefined</c> outside an Array and in its holes, and a store
/// past the end grows it. The import reads the null reference there where the module never tells null from undefined at the value,
/// grows the list with null references, and keeps the trap of the read where it does. The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptObjectListAbsentTests {

  private const string Source = """
    class Box { constructor(v) { /** @type {int32} */ this.v = v; } }
    const CACHE = [];
    /** @param {int32} m @returns {Box} */
    function cached(m) { const hit = CACHE[m]; if (hit) return hit; const made = new Box(m); CACHE[m] = made; return made; }
    export function cache() { return cached(3).v + cached(3).v + CACHE.length * 100; }
    export function far() { const a = []; a[5] = new Box(1); return a.length * 10 + (a[2] ? 1 : 0); }
    export function loose() { const a = [new Box(1)]; return a[2] == null; }
    export function negative() { const a = [new Box(1)]; return a[-1] ? 1 : 0; }
    export function last() { const a = [new Box(4)]; const x = a[0]; return x ? x.v : -1; }
    export function pastLast() { const a = [new Box(4)]; const x = a[1]; return x ? x.v : -1; }
    export function fraction() { const a = [new Box(4)]; const i = 0.5; const x = a[i]; return x ? x.v : -1; }
    export function undefinedTest() { const a = [new Box(1)]; return a[3] === undefined; }
    export function onLength() { const a = [new Box(1)]; a[1] = new Box(2); return a.length * 10 + a[1].v; }
    export function counted() { const a = [new Box(1), new Box(2)]; let n = 0; for (let i = 0; i < a.length; i++) n += a[i].v; return n; }
    """;

  private static IrModule Imported(string source) {
    var result = JavaScriptFrontend.Import("absent.mjs", source);
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", result.Diagnostics));
    Assert.That(IrVerifier.Verify(result.Module!), Is.Empty);
    return result.Module!;
  }

  /// <summary>
  /// Happy path, boundaries and equivalence classes in the interpreter and in C#: the cache of the issue, a store far past the end
  /// and a hole tested for truth, a loose comparison with null, an index below, on and just past the last element, a fraction, a
  /// strict comparison with undefined of elements never null, a store on the length and a loop the length bounds.
  /// </summary>
  [TestCase("cache", 406.0)]
  [TestCase("far", 60.0)]
  [TestCase("loose", true)]
  [TestCase("negative", 0.0)]
  [TestCase("last", 4)]
  [TestCase("pastLast", -1)]
  [TestCase("fraction", -1)]
  [TestCase("undefinedTest", true)]
  [TestCase("onLength", 22.0)]
  [TestCase("counted", 3.0)]
  public void TheInterpreterAndCSharp_ComputeWhatNodeComputes(string function, object expected) {
    var module = Imported(Source);
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content, false);
    Assert.That(Convert.ToDouble(IrInterpreter.Call(module, function, [])), Is.EqualTo(Convert.ToDouble(expected)));
    Assert.That(compiled.Method(function).Invoke(null, []), Is.EqualTo(IrInterpreter.Call(module, function, [])));
  }

  /// <summary>A read the length of the list proves inside is the element itself, with no test.</summary>
  [Test]
  public void AReadALoopBounds_IsNotGuarded() {
    var counted = Imported(Source).Functions.Single(function => function.Name == "counted");
    Assert.That(IrTree.Nodes(counted.Body).OfType<IrConditional>(), Is.Empty);
  }

  /// <summary>
  /// Error path: a strict comparison with null, typeof, and a strict comparison with undefined of elements that may be null tell the
  /// two apart; such a read keeps the trap outside the list, and inside it reads the element.
  /// </summary>
  [TestCase("const x = a[2]; return x === null;")]
  [TestCase("return a[2] !== null;")]
  [TestCase("const x = a[2]; return typeof x;")]
  [TestCase("a[0] = null; let x; x = a[2]; return x === undefined;")]
  public void AReadThatTellsUndefinedFromNull_KeepsTheTrap(string body) {
    var module = Imported("class Box { constructor(v) { /** @type {int32} */ this.v = v; } }\nexport function f() { const a = [new Box(1)]; " + body + " }");
    Assert.That(IrTree.Nodes(module.Functions.Single(function => function.Name == "f").Body).OfType<IrConditional>(), Is.Empty);
    Assert.That(() => IrInterpreter.Call(module, "f", []), Throws.Exception);
  }

  /// <summary>Boundary: a told read inside the list reads the element (node: false, then true).</summary>
  [TestCase("const x = a[0]; return x === null;", false)]
  [TestCase("a[0] = null; const x = a[0]; return x === null;", true)]
  public void AToldReadInsideTheList_ReadsTheElement(string body, bool expected) {
    var module = Imported("class Box { constructor(v) { /** @type {int32} */ this.v = v; } }\nexport function f() { const a = [new Box(1)]; " + body + " }");
    Assert.That(IrInterpreter.Call(module, "f", []), Is.EqualTo(expected));
  }

  /// <summary>Boundary of the holes: a store past the end of a list whose elements the module tells from null keeps the trap.</summary>
  [Test]
  public void AStorePastTheEnd_OfAToldList_Traps() {
    var module = Imported("""
      class Box { constructor(v) { /** @type {int32} */ this.v = v; } }
      export function f() { const a = []; a[2] = new Box(1); let n = 0; for (let i = 0; i < a.length; i++) if (a[i] === null) n++; return n; }
      """);
    Assert.That(() => IrInterpreter.Call(module, "f", []), Throws.Exception);
  }

  /// <summary>Equivalence class out of scope: an Array of numbers keeps the trap outside (caveat js-oob-read).</summary>
  [Test]
  public void AListOfNumbers_KeepsTheTrap() {
    var module = Imported("export function f() { const a = [1.5]; a.push(2.5); const x = a[3]; return x; }");
    Assert.That(() => IrInterpreter.Call(module, "f", []), Throws.Exception);
  }

}
