using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using NUnit.Framework;
using Polypiler.Catalog;
using Polypiler.Catalog.Naming;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tooling.Toolchains;

namespace Polypiler.Tests.Acceptance.Catalog;

/// <summary>
/// The oracle of the name mapping (#601): every name <see cref="TargetNameMapper"/> gives is compiled as a one-line
/// module by the language's own toolchain, which must accept it. The names are those of the naming fixture's IDs, of
/// IDs whose segments are reserved words and of a namespace whose last segment starts with a digit. C# is compiled in
/// process by Roslyn; the other languages need their toolchain installed.
/// </summary>
[TestFixture, Category("ExternalInterop")]
public sealed class NamingIdentifierTests {

  private static readonly string[] _ids = [
    "checksum.adler32", "checksum.crc32", "color.dithering.bayer-8x8", "color.dithering.floyd-steinberg",
    "file-formats.images.raster.qoi.reader", "file-formats.images.raster.windows-bmp.reader", "file-formats.images.raster.windows-bmp.writer",
    "encoding.type", "cipher.class", "text.fn", "text.import", "text.package", "text.self", "text.func", "text.namespace", "text.int"
  ];

  private string _directory = "";

  [SetUp]
  public void CreateDirectory() => this._directory = Directory.CreateTempSubdirectory("polypiler-naming-").FullName;

  [TearDown]
  public void DeleteDirectory() => Directory.Delete(this._directory, true);

  private static IEnumerable<TargetName> Names(string language)
    => _ids.Select(id => TargetNameMapper.Map(AlgorithmId.Parse(id), language)).Append(TargetNameMapper.MapNamespace("cipher.block.3way", language));

  private string Write(string name, string text) {
    var file = Path.Combine(this._directory, name);
    Directory.CreateDirectory(Path.GetDirectoryName(file)!);
    File.WriteAllText(file, text);
    return file;
  }

  private static void Accepted(IReadOnlyList<string> argv, string name) {
    var result = new ProcessRunner().Run(argv, TimeSpan.FromMinutes(2));
    Assert.That(result.ExitCode, Is.Zero, $"{name}: {result.StandardOutput}{result.StandardError}");
  }

  [Test]
  public void CSharp_AcceptsEveryNamespace() {
    var trees = Names("csharp").Select(name => CSharpSyntaxTree.ParseText($"namespace {name.Rendered} {{ public static class Probe {{ }} }}"));
    var compilation = CSharpCompilation.Create("naming", trees, [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)], new(OutputKind.DynamicallyLinkedLibrary));
    Assert.That(compilation.GetDiagnostics().Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty);
  }

  [Test, RequiresToolchain("rust")]
  public void Rust_AcceptsEveryModulePath() {
    var modules = Names("rust").Select((name, index) => string.Concat(name.Segments.Select(segment => $"pub mod {segment} {{ ")) + $"pub fn probe{index}() {{}} " + new string('}', name.Segments.Length));
    var file = this.Write("lib.rs", string.Join("\n", Names("rust").Select((name, index) => $"pub mod m{index} {{ {modules.ElementAt(index)} }}")));
    Accepted(["rustc", "--edition", "2024", "--crate-type", "lib", "--emit", "metadata", "-o", Path.Combine(this._directory, "lib.rmeta"), file], "rust");
  }

  [Test, RequiresToolchain("perl")]
  public void Perl_AcceptsEveryPackage() {
    foreach (var name in Names("perl"))
      Accepted(["perl", "-c", this.Write("probe.pl", $"package {name.Rendered};\n1;\n")], name.Rendered);
  }

  [Test, RequiresToolchain("python")]
  public void Python_AcceptsEveryModulePath() {
    var file = this.Write("probe.py", string.Join("\n", Names("python").Select(name => $"import {name.Rendered}")) + "\n");
    Accepted(["python3", "-I", "-c", "import ast, sys; ast.parse(open(sys.argv[1]).read())", file], "python");
  }

  [Test, RequiresToolchain("jdk")]
  public void Java_AcceptsEveryPackage() {
    var files = Names("java").Select((name, index) => this.Write($"p{index}/Probe.java", $"package {name.Rendered};\npublic class Probe {{ }}\n")).ToList();
    Accepted(["javac", "-d", Path.Combine(this._directory, "classes"), .. files], "java");
  }

  [Test, RequiresToolchain("go")]
  public void Go_AcceptsEveryPackageClause() {
    foreach (var name in Names("go"))
      Accepted(["gofmt", "-e", this.Write("probe.go", $"package {name.Segments[^1]}\n")], name.Rendered);
  }

  [Test, RequiresToolchain("php")]
  public void Php_AcceptsEveryNamespace() {
    foreach (var name in Names("php"))
      Accepted(["php", "-l", this.Write("probe.php", $"<?php\nnamespace {name.Rendered};\n")], name.Rendered);
  }

  [Test, RequiresToolchain("node")]
  public void JavaScript_NamesAreNpmPackagePaths() {
    var file = this.Write("names.txt", string.Join("\n", Names("javascript").Select(name => name.Rendered)));
    const string Check = "const names = require('fs').readFileSync(process.argv[1], 'utf8').split('\\n');"
      + "const bad = names.filter(n => !/^@[a-z0-9][a-z0-9._-]*(\\/[a-z0-9][a-z0-9._-]*)+$/.test(n) || n.split('/').some(s => encodeURIComponent(s.replace(/^@/, '')) !== s.replace(/^@/, '')) || n.split('/').slice(0, 2).join('/').length > 214);"
      + "if (bad.length) { console.error(bad.join('\\n')); process.exit(1); }";
    Accepted(["node", "-e", Check, file], "javascript");
  }

}
