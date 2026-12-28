using System.Linq;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Backends.Testing;

namespace Polypiler.Tests.Exceptions;

/// <summary>
/// The name of an error as a value (#3703): <c>this.name = '…'</c> and <c>e.name = '…'</c> are a field where the file
/// may see the name, and <c>e.name</c>, <c>String(e)</c>, <c>e.toString()</c>, a template hole and a concatenation
/// give node's <c>name: message</c>, the name alone for an empty message and the message alone for an empty name. A
/// class without a store has Error.prototype's name. Where nothing sees the name, the store is dropped as before.
/// Expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptErrorNameTests {

  private const string Classes = """
    class MyErr extends Error { constructor(m) { super(m); this.name = 'Custom'; } }
    class Sub extends MyErr { constructor(m) { super(m); } }
    class Later extends Error { constructor(m) { super(m); } }
    class Blank extends Error { constructor(m) { super(m); this.name = ''; } }

    """;

  private const string Texts = Classes + """
    /** @param {number} k @returns {string} */
    export function text(k) {
      try {
        if (k === 0) throw new MyErr('boom');
        if (k === 1) { const e = new Later('x'); e.name = 'Set'; throw e; }
        if (k === 2) throw new Later('nn');
        if (k === 3) throw new MyErr('');
        if (k === 4) throw new Blank('q');
        throw new Sub('s');
      } catch (e) {
        return String(e) + '|' + e.toString() + '|' + `${e}` + '|' + e.name + '|' + ('<' + e + '>');
      }
    }
    """;

  private static IrModule Imported(string source) {
    var result = JavaScriptFrontend.Import("errors.mjs", source);
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", result.Diagnostics));
    Assert.That(IrVerifier.Verify(result.Module!), Is.Empty);
    return result.Module!;
  }

  private static IrClassType Class(IrModule module, string name) => module.Types.OfType<IrClassType>().Single(type => type.Name == name);

  [TestCase(0, "Custom: boom|Custom: boom|Custom: boom|Custom|<Custom: boom>")]
  [TestCase(1, "Set: x|Set: x|Set: x|Set|<Set: x>")]
  [TestCase(2, "Error: nn|Error: nn|Error: nn|Error|<Error: nn>")]
  [TestCase(3, "Custom|Custom|Custom|Custom|<Custom>")]
  [TestCase(4, "q|q|q||<q>")]
  [TestCase(5, "Custom: s|Custom: s|Custom: s|Custom|<Custom: s>")]
  public void TheTextOfAnError_IsNodes(int k, string expected)
    => Assert.That(IrInterpreter.Call(Imported(Texts), "text", [(double)k]), Is.EqualTo(expected));

  /// <summary>An error class no store names reads Error.prototype's name, and has no field of it.</summary>
  [Test]
  public void AClassWithoutAStore_HasTheNativeName() {
    var module = Imported("""
      class Plain extends Error { constructor(m) { super(m); } }
      /** @returns {string} */
      export function f() { try { throw new Plain('p'); } catch (e) { return e.name + '/' + String(e); } }
      """);
    Assert.That(IrInterpreter.Call(module, "f", []), Is.EqualTo("Error/Error: p"));
    Assert.That(Class(module, "Plain").Fields.Select(field => field.Name), Has.None.EqualTo("name"));
  }

  /// <summary>Where nothing sees the name - every throw caught, only the message read - the store is dropped as before.</summary>
  [Test]
  public void ANameNothingSees_IsDropped() {
    var module = Imported("""
      class MyErr extends Error { constructor(m) { super(m); this.name = 'Custom'; } }
      /** @returns {string} */
      export function f() { try { throw new MyErr('m'); } catch (e) { return e.message; } }
      """);
    Assert.That(IrInterpreter.Call(module, "f", []), Is.EqualTo("m"));
    Assert.That((Class(module, "MyErr").Fields.Select(field => field.Name), Class(module, "MyErr").Text), Is.EqualTo((System.Array.Empty<string>(), (string?)null)));
  }

  /// <summary>A class that names itself is named so by every backend: a throw that leaves the module keeps no field.</summary>
  [Test]
  public void ANameEqualToTheClass_ChangesNothing() {
    var module = Imported("""
      class X extends Error { constructor(m) { super(m); this.name = 'X'; } }
      /** @returns {number} */
      export function f() { throw new X('x'); }
      """);
    Assert.That(Class(module, "X").Fields.Select(field => field.Name), Has.None.EqualTo("name"));
  }

  /// <summary>
  /// A renamed error that may leave the module uncaught keeps its name, and has node's text as its own: C# writes it as
  /// ToString, which .NET prints for an unhandled exception; the subclass inherits it.
  /// </summary>
  [Test]
  public void AnErrorThatMayLeaveTheModule_HasItsTextAsItsOwn() {
    var module = Imported("""
      class MyErr extends Error { constructor(m) { super(m); this.name = 'Custom'; } }
      class Sub extends MyErr { constructor(m) { super(m); } }
      /** @returns {number} */
      export function f() { throw new Sub('boom'); }
      """);
    var named = Class(module, "MyErr");
    Assert.That((named.Fields.Select(field => field.Name).Contains("name"), named.Text), Is.EqualTo((true, "MyErr$text")));
    var text = LegalizedCSharp.Emit(module, CSharpProfile.Parse("net10.0"))[0].Content;
    Assert.That(text, Does.Contain("override string ToString()"), text);
  }

  /// <summary>console.log of an error stays refused by name: node writes its stack, which no translation can.</summary>
  [Test]
  public void ConsoleLogOfAnError_IsRefusedByName() {
    var result = JavaScriptFrontend.Import("errors.mjs", Classes + """
      export function f() { try { throw new MyErr('q'); } catch (e) { console.log(e); } }
      """);
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains("what console.log writes"));
  }

}
