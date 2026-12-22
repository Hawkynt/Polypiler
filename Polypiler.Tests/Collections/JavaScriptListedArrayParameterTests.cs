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
/// A list passed where JSDoc states <c>string[]</c> (#2637) - <c>new PigpenMapping(letters, symbols)</c> of <c>classical/pigpen.js</c>
/// after <c>symbols.push(…)</c> - is the list the parameter is, of a constructor, a method and a function alike; the literals other
/// calls pass are lists as well, and a push after the call is seen through the field, as JavaScript shares the one Array. The
/// expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptListedArrayParameterTests {

  private const string Listed = """
    class M {
      /** @param {string[]} symbols */
      constructor(symbols) { this.symbols = symbols; }
      /** @param {string[]} more @returns {M} */
      with(more) { this.more = more; return this; }
    }
    /** @param {string[]} parts @returns {string} */
    function joined(parts) { let s = ''; for (let i = 0; i < parts.length; i++) s += parts[i]; return s; }
    /** @param {number} n @returns {string} */
    export function f(n) {
      const a = new M(['x', 'y']).with(['p']);
      const symbols = ['x']; for (let i = 0; i < n; i++) symbols.push('d' + i);
      const b = new M(symbols).with(symbols);
      symbols.push('!');
      return a.symbols.join('') + a.more.join('') + b.symbols.length + b.more.join('') + joined(['q']) + joined(symbols);
    }
    """;

  private const string Numbers = """
    class M {
      /** @param {string[]} symbols */
      constructor(symbols) { this.symbols = symbols; }
    }
    /** @param {number} n @returns {number} */
    export function f(n) { const a = new M(['x']); const l = [1]; for (let i = 0; i < n; i++) l.push(i); const b = new M(l); return a.symbols.length + b.symbols.length; }
    """;

  /// <summary>Happy path, the equivalence classes of a constructor, a method and a function, and the boundaries no push, one and three.</summary>
  [TestCase(0.0, "xyp2x!qx!")]
  [TestCase(1.0, "xyp3xd0!qxd0!")]
  [TestCase(3.0, "xyp5xd0d1d2!qxd0d1d2!")]
  public void AListPassedWhereStringsAreStated_IsTheParameter(double n, string node) {
    var imported = JavaScriptFrontend.Import("listed.mjs", Listed, null);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    Assert.That(IrVerifier.Verify(imported.Module!), Is.Empty);
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(imported.Module!, CSharpProfile.Default)[0].Content, false);
    Assert.That(IrInterpreter.Call(imported.Module!, "f", [n]), Is.EqualTo(node));
    Assert.That(compiled.Method("f").Invoke(null, [n]), Is.EqualTo(node));
  }

  /// <summary>Error path: a list of numbers passed where JSDoc states strings stays refused.</summary>
  [Test]
  public void AListOfNumbersWhereStringsAreStated_IsRefused()
    => Assert.That(JavaScriptFrontend.Import("listed.mjs", Numbers, null).Diagnostics.Select(diagnostic => diagnostic.Message),
      Has.Some.Contains("float64 list where string[] is expected"));
}
