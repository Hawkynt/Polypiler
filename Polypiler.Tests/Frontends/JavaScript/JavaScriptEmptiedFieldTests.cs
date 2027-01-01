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
/// A field a method makes empty and fills past its length grows as the Array does (#2634), where the constructor first gives
/// it <c>null</c>, <c>undefined</c> or <c>void 0</c>: none of them makes an Array, so only the Arrays the field holds bound the
/// write. The empty Array may come through a local, <c>const a = []; this.v = a</c>. The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptEmptiedFieldTests {

  private const string Source = """
    export class Literal {
      constructor() { this.v = null; }
      /** @param {number} n @returns {number} */
      fill(n) { this.v = []; for (let i = 0; i < n; i++) this.v[i] = i * 3 + 0.5; let s = 0; for (let i = 0; i < this.v.length; i++) s += this.v[i]; return s; }
    }
    export class Aliased {
      constructor() { this.v = undefined; }
      /** @param {number} n @returns {number} */
      fill(n) { const a = []; this.v = a; for (let i = 0; i < n; i++) this.v[i] = i * 3 + 0.5; let s = 0; for (let i = 0; i < this.v.length; i++) s += this.v[i]; return s; }
    }
    export class Constructed {
      constructor() { this.v = void 0; }
      /** @param {number} n @returns {number} */
      fill(n) { this.v = new Array(); for (let i = 0; i < n; i++) this.v[i] = i * 3 + 0.5; let s = 0; for (let i = 0; i < this.v.length; i++) s += this.v[i]; return s; }
    }
    export class Sized {
      constructor() { this.v = null; }
      /** @param {number} n @returns {number} */
      fill(n) { this.v = [0, 0, 0]; for (let i = 0; i < this.v.length; i++) this.v[i] = i + n; return this.v[0] + this.v[1] + this.v[2]; }
    }
    /** @param {number} n @returns {number} */
    export function literal(n) { return new Literal().fill(n); }
    /** @param {number} n @returns {number} */
    export function aliased(n) { return new Aliased().fill(n); }
    /** @param {number} n @returns {number} */
    export function constructed(n) { return new Constructed().fill(n); }
    /** @param {number} n @returns {number} */
    export function sized(n) { return new Sized().fill(n); }
    /** @param {number} n @returns {number} */
    export function local(n) { let v = null; v = []; for (let i = 0; i < n; i++) v[i] = i * 3 + 0.5; let s = 0; for (let i = 0; i < v.length; i++) s += v[i]; return s; }
    """;

  private static ImportResult _imported = null!;
  private static GeneratedCSharp _compiled = null!;

  [OneTimeSetUp]
  public static void Import() {
    _imported = JavaScriptFrontend.Import("emptied.mjs", Source);
    Assert.That(_imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", _imported.Diagnostics));
    Assert.That(IrVerifier.Verify(_imported.Module!), Is.Empty);
    _compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(_imported.Module!, CSharpProfile.Default)[0].Content, false);
  }

  /// <summary>
  /// Happy path, boundaries and equivalence classes: the example of #2634 at n = 3, nothing written at n = 0 and one element at
  /// n = 1; the field made empty by <c>[]</c>, through a local and by <c>new Array()</c>, and a local given <c>null</c> first.
  /// </summary>
  [TestCase("literal", 0.0, 0.0)]
  [TestCase("literal", 1.0, 0.5)]
  [TestCase("literal", 3.0, 10.5)]
  [TestCase("aliased", 0.0, 0.0)]
  [TestCase("aliased", 3.0, 10.5)]
  [TestCase("constructed", 1.0, 0.5)]
  [TestCase("constructed", 3.0, 10.5)]
  [TestCase("local", 0.0, 0.0)]
  [TestCase("local", 3.0, 10.5)]
  [TestCase("sized", 2.0, 9.0)]
  public void FieldEmptiedInAMethod_GrowsAsNodeDoes(string function, double argument, double expected) {
    Assert.That(Convert.ToDouble(IrInterpreter.Call(_imported.Module!, function, [argument])), Is.EqualTo(expected));
    Assert.That(Convert.ToDouble(_compiled.Method(function).Invoke(null, [argument])), Is.EqualTo(expected));
  }

  /// <summary>
  /// Equivalence classes: a field given an absent value and then an empty Array is a list; one given an absent value and then
  /// three elements, written only up to its own length, stays an array.
  /// </summary>
  [TestCase("Literal", true)]
  [TestCase("Aliased", true)]
  [TestCase("Constructed", true)]
  [TestCase("Sized", false)]
  public void FieldGivenAnAbsentValueFirst_IsAListWhereItGrows(string type, bool list) {
    var declared = _imported.Module!.Types.OfType<IrClassType>().Single(candidate => candidate.Name == type).Fields.Single(candidate => candidate.Name == "v").Type;
    Assert.That((declared.IsList, declared.IsArray), Is.EqualTo((list, !list)));
  }

}
