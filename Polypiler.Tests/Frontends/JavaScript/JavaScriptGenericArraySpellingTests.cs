using System.Linq;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Frontends.JavaScript;

/// <summary>JSDoc's generic spelling of an array, <c>Array&lt;T&gt;</c>, is <c>T[]</c> (#2529).</summary>
[TestFixture]
public sealed class JavaScriptGenericArraySpellingTests {

  /// <summary>Happy path, boundaries and equivalence classes: a parameter, white space, a result and a nested array state what <c>T[]</c> states.</summary>
  [TestCase("Array<uint8>", "uint8[]")]
  [TestCase("Array< int32 >", "int32[]")]
  [TestCase("Array<Array<int32>>", "int32[][]")]
  [TestCase("Array<string>", "string[]")]
  public void GenericSpelling_StatesTheArray(string generic, string plain) {
    IrType Parameter(string spelling) {
      var result = JavaScriptFrontend.Import("m.mjs", $$"""
        /** @param {{{spelling}}} a @returns {{{spelling}}} */
        export function f(a) { return a; }
        """);
      Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", result.Diagnostics));
      var function = result.Module!.Functions.Single(each => each.Name == "f");
      Assert.That(function.ReturnType, Is.EqualTo(function.Parameters[0].Type));
      return function.Parameters[0].Type;
    }

    Assert.That(Parameter(generic), Is.EqualTo(Parameter(plain)));
  }

  /// <summary>Error path: an element no supported spelling names is refused, as it is in <c>T[]</c>.</summary>
  [Test]
  public void UnknownElement_IsRefused() {
    var result = JavaScriptFrontend.Import("m.mjs", """
      /** @param {Array<Unknown>} a */
      export function f(a) { return 1; }
      """);
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains("has no supported JSDoc type"));
  }
}
