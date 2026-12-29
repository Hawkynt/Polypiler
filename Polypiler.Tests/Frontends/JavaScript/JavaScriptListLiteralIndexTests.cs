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
/// A literal of objects read where it stands (#3678): <c>[this][0]</c>, <c>[a, b][i]</c>, its length and its <c>indexOf</c>. The literal
/// is the list the inference makes of it, so the read is the element of that list, with the out-of-range rule of a list of objects
/// (<c>js-oob-read</c>) past its end. The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptListLiteralIndexTests {

  private const string Source = """
    class P {
      constructor(v) { /** @type {int32} */ this.v = v; }
      /** @param {int32} k @returns {int32} */
      t(k) { return k + this.v - this.v; }
      /** @returns {int32} */
      g() { return [this][0].t(1); }
    }
    export function self() { return new P(5).g(); }
    export function first() { const a = new P(1), b = new P(2); return [a, b][0].v; }
    export function second() { const a = new P(1), b = new P(2); return [a, b][1].v; }
    export function past() { const x = [new P(1), new P(2)][2]; return x ? x.v : -1; }
    export function local() { const l = [new P(1), new P(2)]; return l[1].v; }
    export function counted() { return [new P(1), new P(2)].length; }
    export function found() { const a = new P(1); return [new P(2), a].indexOf(a); }
    """;

  private static IrModule Imported() {
    var result = JavaScriptFrontend.Import("literal.mjs", Source);
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", result.Diagnostics));
    Assert.That(IrVerifier.Verify(result.Module!), Is.Empty);
    return result.Module!;
  }

  /// <summary>
  /// Happy path, boundaries and equivalence classes in the interpreter and in C#: the literal of the issue in a method, the first and
  /// the last element of two, one past the end, the literal in a local, and its length and indexOf where it stands.
  /// </summary>
  [TestCase("self", 1)]
  [TestCase("first", 1)]
  [TestCase("second", 2)]
  [TestCase("past", -1)]
  [TestCase("local", 2)]
  [TestCase("counted", 2)]
  [TestCase("found", 1)]
  public void TheInterpreterAndCSharp_ComputeWhatNodeComputes(string function, int expected) {
    var module = Imported();
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content, false);
    Assert.That(Convert.ToDouble(IrInterpreter.Call(module, function, [])), Is.EqualTo(expected));
    Assert.That(Convert.ToDouble(compiled.Method(function).Invoke(null, [])), Is.EqualTo(expected));
  }

  /// <summary>The literal where it stands is a list, as the one in a local is: no element is read from an array.</summary>
  [TestCase("second")]
  [TestCase("counted")]
  [TestCase("found")]
  public void TheLiteral_IsAList(string function) {
    var body = Imported().Functions.Single(each => each.Name == function).Body;
    Assert.That(IrTree.Nodes(body).OfType<IrCollection>().Any(collection => collection.Op == IrCollectionOp.ListOf), Is.True);
    Assert.That(IrTree.Nodes(body).OfType<IrIntrinsic>().Where(intrinsic => intrinsic.Op == IrIntrinsicOp.ArrayOf), Is.Empty);
  }

}
