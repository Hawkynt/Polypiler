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
/// A variable of a property setter spelled <c>value</c>, the setter's implicit parameter in C# (#2531): another spelling, so that
/// the C# builds; a method keeps the spelling. The expected value is node's.
/// </summary>
[TestFixture]
public sealed class CSharpSetterValueTests {

  /// <summary>Happy path and equivalence classes: a setter and a method that both declare <c>value</c>.</summary>
  [Test]
  public void SetterLocalNamedValue_Builds() {
    var imported = JavaScriptFrontend.Import("setter.mjs", """
      export class K {
        constructor() { this._n = 0; }
        /** @param {uint8[]} b */
        set seed(b) { const value = b.length * 2; this._n = value; }
        get seed() { return null; }
        /** @returns {int32} */
        size() { const value = this._n + 1; return value; }
      }
      /** @param {int32} n */
      export function f(n) { const k = new K(); k.seed = [n & 255, n & 255, n & 255]; return k.size(); }
      """);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    var code = LegalizedCSharp.Emit(imported.Module!, CSharpProfile.Default)[0].Content;
    Assert.That(code, Does.Contain("var value_1 = ").And.Contain("var value = "));
    Assert.That(System.Convert.ToDouble(GeneratedCSharp.Compile(code, false).Method("f").Invoke(null, [1])), Is.EqualTo(7.0));
  }
}
