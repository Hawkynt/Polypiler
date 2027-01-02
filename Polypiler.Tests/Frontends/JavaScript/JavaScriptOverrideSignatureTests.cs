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
/// A method and its overrides have one signature where only some of them state a type (#2858): a <c>@returns {number}</c> of the
/// base made its result a double, that of an override without JSDoc stayed an integer, and the verifier found no method to
/// override. The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptOverrideSignatureTests {

  private const string Base = "export class B { /** @param {boolean} inv @returns {number} */ make(inv = false) { return inv ? 1 : 2; } }\n";
  private const string Call = "/** @param {boolean} k @returns {number} */\nexport function f(k) { return pick(new D(), k) * 100 + pick(new B(), k); }\n/** @param {B} b @param {boolean} k @returns {number} */\nfunction pick(b, k) { return b.make(k); }\n";

  private static IrModule Imported(string source) {
    var result = JavaScriptFrontend.Import("orange.mjs", source);
    var module = result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
    Assert.That(IrVerifier.Verify(module).Select(problem => problem.Message), Is.Empty);
    return module;
  }

  // The base alone states, with a default; the override has its own default; over two levels; the override
  // alone states; both state, differently; what the base states does not hold every result.
  [TestCase(Base + "export class D extends B { make(inv) { return inv ? 10 : 20; } }\n" + Call, 1001.0, 2002.0)]
  [TestCase(Base + "export class D extends B { make(inv = true) { return inv ? 10 : 20; } }\n" + Call, 1001.0, 2002.0)]
  [TestCase(Base + "export class M extends B { }\nexport class D extends M { make(inv) { return inv ? 10 : 20; } }\n" + Call, 1001.0, 2002.0)]
  [TestCase(Base + "export class M extends B { make(inv) { return inv ? 5 : 6; } }\nexport class D extends M { make(inv) { return inv ? 10 : super.make(inv); } }\n" + Call, 1001.0, 602.0)]
  [TestCase("export class B { make(inv) { return inv ? 1 : 2; } }\nexport class D extends B { /** @param {boolean} inv @returns {number} */ make(inv) { return inv ? 10 : 20; } }\n" + Call, 1001.0, 2002.0)]
  [TestCase(Base + "export class D extends B { /** @param {boolean} inv @returns {int32} */ make(inv) { return inv ? 10 : 20; } }\n" + Call, 1001.0, 2002.0)]
  [TestCase("export class B { /** @param {boolean} inv @returns {uint8} */ make(inv) { return inv ? 1 : 2; } }\nexport class D extends B { make(inv) { return inv ? 0.5 : 300; } }\n" + Call, 51.0, 30002.0)]
  public void AnOverride_HasTheSignatureOfItsBase(string source, double whenTrue, double whenFalse) {
    var module = Imported(source);
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content, false);
    Assert.Multiple(() => {
      foreach (var (argument, expected) in new[] { (true, whenTrue), (false, whenFalse) }) {
        Assert.That(Convert.ToDouble(IrInterpreter.Call(module, "f", [argument])), Is.EqualTo(expected));
        Assert.That(Convert.ToDouble(compiled.Method("f").Invoke(null, [argument])), Is.EqualTo(expected));
      }
    });
  }

  /// <summary>An override with one more parameter has another signature: it is none of the base's slot, and a call through the base is refused by name.</summary>
  [Test]
  public void AnOverrideWithMoreParameters_IsRefusedThroughItsBase()
    => Assert.That(JavaScriptFrontend.Import("orange.mjs", Base + "export class D extends B { make(inv, more) { return inv ? 10 : 20; } }\n" + Call).Diagnostics.Select(diagnostic => diagnostic.Message),
      Has.Some.Contains("which takes 2 parameters for its 1"));

  /// <summary>Where nothing is stated the result keeps the type its values have.</summary>
  [Test]
  public void WithoutAStatement_TheResultStaysAnInteger() {
    var module = Imported("export class B { make() { return 1; } }\nexport class D extends B { make() { return 10; } }\n");
    Assert.That(module.Functions.Where(function => function.Name.EndsWith("make", StringComparison.Ordinal)).Select(function => function.ReturnType), Is.EqualTo(new[] { IrType.I32, IrType.I32 }));
  }

}
