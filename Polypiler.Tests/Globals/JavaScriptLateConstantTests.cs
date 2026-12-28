using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Globals;

/// <summary>
/// A constant of the module read before its declaration (#3841): JavaScript finds the <c>const</c> in its temporal dead zone and
/// throws a ReferenceError as the module loads (ECMA-262 §16.2, §14.3.1), while the IR has its value from the start. An initializer
/// or a statement of the top level that reads one declared after it - itself or through what it runs - is refused by name, never
/// answered with the value. One declared before it imports. The expected values and errors are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptLateConstantTests {

  private static string[] Errors(string source)
    => [.. JavaScriptFrontend.Import("late.mjs", source, null).Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).Select(diagnostic => diagnostic.Message)];

  /// <summary>
  /// Error paths and equivalence classes: a number, a string and an Array constant, read through a function, directly, through a
  /// constructor with new, through a call that makes an object, through a method and by a statement of the top level; node throws
  /// "Cannot access 'T' before initialization" for each.
  /// </summary>
  [TestCase("function g() { return N + 1; }\nconst X = g();\nconst N = 5;\nexport function f() { return X; }\n", "N")]
  [TestCase("function g() { return S.length; }\nconst X = g();\nconst S = 'ab';\nexport function f() { return X; }\n", "S")]
  [TestCase("function g() { return T[0]; }\nconst X = g();\nconst T = [7];\nexport function f() { return X; }\n", "T")]
  [TestCase("const X = T[0] + 1;\nconst T = [7];\nexport function f() { return X; }\n", "T")]
  [TestCase("class B { /** @param {int32} l */ constructor(l) { /** @type {int32} */ this.v = T[l]; } }\nconst X = new B(0);\nconst T = [7];\nexport function f() { return X.v; }\n", "T")]
  [TestCase("class B { /** @param {int32} l */ constructor(l) { /** @type {int32} */ this.v = T[l]; } }\nfunction Make(l) { return new B(l); }\nconst X = Make(0);\nconst T = [7];\nexport function f() { return X.v; }\n", "T")]
  [TestCase("class B { /** @returns {int32} */ get() { return T[0]; } }\nconst X = new B().get();\nconst T = [7];\nexport function f() { return X; }\n", "T")]
  [TestCase("let total = 0;\nfunction g() { return T[0]; }\ntotal = g();\nconst T = [7];\nexport function f() { return total; }\n", "T")]
  public void AConstantReadBeforeItsDeclaration_IsRefused(string source, string constant)
    => Assert.That(Errors(source), Has.Some.Contains($"{constant}, read before the module computes it"));

  /// <summary>Happy path and boundary: the constant declared right before the initializer, and before the statement, imports with node's value.</summary>
  [TestCase("const T = [7];\nfunction g() { return T[0]; }\nconst X = g();\nexport function f() { return X; }\n", 7.0)]
  [TestCase("let total = 0;\nfunction g() { return T[0] + 1; }\nconst T = [7];\ntotal = g();\nexport function f() { return total; }\n", 8.0)]
  public void AConstantReadAfterItsDeclaration_Imports(string source, double node) {
    var imported = JavaScriptFrontend.Import("late.mjs", source, null);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    var module = imported.Module!;
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    Assert.That(System.Convert.ToDouble(IrInterpreter.Call(module, "f", [])), Is.EqualTo(node));
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content, false);
    Assert.That(System.Convert.ToDouble(compiled.Method("f").Invoke(null, [])), Is.EqualTo(node));
  }

  /// <summary>Boundary: a constant only functions the module's initializer never runs read may be declared anywhere.</summary>
  [Test]
  public void AConstantOnlyAnExportedFunctionReads_Imports()
    => Assert.That(Errors("let total = 1;\nexport function f() { return total + T[0]; }\nconst T = [7];\n"), Is.Empty);

}
