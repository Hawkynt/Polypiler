using System.Collections.Generic;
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
/// <c>console.log</c>, <c>info</c> and <c>debug</c> write a line to standard output, <c>console.warn</c>
/// and <c>error</c> to standard error (#2411), as the Cipher corpus reports a detected error. The expected
/// text is node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptConsoleTests {

  private const string Source = """
    export function f(n) { if (n > 2) console.warn('big ' + n); console.log('n is', String(n)); console.log(); console.error('e'); console.info('i', 'j'); console.debug('d'); return n * 2; }
    """;

  private static (string Output, string Error, object? Result) Run(string source, double argument) {
    var result = JavaScriptFrontend.Import("console.mjs", source);
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", result.Diagnostics));
    Assert.That(IrVerifier.Verify(result.Module!), Is.Empty);
    var host = new FixedHost([], new Dictionary<string, string>());
    var value = IrInterpreter.InstantiateHosted(result.Module!, host).Call("f", [argument]);
    return (host.Output, host.Error, value);
  }

  /// <summary>
  /// Happy path and equivalence classes: one string, two separated by a space, none (an empty line); each
  /// method on its stream. Boundary: the warning written only on one side of its test.
  /// </summary>
  [TestCase(1.0, "n is 1\n\ni j\nd\n", "e\n")]
  [TestCase(3.0, "n is 3\n\ni j\nd\n", "big 3\ne\n")]
  public void Console_WritesItsStream(double argument, string output, string error) {
    var (written, errors, value) = Run(Source, argument);
    Assert.That(written, Is.EqualTo(output));
    Assert.That(errors, Is.EqualTo(error));
    Assert.That(value, Is.EqualTo(argument * 2));
  }

  /// <summary>The C# translation writes through the host streams, output and error, and computes the same.</summary>
  [Test]
  public void CSharpTranslation_WritesBothStreams() {
    var text = LegalizedCSharp.Emit(JavaScriptFrontend.Import("console.mjs", Source).Module!, CSharpProfile.Default)[0].Content;
    Assert.That(text, Does.Contain("HostStreams.Out(").And.Contain("HostStreams.Err("));
    Assert.That(GeneratedCSharp.Compile(text, false).Method("f").Invoke(null, [1.0]), Is.EqualTo(2.0));
  }

  /// <summary>Error path: a number node writes in its own notation is refused by name; a console of the file is no console.</summary>
  [TestCase("export function f(n) { console.log(n); return n; }", "as what console.log writes")]
  [TestCase("export function f(n) { console.table('x'); return n; }", "console.table")]
  [TestCase("class Out { log(x) { return x; } }\nexport function f(n) { const console = new Out(); console.log('x'); return n; }", null)]
  public void OtherCalls_AreNotWrites(string source, string? refusal) {
    var result = JavaScriptFrontend.Import("other.mjs", source);
    var errors = result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).Select(diagnostic => diagnostic.Message).ToList();
    if (refusal is null) {
      Assert.That(errors, Is.Empty);
      var host = new FixedHost([], new Dictionary<string, string>());
      IrInterpreter.InstantiateHosted(result.Module!, host).Call("f", [1.0]);
      Assert.That(host.Output + host.Error, Is.Empty);
    } else {
      Assert.That(errors, Has.Some.Contains(refusal));
    }
  }

}
