using System;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.JavaScript;

/// <summary>
/// Reads before assignment that JavaScript throws on (#2659): a switch section that ends in <c>throw</c> leaves the switch, as
/// <c>random/lagged-fibonacci.js</c> picks its lags, and an array or an object declared without a value and read only as the object
/// of a member starts as null, so the path that leaves it unassigned traps where node throws a TypeError, as <c>hash/fugue.js</c>
/// picks its initial value. The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptThrowingReadTests {

  private const string Switch = """
    /** @param {number} k @returns {number} */
    export function f(k) {
      let a, b;
      switch (k) {
        case 1: a = 5; b = 2; break;
        case 2: a = 7; b = 3; break;
        default: throw new Error('no lags');
      }
      return a * 10 + b;
    }
    """;

  private const string Picked = """
    const T1 = [1, 2, 3];
    const T2 = [4, 5];
    class P { constructor() { this.v = 9; } }
    /** @param {number} k @returns {number} */
    export function f(k) {
      /** @type {uint32[]} */
      let t;
      if (k === 1) t = T1;
      else if (k === 2) t = T2;
      return t.length * 10 + t[0];
    }
    /** @param {number} k @returns {number} */
    export function g(k) {
      let p;
      if (k > 0) p = new P();
      return p.v;
    }
    /** @param {number} k @returns {number} */
    export function h(k) {
      /** @type {uint32[]} */
      let t;
      if (k > 0) t = T1; else t = T2;
      return t.length;
    }
    """;

  private static IrModule Imported(string source) {
    var imported = JavaScriptFrontend.Import("throwing.mjs", source, null);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    Assert.That(IrVerifier.Verify(imported.Module!), Is.Empty);
    return imported.Module!;
  }

  private static double Run(IrModule module, string function, double k) {
    var interpreted = Convert.ToDouble(IrInterpreter.Call(module, function, [k]));
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content, false);
    Assert.That(Convert.ToDouble(compiled.Method(function).Invoke(null, [k])), Is.EqualTo(interpreted));
    return interpreted;
  }

  private static string[] Refusals(string source)
    => JavaScriptFrontend.Import("throwing.mjs", source, null).Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).Select(diagnostic => diagnostic.Code).ToArray();

  /// <summary>Happy path and equivalence classes: each case of a switch whose default throws assigns what is read after it.</summary>
  [TestCase(1.0, 52.0)]
  [TestCase(2.0, 73.0)]
  public void ASwitchWhoseDefaultThrows_AssignsEveryPath(double k, double node) => Assert.That(Run(Imported(Switch), "f", k), Is.EqualTo(node));

  /// <summary>Error path: the default throws as node does.</summary>
  [Test]
  public void ASwitchWhoseDefaultThrows_ThrowsForAnyOtherValue() {
    var module = Imported(Switch);
    Assert.That(() => IrInterpreter.Call(module, "f", [3.0]), Throws.InstanceOf<IrException>());
  }

  /// <summary>Boundary: a section that falls out of the switch without assigning still leaves the variable unassigned.</summary>
  [Test]
  public void ASwitchWithASectionThatAssignsNothing_StaysRefused()
    => Assert.That(Refusals("/** @param {number} k @returns {number} */\nexport function f(k) {\n  let a;\n  switch (k) {\n    case 1: a = 5; break;\n    case 2: break;\n    default: throw new Error('x');\n  }\n  return a;\n}\n"), Does.Contain(JavaScriptFrontend.ReadBeforeAssignment));

  /// <summary>Happy path and equivalence classes: an array picked by an if chain and read by length and element, an object read by a field.</summary>
  [TestCase("f", 1.0, 31.0)]
  [TestCase("f", 2.0, 24.0)]
  [TestCase("g", 1.0, 9.0)]
  public void AnArrayOrObjectAssignedOnSomePaths_IsReadThroughItsMembers(string function, double k, double node)
    => Assert.That(Run(Imported(Picked), function, k), Is.EqualTo(node));

  /// <summary>Error path: on the path that leaves it unassigned the read traps, where node throws a TypeError.</summary>
  [TestCase("f", 3.0)]
  [TestCase("g", 0.0)]
  public void AnArrayOrObjectLeftUnassigned_TrapsAsANullReference(string function, double k) {
    var module = Imported(Picked);
    Assert.That(Assert.Throws<IrTrapException>(() => IrInterpreter.Call(module, function, [k]))!.Trap, Is.EqualTo(IrTrap.NullReference));
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content, false);
    Assert.That(Assert.Throws<TargetInvocationException>(() => compiled.Method(function).Invoke(null, [k]))!.InnerException, Is.InstanceOf<NullReferenceException>());
  }

  /// <summary>Boundary: a variable assigned on every path keeps its declaration without a value.</summary>
  [Test]
  public void AnArrayAssignedOnEveryPath_StartsWithoutAValue() {
    var module = Imported(Picked);
    var declared = module.Functions.Single(function => function.Name == "h").Body.Statements.OfType<IrDeclare>().Single();
    Assert.That(declared.Initializer, Is.Null);
    Assert.That(Run(module, "h", 1.0), Is.EqualTo(3.0));
  }

  /// <summary>Error paths and equivalence classes: an optional member, a whole-value read, a number and a list stay refused.</summary>
  [TestCase("/** @type {uint32[]} */\n  let t;\n  if (k > 0) t = [1];\n  return t?.length ?? -1;")]
  [TestCase("/** @type {uint32[]} */\n  let t;\n  if (k > 0) t = [1];\n  return n(t);")]
  [TestCase("let t;\n  if (k > 0) t = 1;\n  return t;")]
  [TestCase("let t;\n  if (k > 0) t = [1, 2];\n  t.push(3);\n  return t.length;")]
  public void AReadOtherThanThroughAMember_StaysRefused(string body)
    => Assert.That(Refusals($"/** @param {{uint32[]}} a @returns {{number}} */\nfunction n(a) {{ return a.length; }}\n/** @param {{number}} k @returns {{number}} */\nexport function f(k) {{\n  {body}\n}}\n"), Does.Contain(JavaScriptFrontend.ReadBeforeAssignment));
}
