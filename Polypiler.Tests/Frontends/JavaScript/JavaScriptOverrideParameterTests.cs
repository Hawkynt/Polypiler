using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Cli;
using Polypiler.Core;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Backends.Perl;
using Polypiler.Core.Backends.Python;
using Polypiler.Core.Backends.Rust;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.JavaScript;

/// <summary>
/// A parameter of an override that JSDoc states nothing for takes what JSDoc states for the method it overrides (#2757), as the
/// result does (#1413): the override of <c>CreateInstance(isInverse)</c> no call of the file reaches but through the base class was
/// a Number, and its signature no longer that of the base. The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptOverrideParameterTests {

  private const string Source = """
    class Inst { constructor(inv) { this.inv = inv; } }
    class Base {
      /**
       * @param {bool} isInverse - x
       * @param {number} n - y
       * @returns {Inst} y
       */
      CreateInstance(isInverse, n) { return new Inst(isInverse); }
    }
    class Derived extends Base {
      CreateInstance(isInverse, n) { return new Inst(!isInverse); }
    }
    class Other extends Base {
      CreateInstance(isInverse, n) { return new Inst(isInverse === (n > 0)); }
    }
    /**
     * @param {Base} b
     * @param {bool} x
     */
    function make(b, x) { return b.CreateInstance(x, 1).inv ? 1 : 0; }
    /** @param {bool} x */
    export function f(x) { return make(new Derived(), x) + make(new Base(), x) * 10 + make(new Other(), x) * 100 + (new Derived().CreateInstance(x, 0).inv ? 1000 : 0); }
    """;

  private static IrModule Imported() {
    var result = JavaScriptFrontend.Import("overrides.mjs", Source);
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", result.Diagnostics));
    Assert.That(IrVerifier.Verify(result.Module!), Is.Empty);
    return result.Module!;
  }

  /// <summary>
  /// Happy path and equivalence classes: overrides called through the base class, one that tests the parameter with <c>===</c>, one
  /// called directly, the first and the second parameter of the slot, in the interpreter and in C#.
  /// </summary>
  [TestCase(true, 110.0)]
  [TestCase(false, 1001.0)]
  public void AnOverrideStatingNothing_TakesTheStatedParameters(bool x, double expected) {
    var module = Imported();
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content, false);
    Assert.That(System.Convert.ToDouble(IrInterpreter.Call(module, "f", [x])), Is.EqualTo(expected));
    Assert.That(System.Convert.ToDouble(compiled.Method("f").Invoke(null, [x])), Is.EqualTo(expected));
  }

  /// <summary>Python, Perl and Rust write the module.</summary>
  [Test]
  public void EveryTarget_WritesTheModule() {
    var module = Imported();
    Assert.That(PythonEmitter.Check(IrBlockValues.Lower(module, PythonEmitter.BlockValueForms), PythonProfile.Default), Is.Empty);
    Assert.That(PerlEmitter.Check(IrBlockValues.Lower(module, IrBlockValueForms.Lambda)), Is.Empty);
    Assert.That(RustEmitter.Check(RustEmitter.Legalize(module, () => PrecomputedImplementations.Module, RustProfile.Default), RustProfile.Default), Is.Empty);
  }

  /// <summary>Error path: a direct call of the override with what the base does not state is refused by name.</summary>
  [Test]
  public void AnArgumentTheBaseDoesNotState_IsRefused() {
    var result = JavaScriptFrontend.Import("overrides.mjs", Source.Replace("new Derived().CreateInstance(x, 0)", "new Derived().CreateInstance(\"x\", 0)"));
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains("string where boolean is expected"));
  }
}
