using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Collections;

/// <summary>
/// <c>concat</c> of a parameter JSDoc states as <c>T[]</c> that no call of the file decides (#2665), as <c>hash/siphash.js</c>
/// buffers what <c>Feed</c> is given: the argument is joined as an Array, its elements after the receiver's, to an Array or
/// to a list; a typed array by its value, which JavaScript appends as one element, stays refused. The compiled C# is driven as
/// the harness drives the class; the expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptConcatStatedParameterTests {

  private const string Buffers = """
    export class H {
      constructor() {
        /** @type {uint8[]} */
        this.buf = [];
      }
      /** @param {uint8[]} data */
      Feed(data) { this.buf = this.buf.concat(data); }
      /** @param {uint8[]} data */
      FeedTwo(data) { this.buf = this.buf.concat(data, [7]); }
      /** @returns {number} */
      Result() { let s = 0; for (let i = 0; i < this.buf.length; i++) s += this.buf[i] * (i + 1); return s + this.buf.length * 1000; }
    }
    export class L {
      constructor() { this.buf = []; }
      /** @param {number} v */
      Add(v) { this.buf.push(v); }
      /** @param {uint8[]} data */
      Feed(data) { this.buf = this.buf.concat(data); }
      /** @returns {number} */
      Result() { let s = 0; for (let i = 0; i < this.buf.length; i++) s += this.buf[i] * (i + 1); return s + this.buf.length * 1000; }
    }
    """;

  private static GeneratedCSharp Compiled() {
    var imported = JavaScriptFrontend.Import("buffers.mjs", Buffers, null);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    Assert.That(IrVerifier.Verify(imported.Module!), Is.Empty);
    return GeneratedCSharp.Compile(LegalizedCSharp.Emit(imported.Module!, CSharpProfile.Default)[0].Content, false);
  }

  private static double Result(object instance) => Convert.ToDouble(instance.GetType().GetMethod("Result")!.Invoke(instance, []));

  /// <summary>Happy path, boundaries and equivalence classes: an Array joined with the parameter, with an empty one, and with it and an Array.</summary>
  [Test]
  public void AStatedParameter_IsJoinedToAnArray() {
    var type = Compiled().Type("H");
    var buffer = Activator.CreateInstance(type)!;
    type.GetMethod("Feed")!.Invoke(buffer, [new byte[] { 1, 2, 3 }]);
    type.GetMethod("Feed")!.Invoke(buffer, [Array.Empty<byte>()]);
    type.GetMethod("FeedTwo")!.Invoke(buffer, [new byte[] { 4 }]);
    Assert.That(Result(buffer), Is.EqualTo(5065.0));
  }

  /// <summary>Boundary: only an empty parameter joined leaves the Array empty.</summary>
  [Test]
  public void AnEmptyStatedParameter_LeavesTheArrayEmpty() {
    var type = Compiled().Type("H");
    var buffer = Activator.CreateInstance(type)!;
    type.GetMethod("Feed")!.Invoke(buffer, [Array.Empty<byte>()]);
    Assert.That(Result(buffer), Is.EqualTo(0.0));
  }

  /// <summary>Equivalence class: a list joined with the parameter.</summary>
  [Test]
  public void AStatedParameter_IsJoinedToAList() {
    var type = Compiled().Type("L");
    var buffer = Activator.CreateInstance(type)!;
    type.GetMethod("Add")!.Invoke(buffer, [5.0]);
    type.GetMethod("Feed")!.Invoke(buffer, [new byte[] { 1, 2 }]);
    Assert.That(Result(buffer), Is.EqualTo(3013.0));
  }

  /// <summary>Error path: a typed array by its value, which concat appends as one element, stays refused by name.</summary>
  [Test]
  public void ATypedArrayByItsValue_StaysRefused()
    => Assert.That(JavaScriptFrontend.Import("buffers.mjs", "/** @returns {number} */\nexport function g() { return [1].concat(new Uint8Array(2)).length; }\n", null)
      .Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains("concat of int32[] with uint8[]"));
}
