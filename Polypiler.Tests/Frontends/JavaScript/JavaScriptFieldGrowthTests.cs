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
/// The Array a field holds grows when it is written past its length (#2482), as ECMA-262 §10.4.2.1 grows any Array: enigma.js
/// stores <c>[]</c> into its rotor wirings and fills them by index in another method. A field is a list unless every write of
/// an element is proven inside every Array the file stores into it. The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptFieldGrowthTests {

  private const string Source = """
    class Rotors {
      constructor(n) { /** @type {string[]} */ this.names = []; this.fixed = new Array(4); this.zeros = []; this.given = [1, 2]; this.sized = new Array(3); this.n = n; this.setup(); }
      setup() {
        this.names = [];
        for (let i = 0; i < this.n; i++) this.names[i] = 'r' + i;
        for (let i = 0; i < 4; i++) this.fixed[i] = i * 3;
        this.zeros = [0, 0, 0];
        for (let i = 0; i < this.zeros.length; i++) this.zeros[i] = i + 1;
      }
      give() { this.given[2] = 9; return this.given.length; }
      put(n) { this.sized[n] = n; return this.sized.length; }
    }
    class Declared {
      items = [];
      fill(n) { for (let i = 0; i < n; i++) this.items[i] = i * i; return this.items.length; }
      skip() { this.items[1] = 1; return this.items.length; }
    }
    class Other {
      constructor() { this.a = []; this.b = [5, 6, 7]; }
      /** @param {Other} o */
      copy(o) { for (let i = 0; i < o.b.length; i++) this.a[i] = o.b[i]; return this.a.length; }
    }
    class Held {
      constructor() { this.cells = []; this.cells = [0, 0]; }
      /** @param {Held} o */
      clear(o) { const h = o; for (let i = 0; i < h.cells.length; i++) h.cells[i] = 1; return h.cells.length; }
    }
    class Mirror {
      constructor() { this.c = []; this.c = [0, 0]; }
      /** @param {Mirror} o */
      from(o) { for (let i = 0; i < o.c.length; i++) this.c[i] = o.c[i] + 1; return this.c.length; }
      /** @param {Mirror} p @param {Mirror} q */
      between(p, q) { for (let i = 0; i < p.c.length; i++) q.c[i] = 2; return q.c.length; }
    }
    export function names(n) { const r = new Rotors(n); return r.names.length * 100 + (n > 0 ? Number(r.names[n - 1].slice(1)) : 0); }
    export function fixedOnes(n) { const r = new Rotors(n); return r.fixed[3] * 1000 + r.zeros[2] * 100 + r.give() * 10 + r.put(n); }
    export function declared(n) { return new Declared().fill(n); }
    export function skipped(n) { return new Declared().skip() + n; }
    export function other(n) { const o = new Other(); return o.copy(o) * 10 + n; }
    export function held(n) { return new Held().clear(new Held()) + n; }
    export function mirror(n) { const m = new Mirror(); return m.from(new Mirror()) * 10 + m.between(m, new Mirror()) + n; }
    """;

  private static ImportResult _imported = null!;
  private static GeneratedCSharp _compiled = null!;

  [OneTimeSetUp]
  public static void Import() {
    _imported = JavaScriptFrontend.Import("fields.mjs", Source);
    Assert.That(_imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", _imported.Diagnostics));
    Assert.That(IrVerifier.Verify(_imported.Module!), Is.Empty);
    _compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(_imported.Module!, CSharpProfile.Default)[0].Content, false);
  }

  /// <summary>
  /// Happy path, boundaries and equivalence classes: <c>[]</c> stored again and filled by index from none to three elements,
  /// a write at a literal index at the length of a field, a field a declaration gives <c>[]</c>, a field filled up to the length
  /// of another field, and fields filled up to their own length or of another object; a write that leaves a hole grows the
  /// field with it (#2732).
  /// </summary>
  [TestCase("names", 0.0, 0.0)]
  [TestCase("names", 1.0, 100.0)]
  [TestCase("names", 3.0, 302.0)]
  [TestCase("fixedOnes", 0.0, 9333.0)]
  [TestCase("fixedOnes", 2.0, 9333.0)]
  [TestCase("declared", 0.0, 0.0)]
  [TestCase("declared", 3.0, 3.0)]
  [TestCase("skipped", 0.0, 2.0)]
  [TestCase("other", 0.0, 30.0)]
  [TestCase("held", 1.0, 3.0)]
  [TestCase("mirror", 1.0, 23.0)]
  public void FieldWrittenPastItsLength_Grows(string function, double argument, double expected) {
    Assert.That(Convert.ToDouble(IrInterpreter.Call(_imported.Module!, function, [argument])), Is.EqualTo(expected));
    Assert.That(Convert.ToDouble(_compiled.Method(function).Invoke(null, [argument])), Is.EqualTo(expected));
  }

  /// <summary>
  /// Equivalence classes: a field whose writes are proven inside - up to a literal no greater than its length, up to its own length
  /// read of <c>this</c> or of the variable written - stays an array, and so does one only ever made with elements and written at an
  /// index nothing bounds; one made empty and written at an index nothing bounds, up to the length of another field or of another
  /// object, or one written at a literal index past its length is a list.
  /// </summary>
  [TestCase("Rotors", "fixed", false)]
  [TestCase("Rotors", "zeros", false)]
  [TestCase("Rotors", "sized", false)]
  [TestCase("Held", "cells", false)]
  [TestCase("Other", "b", false)]
  [TestCase("Rotors", "names", true)]
  [TestCase("Rotors", "given", true)]
  [TestCase("Declared", "items", true)]
  [TestCase("Other", "a", true)]
  [TestCase("Mirror", "c", true)]
  public void FieldArray_IsAListWhereItGrows(string type, string field, bool list) {
    var declared = _imported.Module!.Types.OfType<IrClassType>().Single(candidate => candidate.Name == type).Fields.Single(candidate => candidate.Name == field).Type;
    Assert.That((declared.IsList, declared.IsArray), Is.EqualTo((list, !list)));
  }

  /// <summary>Error path: a write past the end of a field only ever made with elements, which JavaScript grows, traps.</summary>
  [TestCase("fixedOnes", 3.0)]
  public void WritePastAFilledField_Traps(string function, double argument)
    => Assert.That(() => IrInterpreter.Call(_imported.Module!, function, [argument]), Throws.InstanceOf<IrTrapException>());

}
