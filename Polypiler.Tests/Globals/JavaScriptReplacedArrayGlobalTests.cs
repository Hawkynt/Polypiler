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
    var output = Path.Combine(this._directory, "out-" + target.Replace(' ', '-'));
    using var written = new StringWriter();
    using var error = new StringWriter();
    var exitCode = Program.Run(["translate", path, "--from", "javascript", "--to", .. target.Split(' '), "--output", output], written, error);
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

  /// <summary>
  /// The order of ECMA-262: the Array a variable of the module holds is taken before an index, a value, a position, a separator or an
  /// argument runs the function that replaces it, a <c>for…of</c> goes on over the Array it began with, and a loop the length of the
  /// Array bounds proves no access to the one that replaced it. The expected values are node's.
  /// </summary>
  [TestCase("let N = [1, 2]; function swap() { N = [7, 8]; return 5; } export function f() { const A = N; N[0] += swap(); return A[0] * 100 + N[0]; }", 607.0)]
  [TestCase("let N = [1, 2, 3]; function swap() { N = [7]; return 1; } export function f() { return N[swap()]; }", 2.0)]
  [TestCase("let N = [1, 2, 3]; function swap() { N = [7, 8, 9]; return 2; } export function f() { const A = N; const v = (N[0] = swap()); return A[0] * 100 + N[0] * 10 + v; }", 272.0)]
  [TestCase("let L = [1, 2, 3]; function swap() { L = [7, 8, 9]; L.push(1); return 2; } export function f() { const A = L; const v = (L[0] = swap()); return A[0] * 100 + L[0] * 10 + v; }", 272.0)]
  [TestCase("let N = [1, 2, 3]; export function f() { let s = 0; for (const x of N) { s = s * 10 + x; N = [9]; } return s * 10 + N.length; }", 1231.0)]
  [TestCase("let N = [1, 2, 3]; function swap() { N = [7]; return 1; } export function f() { return N.slice(swap(), 3).length * 10 + N.length; }", 21.0)]
  [TestCase("let N = ['a', 'b']; function swap() { N = ['c']; return '--'; } export function f() { return N.join(swap()).length * 10 + N.join('+').length; }", 41.0)]
  [TestCase("let N = new Uint8Array([1, 2, 3, 4]); function swap() { N = new Uint8Array([9, 9]); return new Uint8Array([6, 6]); } export function f() { const A = N; N.set(swap(), 1); return A[1] * 10 + N[1]; }", 69.0)]
  [TestCase("let N = new Uint8Array(4); function shrink() { N = new Uint8Array(1); } export function f() { let s = 0; for (let i = 0; i < N.length; i++) { if (i === 0) N[3] = 1; s += 1; shrink(); N[i] = 5; } return N[0] * 10 + s; }", 51.0)]
  public void TheArrayIsTakenBeforeWhatReplacesIt(string source, double expected) {
    var module = Imported(source);
    Assert.That(Convert.ToDouble(IrInterpreter.Call(module, "f", [])), Is.EqualTo(expected));
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content, false);
    Assert.That(Convert.ToDouble(compiled.Method("f").Invoke(null, [])), Is.EqualTo(expected));
  }

  /// <summary>
  /// Order: a declaration whose value the module computes as it loads gives the variable its Array, also where a function the module ran
  /// before gave it another, longer one. The expected values are node's: the length, then the first element.
  /// </summary>
  [TestCase("const T = [1, 2, 3, 4]; function early() { N = [9, 9, 9, 9, 9]; }\nearly(); var N = T.slice(0, 2); export function f() { return N.length * 100 + N[0]; }", 201.0)]
  [TestCase("const T = [1, 2, 3, 4]; let N = T.slice(0, 2); N = T.slice(1); export function f() { return N.length * 100 + N[0]; }", 302.0)]
  public void ADeclarationComputedAsTheModuleLoads_ReplacesTheArrayGivenBefore(string source, double expected) {
    var module = Imported(source);
    Assert.That(Convert.ToDouble(IrInterpreter.Call(module, "f", [])), Is.EqualTo(expected));
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content, false);
    Assert.That(Convert.ToDouble(compiled.Method("f").Invoke(null, [])), Is.EqualTo(expected));
  }

  /// <summary>
  /// An exported variable a statement gives another Array (#3783 with #3938) is read by importers and written by the module alone: a
  /// property with a private setter in C#, a plain Array before and after in JavaScript where every Array it is given is listed, a typed
  /// array before and after where one is not, and a getter where the target is CommonJS, as the binding is live.
  /// </summary>
  [TestCase("export let N = [1, 2]; export function f() { N = [7, 8, 9]; return N.length; }", "csharp", "public static int[] N { get; private set; } = new int[] { 1, 2 };", "N = new int[] { 7, 8, 9 };")]
  [TestCase("export let N = [1, 2]; export function f() { N = [7, 8, 9]; return N.length; }", "javascript", "export let N = [1, 2];", "N = [7, 8, 9];")]
  [TestCase("export let N = [1, 2]; function mk() { const a = [4, 5]; a[0] = 9; return a; } export function f() { N = mk(); return N.length; }", "javascript", "export let N = new Int32Array([1, 2]);", "N = mk();")]
  [TestCase("export let N = [1, 2]; export function f() { N = [7, 8, 9]; return N.length; }", "javascript --module cjs", "Object.defineProperty(exports, \"N\"", "N = [7, 8, 9];")]
  public void AnExportedReplacedArray_IsALiveBinding(string source, string target, string declared, string replaced) {
    var (exitCode, error, text) = this.Translate(source, target);
    Assert.That(exitCode, Is.EqualTo(0), error);
    Assert.That(text, Does.Contain(declared).And.Contain(replaced), text);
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
  [TestCase("go", "= []int32{1, 2}", "n = []int32{7}")]
  [TestCase("rust", "static N: LazyLock<Mutex<Vec<i32>>> = LazyLock::new(|| Mutex::new(vec![1, 2]));", "ply_with(&N, |n| *n = vec![7]);")]
  [TestCase("cpp", "std::vector<std::int32_t> ply_g_n = {1, 2};", "ply_g_n = std::vector<std::int32_t>{7};")]
  public void EachTarget_WritesTheReplacedArrayGlobal(string target, string declared, string replaced) {
    var (exitCode, error, text) = this.Translate(Swap, target);
    Assert.That(exitCode, Is.EqualTo(0), error);
    Assert.That(text, Does.Contain(declared).And.Contain(replaced), text);
  }

  /// <summary>Boundary: an array global no statement replaces keeps the fixed form in C#, JavaScript, Go, Rust and C++.</summary>
  [TestCase("csharp", "private static readonly int[] N")]
  [TestCase("javascript", "const N = new Int32Array([1, 2]);")]
  [TestCase("go", "= []int32{1, 2}")]
  [TestCase("rust", "static N: Mutex<[i32; 2]>")]
  [TestCase("cpp", "std::vector<std::int32_t> ply_g_n = {1, 2};")]
  public void AnArrayGlobalNothingReplaces_KeepsItsFixedForm(string target, string declared) {
    var (exitCode, error, text) = this.Translate("let N = [1, 2]; export function f(k) { N[0] = k | 0; return N[0] + N[1]; }", target);
    Assert.That(exitCode, Is.EqualTo(0), error);
    Assert.That(text, Does.Contain(declared), text);
  }

  /// <summary>
  /// Exception: Rust keeps the Array in a vector behind a lock, so it refuses by name what would need the old one after the replacement,
  /// or an Array that something else may hold.
  /// </summary>
  [TestCase("let N = [1, 2, 3]; function swap() { N = [7]; return 1; } export function f() { return N[swap()]; }", "the global array 'N' used with an operand that replaces it")]
  [TestCase("let N = [1, 2]; function swap() { N = [7, 8, 9]; return 5; } export function f() { N[0] = swap(); return N[0]; }", "the global array 'N' used with an operand that replaces it")]
  [TestCase("let N = [1, 2]; function reset(a) { N = a; } export function f() { const b = [3, 4]; reset(b); b[0] = 9; return N[0]; }", "the global array 'N' given an array another variable, field or function may hold")]
  [TestCase("let N = [1, 2]; export function f() { const b = [3, 4]; N = b; b[0] = 9; return N[0]; }", "the global array 'N' given an array another variable, field or function may hold")]
  [TestCase("class C { constructor() { this.a = [1, 2]; } } let N = [1]; export function f() { const c = new C(); N = c.a; c.a[0] = 9; return N[0]; }", "the global array 'N' given an array another variable, field or function may hold")]
  [TestCase("let N = [1, 2]; const H = [N, N]; function swap() { N = [7]; } export function f() { swap(); return H[1][0]; }", "the global 'H' whose first value holds the global array 'N', which a statement replaces")]
  public void Rust_RefusesWhatItsVectorCannotShare(string source, string reason) {
    var (exitCode, error, _) = this.Translate(source, "rust");
    Assert.That(exitCode, Is.EqualTo(3), error);
    Assert.That(error, Does.Contain("PLY1550").And.Contain(reason));
  }

  /// <summary>Equivalence: Rust moves an Array nothing else holds into the global - one a local made and used no more, one a function made, one of a choice.</summary>
  [TestCase("let N = [1, 2]; export function f() { const b = [3, 4]; b[1] = 6; N = b; return N[0]; }", "ply_with(&N, |n| *n = b);")]
  [TestCase("let N = [1, 2]; function make(k) { const r = [k, k + 1]; return r; } export function f() { N = make(4); return N[1]; }", "*n = value);")]
  [TestCase("let N = [1, 2]; export function f(k) { N = k > 1 ? [3] : [4, 5]; return N[0]; }", "vec![4, 5]")]
  public void Rust_MovesAnArrayNothingElseHolds(string source, string expected) {
    var (exitCode, error, text) = this.Translate(source, "rust");
    Assert.That(exitCode, Is.EqualTo(0), error);
    Assert.That(text, Does.Contain(expected), text);
  }

  /// <summary>
  /// The other frontends that import such an assignment: Kotlin's array is a reference, taken before the index that replaces it (kotlinc:
  /// 27); C++ gives a new array, and a copy of another one is refused by name, as the IR would share the array where C++ copies it.
  /// </summary>
  [Test]
  public void AKotlinArrayAStatementReplaces_IsReplaced() {
    var result = Polypiler.Core.Frontends.Kotlin.KotlinFrontend.Import("m.kt", "var N = intArrayOf(1, 2, 3)\nfun swap(): Int { N = intArrayOf(7, 8, 9); return 1 }\nfun f(): Int { N = intArrayOf(1, 2, 3); return N[swap()] * 10 + N[0] }\n");
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", result.Diagnostics));
    Assert.That(Convert.ToInt32(IrInterpreter.Call(result.Module!, "f", [])), Is.EqualTo(27));
  }

  [TestCase("n = {7, 8, 9};", null)]
  [TestCase("n = m;", "the array variable 'n' assigned a copy of another array")]
  [TestCase("std::array<std::int32_t, 3> b = {7, 8, 9}; n = b;", "the array variable 'n' assigned a copy of another array")]
  public void ACppArrayAStatementAssigns_IsNewOrRefused(string statement, string? refused) {
    var source = "#include <array>\n#include <cstdint>\nstd::array<std::int32_t, 3> n = {1, 2, 3};\nstd::array<std::int32_t, 3> m = {4, 5, 6};\nstd::int32_t f() { " + statement + " return n[0] + m[0]; }\n";
    var result = Polypiler.Core.Frontends.Cpp.CppFrontend.Import("m.cpp", source);
    if (refused is null)
      Assert.That(Convert.ToInt32(IrInterpreter.Call(result.Module!, "f", [])), Is.EqualTo(11));
    else
      Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains(refused));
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
    var (exitCode, error, _) = this.Translate(Swap, "kotlin");
    Assert.That(exitCode, Is.EqualTo(3));
    Assert.That(error, Does.Contain("error PLY0174: the replaced array global N cannot be written by the kotlin backend yet"));
  }

  /// <summary>Exception: so is a replacement that stands inside an expression.</summary>
  [TestCase("jvm")]
  public void ABackendWithoutTheForm_RefusesAReplacementInsideAnExpression(string target) {
    var (exitCode, error, _) = this.Translate("let N = [1, 2, 3]; export function f() { return N[0] + (N = [5, 6])[1]; }", target);
    Assert.That(exitCode, Is.EqualTo(3));
    Assert.That(error, Does.Contain($"error PLY0174: the replaced array global N cannot be written by the {target} backend yet"));
  }

}
