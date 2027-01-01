using System;
using System.Collections;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using NUnit.Framework;
using Polypiler.Cli;

namespace Polypiler.Tests.Frontends.JavaScript;

/// <summary>
/// A JavaScript module of values alone (#4140) translated and read on each target against node: the tables and constants an importer
/// reads are node's, element by element.
/// </summary>
[TestFixture, Category("EndToEnd")]
public sealed class JavaScriptValuesOnlyModuleEndToEndTests {

  private const string Cjs = "\"use strict\";\nconst T = Object.freeze([1, 2, 3]);\nconst N = 5;\nmodule.exports = { T, N };\n";

  /// <summary>A statement gives the exported variable another array before it is handed out (#3938).</summary>
  private const string Replaced = "\"use strict\";\nlet T = [1, 2];\nT = [7, 8, 9];\nmodule.exports = { T };\n";

  private string _directory = "";

  [SetUp]
  public void CreateWorkingDirectory() {
    this._directory = Path.Combine(Path.GetTempPath(), "polypiler-values-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(this._directory);
  }

  [TearDown]
  public void DeleteWorkingDirectory() => Directory.Delete(this._directory, true);

  private static string Run(string program, string directory, params string[] arguments) {
    var start = new ProcessStartInfo(program, arguments) { WorkingDirectory = directory, RedirectStandardOutput = true, RedirectStandardError = true };
    using var process = Process.Start(start)!;
    var error = process.StandardError.ReadToEndAsync();
    var output = process.StandardOutput.ReadToEnd();
    process.WaitForExit();
    Assert.That(process.ExitCode, Is.Zero, program + ": " + error.Result + output);
    return output.Trim();
  }

  /// <summary>The source as the file m.js, and what node gives an importer: the named values as JSON, in the order given.</summary>
  private string Expected(string source, string[] names) {
    File.WriteAllText(Path.Combine(this._directory, "m.js"), source);
    File.WriteAllText(Path.Combine(this._directory, "oracle.js"), $"const m = require('./m.js');\nconsole.log(JSON.stringify([{string.Join(", ", names.Select(name => "m." + name))}]));\n");
    return Run("node", this._directory, "oracle.js");
  }

  private string Translate(string target) {
    var output = Path.Combine(this._directory, "out-" + target);
    using var written = new StringWriter();
    using var error = new StringWriter();
    var exitCode = Program.Run(["translate", Path.Combine(this._directory, "m.js"), "--from", "javascript", "--to", target, "--output", output], written, error);
    Assert.That(exitCode, Is.Zero, error.ToString());
    return output;
  }

  /// <summary>A value of the translation as JSON writes it: an array as its elements, a string quoted, a number as its shortest text.</summary>
  private static string Json(object? value) => value switch {
    string text => "\"" + text + "\"",
    IEnumerable items => "[" + string.Join(",", items.Cast<object?>().Select(Json)) + "]",
    IFormattable number => Convert.ToDouble(number, CultureInfo.InvariantCulture).ToString("R", CultureInfo.InvariantCulture),
    var other => throw new AssertionException($"{other} is no value of a table")
  };

  [TestCase(Cjs, "T,N")]
  [TestCase(JavaScriptValuesOnlyModuleTests.Umd, "B,S")]
  [TestCase(Replaced, "T")]
  public void CSharp_ReadsTheValuesAsNodeDoes(string source, string names) {
    var expected = this.Expected(source, names.Split(','));
    var output = this.Translate("csharp");
    var text = string.Join("\n", Directory.EnumerateFiles(output, "*.cs", SearchOption.AllDirectories).Select(File.ReadAllText));
    var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
      .Where(path => Path.GetFileName(path).StartsWith("System.", StringComparison.Ordinal) || Path.GetFileName(path) is "netstandard.dll" or "mscorlib.dll")
      .Select(path => MetadataReference.CreateFromFile(path));
    var compilation = CSharpCompilation.Create("values", Directory.EnumerateFiles(output, "*.cs", SearchOption.AllDirectories).Select(path => CSharpSyntaxTree.ParseText(File.ReadAllText(path))),
      references, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
    using var image = new MemoryStream();
    var emitted = compilation.Emit(image);
    Assert.That(emitted.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).Select(diagnostic => diagnostic.ToString()), Is.Empty, text);
    image.Position = 0;
    var context = new AssemblyLoadContext("values", true);
    try {
      var type = context.LoadFromStream(image).GetTypes().Single(candidate => candidate.GetMember(names.Split(',')[0], BindingFlags.Public | BindingFlags.Static | BindingFlags.IgnoreCase).Length > 0);
      object? Member(string name) => type.GetMember(name, BindingFlags.Public | BindingFlags.Static | BindingFlags.IgnoreCase).Single() switch {
        FieldInfo field => field.GetValue(null),
        PropertyInfo property => property.GetValue(null),
        var other => throw new AssertionException($"{other} is no field or property")
      };
      Assert.That("[" + string.Join(",", names.Split(',').Select(name => Json(Member(name)))) + "]", Is.EqualTo(expected), text);
    } finally {
      context.Unload();
    }
  }

  [TestCase(Cjs, "T,N")]
  [TestCase(JavaScriptValuesOnlyModuleTests.Umd, "B,S")]
  [TestCase(Replaced, "T")]
  public void Python_ReadsTheValuesAsNodeDoes(string source, string names) {
    var expected = this.Expected(source, names.Split(','));
    var output = this.Translate("python");
    var file = Directory.EnumerateFiles(output, "*.py", SearchOption.AllDirectories).Single();
    var module = Path.GetFileNameWithoutExtension(file);
    var script = $"import json, sys\nsys.path.insert(0, '.')\nimport {module} as m\nprint(json.dumps([{string.Join(", ", names.Split(',').Select(name => "m." + name))}], separators=(',', ':')))\n";
    Assert.That(Run("python3", Path.GetDirectoryName(file)!, "-I", "-c", script), Is.EqualTo(expected), File.ReadAllText(file));
  }

}
