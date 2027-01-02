using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using NUnit.Framework;
using Polypiler.Cli;

namespace Polypiler.Tests.Globals;

/// <summary>
/// An array variable of the module that a function replaces (#3938), translated and run on C#, JavaScript, Python, Perl and C++ (#4017), against node
/// running the source: a store through an alias reaches the global, as it is the same Array, and an alias taken before the replacement
/// keeps the old Array.
/// </summary>
[TestFixture, Category("EndToEnd")]
public sealed class JavaScriptReplacedArrayGlobalEndToEndTests {

  private const string Source = "let N = [1, 2];\nexport function alias() { const A = N; A[0] = 9; return N[0]; }\n"
    + "export function swap() { const A = N; N = [7]; return A[0] * 10 + N.length; }\n"
    + "function next() { M = [7, 8]; c = 5; return 1; }\nlet M = [1, 2, 3];\nlet c = 1;\nfunction add(a, b) { return a * 10 + b; }\nfunction first(a, b) { return a[0] * 10 + b; }\n"
    + "export function taken() { M = [1, 2, 3]; return M[next()]; }\n"
    + "export function store() { M = [1, 2, 3]; const A = M; M[next()] = 40; return A[1] * 100 + M[1]; }\n"
    + "export function handed() { M = [1, 2, 3]; return first(M, next()); }\n"
    + "export function counted() { c = 1; return add(c, next()); }\n"
    + "export function chosen(k) { M = [1, 2, 3]; return first(k > 1 ? [4] : M, next()); }\n";

  /// <summary>The calls of the module, in order: what a function replaces is read before it runs (#3938).</summary>
  private static readonly string[] _calls = ["alias()", "swap()", "taken()", "store()", "handed()", "counted()", "chosen(1)"];

  private string _directory = "";

  [SetUp]
  public void CreateWorkingDirectory() {
    this._directory = Path.Combine(Path.GetTempPath(), "polypiler-replaced-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(this._directory);
    File.WriteAllText(Path.Combine(this._directory, "m.mjs"), Source);
  }

  [TearDown]
  public void DeleteWorkingDirectory() => Directory.Delete(this._directory, true);

  private double[] Expected() {
    File.WriteAllText(Path.Combine(this._directory, "oracle.mjs"), "import * as m from './m.mjs';\n" + string.Concat(_calls.Select(call => $"console.log(m.{call});\n")));
    return Numbers(Run("node", this._directory, "oracle.mjs"));
  }

  private static double[] Numbers(string output)
    => [.. output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(line => double.Parse(line, CultureInfo.InvariantCulture))];

  private string Translate(string target) {
    var output = Path.Combine(this._directory, "out-" + target);
    using var written = new StringWriter();
    using var error = new StringWriter();
    var exitCode = Program.Run(["translate", Path.Combine(this._directory, "m.mjs"), "--from", "javascript", "--to", target, "--output", output], written, error);
    Assert.That(exitCode, Is.Zero, error.ToString());
    return output;
  }

  private static string Single(string directory, string pattern) => Directory.EnumerateFiles(directory, pattern, SearchOption.AllDirectories).Single();

  private static string Run(string program, string directory, params string[] arguments) {
    var start = new ProcessStartInfo(program, arguments) { WorkingDirectory = directory, RedirectStandardOutput = true, RedirectStandardError = true };
    using var process = Process.Start(start)!;
    var error = process.StandardError.ReadToEndAsync();
    var output = process.StandardOutput.ReadToEnd();
    process.WaitForExit();
    Assert.That(process.ExitCode, Is.Zero, program + ": " + error.Result + output);
    return output;
  }

  [Test]
  public void CSharp_ReplacesTheArrayAsNodeDoes() {
    var output = this.Translate("csharp");
    var files = Directory.EnumerateFiles(output, "*.cs", SearchOption.AllDirectories).ToArray();
    var text = string.Join("\n", files.Select(File.ReadAllText));
    var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
      .Where(path => Path.GetFileName(path).StartsWith("System.", StringComparison.Ordinal) || Path.GetFileName(path) is "netstandard.dll" or "mscorlib.dll")
      .Select(path => MetadataReference.CreateFromFile(path));
    var compilation = CSharpCompilation.Create("replaced", files.Select(path => CSharpSyntaxTree.ParseText(File.ReadAllText(path))), references,
      new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: true));
    using var image = new MemoryStream();
    var emitted = compilation.Emit(image);
    Assert.That(emitted.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).Select(diagnostic => diagnostic.ToString()), Is.Empty, text);
    image.Position = 0;
    var context = new AssemblyLoadContext("replaced", true);
    try {
      var type = context.LoadFromStream(image).GetTypes().Single(candidate => candidate.GetMethod("swap", BindingFlags.Public | BindingFlags.Static) is not null);
      double Call(string call) {
        var method = type.GetMethod(call[..call.IndexOf('(')], BindingFlags.Public | BindingFlags.Static)!;
        return Convert.ToDouble(method.Invoke(null, [.. method.GetParameters().Select(parameter => Convert.ChangeType(1, parameter.ParameterType, CultureInfo.InvariantCulture))]), CultureInfo.InvariantCulture);
      }

      Assert.That(_calls.Select(Call).ToArray(), Is.EqualTo(this.Expected()), text);
      Assert.That(text, Does.Contain("private static int[] N"), "the replaced global is not readonly");
    } finally {
      context.Unload();
    }
  }

  /// <summary>Compiles the translated C++ with a driver that prints what each of <paramref name="called"/> returns, and runs it.</summary>
  private double[] CompiledCpp(params string[] called) {
    var compiler = Backends.Cpp.CppTestHarness.Compiler;
    if (compiler is null)
      Assert.Ignore("No C++ compiler (g++/clang++) found on this runner.");
    var output = this.Translate("cpp");
    var header = Path.GetFileName(Single(output, "*.hpp"));
    var space = Path.GetFileNameWithoutExtension(header);
    var translated = Single(output, "*.cpp");
    var calls = string.Concat(called.Select(call => $"  std::printf(\"%.17g\\n\", static_cast<double>({space}::{call}));\n"));
    File.WriteAllText(Path.Combine(output, "driver.cpp"), $"#include \"{header}\"\n#include <cstdio>\n\nint main() {{\n{calls}  return 0;\n}}\n");
    var runner = Path.Combine(output, OperatingSystem.IsWindows() ? "runner.exe" : "runner");
    Run(compiler!, output, "-std=c++20", "-Wall", "-Wextra", "-Werror", "-o", runner, translated, "driver.cpp");
    return Numbers(Run(runner, output));
  }

  [Test]
  public void Cpp_ReplacesTheArrayAsNodeDoes() {
    var expected = this.Expected();
    Assert.That(this.CompiledCpp(_calls), Is.EqualTo(expected));
  }

  /// <summary>
  /// The cases of the IR test on C++: the top level replaces the Array (2), a destructuring target (5), an empty Array (0), a store through
  /// an alias the global sees before the replacement (399), a loop of the top level that read the Array before (2), a replacement
  /// inside an expression (7).
  /// </summary>
  [TestCase("let N = [1]; N = [2, 3]; export function f() { return N.length; }", 2.0)]
  [TestCase("let N = [1, 2]; export function f() { [N] = [[5]]; return N[0]; }", 5.0)]
  [TestCase("let N = [1, 2]; export function f() { N = []; return N.length; }", 0.0)]
  [TestCase("let N = [1, 2]; export function f() { const A = N; A[0] = 9; N = [N[0], 3]; return A[0] + N[0] * 10 + N[1] * 100; }", 399.0)]
  [TestCase("let N = ['a', 'b']; const R = []; function reg(x) { R.push(x); } for (let i = 0; i < N.length; ++i) reg(N[i]); export function f() { N = ['c']; return R.length; }", 2.0)]
  [TestCase("let N = [1, 2, 3]; export function f() { return N[0] + (N = [5, 6])[1]; }", 7.0)]
  public void Cpp_EachReplacement_RunsAsNodeDoes(string source, double expected) {
    File.WriteAllText(Path.Combine(this._directory, "m.mjs"), source);
    Assert.That(this.CompiledCpp("f()"), Is.EqualTo(new[] { expected }));
  }

  /// <summary>
  /// A variable that only looks into the Array holds the old one after the replacement, though the source writes down the numbers of it: an
  /// alias, one a function is given, the Array a loop goes over, the one a method is called on, an alias a closure reads, one a choice gives,
  /// one that is searched, which is a list.
  /// </summary>
  [TestCase("let N = [1, 2, 3]; function swap() { N = [7, 8]; return 1; } export function f() { const A = N; swap(); return A[0] * 10 + N.length; }", 12.0)]
  [TestCase("let N = [1, 2, 3]; function swap() { N = [7, 8]; return 1; } function sum(a) { let t = 0; for (let i = 0; i < a.length; ++i) t = t * 10 + a[i]; return t; } export function f() { const A = N; swap(); return sum(A) * 100 + sum(N); }", 12378.0)]
  [TestCase("let N = [1, 2, 3]; function swap() { N = [7, 8]; return 1; } export function f() { let t = 0; for (const x of N) { if (t < 1) swap(); t = t * 10 + x; } return t; }", 123.0)]
  [TestCase("let N = [1, 2, 3]; function swap() { N = [7, 8]; return 1; } export function f() { const S = N.slice(swap()); return S[0] * 10 + S.length; }", 22.0)]
  [TestCase("let N = [1, 2, 3]; function swap() { N = [7, 8]; return 1; } export function f() { const A = N; const g = () => A[0] * 10 + N[0]; const a = g(); swap(); return a * 100 + g(); }", 1117.0)]
  [TestCase("let N = [1, 2, 3]; function swap() { N = [7, 8]; return 1; } export function f() { const A = N; swap(); return (N.length > 1 ? A : N)[0]; }", 1.0)]
  [TestCase("let N = [1, 2, 3]; function swap() { N = [7, 8]; return 1; } export function f() { const A = N; swap(); return (A.includes(3) ? 10 : 0) + (N.includes(3) ? 1 : 0); }", 10.0)]
  public void Cpp_WhatOnlyReadsTheArray_KeepsTheOldOne(string source, double expected) {
    File.WriteAllText(Path.Combine(this._directory, "m.mjs"), source);
    Assert.That(this.CompiledCpp("f()"), Is.EqualTo(new[] { expected }));
  }

  /// <summary>
  /// A table with more than one name (#4807) whose name an expression gives another Array: another name of rows, of numbers, of rows a
  /// function makes, a row of a list and the list itself.
  /// </summary>
  [TestCase("const S = [[1, 2, 3], [4, 5, 6]]; let T = S; function swap() { return (T = [[7, 8, 9], [2, 4, 1]]).length; } export function f() { const a = T; const z = swap(); return a[1][1] * 100 + T[1][1] * 10 + z; }", 542.0)]
  [TestCase("const S = [3, 1, 4, 1]; let T = S; export function f() { const a = T; const z = (T = [5, 9, 2]).length; return a[2] * 100 + T[2] * 10 + z; }", 423.0)]
  [TestCase("function mk(s) { const r = []; for (let i = 0; i < 2; ++i) { const q = []; for (let j = 0; j < 3; ++j) q.push(s * i + j); r.push(q); } return r; } const S = mk(2); let T = S; function swap() { return (T = [[7, 8, 9], [2, 4, 1]]).length; } export function f() { const a = T; const z = swap(); return a[1][1] * 100 + T[1][1] * 10 + z; }", 342.0)]
  [TestCase("let A = [1, 2, 3]; const B = [4, 5, 6]; const T = [A, B]; export function f() { const a = T[0]; const z = (A = [9, 8, 7]).length; return a[1] * 100 + T[0][1] * 10 + z; }", 223.0)]
  [TestCase("const A = [1, 2, 3]; const B = [4, 5, 6]; let T = [A, B]; export function f() { const a = T; const z = (T = [B, A]).length; return a[0][1] * 100 + T[0][1] * 10 + z; }", 252.0)]
  public void Cpp_AnotherNameOfATable_IsReplacedInAnExpression(string source, double expected) {
    File.WriteAllText(Path.Combine(this._directory, "m.mjs"), source);
    Assert.That(this.CompiledCpp("f()"), Is.EqualTo(new[] { expected }));
  }

  [Test]
  public void JavaScript_ReplacesTheArrayAsNodeDoes() {
    var output = this.Translate("javascript");
    var file = Path.GetFileName(Single(output, "*.mjs"));
    File.WriteAllText(Path.Combine(output, "run.mjs"), $"import * as m from './{file}';\n" + string.Concat(_calls.Select(call => $"console.log(m.{call});\n")));
    Assert.That(Numbers(Run("node", output, "run.mjs")), Is.EqualTo(this.Expected()), File.ReadAllText(Path.Combine(output, file)));
  }

  [Test]
  public void Python_ReplacesTheArrayAsNodeDoes() {
    var output = this.Translate("python");
    var module = Path.GetFileNameWithoutExtension(Single(output, "*.py"));
    var script = $"import sys\nsys.path.insert(0, '.')\nimport {module} as m\n" + string.Concat(_calls.Select(call => $"print(m.{call})\n"));
    Assert.That(Numbers(Run("python3", output, "-I", "-c", script)), Is.EqualTo(this.Expected()), File.ReadAllText(Single(output, "*.py")));
  }

  [Test]
  public void Perl_ReplacesTheArrayAsNodeDoes() {
    var output = this.Translate("perl");
    var file = Single(output, "*.pm");
    var text = File.ReadAllText(file);
    var package = Regex.Match(text, @"^package ([\w:]+);", RegexOptions.Multiline).Groups[1].Value;
    var script = $"require './{Path.GetRelativePath(output, file).Replace('\\', '/')}';\n" + string.Concat(_calls.Select(call => $"print {package}::{call}, \"\\n\";\n"));
    Assert.That(Numbers(Run(Backends.Perl.PerlTool.Executable, output, "-e", script)), Is.EqualTo(this.Expected()), text);
  }

}
