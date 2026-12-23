using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Precomputed.Support;

namespace Polypiler.Tests.Frontends.Python;

/// <summary>
/// #2121: a module-level value that calls a str method of the semantics table (<c>upper</c>, <c>lower</c>,
/// <c>casefold</c>) is evaluated at import with that helper and its case tables. Every expected value is
/// what CPython 3.14 gives.
/// </summary>
[TestFixture]
public sealed class PythonModuleValueHelperTests {

  private const string Source = "X = 'new ' + 'doc'.upper()\nY = 'Straße'.upper()\nZ = 'ΣΑ'.lower()\nW = 'a' + 'b'\n\n\ndef f(n: int) -> str:\n    return X + '|' + Y + '|' + Z + '|' + W\n";

  private const string Expected = "String new DOC|STRASSE|σα|ab";

  [Test]
  public void TheInterpreter_RunsAsCPython() => Assert.That(PythonSnippet.Run(Source, "f", 1L), Is.EqualTo(Expected));

  [Test, Category("Slow")]
  public void TheEmittedCSharp_RunsAsCPython() {
    var build = GeneratedCSharp.Compile(LegalizedCSharp.Emit(PythonSnippet.Module(Source)).Single().Content, false);
    Assert.That(PythonOutcome.Invoked(build.Method("f"), new PythonCall("f", [1L])), Is.EqualTo(Expected));
  }

  /// <summary>A module-level value that raises stays refused by name.</summary>
  [Test]
  public void AValueThatRaises_IsRefused()
    => Assert.That(PythonSnippet.Refusals("X = 'abc'[5]\n\n\ndef f(n: int) -> int:\n    return n\n"),
      Has.Some.Contains("PLY1810").And.Some.Contains("which raises IndexError when the module is imported").And.None.Contains("PLY0001"));

}
