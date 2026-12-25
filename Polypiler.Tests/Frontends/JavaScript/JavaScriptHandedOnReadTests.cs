using System;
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
/// A parameter a method hands on to a method of an object it makes only reads it where that method does (#2756), whichever
/// function asks (#2849): the copy of narrower numbers a caller takes is decided while the caller is lowered, and the receiver
/// is typed in the method that hands the array on. ed25519's <c>sha512Hash</c> hands its key to <c>sha512.Feed</c>.
/// The expected values are node's.
/// </summary>
[TestFixture]
[NonParallelizable]
public sealed class JavaScriptHandedOnReadTests {

  private const string Source = """
    class Sum { /** @param {uint8[]} d @returns {number} */ take(d) { let s = 0; for (let i = 0; i < d.length; i++) s += d[i] * (i + 1); return s; } }
    class Count extends Sum { /** @param {uint8[]} d @returns {number} */ take(d) { return d.length; } }
    export class Hub {
      /** @param {uint8[]} a @returns {number} */ hub(a) { const s = new Sum(); return s.take(a); }
      /** @param {uint8[]} data @returns {number} */
      check(data) { return this.hub(data) + this.hub([0.25, data.length]) * 1000; }
      /** @returns {number} */
      count() { return new Count().take([1, 2]); }
    }
    """;

  private static GeneratedCSharp _compiled = null!;

  [OneTimeSetUp]
  public static void Import() {
    var imported = JavaScriptFrontend.Import("hub.mjs", Source);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    Assert.That(IrVerifier.Verify(imported.Module!), Is.Empty);
    _compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(imported.Module!, CSharpProfile.Default)[0].Content, false);
  }

  /// <summary>Happy path, boundaries and equivalence classes: no, one and three bytes up to 255, every override only reading.</summary>
  [TestCase(new byte[0], 250.0)]
  [TestCase(new byte[] { 255 }, 2505.0)]
  [TestCase(new byte[] { 1, 2, 255 }, 7020.0)]
  public void BytesHandedOn_AreCopiedIntoDoubles(byte[] data, double expected) {
    var type = _compiled.Type("Hub");
    Assert.That(Convert.ToDouble(type.GetMethod("check")!.Invoke(Activator.CreateInstance(type), [data])), Is.EqualTo(expected));
  }

  /// <summary>Error path: an override that writes the array makes the hand-over no read, and the call stays refused by name.</summary>
  [Test]
  public void WritingOverride_IsRefused()
    => Assert.That(JavaScriptFrontend.Import("hub.mjs", Source.Replace("{ return d.length; }", "{ d[0] = 1; return d.length; }", StringComparison.Ordinal))
      .Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.EqualTo("'uint8[] where float64[] is expected' is not supported yet"));

  private const string Open = """
    export class Sink { /** @param {uint8[]} d @returns {number} */ take(d) { throw new Error('abstract'); } }
    export class User {
      /** @param {Sink} s @param {uint8[]} data @returns {number} */
      use(s, data) { s.take(data); s.take([0.5]); return data.length; }
    }
    """;

  /// <summary>Error path: a public class whose method only throws and that the file never implements is outside code's to implement, so it reads nothing.</summary>
  [Test]
  public void OpenMethod_IsRefused()
    => Assert.That(JavaScriptFrontend.Import("sink.mjs", Open).Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.EqualTo("'uint8[] where float64[] is expected' is not supported yet"));

  /// <summary>Boundary: once the file implements the method, by an override that only reads, the call is closed again.</summary>
  [Test]
  public void ImplementedMethod_IsRead() {
    var implemented = JavaScriptFrontend.Import("sink.mjs", Open + "class Sized extends Sink { /** @param {uint8[]} d @returns {number} */ take(d) { return d.length; } }\n"
      + "/** @param {uint8[]} data @returns {number} */ export function run(data) { return new User().use(new Sized(), data); }\n");
    Assert.That(implemented.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", implemented.Diagnostics));
  }

}
