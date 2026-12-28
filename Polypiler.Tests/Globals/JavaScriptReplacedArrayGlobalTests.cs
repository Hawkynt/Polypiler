using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Cli;
using Polypiler.Core;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Globals;

/// <summary>
/// #3938: an array variable of the module that a statement gives another Array holds a reference, as a JavaScript <c>let</c> does: the
/// assignment replaces it, a reader that took the old one keeps it. The IR models it as any written global, the backends as a reassignable
/// array local; a backend without that form refuses it by name.
/// </summary>
[TestFixture]
public sealed class JavaScriptReplacedArrayGlobalTests {

  private const string Swap = "let N = [1, 2]; export function swap() { const A = N; N = [7]; return A[0] * 10 + N.length; }";

  private string _directory = "";

  [SetUp]
  public void CreateWorkingDirectory() {
    this._directory = Path.Combine(Path.GetTempPath(), "polypiler-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(this._directory);
  }

  [TearDown]
  public void DeleteWorkingDirectory() => Directory.Delete(this._directory, true);

  private static IrModule Imported(string source, string path = "m.mjs") {
    var result = JavaScriptFrontend.Import(path, source, null);
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", result.Diagnostics));
    Assert.That(IrVerifier.Verify(result.Module!), Is.Empty);
    return result.Module!;
  }

  private (int ExitCode, string Error, string Text) Translate(string source, string target) {
    var path = Path.Combine(this._directory, "m.mjs");
    File.WriteAllText(path, source);
    var output = Path.Combine(this._directory, "out-" + target);
    using var written = new StringWriter();
    using var error = new StringWriter();
    var exitCode = Program.Run(["translate", path, "--from", "javascript", "--to", target, "--output", output], written, error);
    var text = Directory.Exists(output) ? string.Join("\n", Directory.EnumerateFiles(output, "*", SearchOption.AllDirectories).Where(name => !name.EndsWith(".json", StringComparison.Ordinal)).Order(StringComparer.Ordinal).Select(File.ReadAllText)) : "";
    return (exitCode, error.ToString(), text);
  }

  /// <summary>
  /// Happy path, equivalence classes and boundaries: a function replaces the Array and an alias it took before keeps the old one (node:
  /// 11); the top level replaces it after its declaration (2); a destructuring target (5); an empty Array (0); the reproduction of the
  /// issue, whose function replaces the Array a loop of the top level read before (2); a store through an alias before the replacement, which the
  /// global sees, as it is the same Array (399).
  /// </summary>
  [TestCase(Swap, "swap", 11.0)]
  [TestCase("let N = [1]; N = [2, 3]; export function f() { return N.length; }", "f", 2.0)]
  [TestCase("let N = [1, 2]; export function f() { [N] = [[5]]; return N[0]; }", "f", 5.0)]
  [TestCase("let N = [1, 2]; export function f() { N = []; return N.length; }", "f", 0.0)]
  [TestCase("let N = [1, 2]; export function f() { const A = N; A[0] = 9; N = [N[0], 3]; return A[0] + N[0] * 10 + N[1] * 100; }", "f", 399.0)]
  [TestCase("let N = ['a', 'b']; const R = []; function reg(x) { R.push(x); } for (let i = 0; i < N.length; ++i) reg(N[i]); export function count() { N = ['c']; return R.length; }", "count", 2.0)]
  public void AnArrayVariableAStatementReplaces_IsReplaced_AndAnEarlierReaderKeepsTheOld(string source, string function, double expected) {
    var module = Imported(source);
    Assert.That(IrReplacedGlobals.Of(module), Is.EquivalentTo(new[] { "N" }));
    Assert.That(Convert.ToDouble(IrInterpreter.Call(module, function, [])), Is.EqualTo(expected));
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content, false);
    Assert.That(Convert.ToDouble(compiled.Method(function).Invoke(null, [])), Is.EqualTo(expected));
  }

  /// <summary>Equivalence: an Array only written element by element, or never, is not replaced, and keeps the form of one array.</summary>
  [TestCase("let N = [1, 2]; export function f(k) { N[0] = k; return N[0]; }")]
  [TestCase("const N = [1, 2]; export function f() { return N[1]; }")]
  public void AnArrayWrittenOnlyByElement_IsNotReplaced(string source)
    => Assert.That(IrReplacedGlobals.Of(Imported(source)), Is.Empty);

  /// <summary>The verifier: an array global may be assigned another array; a read-only one may not, as no read-only global may.</summary>
  [Test]
  public void TheVerifier_TakesAReplacedArrayGlobal_AndRefusesAReadOnlyOne() {
    var type = IrType.Array(IrType.U8);
    IrModule Assigning(IrGlobal table) => new("M", [new IrFunction("F", true, IrType.Void, [], [], new IrBlock([new IrGlobalAssign(table, new IrNewArray(type, new IrConst(IrType.I32, 1)))]))]) { Globals = [table] };
    var table = new IrGlobal("table", type, new IrNewArray(type, new IrConst(IrType.I32, 4)));
    Assert.That(IrVerifier.Verify(Assigning(table)), Is.Empty);
    Assert.That(IrReplacedGlobals.Of(Assigning(table)), Is.EquivalentTo(new[] { "table" }));
    Assert.That(IrVerifier.Verify(Assigning(table with { Mutability = IrGlobalMutability.ReadOnly })).Select(diagnostic => diagnostic.Message),
      Has.Some.Contains("a readonly global without an initializer of its kind, or one that a function writes"));
  }

  /// <summary>Each of the six targets writes the replaced Array as it writes a reassignable array local; one only read keeps its fixed form.</summary>
  [TestCase("csharp", "private static int[] N = new int[] { 1, 2 };", "N = new int[] { 7 };")]
  [TestCase("javascript", "let N = new Int32Array([1, 2]);", "N = new Int32Array([7]);")]
  [TestCase("python", "_n: list[int] = [1, 2]", "    global _n")]
  [TestCase("perl", "our $_g_n;", "$_g_n = [7];")]
  [TestCase("rust", "static N: LazyLock<Mutex<Vec<i32>>> = LazyLock::new(|| Mutex::new(vec![1, 2]));", "ply_with(&N, |n| *n = vec![7]);")]
  [TestCase("cpp", "std::vector<std::int32_t> ply_g_n = {1, 2};", "ply_g_n = std::vector<std::int32_t>{7};")]
  public void EachTarget_WritesTheReplacedArrayGlobal(string target, string declared, string replaced) {
    var (exitCode, error, text) = this.Translate(Swap, target);
    Assert.That(exitCode, Is.EqualTo(0), error);
    Assert.That(text, Does.Contain(declared).And.Contain(replaced), text);
  }

  /// <summary>Boundary: an array global no statement replaces keeps the fixed form in C#, JavaScript, Rust and C++.</summary>
  [TestCase("csharp", "private static readonly int[] N")]
  [TestCase("javascript", "const N = new Int32Array([1, 2]);")]
  [TestCase("rust", "static N: Mutex<[i32; 2]>")]
  [TestCase("cpp", "std::vector<std::int32_t> ply_g_n = {1, 2};")]
  public void AnArrayGlobalNothingReplaces_KeepsItsFixedForm(string target, string declared) {
    var (exitCode, error, text) = this.Translate("let N = [1, 2]; export function f(k) { N[0] = k | 0; return N[0] + N[1]; }", target);
    Assert.That(exitCode, Is.EqualTo(0), error);
    Assert.That(text, Does.Contain(declared), text);
  }

  /// <summary>
  /// C++ (#4017): a replaced global whose elements the source writes down is no <c>constexpr</c> table, whatever reads it; one an alias
  /// writes through is shared, so the store reaches the global and the replacement leaves the alias the old array.
  /// </summary>
  [TestCase("let N = [1]; N = [2, 3]; export function f() { return N.length; }", "std::vector<std::int32_t> ply_g_n = {1};", "ply_g_n = std::vector<std::int32_t>{2, 3};")]
  [TestCase("let N = [1, 2]; export function f() { N = []; return N.length; }", "std::vector<std::int32_t> ply_g_n = {1, 2};", "ply_g_n = std::vector<std::int32_t>{};")]
  [TestCase("let N = [1, 2]; export function f() { const A = N; A[0] = 9; N = [7]; return A[0] + N[0]; }",
    "std::shared_ptr<std::vector<std::int32_t>> ply_g_n = std::make_shared<std::vector<std::int32_t>>(std::vector<std::int32_t>{1, 2});",
    "ply_g_n = std::make_shared<std::vector<std::int32_t>>(std::vector<std::int32_t>{7});")]
  public void Cpp_AReplacedArrayGlobal_IsNoTable_AndIsSharedWhereAnAliasWrites(string source, string declared, string replaced) {
    var (exitCode, error, text) = this.Translate(source, "cpp");
    Assert.That(exitCode, Is.EqualTo(0), error);
    Assert.That(text, Does.Contain(declared).And.Contain(replaced).And.Not.Contain("constexpr std::array"), text);
  }

  /// <summary>Exception: a backend without the form refuses the module by name, exit code 3, PLY0174.</summary>
  [Test]
  public void ABackendWithoutTheForm_RefusesByName() {
    var (exitCode, error, _) = this.Translate(Swap, "go");
    Assert.That(exitCode, Is.EqualTo(3));
    Assert.That(error, Does.Contain("error PLY0174: the replaced array global N cannot be written by the go backend yet"));
  }

}
