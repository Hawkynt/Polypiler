using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Objects;

/// <summary>
/// Constructor functions that give each instance its methods, <c>this.m = function (…) { … }</c>, and those an object holds, which
/// <c>new</c> calls by their path (#2521): the <c>_BitStream</c> of OpCodes, which nine compression coders write their bits
/// through. The expected values are node's.
/// </summary>
[TestFixture]
[NonParallelizable]
public sealed class JavaScriptConstructorMethodTests {

  private const string Counter = """
    /** @param {int32} start */
    function Counter(start) {
      /** @type {int32} */
      this.n = start;
      /** @returns {int32} */
      this.next = function() { this.n += 1; return this.n; };
      /** @returns {int32} */
      this.first = function() { return start; };
      this.add = function(k) { this.n += k === undefined ? 10 : k; return this.n; };
    }
    /** @param {int32} s @returns {int32} */
    export function f(s) { const c = new Counter(s); c.next(); c.add(); c.add(2); return c.next() * 100 + c.first(); }
    """;

  private const string Ops = """
    const Ops = {
      /** @param {uint8[]} init @returns {Bits} */
      Make: function(init) { return new Ops.Bits(init); },
      Bits: function(init) {
        /** @type {int32} */
        this.count = 0;
        /** @type {uint8[]} */
        this.bytes = [];
        if (init && init.length > 0) { this.bytes = init.slice(); this.count = init.length * 8; }
        /** @param {uint32} b @param {int32} times @returns {void} */
        this.put = function(b, times) { const k = times === undefined ? 1 : times; for (let i = 0; i < k; ++i) { this.bytes.push(b & 0xFF); this.count += 8; } };
        /** @returns {int32} */
        this.size = function() { return this.count; };
        this.debug = function() { return { text: 'x' + this.count }; };
      }
    };
    module.exports = Ops;
    """;

  private const string Coder = """
    const Ops = require('./ops.js');
    class Coder {
      constructor() { this.inputBuffer = []; }
      /** @param {uint8[]} data */
      Feed(data) { for (const b of data) this.inputBuffer.push(b); }
      /** @returns {int32} */
      Result() {
        const s = Ops.Make(); s.put(1); s.put(2, 3);
        const t = Ops.Make(this.inputBuffer); t.put(3);
        const u = new Ops.Bits([9]);
        return s.size() + t.size() * 100 + u.size() * 10000 + t.bytes[t.bytes.length - 1];
      }
    }
    /** @param {int32} n @returns {int32} */
    function run(n) { const c = new Coder(); const d = []; for (let i = 0; i < n; ++i) d.push(i + 1); c.Feed(d); return c.Result(); }
    module.exports = { run };
    """;

  private static readonly string _root = Path.Combine(Path.GetTempPath(), "polypiler-constructor-methods");

  private static string At(string name) => Path.Combine(_root, name);

  private static ImportResult Import(string entry, params (string Name, string Text)[] files) {
    var all = files.ToDictionary(file => At(file.Name), file => file.Text);
    return JavaScriptFrontend.Import(At(entry), all[At(entry)], null, path => all.GetValueOrDefault(path));
  }

  private static IrModule Imported(ImportResult result) {
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", result.Diagnostics));
    Assert.That(IrVerifier.Verify(result.Module!), Is.Empty);
    return result.Module!;
  }

  private static IrModule _counter = null!;
  private static GeneratedCSharp _counted = null!;
  private static IrModule _coder = null!;
  private static GeneratedCSharp _coded = null!;

  [OneTimeSetUp]
  public static void ImportBoth() {
    _counter = Imported(JavaScriptFrontend.Import("counter.mjs", Counter));
    _counted = GeneratedCSharp.Compile(LegalizedCSharp.Emit(_counter, CSharpProfile.Default)[0].Content, false);
    _coder = Imported(Import("main.js", ("main.js", Coder), ("ops.js", Ops)));
    _coded = GeneratedCSharp.Compile(LegalizedCSharp.Emit(_coder, CSharpProfile.Default)[0].Content, false);
  }

  private static double Run(IrModule module, GeneratedCSharp compiled, string function, int argument) {
    var interpreted = Convert.ToDouble(IrInterpreter.Call(module, function, [argument]));
    Assert.That(Convert.ToDouble(compiled.Method(function).Invoke(null, [argument])), Is.EqualTo(interpreted));
    return interpreted;
  }

  /// <summary>
  /// Happy path and equivalence classes: a constructor function of the module gives each instance a method, which is one of the
  /// class, and a function that reads a parameter of the constructor, which stays the function value of a field; a method without
  /// JSDoc called once with its parameter left out.
  /// </summary>
  [TestCase(0, 1400.0)]
  [TestCase(5, 1905.0)]
  public void ConstructorFunction_GivesItsMethods(int start, double expected) {
    var counter = _counter.Types.OfType<IrClassType>().Single(type => type.Name == "Counter");
    Assert.That(counter.Methods.Select(method => method.Name), Has.Member("next"));
    Assert.That(counter.Fields.Single(field => field.Name == "first").Type.IsFunction, Is.True);
    Assert.That(Run(_counter, _counted, "f", start), Is.EqualTo(expected));
  }

  /// <summary>
  /// Equivalence class and boundaries: the constructor function an object of a required file holds, made by its path from a
  /// function of that file and from the entry file, of no bytes and of the bytes fed; a method called with a parameter left out;
  /// the method nothing names, which builds a record of strings, left out.
  /// </summary>
  [TestCase(0, 80835.0)]
  [TestCase(1, 81635.0)]
  [TestCase(3, 83235.0)]
  public void ConstructorFunctionOfAnObject_IsAClass(int count, double expected) {
    var bits = _coder.Types.OfType<IrClassType>().Single(type => type.Name == "Bits");
    Assert.That(bits.Methods.Select(method => method.Name), Is.EquivalentTo(new[] { "put", "size" }));
    Assert.That(Run(_coder, _coded, "run", count), Is.EqualTo(expected));
  }

  /// <summary>Error path: a function of an object that a <c>new</c> calls but that assigns nothing of <c>this</c> stays refused by name.</summary>
  [Test]
  public void FunctionOfAnObjectWithoutThis_IsRefused()
    => Assert.That(Import("er.js", ("er.js", """
      const Ops = { Thing: function(x) { return x + 1; } };
      /** @param {int32} n @returns {int32} */
      function f(n) { const t = new Ops.Thing(n); return n; }
      module.exports = { f };
      """)).Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.EqualTo("'new Ops.Thing' is not supported yet"));

}
