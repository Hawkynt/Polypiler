using System;
using System.Collections.Generic;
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

namespace Polypiler.Tests.Frontends.JavaScript;

/// <summary>
/// The exported values of a JavaScript module translated and run on each target (#3783), against node running the source: an importer
/// that stores into an exported Array is read by the module's own function afterwards, and a later write of the module to an exported
/// let is what the importer reads then, and an exported Array the module writes holds the fraction an importer stores, as node's does.
/// </summary>
[TestFixture, Category("EndToEnd")]
public sealed class JavaScriptExportedValuesEndToEndTests {

  private const string Source = "export const T = [1, 2];\nexport let n = 1;\nexport function bump() { n = n + 1; return n; }\nexport function first() { return T[0]; }\n"
    + "export const W = [1, 2];\nexport function reset() { W[1] = 0; }\nexport function second() { return W[0]; }\n";

  private string _directory = "";

  [SetUp]
  public void CreateWorkingDirectory() {
    this._directory = Path.Combine(Path.GetTempPath(), "polypiler-exports-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(this._directory);
    File.WriteAllText(Path.Combine(this._directory, "m.mjs"), Source);
  }

  [TearDown]
  public void DeleteWorkingDirectory() => Directory.Delete(this._directory, true);

  /// <summary>What node prints for the source: the element the importer stored, then the let after the module's write.</summary>
  private double[] Expected() {
    File.WriteAllText(Path.Combine(this._directory, "oracle.mjs"), "import * as m from './m.mjs';\nm.T[0] = 9;\nconsole.log(m.first());\nm.bump();\nconsole.log(m.n);\nm.W[0] = 9.5;\nconsole.log(m.second());\n");
    return Numbers(Run("node", this._directory, "oracle.mjs"));
  }

  private static double[] Numbers(string output)
    => [.. output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(line => double.Parse(line, CultureInfo.InvariantCulture))];

  private string Translate(string target, params string[] options) {
    var output = Path.Combine(this._directory, "out-" + target + string.Concat(options));
    using var written = new StringWriter();
    using var error = new StringWriter();
    var exitCode = Program.Run(["translate", Path.Combine(this._directory, "m.mjs"), "--from", "javascript", "--to", target, "--output", output, .. options], written, error);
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

  [TestCase("esm", ".mjs", "import * as m from './{0}';\n")]
  [TestCase("cjs", ".cjs", "const m = require('./{0}');\n")]
  [TestCase("iife", ".js", "const m = (0, eval)(require('fs').readFileSync(__dirname + '/{0}', 'utf8') + '; Lib');\n")]
  public void JavaScript_HandsOutTheValuesAsNodeDoes(string format, string extension, string load) {
    var output = format == "iife" ? this.Translate("javascript", "--module", format, "--global", "Lib") : this.Translate("javascript", "--module", format);
    var file = Path.GetFileName(Single(output, "*" + extension));
    var driver = format == "esm" ? "run.mjs" : "run.cjs";
    File.WriteAllText(Path.Combine(output, driver), string.Format(CultureInfo.InvariantCulture, load, file) + "m.T[0] = 9;\nconsole.log(m.first());\nm.bump();\nconsole.log(m.n);\nm.W[0] = 9.5;\nconsole.log(m.second());\n");
    Assert.That(Numbers(Run("node", output, driver)), Is.EqualTo(this.Expected()), File.ReadAllText(Path.Combine(output, file)));
  }

  [Test]
  public void Python_HandsOutTheValuesAsNodeDoes() {
    var output = this.Translate("python");
    var module = Path.GetFileNameWithoutExtension(Single(output, "*.py"));
    var script = $"import sys\nsys.path.insert(0, '.')\nimport {module} as m\nm.T[0] = 9\nprint(m.first())\nm.bump()\nprint(m.n)\nm.W[0] = 9.5\nprint(m.second())\n";
    Assert.That(Numbers(Run("python3", output, "-I", "-c", script)), Is.EqualTo(this.Expected()), File.ReadAllText(Single(output, "*.py")));
  }

  [Test]
  public void Perl_HandsOutTheValuesAsNodeDoes() {
    var output = this.Translate("perl");
    var file = Single(output, "*.pm");
    var text = File.ReadAllText(file);
    var package = Regex.Match(text, @"^package ([\w:]+);", RegexOptions.Multiline).Groups[1].Value;
    var script = $"require './{Path.GetRelativePath(output, file).Replace('\\', '/')}';\n${package}::T->[0] = 9;\nprint {package}::first(), \"\\n\";\n{package}::bump();\nprint ${package}::n, \"\\n\";\n${package}::W->[0] = 9.5;\nprint {package}::second(), \"\\n\";\n";
    Assert.That(Numbers(Run(Backends.Perl.PerlTool.Executable, output, "-e", script)), Is.EqualTo(this.Expected()), text);
  }

  [Test]
  public void CSharp_HandsOutTheValuesAsNodeDoes() {
    var output = this.Translate("csharp");
    var text = string.Join("\n", Directory.EnumerateFiles(output, "*.cs", SearchOption.AllDirectories).Select(File.ReadAllText));
    var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
      .Where(path => Path.GetFileName(path).StartsWith("System.", StringComparison.Ordinal) || Path.GetFileName(path) is "netstandard.dll" or "mscorlib.dll")
      .Select(path => MetadataReference.CreateFromFile(path));
    var compilation = CSharpCompilation.Create("exports", Directory.EnumerateFiles(output, "*.cs", SearchOption.AllDirectories).Select(path => CSharpSyntaxTree.ParseText(File.ReadAllText(path))),
      references, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: true));
    using var image = new MemoryStream();
    var emitted = compilation.Emit(image);
    Assert.That(emitted.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).Select(diagnostic => diagnostic.ToString()), Is.Empty, text);
    image.Position = 0;
    var context = new AssemblyLoadContext("exports", true);
    try {
      var type = context.LoadFromStream(image).GetTypes().Single(candidate => candidate.GetMethods(BindingFlags.Public | BindingFlags.Static).Any(method => method.Name.Equals("bump", StringComparison.OrdinalIgnoreCase)));
      object? Member(string name) => type.GetMember(name, BindingFlags.Public | BindingFlags.Static | BindingFlags.IgnoreCase).Single() switch {
        FieldInfo field => field.GetValue(null),
        PropertyInfo property => property.GetValue(null),
        var other => throw new AssertionException($"{other} is no field or property")
      };
      object? Call(string name) => type.GetMethods(BindingFlags.Public | BindingFlags.Static).Single(method => method.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).Invoke(null, []);
      var table = (Array)Member("T")!;
      table.SetValue(Convert.ChangeType(9, table.GetType().GetElementType()!, CultureInfo.InvariantCulture), 0);
      var first = Convert.ToDouble(Call("first"), CultureInfo.InvariantCulture);
      Call("bump");
      var n = Convert.ToDouble(Member("n"), CultureInfo.InvariantCulture);
      var written = (Array)Member("W")!;
      written.SetValue(Convert.ChangeType(9.5, written.GetType().GetElementType()!, CultureInfo.InvariantCulture), 0);
      Assert.That(new[] { first, n, Convert.ToDouble(Call("second"), CultureInfo.InvariantCulture) }, Is.EqualTo(this.Expected()), text);
      Assert.That(type.GetProperty("n", BindingFlags.Public | BindingFlags.Static | BindingFlags.IgnoreCase)?.SetMethod?.IsPublic ?? false, Is.False, "a caller writes the let");
    } finally {
      context.Unload();
    }
  }

  [Test]
  public void Rust_HandsOutTheValuesAsNodeDoes() {
    var output = this.Translate("rust");
    var source = Directory.EnumerateFiles(Path.Combine(output, "src"), "*.rs").Single(path => Path.GetFileName(path) is not ("lib.rs" or "error.rs"));
    var text = File.ReadAllText(source);
    var module = Path.GetFileNameWithoutExtension(source);
    var element = Regex.Match(text, @"pub static T: (?:LazyLock<)?Mutex<(?:Vec<|\[)(\w+)").Groups[1].Value;
    Assert.That(element, Is.Not.Empty, text);
    var nine = element.StartsWith('f') ? "9.0" : "9";
    var edition = Regex.Match(File.ReadAllText(Path.Combine(output, "Cargo.toml")), "edition = \"(\\d+)\"").Groups[1].Value;
    var library = Path.Combine(output, "libexported.rlib");
    Run("rustc", output, "--edition", edition, "--crate-type", "lib", "--crate-name", "exported", "-o", library, "src/lib.rs");
    File.WriteAllText(Path.Combine(output, "main.rs"),
      $"use exported::{module}::*;\nfn main() {{\n    T.lock().unwrap()[0] = {nine};\n    println!(\"{{}}\", first());\n    bump();\n    println!(\"{{}}\", n());\n    W.lock().unwrap()[0] = 9.5;\n    println!(\"{{}}\", second());\n}}\n");
    Run("rustc", output, "--edition", edition, "--extern", "exported=" + library, "-o", "driver", "main.rs");
    Assert.That(Numbers(Run(Path.Combine(output, "driver"), output)), Is.EqualTo(this.Expected()), text);
  }

}
