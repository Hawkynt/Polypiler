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
/// An array variable of the module that a function replaces (#3938), translated and run on C#, JavaScript, Python and Perl, against node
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
