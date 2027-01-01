using System.Linq;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Backends.Testing;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Exceptions;

/// <summary>
/// The name of an error as a value (#3703): <c>this.name = '…'</c> and <c>e.name = '…'</c> are a field where the file
/// may see the name, and <c>e.name</c>, <c>String(e)</c>, <c>e.toString()</c>, a template hole and a concatenation
/// give node's <c>name: message</c>, the name alone for an empty message and the message alone for an empty name. A
/// class without a store has the name of the native class it extends (#4717). Where nothing sees the name, the store is dropped as before.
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

  private const string Native = """
    class Odd extends TypeError { constructor(m) { super(m); } }
    class Bare extends RangeError { }
    class Mine extends RangeError { constructor(m) { super(m); this.name = 'Mine'; } }
    /** @param {number} k @returns {string} */
    export function thrown(k) {
      try {
        if (k === 1) throw new TypeError('t');
        if (k === 2) throw new RangeError('r');
        if (k === 3) throw new Odd('o');
        if (k === 4) throw new Bare('b');
        if (k === 5) throw new Mine('m');
        if (k === 6) throw new TypeError('');
        throw new Error('e');
      } catch (e) {
        return e.name + '|' + String(e) + '|' + e.toString() + '|' + `${e}` + '|' + ('<' + e + '>') + '|' + (e instanceof TypeError ? e.name : '-');
      }
    }
    """;

  /// <summary>
  /// Happy path and equivalence (#4717): each native class, a class over one with and without a constructor, one that names itself and
  /// an empty message have node's name, interpreted and in C#. Before, each without a store read Error.
  /// </summary>
  [TestCase(0, "Error|Error: e|Error: e|Error: e|<Error: e>|-")]
  [TestCase(1, "TypeError|TypeError: t|TypeError: t|TypeError: t|<TypeError: t>|TypeError")]
  [TestCase(2, "RangeError|RangeError: r|RangeError: r|RangeError: r|<RangeError: r>|-")]
  [TestCase(3, "TypeError|TypeError: o|TypeError: o|TypeError: o|<TypeError: o>|TypeError")]
  [TestCase(4, "RangeError|RangeError: b|RangeError: b|RangeError: b|<RangeError: b>|-")]
  [TestCase(5, "Mine|Mine: m|Mine: m|Mine: m|<Mine: m>|-")]
  [TestCase(6, "TypeError|TypeError|TypeError|TypeError|<TypeError>|TypeError")]
  public void TheNameOfANativeError_IsNodes(int k, string expected) {
    var module = Imported(Native);
    Assert.That(IrInterpreter.Call(module, "thrown", [(double)k]), Is.EqualTo(expected), "interpreted");
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content, false);
    Assert.That(compiled.Method("thrown").Invoke(null, [(double)k]), Is.EqualTo(expected), "C#");
  }

  private const string Raised = """
    class Box { constructor(v) { this.v = v; } }
    /** @param {Box|null} b @returns {string} */
    function read(b) { try { return String(b.v); } catch (e) { return e.name; } }
    /** @param {number} k @returns {string} */
    export function member(k) { return read(k > 0 ? null : new Box(3)); }
    /** @param {boolean} big @returns {string} */
    export function mixed(big) { try { const v = big ? 1n : 1; return String(v + 1n); } catch (e) { return e.name + '|' + String(e); } }
    /** @param {string} s @returns {string} */
    export function quotient(s) { try { return String(6n / BigInt(s)); } catch (e) { return e.name; } }
    """;

  /// <summary>
  /// The errors the translated code throws for node, each beside the call that throws none: a member of null, a BigInt beside a
  /// Number, a BigInt division by zero and a text that is no BigInt.
  /// </summary>
  [TestCase("member", 0.0, "3")]
  [TestCase("member", 1.0, "TypeError")]
  [TestCase("mixed", true, "2")]
  [TestCase("mixed", false, "TypeError|TypeError: Cannot mix BigInt and other types, use explicit conversions")]
  [TestCase("quotient", "2", "3")]
  [TestCase("quotient", "0", "RangeError")]
  [TestCase("quotient", "q", "SyntaxError")]
  public void TheNameOfAnErrorTheOperatorThrows_IsNodes(string function, object argument, string expected) {
    var module = Imported(Raised);
    Assert.That(IrInterpreter.Call(module, function, [argument]), Is.EqualTo(expected), "interpreted");
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content, false);
    Assert.That(compiled.Method(function).Invoke(null, [argument]), Is.EqualTo(expected), "C#");
  }

  /// <summary>Boundary: a name tests only the classes the module can throw, so one that throws none but Error has the constant.</summary>
  [TestCase("throw new Error('e');", new string[0], TestName = "OnlyError_NeedsNoTest")]
  [TestCase("if (k > 0) throw new TypeError('t'); throw new Error('e');", new[] { "NullReferenceException" }, TestName = "ATypeError_NeedsItsTest")]
  [TestCase("if (k > 0) throw new RangeError('t'); throw new Error('e');", new[] { "ArithmeticException" }, TestName = "ARangeError_NeedsItsTest")]
  public void TheName_TestsWhatTheModuleThrows(string body, string[] tested) {
    var module = Imported($$"""
      /** @param {number} k @returns {string} */
      export function f(k) { try { {{body}} } catch (e) { return e.name; } }
      """);
    Assert.That(module.Functions.SelectMany(function => IrTree.Nodes(function.Body)).OfType<IrTypeTest>().Select(test => test.Target.ClassType!.Name), Is.EqualTo(tested));
  }

  /// <summary>A function called as a value may throw any error, so every test stays.</summary>
  [Test]
  public void TheNameOfWhatACallbackThrows_KeepsEveryTest() {
    var module = Imported("""
      /** @param {function(number): number} run @returns {string} */
      function guarded(run) { try { return String(run(1)); } catch (e) { return e.name; } }
      /** @param {number} k @returns {string} */
      export function f(k) { return guarded((x) => x + k); }
      """);
    Assert.That(module.Functions.SelectMany(function => IrTree.Nodes(function.Body)).OfType<IrTypeTest>().Count(), Is.EqualTo(7));
  }

  /// <summary>Error path: an error of node's that is an Error in the IR, of another name, has its name refused, not guessed; its message is read as before.</summary>
  [TestCase("if (n > 0) { OpCodes.And32(n, 1); }", "the ReferenceError 'OpCodes is not defined'", TestName = "AReferenceError_IsRefusedByName")]
  [TestCase("crypto.getRandomValues(new Uint8Array(n));", "the QuotaExceededError of crypto.getRandomValues", TestName = "AQuotaExceededError_IsRefusedByName")]
  public void TheNameOfAnErrorWithoutAClass_IsRefused(string statement, string named) {
    string Source(string read) => $$"""
      /** @param {int32} n @returns {string} */
      export function f(n) { try { {{statement}} return ''; } catch (e) { return {{read}}; } }
      """;
    Assert.That(JavaScriptFrontend.Import("errors.mjs", Source("e.name")).Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains($"the name of an error that may be {named}"));
    Assert.That(JavaScriptFrontend.Import("errors.mjs", Source("String(e)")).Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains(named));
    Imported(Source("e.message"));
  }

}
