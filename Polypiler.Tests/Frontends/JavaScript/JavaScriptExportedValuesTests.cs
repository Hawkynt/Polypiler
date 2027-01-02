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
  /// Equivalence: what a module does as it loads runs where only an importer sees it: an exported variable is state of the module, though
  /// no function reads it. A statement that changes none of it, as a freeze, refuses the module no longer either.
  /// </summary>
  [TestCase("m.js", "const T = [1, 2]; T[0] = 7; function run() { return 1; } module.exports = { T, run };", 7)]
  [TestCase("m.js", "const T = [1, 2]; for (let i = 0; i < 2; i++) T[i] = i + 8; function run() { return 1; } exports.T = T; exports.run = run;", 8)]
  [TestCase("m.js", "const T = [1, 2]; Object.freeze(T); function run() { return 1; } module.exports = { T, run };", 1)]
  [TestCase("m.mjs", "export const T = [1, 2]; T[0] = 7; export function run() { return 1; }", 7)]
  public void AStatementOfAModuleWhoseStateIsOnlyExported_RunsAsItLoads(string file, string source, int first) {
    var module = Imported(JavaScriptFrontend.Import(file, source, read: _ => null));
    Assert.That(Exported(module), Is.EqualTo(new[] { "T" }));
    var table = module.Globals.Single(global => global.Name == "T");
    var read = new IrFunction("read", true, table.Type.Element!, [], [], new IrBlock([new IrReturn(new IrArrayLoad(new IrGlobalRef(table), new IrConst(IrType.I32, 0)))]));
    Assert.That(Convert.ToInt32(IrInterpreter.Call(module with { Functions = [.. module.Functions, read] }, "read", [])), Is.EqualTo(first));
  }

  /// <summary>Boundary: a line to the console as a module loads, beside a table only an importer reads, is part of the translation and refuses nothing.</summary>
  [Test]
  public void ALineToTheConsoleBesideAnExportedTable_IsTranslated() {
    var module = Imported(Script("const T = [1, 2]; console.log(\"loaded\"); function run() { return 1; } module.exports = { T, run };"));
    Assert.That(Exported(module), Is.EqualTo(new[] { "T" }));
    Assert.That(module.Initializer, Is.Not.Null);
  }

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

  /// <summary>
  /// Error path: <c>module.exports</c> and <c>export default</c> hand out the value a variable has at the export. One the module gives another
  /// value later would show that value to an importer, where node's keeps the first: it is no member, with a warning by the name of the export.
  /// </summary>
  [TestCase("m.js", "let count = 0; function hit() { count = count + 1; return count; } module.exports = { count, hit };", "count")]
  [TestCase("m.js", "let count = 0; function hit() { count++; return count; } exports.count = count; exports.hit = hit;", "count")]
  [TestCase("m.js", "let count = 1; function hit() { return count; } module.exports = { count, hit }; count = 5;", "count")]
  [TestCase("m.js", "let a = 1; function hit() { a += 2; return a; } module.exports = { first: a, hit };", "a")]
  [TestCase("m.mjs", "let count = 0; export function hit() { count = count + 1; return count; } export default count;", "count")]
  [TestCase("m.mjs", "let count = 0; export function hit() { return count; } export default count; count = 7;", "count")]
  public void ACopyOfAVariableWrittenLater_IsAWarning(string file, string source, string name) {
    var result = JavaScriptFrontend.Import(file, source, read: _ => null);
    Assert.That(Exported(Imported(result)), Is.Empty);
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Is.EqualTo(new[] { $"export '{name}' is not part of the translation" }));
  }

  /// <summary>Boundary of the case above: a write before the export, a write of another variable of the name, a live binding beside the copy.</summary>
  [TestCase("m.js", "let lim = 1; lim = lim + 4; function hit() { return lim; } module.exports = { lim, hit };", "lim")]
  [TestCase("m.js", "let lim = 1; function hit() { let lim = 2; lim = 3; return lim; } module.exports = { lim, hit };", "lim")]
  [TestCase("m.js", "const T = [1, 2]; function hit() { T[0] = 3; return T[0]; } module.exports = { T, hit };", "T")]
  [TestCase("m.mjs", "let n = 1; export function hit() { n = n + 1; return n; } export { n }; export default n;", "n")]
  [TestCase("m.mjs", "const alias = 3; let s = 1; export function hit() { s = s + 1; return s; } export default alias;", "alias")]
  public void ACopyThatStaysTheValueOfItsVariable_IsExported(string file, string source, string name)
    => Assert.That(Exported(Imported(JavaScriptFrontend.Import(file, source, read: _ => null))), Is.EqualTo(new[] { name }));

  /// <summary>Error path: an exported variable the module gives no value as it loads is undefined to an importer, which no member shows.</summary>
  [TestCase("export let last; export function hit() { last = 5; return last; }", "")]
  [TestCase("export let last; last = 4; export function hit() { last = 5; return last; }", "last")]
  public void AnExportedVariableWithoutAValue_IsAWarning(string source, string names) {
    var result = Module(source);
    Assert.That(string.Join(",", Exported(Imported(result))), Is.EqualTo(names));
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), names.Length > 0 ? Is.Empty : Is.EqualTo(new[] { "export 'last' is not part of the translation" }));
  }

  /// <summary>
  /// Equivalence: what a compiler to CommonJS writes in front of the module, <c>exports.a = exports.b = void 0</c>, exports nothing by itself;
  /// a member that stays undefined is a warning by its own name, and a chain of a value exports each name.
  /// </summary>
  [TestCase("exports.X = exports.run = void 0; const X = 5; exports.X = X; function run() { return X; } exports.run = run;", "X", "")]
  [TestCase("exports.X = void 0; function run() { return 1; } exports.X = 5; exports.run = run;", "X", "")]
  [TestCase("function run() { return 1; } module.exports = { U: undefined, run };", "", "U")]
  [TestCase("exports.V = void 0; function run() { return 1; } exports.run = run;", "", "V")]
  [TestCase("const X = 5; function run() { return 1; } exports.A = exports.B = X; exports.run = run;", "X", "")]
  public void AMemberSetToUndefined_ExportsNothing(string source, string names, string warned) {
    var result = Script(source);
    Assert.That(string.Join(",", Exported(Imported(result))), Is.EqualTo(names));
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), warned.Length == 0 ? Is.Empty : Is.EqualTo(new[] { $"export '{warned}' is not part of the translation" }));
  }

  /// <summary>
  /// Equivalence: a chain of exports of a value computed there, <c>exports.A = exports.B = 7</c>, declares the value under the last name and
  /// warns of each other one; no name of the chain is lost without a word.
  /// </summary>
  [TestCase("function run() { return 1; } exports.A = exports.B = 7; exports.run = run;", "B", "A")]
  [TestCase("function run() { return 1; } exports.A = module.exports.B = exports.C = [1, 2]; exports.run = run;", "C", "A,B")]
  [TestCase("function run() { return 1; } exports.A = exports.B = () => 2; exports.run = run;", "", "A,B")]
  public void AChainOfExportsOfAComputedValue_LosesNoNameSilently(string source, string names, string warned) {
    var result = Script(source);
    Assert.That(string.Join(",", Exported(Imported(result))), Is.EqualTo(names));
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message).Order(StringComparer.Ordinal), Is.EqualTo(warned.Split(',').Select(name => $"export '{name}' is not part of the translation")));
  }

  /// <summary>
  /// Error path: an importer would read the objects the translation makes of the rows of a table of tuples, and the tagged values of an
  /// Array or a variable of several types, where node gives rows and plain values: neither is a member, each with a warning.
  /// </summary>
  [TestCase("m.mjs", "export const T = [[\"a\", 1], [\"b\", 2]]; export function run(n) { return T[n & 1][1]; }")]
  [TestCase("m.js", "const T = [[\"a\", 1], [\"b\", 2]]; function run() { return 1; } module.exports = { T, run };")]
  [TestCase("m.mjs", "export const T = [\"a\", 1]; export function run() { return 1; }")]
  [TestCase("m.mjs", "export let T = 1; export function run(n) { if (n > 1) T = \"a\"; return 1; }")]
  public void AnExportedValueOnlyTheTranslationCanRead_IsAWarning(string file, string source) {
    var result = JavaScriptFrontend.Import(file, source, read: _ => null);
    Assert.That(Exported(Imported(result)), Is.Empty);
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Is.EqualTo(new[] { "export 'T' is not part of the translation" }));
  }

  /// <summary>
  /// Equivalence: a function of a CommonJS module that a pass over the syntax rebuilds - for a table of tuples, a call of <c>Array</c>, a probe
  /// of the host, a store to a read-only name - is exported as one it leaves alone: the rebuilt node keeps its line, by which the import
  /// tells the functions of the file from those of the files it requires. It was lost without a word.
  /// </summary>
  [TestCase("const T = [[\"a\", 1], [\"b\", 2]]; function run(n) { return T[n & 1][1]; } module.exports = { run };")]
  [TestCase("function run(n) { return Array(3).length + n; } module.exports = { run };")]
  [TestCase("function run(n) { return typeof window !== \"undefined\" ? 1 : n; } module.exports = { run };")]
  [TestCase("function run(n) { run.name = \"x\"; return n; } module.exports = { run };")]
  public void AFunctionASyntaxPassRebuilds_IsExported(string source) {
    var result = Script(source);
    Assert.That(Imported(result).Functions.Where(function => function.IsPublic).Select(function => function.Name), Is.EqualTo(new[] { "run" }));
    Assert.That(result.Diagnostics, Is.Empty);
  }

  /// <summary>Equivalence: the JSDoc of a function such a pass rebuilds states its types, as that of any other function.</summary>
  [TestCase("m.js", "/** @param {int32} n @returns {number} */ function run(n) { return Array(3).length + n; } module.exports = { run };")]
  [TestCase("m.mjs", "/** @param {int32} n @returns {number} */ export function run(n) { return Array(3).length + n; }")]
  public void TheCommentOfAFunctionASyntaxPassRebuilds_StatesItsTypes(string file, string source)
    => Assert.That(Imported(JavaScriptFrontend.Import(file, source, read: _ => null)).Functions.Single(function => function.Name == "run").Parameters[0].Type, Is.EqualTo(IrType.I32));

  /// <summary>Boundary: a warning at a declaration such a pass rebuilt points at its line.</summary>
  [Test]
  public void AWarningAtARebuiltDeclaration_PointsAtItsLine() {
    var result = Script("\"use strict\";\n\nconst T = [[\"a\", 1], [\"b\", 2]];\nfunction run() { return 1; }\nmodule.exports = { T, run };\n");
    Assert.That(result.Diagnostics.Select(diagnostic => (diagnostic.Message, diagnostic.Line, diagnostic.Column)), Is.EqualTo(new[] { ("export 'T' is not part of the translation", 3, 7) }));
  }

  /// <summary>Boundary: an exported table of rows of one type and one of records, which an importer reads as the source gives them, stay members.</summary>
  [TestCase("export const T = [[1, 2], [3, 4]]; export function run() { return 1; }")]
  [TestCase("export const T = [{ a: 1, b: \"x\" }, { a: 2, b: \"y\" }]; export function run(n) { return T[n & 1].a; }")]
  public void AnExportedTableAnImporterReadsAsTheSource_IsExported(string source)
    => Assert.That(Exported(Imported(Module(source))), Is.EqualTo(new[] { "T" }));

  /// <summary>Error path: an exported value that nothing but its export names, beside a local of its name, keeps its declaration in JavaScript.</summary>
  [Test]
  public void AnExportedValueNothingReads_KeepsItsDeclarationInJavaScript() {
    var (exitCode, error, text) = this.Translate("export const list = [1, 2]; export function f(n) { let list = n + 1; return list; }", "m.mjs", "javascript");
    Assert.That(exitCode, Is.Zero, error);
    Assert.That(text, Does.Contain("const list$g = ").And.Contain("export { list$g as list };"), text);
  }

  /// <summary>
  /// Equivalence: a value a local of a function has the name of keeps its name for an importer in each format of JavaScript, whatever the
  /// module calls it.
  /// </summary>
  [TestCase("esm", "export { list$g as list };", "export { n$g as n };")]
  [TestCase("cjs", "exports.list = list$g;", "Object.defineProperty(exports, \"n\"")]
  [TestCase("iife", "list: list$g", "n: {")]
  public void AnExportedValueALocalHides_KeepsItsNameInJavaScript(string format, string table, string live) {
    var path = Path.Combine(this._directory, "m.mjs");
    File.WriteAllText(path, "export const list = [1, 2]; export let n = 1; export function f(k) { let list = k + 1; let n = list * 2; return n; } export function hit() { n = n + 1; return f(3) + list[1]; }");
    using var written = new StringWriter();
    using var error = new StringWriter();
    string[] global = format == "iife" ? ["--global", "Lib"] : [];
    Assert.That(Program.Run(["translate", path, "--from", "javascript", "--to", "javascript", "--module", format, "--output", this._directory + "/out", .. global], written, error), Is.Zero, error.ToString());
    var text = File.ReadAllText(Directory.EnumerateFiles(this._directory + "/out", "m.*").Single(name => !name.EndsWith(".json", StringComparison.Ordinal)));
    Assert.That(text, Does.Contain(table).And.Contain(live));
  }

  /// <summary>Boundary: a local whose Perl name is that of an exported value - my_val beside myVal - has another, so that the function reads the value.</summary>
  [Test]
  public void ALocalOfTheNameOfAnExportedValue_IsRenamedInPerl() {
    var (exitCode, error, text) = this.Translate("export let myVal = 1; export function hit() { let my_val = myVal * 2; myVal = my_val + 1; return my_val; }", "m.mjs", "perl");
    Assert.That(exitCode, Is.Zero, error);
    Assert.That(text, Does.Contain("our $my_val;").And.Not.Match(@"my \$my_val\b").And.Not.Match(@"my \(?\$my_val[,;) ]"), text);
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
  /// Each target writes an exported value as its language exports one: C# a public static field, or a property of a read-only type for a frozen Array (#3754), JavaScript the export, Python a global
  /// in <c>__all__</c>, Perl a package variable in <c>@EXPORT_OK</c>, Rust a public static - for an ES module and for a CommonJS one.
  /// </summary>
  [TestCase("csharp", "public static global::System.Collections.Generic.IReadOnlyList<int> T => TMutable;", "public static readonly int[] U")]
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
  /// An exported const that holds rows, a list of arrays rather than an array, is read-only and keeps the name of a constant on each target,
  /// as a table of one dimension does: C# a read-only property, as the rows are frozen (#3754), Python and Perl its capitals, never the snake_case of a variable the module writes.
  /// </summary>
  [TestCase("csharp", "public static global::System.Collections.Generic.IReadOnlyList<global::System.Collections.Generic.IReadOnlyList<int>> B => BMutable;")]
  [TestCase("javascript", "export const B ")]
  [TestCase("python", "__all__ = [\"B\", \"run\"]")]
  [TestCase("perl", "@EXPORT_OK = qw($B run)")]
  public void AnExportedConstOfRows_KeepsTheNameOfAConstant(string target, string expected) {
    var (exitCode, error, text) = this.Translate("\"use strict\"; const B = Object.freeze([Object.freeze([1, 2]), Object.freeze([3, 4])]); function run() { return 1; } module.exports = { B, run };", "m.js", target);
    Assert.That(exitCode, Is.EqualTo(0), error);
    Assert.That(text, Does.Contain(expected), text);
  }

  /// <summary>Equivalence: an exported const is read-only in the IR, an exported let, which the module may write, and a const nobody exports are not.</summary>
  [TestCase("export const B = [[1, 2], [3, 4]]; export function run() { return B.length; }", "B", IrGlobalMutability.ReadOnly)]
  [TestCase("export let B = [[1, 2], [3, 4]]; export function run() { return B.length; }", "B", IrGlobalMutability.Mutable)]
  [TestCase("const B = [[1, 2], [3, 4]]; export function run() { return B.length; }", "B", IrGlobalMutability.Mutable)]
  public void AnExportedConst_IsReadOnly(string source, string name, IrGlobalMutability expected)
    => Assert.That(Imported(Module(source)).Globals.Single(global => global.Name == name).Mutability, Is.EqualTo(expected));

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
