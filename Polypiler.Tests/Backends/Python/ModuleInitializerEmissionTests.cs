using System;
using NUnit.Framework;
using Polypiler.Backends.Testing;

namespace Polypiler.Tests.Backends.Python;

/// <summary>
/// The initializer of a module (#1788): the code at the top level of a JavaScript module is a function
/// the module calls once, at its end, after every global has its first value; a module without one
/// calls nothing. CPython runs it in <c>PythonModuleInitializerTests</c>.
/// </summary>
[TestFixture]
public sealed class ModuleInitializerEmissionTests {

  private static string Python(string source) {
    var translated = PythonFixtures.Translate(source, "init.js");
    Assert.That(translated.Source, Is.Not.Null, string.Join("; ", translated.Problems));
    return translated.Source!;
  }

  [Test]
  public void Initializer_IsCalledOnce_AfterTheGlobals() {
    var text = Python("""
      let total = 0;
      function add(n) { total += n; return total; }
      add(5);
      export function main() { return add(1); }
      """);
    var call = text.IndexOf("\n_initialize()\n", StringComparison.Ordinal);
    Assert.That(call, Is.GreaterThan(text.IndexOf("\n_total: float = 0.0\n", StringComparison.Ordinal)).And.GreaterThan(0), text);
    Assert.That(text.IndexOf("\n_initialize()\n", call + 1, StringComparison.Ordinal), Is.EqualTo(-1), "called once");
    Assert.That(text, Does.EndWith("_initialize()\n"));
  }

  [Test]
  public void ModuleWithoutTopLevelCode_CallsNothing() {
    var text = Python("""
      let total = 0;
      export function main() { total += 1; return total; }
      """);
    Assert.That(text, Does.Not.Contain("_initialize"));
  }

}
