using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Frontends.JavaScript;

/// <summary>
/// The values a JavaScript module exports (#3783): an exported const, let or var of an ES module, and a value a CommonJS or UMD module
/// hands out by <c>module.exports</c>, <c>exports.X</c> or its factory's result, are members of the translation, read or not, frozen or
/// not - never dropped without a word, as they were.
/// </summary>
[TestFixture]
public sealed class JavaScriptExportedValuesTests {

  private string _directory = "";

  [SetUp]
  public void CreateWorkingDirectory() {
    this._directory = Path.Combine(Path.GetTempPath(), "polypiler-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(this._directory);
  }

  [TearDown]
  public void DeleteWorkingDirectory() => Directory.Delete(this._directory, true);

  /// <summary>The names the module hands out as values: its public globals and public constants.</summary>
  private static IReadOnlyList<string> Exported(IrModule module)
    => [.. module.Globals.Where(global => global.IsPublic).Select(global => global.Name).Concat(module.Constants.Where(constant => constant.IsPublic).Select(constant => constant.Name)).Order(StringComparer.Ordinal)];

  private static ImportResult Module(string source) => JavaScriptFrontend.Import("m.mjs", source);

  private static ImportResult Script(string source) => JavaScriptFrontend.Import("m.js", source, read: _ => null);

  private static IrModule Imported(ImportResult result) {
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", result.Diagnostics));
    return result.Module!;
  }

  /// <summary>Happy path and equivalence: each kind of declaration of an ES module, read or not, is exported, with its value.</summary>
  [TestCase("export const T = [1, 2]; export function f() { return T[1]; }", "T")]
  [TestCase("export const T = [3, 4]; export function run() { return 1; }", "T")]
  [TestCase("export let n = 1; export function bump() { n = n + 1; return n; }", "n")]
  [TestCase("export var v = \"a\"; export function run() { return 1; }", "v")]
  [TestCase("export const K = 5; export const B = true; export function run() { return 1; }", "B,K")]
  [TestCase("const E = []; export { E }; export function run() { return 1; }", "E")]
  [TestCase("export const T = Object.freeze([1, 2]); export function run() { return 1; }", "T")]
  public void AnExportedVariableOfAModule_IsExported(string source, string names)
    => Assert.That(Exported(Imported(Module(source))), Is.EqualTo(names.Split(',')));

  /// <summary>Equivalence: each way a CommonJS or UMD module hands out a value exports it, beside its functions.</summary>
  [TestCase("\"use strict\"; const T = Object.freeze([1, 2]); const U = [3, 4]; function run() { return 1; } module.exports = { T, U, run };", "T,U")]
  [TestCase("\"use strict\"; const X = [1, 2]; function run() { return X[0]; } exports.X = X; exports.run = run;", "X")]
  [TestCase("\"use strict\"; const X = 7; function run() { return 1; } module.exports.X = X; module.exports.run = run;", "X")]
  [TestCase("(function (root, factory) { if (typeof module === \"object\" && module.exports) { module.exports = factory(); } else { root.M = factory(); } })(this, function () { \"use strict\"; const TABLE = [5, 6]; function f() { return 1; } return { TABLE, f }; });", "TABLE")]
  public void AValueAScriptHandsOut_IsExported(string source, string names)
    => Assert.That(Exported(Imported(Script(source))), Is.EqualTo(names.Split(',')));

  /// <summary>
  /// Equivalence: a value a CommonJS module computes in the export itself, a plain expression, is declared under its key where the export
  /// stood and exported, in each of the three forms.
  /// </summary>
  [TestCase("\"use strict\"; function run() { return 1; } exports.X = [1, 2]; exports.run = run;")]
  [TestCase("\"use strict\"; function run() { return 1; } module.exports.X = 7; module.exports.run = run;")]
  [TestCase("\"use strict\"; function run() { return 1; }\nmodule.exports = {\n  X: Object.freeze([1, 2]),\n  run\n};")]
  [TestCase("(function (root, factory) { if (typeof module === \"object\" && module.exports) { module.exports = factory(); } else { root.M = factory(); } })(this, function () { \"use strict\"; function f() { return 1; } return { X: 2 * 3, f }; });")]
  public void AValueComputedInTheExport_IsExported(string source)
    => Assert.That(Exported(Imported(Script(source))), Is.EqualTo(new[] { "X" }));

  /// <summary>Boundary: the declaration keeps every line, so that a diagnostic after the export still points at its own line.</summary>
  [Test]
  public void ADeclarationOfAComputedExport_KeepsTheLines() {
    var result = Script("\"use strict\";\nmodule.exports = {\n  X: [1,\n    2],\n  run\n};\nfunction run() { return undefinedName; }");
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).Select(diagnostic => diagnostic.Line), Has.All.EqualTo(7));
  }

  /// <summary>Error path: a computed export under a name the module declares as another value is a real clash, refused by name.</summary>
  [Test]
  public void AComputedExportUnderADeclaredName_IsRefused()
    => Assert.That(Script("\"use strict\"; const X = 1; function run() { return X; } exports.X = [1, 2]; exports.run = run;").Diagnostics.Select(diagnostic => diagnostic.Message),
      Has.Some.Contains("'the export X, whose name the module declares as another value' is not supported yet"));

  /// <summary>
  /// Error path: an exported value no declaration can hold - a function expression, a method, a spread - is a warning, and the file still
  /// translates without it.
  /// </summary>
  [TestCase("\"use strict\"; function run() { return 1; } module.exports = { f: function () { return 2; }, run };", "f")]
  [TestCase("\"use strict\"; function run() { return 1; } module.exports = { g() { return 2; }, run };", "g")]
  [TestCase("\"use strict\"; function run() { return 1; } exports.h = () => 2; exports.run = run;", "h")]
  public void AnExportNoDeclarationHolds_IsAWarning(string source, string key) {
    var result = Script(source);
    Assert.That(result.Module, Is.Not.Null, string.Join("; ", result.Diagnostics));
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Warning).Select(diagnostic => (diagnostic.Code, diagnostic.Message)),
      Is.EqualTo(new[] { (JavaScriptFrontend.DroppedExport, $"export '{key}' is not part of the translation") }));
  }

  /// <summary>
  /// Error path and equivalence: an ES module's export of data no member of the translation holds is a warning at its declaration; one of
  /// an object of functions, a class or a function is translated and warns of nothing.
  /// </summary>
  [Test]
  public void AnExportOfDataNoMemberHolds_IsAWarningAtItsDeclaration() {
    var result = Module("export const PARAMS = { a: 1, b: 2 };\nexport const Algo = { f(x) { return x + 1; } };\nexport class C { g() { return 2; } }\nexport function run() { return 1; }\n");
    Assert.That(result.Module, Is.Not.Null, string.Join("; ", result.Diagnostics));
    Assert.That(result.Diagnostics.Select(diagnostic => (diagnostic.Severity, diagnostic.Code, diagnostic.Message, diagnostic.Line, diagnostic.Column)),
      Is.EqualTo(new[] { (DiagnosticSeverity.Warning, JavaScriptFrontend.DroppedExport, "export 'PARAMS' is not part of the translation", 1, 14) }));
  }

  /// <summary>A later write to an exported let is what an importer reads afterwards, as node's live binding gives (2).</summary>
  [Test]
  public void ALaterWriteToAnExportedLet_IsWhatTheModuleHolds() {
    var module = Imported(Module("export let n = 1; export function bump() { n = n + 1; return n; }"));
    Assert.That(module.Globals.Single(global => global.Name == "n").Mutability, Is.EqualTo(IrGlobalMutability.Mutable));
    Assert.That(Convert.ToDouble(IrInterpreter.Call(module, "bump", [])), Is.EqualTo(2.0));
  }

  /// <summary>A variable nobody exports and nothing reads is no member of the translation: only exports are kept.</summary>
  [Test]
  public void AnUnexportedUnreadVariable_IsNotExported()
    => Assert.That(Exported(Imported(Module("const T = [3, 4]; export function run() { return 1; }"))), Is.Empty);

  private (int ExitCode, string Error, string Text) Translate(string source, string file, string target) {
    var path = Path.Combine(this._directory, file);
    File.WriteAllText(path, source);
    var output = Path.Combine(this._directory, "out-" + target);
    using var written = new StringWriter();
    using var error = new StringWriter();
    var exitCode = Program.Run(["translate", path, "--from", "javascript", "--to", target, "--output", output], written, error);
    var text = Directory.Exists(output) ? string.Join("\n", Directory.EnumerateFiles(output, "*", SearchOption.AllDirectories).Where(name => !name.EndsWith(".json", StringComparison.Ordinal)).Order(StringComparer.Ordinal).Select(File.ReadAllText)) : "";
    return (exitCode, error.ToString(), text);
  }

  /// <summary>
  /// Each target writes an exported value as its language exports one: C# a public static field, JavaScript the export, Python a global
  /// in <c>__all__</c>, Perl a package variable in <c>@EXPORT_OK</c>, Rust a public static - for an ES module and for a CommonJS one.
  /// </summary>
  [TestCase("csharp", "public static readonly int[] T", "public static readonly int[] U")]
  [TestCase("javascript", "export const T", "export const U")]
  [TestCase("python", "\"T\"", "\"U\"")]
  [TestCase("perl", "@EXPORT_OK", "$U")]
  [TestCase("rust", "pub static T", "pub static U")]
  public void EachTarget_WritesTheExportedValues(string target, string first, string second) {
    foreach (var (source, file) in new[] {
        ("export const T = Object.freeze([1, 2]); export const U = [3, 4]; export function run() { return 1; }", "m.mjs"),
        ("\"use strict\"; const T = Object.freeze([1, 2]); const U = [3, 4]; function run() { return 1; } module.exports = { T, U, run };", "m.js")
    }) {
      var (exitCode, error, text) = this.Translate(source, file, target);
      Assert.That(exitCode, Is.EqualTo(0), error);
      Assert.That(text, Does.Contain(first).And.Contain(second), $"{file}: {text}");
    }
  }

  /// <summary>
  /// A later write to an exported let stays the module's own: C# hands it out as a property with a private setter, which callers read
  /// and cannot write, as an importer of the binding cannot - a let the module never writes again as well, of the type its value has.
  /// </summary>
  [TestCase("export let n = 1; export function bump() { n = n + 1; return n; }", "public static double n { get; private set; } = 1.0;")]
  [TestCase("export let k = 1; export function read() { return k; }", "public static int k { get; private set; } = 1;")]
  public void AnExportedLet_IsWhatCSharpHandsOut(string source, string expected) {
    var (exitCode, error, text) = this.Translate(source, "m.mjs", "csharp");
    Assert.That(exitCode, Is.EqualTo(0), error);
    Assert.That(text, Does.Contain(expected), text);
  }

}
