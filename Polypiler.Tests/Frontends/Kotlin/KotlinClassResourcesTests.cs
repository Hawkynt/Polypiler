using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// A class's resources (#4285): <c>C::class.java.getResourceAsStream(p)</c> and <c>javaClass.getResourceAsStream(p)</c>
/// read the file <c>p</c> under the program's directory, the classpath root, absolute with a leading <c>/</c> and
/// otherwise in the directory of the class's package; a missing one is null. The outcomes are those of <c>kotlinc</c>
/// 2.4.21 run as <c>java -cp r.jar:res</c> over the same tree.
/// </summary>
[TestFixture]
public sealed class KotlinClassResourcesTests {

  private const string Prelude = "package com.x.y\n\nclass Loader {\n  fun text(name: String): String? = javaClass.getResourceAsStream(name)?.use { String(it.readBytes()) }\n}\n\nobject Holder\n\n"
    + "fun read(name: String): String = Loader::class.java.getResourceAsStream(name)?.use { String(it.readBytes()) } ?: \"missing\"\n";

  /// <summary>The tree beside the program: <c>top/a.txt</c>, <c>com/x/y/b.txt</c>, <c>com/x/y/deep/c.txt</c> and <c>top/bin.dat</c>.</summary>
  private static readonly (string Path, byte[] Bytes)[] _tree = [
    ("top/a.txt", Encoding.ASCII.GetBytes("abs")), ("com/x/y/b.txt", Encoding.ASCII.GetBytes("rel")),
    ("com/x/y/deep/c.txt", Encoding.ASCII.GetBytes("nest")), ("top/bin.dat", [1, 2, 0xFF])
  ];

  /// <summary>
  /// The program in <c>/fixed/bin</c> with the tree there, and in the working directory <c>/fixed</c> a decoy
  /// <c>top/a.txt</c> that no resource reads.
  /// </summary>
  private static FixedHost Host() {
    var host = new FixedHost([], new Dictionary<string, string>()) { Program = "/fixed/bin/Program.dll" };
    foreach (var directory in new[] { "bin", "bin/top", "bin/com", "bin/com/x", "bin/com/x/y", "bin/com/x/y/deep", "top" })
      host.AddDirectory(directory);
    foreach (var (path, bytes) in _tree.Append(("../top/a.txt", Encoding.ASCII.GetBytes("cwd")))) {
      var file = host.Open(path.StartsWith("../", StringComparison.Ordinal) ? path[3..] : "bin/" + path, IrHostMode.Write);
      file.Write(bytes);
      file.Close();
    }

    return host;
  }

  private static KotlinImportResult Imported(string source) => KotlinFrontend.Import("Snippet.kt", Prelude + source);

  private static IrModule Import(string source) {
    var result = Imported(source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  private static object? Run(string source) => IrInterpreter.InstantiateHosted(Import(source), Host()).Call("f", []);

  private const string Bytes = "fun f(): String = Loader::class.java.getResourceAsStream(\"/top/bin.dat\")!!.use { it.readBytes() }.joinToString(\",\")";
  private const string ReadThenRest = "fun f(): String { val s = Loader::class.java.getResourceAsStream(\"/top/a.txt\")!!; val r = s.read().toString() + \" \" + s.readBytes().size; s.close(); return r }";
  private const string Forced = "fun f(): String = try { Loader::class.java.getResourceAsStream(\"/none\")!!.readBytes().size.toString() } catch (e: NullPointerException) { \"npe\" }";

  // Absolute, relative, nested, absolute into the package; missing absolute and relative; no leading slash; javaClass;
  // an object; the bytes; a read and then the rest; !! of a missing one.
  [TestCase("fun f(): String = read(\"/top/a.txt\")", "abs")]
  [TestCase("fun f(): String = read(\"b.txt\")", "rel")]
  [TestCase("fun f(): String = read(\"deep/c.txt\")", "nest")]
  [TestCase("fun f(): String = read(\"/com/x/y/b.txt\")", "rel")]
  [TestCase("fun f(): String = read(\"/nope.txt\")", "missing")]
  [TestCase("fun f(): String = read(\"nope.txt\")", "missing")]
  [TestCase("fun f(): String = read(\"top/a.txt\")", "missing")]
  [TestCase("fun f(): String = Loader().text(\"/top/a.txt\") + \" \" + Loader().text(\"deep/c.txt\") + \" \" + Loader().text(\"x\")", "abs nest null")]
  [TestCase("fun f(): Int = Holder::class.java.getResourceAsStream(\"b.txt\")!!.readBytes().size", 3)]
  [TestCase(Bytes, "1,2,-1")]
  [TestCase(ReadThenRest, "97 2")]
  [TestCase(Forced, "npe")]
  public void AResource_IsTheFileUnderTheProgramsDirectory_AsTheJvmFindsIt(string source, object expected)
    => Assert.That(Run(source), Is.EqualTo(expected));

  [Test]
  public void TheTranslator_SaysWhatShipsBesideTheProgram() {
    var result = Imported("fun f(name: String): Int = (Loader::class.java.getResourceAsStream(\"/top/a.txt\")?.readBytes()?.size ?: 0)"
      + " + (Loader::class.java.getResourceAsStream(\"/cdef/$name\")?.readBytes()?.size ?: 0)");
    var notes = result.Diagnostics.Where(diagnostic => diagnostic.Code == "PLY1642").Select(diagnostic => diagnostic.Message).ToList();
    Assert.That(result.Module, Is.Not.Null);
    Assert.That(notes, Has.Some.Contains("'top/a.txt'").And.Some.Contains("'cdef/'"));
  }

  [Test]
  public void JavaClassOfAnOpenClass_IsRefusedByName() {
    var result = KotlinFrontend.Import("Snippet.kt", "package com.x.y\nopen class Base {\n  fun bytes(): Int = javaClass.getResourceAsStream(\"b.txt\")?.readBytes()?.size ?: 0\n}\n");
    Assert.That(string.Join("\n", result.Diagnostics.Select(diagnostic => diagnostic.Message)), Does.Contain("javaClass of the open class 'Base'"));
  }

  [Test]
  public void InCSharp_TheResourcesBesideTheAssemblyAreRead() {
    var source = "fun f(): String = read(\"/top/a.txt\") + \"|\" + read(\"b.txt\") + \"|\" + read(\"deep/c.txt\") + \"|\" + read(\"nope.txt\") + \"|\" + read(\"top/a.txt\")"
      + " + \"|\" + Loader().text(\"/top/a.txt\") + \" \" + Loader().text(\"x\") + \"|\" + Holder::class.java.getResourceAsStream(\"b.txt\")!!.use { it.readBytes() }.size"
      + " + \"|\" + g() + \"|\" + h()\n" + Bytes.Replace("fun f(", "fun g(", StringComparison.Ordinal) + "\n" + Forced.Replace("fun f(", "fun h(", StringComparison.Ordinal);
    var text = LegalizedCSharp.Emit(Import(source), CSharpProfile.Default)[0].Content;
    var compiled = GeneratedCSharp.Compile(text, false);
    var root = AppContext.BaseDirectory;
    var written = new List<string>();
    try {
      foreach (var (path, bytes) in _tree) {
        var full = Path.Combine(root, path);
        if (File.Exists(full))
          continue;

        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllBytes(full, bytes);
        written.Add(full);
      }

      Assert.That(compiled.Method("f").Invoke(null, []), Is.EqualTo("abs|rel|nest|missing|missing|abs null|3|1,2,-1|npe"));
    } finally {
      foreach (var full in written)
        File.Delete(full);
    }
  }
}
