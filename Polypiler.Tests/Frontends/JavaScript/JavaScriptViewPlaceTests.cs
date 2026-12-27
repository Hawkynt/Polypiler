using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.JavaScript;

/// <summary>
/// Places that typed arrays and views reach (#2839): a local, a field and a parameter JSDoc states as <c>uint8[]</c> are views, and a
/// typed array stored there is the view of all of it, which aliases it as JavaScript does. A view a field keeps enters the constructor
/// as the memory the field is. The expected values are node's (22.23.3).
/// </summary>
[TestFixture]
public sealed class JavaScriptViewPlaceTests {

  private const string Source = """
    class Root {
      /** @param {uint8[]} root @param {boolean} ok */
      constructor(root, ok) {
        /** @type {uint8[]} */
        this.root = root;
        this.ok = ok;
      }
    }
    /** @param {int32} k @returns {int32} */
    export function local(k) {
      const state = new Uint8Array([1, 2, 3, k]);
      /** @type {uint8[]} */
      const tag = state.subarray(1, 3);
      /** @type {uint8[]} */
      let root = new Uint8Array(2);
      if (k > 2) root = state.subarray(2);
      root[0] = 9;
      return tag[0] * 1000 + tag[1] * 100 + state[2] * 10 + root.length;
    }
    /** @param {int32} k @returns {int32} */
    export function field(k) {
      const tree = new Uint8Array([4, 5, 6, k]);
      const r = new Root(tree.subarray(2), true);
      const s = new Root(new Uint8Array(1), false);
      r.root[0] = 7;
      return r.root[1] * 1000 + tree[2] * 100 + r.root.length * 10 + s.root.length;
    }
    /** @param {uint8[]} body @returns {int32} */
    function decode(body) { let s = 0; for (let i = 0; i < body.length; ++i) s = s * 10 + body[i]; body[0] = 0; return s; }
    /** @param {int32} k @returns {int32} */
    export function stated(k) {
      const c = new Uint8Array([1, 2, k]);
      const a = decode(c.subarray(1)) * 1000 + decode(new Uint8Array([4, 5]));
      return a * 10 + c[1];
    }
    """;

  private static readonly Lazy<ImportResult> _imported = new(() => JavaScriptFrontend.Import("m.mjs", Source));

  private static IrModule Module {
    get {
      Assert.That(_imported.Value.Module, Is.Not.Null, string.Join("; ", _imported.Value.Diagnostics));
      Assert.That(IrVerifier.Verify(_imported.Value.Module!), Is.Empty);
      return _imported.Value.Module!;
    }
  }

  private static readonly Lazy<GeneratedCSharp> _compiled = new(() => GeneratedCSharp.Compile(LegalizedCSharp.Emit(Module, CSharpProfile.Default)[0].Content, false));

  private static void AssertResult(string function, int argument, double expected) {
    Assert.That(Convert.ToDouble(IrInterpreter.Call(Module, function, [argument])), Is.EqualTo(expected), "interpreted");
    Assert.That(Convert.ToDouble(_compiled.Value.Method(function).Invoke(null, [argument])), Is.EqualTo(expected), "C#");
  }

  /// <summary>Happy path and boundaries: a stated local made a view, and one a typed array and a view reach, written through.</summary>
  [TestCase(0, 2332)]
  [TestCase(3, 2992)]
  [TestCase(255, 2992)]
  public void ALocalTypedArraysAndViewsReach_IsAView(int k, double node) => AssertResult("local", k, node);

  /// <summary>Equivalence class: a field a view and a typed array reach keeps memory, and its constructor takes it.</summary>
  [TestCase(0, 721)]
  [TestCase(3, 3721)]
  [TestCase(255, 255721)]
  public void AFieldTypedArraysAndViewsReach_KeepsMemory(int k, double node) {
    AssertResult("field", k, node);
    Assert.That(Module.Functions.SelectMany(function => function.Parameters).Where(parameter => parameter.Name == "root").Select(parameter => parameter.Type.IsMemory),
      Is.Not.Empty.And.All.True);
  }

  /// <summary>Equivalence class: a private parameter JSDoc states as uint8[] that a view and a typed array reach is a view, written through.</summary>
  [TestCase(0, 200450)]
  [TestCase(3, 230450)]
  [TestCase(255, 2750450)]
  public void AStatedArrayParameterTypedArraysAndViewsReach_IsAView(int k, double node) {
    AssertResult("stated", k, node);
    Assert.That(Module.Functions.Single(function => function.Name == "decode").Parameters[0].Type.IsView, Is.True);
  }
}
