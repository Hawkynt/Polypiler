using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Prototype;

namespace Polypiler.Tests.Frontends.JavaScript;

/// <summary>
/// The <c>translate</c> command with a JavaScript source, run inside the test process. The acceptance
/// tests start the real executable and run what it writes.
/// </summary>
[TestFixture]
public sealed class JavaScriptTranslateCommandTests {

  private string _directory = "";
  private string _out = "";

  [SetUp]
  public void CreateWorkingDirectory() {
    this._directory = Path.Combine(Path.GetTempPath(), "polypiler-" + Guid.NewGuid().ToString("N"));
    this._out = Path.Combine(this._directory, "out");
    Directory.CreateDirectory(this._directory);
  }

  [TearDown]
  public void DeleteWorkingDirectory() => Directory.Delete(this._directory, true);

  private static (int ExitCode, string Output, string Error) Invoke(params string[] arguments) {
    using var output = new StringWriter();
    using var error = new StringWriter();
    var exitCode = Program.Run(arguments, output, error);
    return (exitCode, output.ToString(), error.ToString());
  }

  private (int ExitCode, string Output, string Error) Translate(string source, params string[] further) {
    var path = Path.Combine(this._directory, "snippet.js");
    File.WriteAllText(path, source);
    return Invoke(["translate", path, "--from", "javascript", "--to", "javascript", "--output", this._out, .. further]);
  }

  /// <summary>
  /// A JavaScript module goes through the IR and comes out as a module; the caveats of the import are
  /// noted. Adler's loops index inside their arrays, which the import proves: it has none (#1367).
  /// </summary>
  [Test]
  public void Translate_WritesTheModuleAndNotesTheCaveats() {
    var source = JavaScriptFixture.PathOf("adler32");
    var path = Path.Combine(this._out, "adler32.mjs");
    var (exitCode, output, error) = Invoke("translate", source, "--from", "javascript", "--to", "javascript", "--output", this._out);
    Assert.That((exitCode, output.Trim()), Is.EqualTo(((int)ExitCode.Success, path)));
    Assert.That(File.ReadAllText(path), Does.Contain("export function compute(data) {"));
    Assert.That(error.Split('\n', StringSplitOptions.RemoveEmptyEntries), Is.Empty);

    // Every caveat a module can have is noted the same way.
    var all = this.Translate("function g(d, a) { return (d[a | 0] % (a >>> 0)) + (a << 1); } function f() { return g(new Uint8Array(1), 1); }").Error;
    Assert.That(System.Text.RegularExpressions.Regex.Matches(all, @"snippet\.js: note ([\w-]+): \S").Select(match => match.Groups[1].Value),
      Is.EqualTo(new[] { "js-oob-read", "js-div-zero", "js-param-integer-inferred", "js-param-array-inferred" }));
  }

  /// <summary>
  /// <c>--explain-types</c> prints, for every function, each parameter, local and result with its
  /// type and the expression that decided it, before the files the command writes.
  /// </summary>
  [Test]
  public void ExplainTypes_PrintsEveryTypeWithItsEvidence() {
    var path = Path.Combine(this._directory, "snippet.js");
    var (exitCode, output, error) = this.Translate("function f(a, b) {\n  let x = 0;\n  x = (a ^ b) >>> 0;\n  return x / 2;\n}", "--explain-types");
    Assert.That((exitCode, error), Is.EqualTo(((int)ExitCode.Success, $"{path}: note js-param-integer-inferred: a parameter without a JSDoc type that its function reads only "
      + "under ToInt32 or ToUint32 is that 32-bit integer; JavaScript coerces whatever number is passed, the imported function takes the integer: f(a, b)" + Environment.NewLine)));
    Assert.That(output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line.TrimEnd('\r')), Is.EqualTo(new[] {
      $"{path}: type f: parameter a: i32 from 'a ^ b' at (3,8)",
      $"{path}: type f: parameter b: i32 from 'a ^ b' at (3,8)",
      $"{path}: type f: local x: u32 from '(a ^ b) >>> 0' at (3,7)",
      $"{path}: type f: result: f64 from 'x / 2' at (4,10)",
      Path.Combine(this._out, "snippet.mjs")
    }));

    // Without the flag nothing but the written file is printed, and a refused source explains nothing.
    Assert.That(this.Translate("function f(a) { return a; }").Output.Trim(), Is.EqualTo(Path.Combine(this._out, "snippet.mjs")));
    Assert.That(this.Translate("function f(a) { return this; }", "--explain-types").Output, Is.Empty);
  }

  /// <summary>
  /// <c>--jsdoc-contracts</c> takes a JSDoc integer type of a parameter as a contract (#2450): a call of the file that passes a
  /// literal past it is refused, where by default the parameter holds it, as JavaScript passes it.
  /// </summary>
  [Test]
  public void JsDocContracts_CheckTheStatedTypes() {
    const string source = "/** @param {uint8} b @returns {number} */\nfunction byte(b) { return b * 2; }\nfunction f() { return byte(-1); }";
    Assert.That(this.Translate(source).ExitCode, Is.EqualTo((int)ExitCode.Success));
    var (exitCode, _, error) = this.Translate(source, "--jsdoc-contracts");
    Assert.That(exitCode, Is.EqualTo((int)ExitCode.UnsupportedConstruct));
    Assert.That(error, Does.Contain("where uint8 is expected"));
  }

  /// <summary>
  /// <c>--export</c> picks functions out of a file that does not import as a whole; the names are
  /// separated by commas or given by repeating the option, and what the functions do not use is not noted.
  /// </summary>
  [TestCase("RotL32,RotR32")]
  [TestCase(" RotR32 , RotL32")]
  [TestCase("RotL32", "--export", "RotR32")]
  public void Translate_ExportsTheNamedFunctions(params string[] names) {
    var (exitCode, _, error) = Invoke(["translate", "--export", .. names, JavaScriptFixture.OpCodesPath, "--from", "javascript", "--to", "javascript", "--output", this._out]);
    Assert.That((exitCode, error), Is.EqualTo(((int)ExitCode.Success, "")));
    var module = File.ReadAllText(Path.Combine(this._out, "OpCodes.mjs"));
    Assert.That(module.Split('\n').Where(line => line.StartsWith("export function ", StringComparison.Ordinal)),
      Is.EqualTo(new[] { "export function RotL32(value, positions) {", "export function RotR32(value, positions) {" }));
  }

  /// <summary>
  /// The same IR goes to every target: Cipher's rotation becomes C# that the C# compiler accepts
  /// without complaint and that returns what the work order states for it.
  /// </summary>
  [Test]
  public void Translate_WritesCSharpFromJavaScript() {
    var (exitCode, _, error) = Invoke("translate", JavaScriptFixture.OpCodesPath, "--from", "javascript", "--to", "csharp", "--output", this._out, "--export", "RotL32", "--namespace", "Cipher");
    Assert.That((exitCode, error), Is.EqualTo(((int)ExitCode.Success, "")));
    var text = File.ReadAllText(Path.Combine(this._out, "OpCodes.cs"));
    Assert.That(text, Does.Contain("namespace Cipher;").And.Contain("public static uint RotL32(uint value, int positions) {"));
    foreach (var checking in new[] { false, true }) {
      var build = GeneratedCSharp.Compile(text, checking);
      Assert.That(build.ClassName, Is.EqualTo("Cipher.OpCodes"));
      Assert.That(build.Method("RotL32").Invoke(null, [0x12345678u, 8]), Is.EqualTo(878082066u));
    }
  }

  /// <summary>Test design 9 to 13: what the importer refuses is exit code 4 for a syntax error and 3 otherwise, and writes nothing.</summary>
  [TestCase("function f( {", new string[0], 4, "PLY1100: Unexpected end of input")]
  [TestCase("/** @param {symbol} a */ function f(a) { return a; }", new string[0], 3, "PLY1101: parameter 'a' of 'f' has no supported JSDoc type")]
  [TestCase("function f(a) { return a[0]; }", new string[0], 3, "PLY1101: parameter 'a' of 'f' is used as an array and needs a JSDoc type")]
  [TestCase("function f() { return this; }", new string[0], 3, "PLY1102: 'this' is not supported yet")]
  [TestCase("export function f(t) { return 2n * t; }", new string[0], 3, "PLY1102: '* on bigint and number' is not supported yet")]
  [TestCase("function f(n) { let x = 0; if (n > 1) x = new Uint8Array(n); return x; }", new string[0], 3, "PLY1105: 'x' holds both number and uint8[]")]
  [TestCase("function f(n) { let x; if (n > 1) x = 1; return x; }", new string[0], 3, "PLY1106: 'x' may be read before it is assigned")]
  [TestCase("function f() { }", new[] { "--export", "g" }, 3, "PLY1104: the file has no function 'g' to export")]
  [TestCase("const size = 4;", new string[0], 3, "PLY1102: 'a file without a function' is not supported yet")]
  public void RefusedSource_IsExitCode3Or4AndWritesNothing(string source, string[] further, int expected, string message) {
    var (exitCode, output, error) = this.Translate(source, further);
    Assert.That((exitCode, output), Is.EqualTo((expected, "")));
    Assert.That(error, Does.Match(@"^.*snippet\.js\(1,\d+\): error " + System.Text.RegularExpressions.Regex.Escape(message) + @"\r?\npolypiler: 1 error\(s\), 0 warning\(s\)\r?\n$"));
    Assert.That(Directory.Exists(this._out), Is.False);
    Assert.That((TranslateCommand.InvalidSource, TranslateCommand.UnsupportedConstruct), Is.EqualTo((4, 3)));
  }

  /// <summary>
  /// #3753 ruling: a write the frontend made as written although outside code may pass a frozen Array into it is warned of by every backend
  /// that does not type the frozen boundary read-only - PLY1109 at the write, naming the Array - and the translation is written, exit code 0,
  /// with the note naming the marked field and the write. A frozen Array the file itself passes there stays refused: exit code 3, nothing written.
  /// </summary>
  [TestCase("csharp", "net2.0", "List<int[]>")]
  [TestCase("javascript", null, null)]
  [TestCase("python", null, null)]
  public void AWriteMadeOnTheFrozenBoundary_IsAWarningOfABackendThatTypesNoBoundary(string target, string? profile, string? rows) {
    // C# types the boundary of one level on every profile (#3754), of nested rows from .NET Framework 4.5 on: rows before it.
    var source = rows is null
      ? "\"use strict\"; class G { constructor() { /** @type {number[]} */ this.S = Object.freeze([1, 2]); } /** @param {number[]} s */ t(s) { s[0] = 5; return s[0] + this.S[1]; } } function make() { return new G(); }"
      : "\"use strict\"; class G { constructor() { /** @type {number[][]} */ this.S = Object.freeze([Object.freeze([1, 2])]); } /** @param {number[]} s */ t(s) { s[0] = 5; return s[0] + this.S[0][1]; } } function make() { return new G(); }";
    var path = Path.Combine(this._directory, "snippet.js");
    File.WriteAllText(path, source);
    string[] chosen = profile is null ? [] : ["--profile", profile];
    var (exitCode, output, error) = Invoke(["translate", path, "--from", "javascript", "--to", target, .. chosen, "--output", this._out]);
    Assert.That((exitCode, output.Length > 0), Is.EqualTo((0, true)), error);
    var column = source.IndexOf("s[0] = 5", System.StringComparison.Ordinal) + 1;
    Assert.That(error, Does.Contain($"snippet.js(1,{column}): warning PLY1109: a store into an element of 's', into which outside code may pass a frozen Array: the frozen case is not enforced on this target"));
    Assert.That(error, Does.Contain("note js-frozen-boundary: read-only at the boundary: field G.S; writes safe only so: "));

    if (rows is not null)
      Assert.That(File.ReadAllText(Path.Combine(this._out, "snippet.cs")), Does.Contain($"public global::System.Collections.Generic.{rows} S;"));

    File.WriteAllText(path, source + " function use() { return make().t(Object.freeze([0, 0])); }");
    var frozen = Invoke(["translate", path, "--from", "javascript", "--to", target, .. chosen, "--output", Path.Combine(this._directory, "frozen")]);
    Assert.That((frozen.ExitCode, frozen.Output), Is.EqualTo((TranslateCommand.UnsupportedConstruct, "")), frozen.Error);
    Assert.That(frozen.Error, Does.Contain($"snippet.js(1,{column}): error PLY1102: 'a store into an element of an Array that may be frozen' is not supported yet").And.Not.Contain("PLY1109"));
  }

  /// <summary>
  /// #3754: C# types the frozen boundary read-only, so the write made on its promise is no warning; a frozen Array the file itself passes
  /// there stays refused as on every backend.
  /// </summary>
  [TestCase("net10.0", "public global::System.Collections.Generic.IReadOnlyList<int> S => this.SMutable;")]
  [TestCase("net2.0", "public global::System.Collections.ObjectModel.ReadOnlyCollection<int> S {")]
  public void AWriteMadeOnTheFrozenBoundary_IsNoWarningWhereCSharpTypesTheBoundary(string profile, string declaration) {
    const string source = "\"use strict\"; class G { constructor() { /** @type {number[]} */ this.S = Object.freeze([1, 2]); } /** @param {number[]} s */ t(s) { s[0] = 5; return s[0] + this.S[1]; } } function make() { return new G(); }";
    var path = Path.Combine(this._directory, "snippet.js");
    File.WriteAllText(path, source);
    var (exitCode, output, error) = Invoke("translate", path, "--from", "javascript", "--to", "csharp", "--profile", profile, "--output", this._out);
    Assert.That((exitCode, output.Length > 0), Is.EqualTo((0, true)), error);
    Assert.That(error, Does.Not.Contain("PLY1109").And.Contain("note js-frozen-boundary: read-only at the boundary: field G.S; writes safe only so: "));
    Assert.That(File.ReadAllText(Path.Combine(this._out, "snippet.cs")), Does.Contain(declaration));

    File.WriteAllText(path, source + " function use() { return make().t(Object.freeze([0, 0])); }");
    var frozen = Invoke("translate", path, "--from", "javascript", "--to", "csharp", "--profile", profile, "--output", Path.Combine(this._directory, "frozen"));
    Assert.That((frozen.ExitCode, frozen.Output), Is.EqualTo((TranslateCommand.UnsupportedConstruct, "")), frozen.Error);
    Assert.That(frozen.Error, Does.Contain("error PLY1102: 'a store into an element of an Array that may be frozen' is not supported yet"));
  }

  /// <summary>A command line that cannot be carried out is PLY0003, exit code 2, and names what exists.</summary>
  [TestCase(new[] { "A.js", "--from", "javascript", "--to", "javascript", "--output", "out", "--export" }, "option '--export' requires a value", TestName = "Misuse: --export without value")]
  [TestCase(new[] { "A.js", "--from", "javascript", "--to", "javascript", "--output", "out", "--export", " , " }, "the option '--export' names no function", TestName = "Misuse: --export without a name")]
  [TestCase(new[] { "A.cs", "--from", "csharp", "--to", "javascript", "--output", "out", "--export", "F" }, "the option '--export' does not apply to the source language 'csharp'", TestName = "Misuse: --export for C#")]
  [TestCase(new[] { "A.cs", "--from", "csharp", "--to", "javascript", "--output", "out", "--explain-types" }, "the option '--explain-types' does not apply to the source language 'csharp'", TestName = "Misuse: --explain-types for C#")]
  [TestCase(new[] { "A.js", "--explain-types=B.js", "--from", "javascript", "--to", "javascript", "--output", "out" }, "option '--explain-types' does not take a value", TestName = "Misuse: --explain-types takes no value")]
  [TestCase(new[] { "A.js", "--from", "typescript", "--to", "javascript", "--output", "out" }, "unknown source language 'typescript'; the prototype reads 'csharp', 'javascript', 'python', 'rust', 'perl', 'batch', 'msil', 'jvm', 'elf', 'cpp', 'vbscript', 'visualbasic', 'go', 'powerbasic', 'kotlin', 'java', 'x86-asm' and 'c'", TestName = "Misuse: unknown --from names the sources")]
  [TestCase(new[] { "A.js", "--from", "javascript", "--to", "cobol", "--output", "out" }, "unknown target language 'cobol'; the prototype writes 'javascript', 'csharp', 'python', 'rust', 'perl', 'batch', 'msil', 'jvm', 'cpp', 'elf', 'vbscript', 'visualbasic', 'go', 'kotlin' and 'powerbasic'", TestName = "Misuse: unknown --to names the targets")]
  public void Misuse_IsAUsageError(string[] arguments, string message) {
    var (exitCode, output, error) = Invoke(arguments.Prepend("translate").ToArray());
    Assert.That((exitCode, output), Is.EqualTo(((int)ExitCode.UsageError, "")));
    // A refusal of the grammar is the one line; a command that ran and refused ends with the tally line (issue #23).
    var tally = TranslateCommandTests.OfTheGrammar(message) ? "" : "polypiler: 1 error(s), 0 warning(s)" + Environment.NewLine;
    Assert.That(error, Is.EqualTo("polypiler: error PLY0003: " + message + Environment.NewLine + tally));
  }

  /// <summary>A source file that cannot be read is PLY0004, exit code 1.</summary>
  [Test]
  public void UnreadableFile_IsPly0004() {
    var (exitCode, output, error) = Invoke("translate", "missing.js", "--from", "javascript", "--to", "javascript", "--output", "out");
    Assert.That((exitCode, output), Is.EqualTo(((int)ExitCode.EnvironmentError, "")));
    Assert.That(error, Is.EqualTo("polypiler: error PLY0004: input 'missing.js' does not exist or is not readable" + Environment.NewLine + "polypiler: 1 error(s), 0 warning(s)" + Environment.NewLine));
  }

  /// <summary>The help names every language the command takes, and <c>--export</c>.</summary>
  [Test]
  public void Help_NamesTheLanguagesAndTheExportOption() {
    var help = Invoke("translate", "--help").Output;
    Assert.That(help, Does.Contain("usage: polypiler translate <path>... [options]").And.Contain("small subsets of its languages"));
    Assert.That(help, Does.Contain("  --from <csharp|javascript|python|rust|perl|batch|msil|jvm|elf|cpp|vbscript|visualbasic|go|powerbasic|kotlin|java|x86-asm|c> ").And.Contain("  --to <javascript|csharp|python|rust|perl|batch|msil|jvm|cpp|elf|vbscript|visualbasic|go|kotlin|powerbasic> ").And.Contain("  --output <directory> ")
      .And.Contain("  --export <name>[,<name>...] ").And.Contain("  --disable-opt <O####>[,<O####>...] ").And.Contain("  --explain-types "));
    Assert.That(Invoke("--help").Output, Does.Contain("  translate     translate source files or folders").And.Contain("small subsets of its languages"));
  }

}
