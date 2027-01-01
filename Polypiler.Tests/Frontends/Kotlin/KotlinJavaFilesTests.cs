using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// <c>java.io.File</c> in the Kotlin frontend (#2720): what a snippet computes in the interpreter against
/// a fixed host, with what <c>kotlinc</c> 2.4.21 printed on Linux, and what is refused.
/// </summary>
[TestFixture]
public sealed class KotlinJavaFilesTests {

  private const string Imports = "import java.io.File\nimport java.io.IOException\nimport java.io.FileNotFoundException\n";

  private static readonly Dictionary<string, string> _none = [];

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", Imports + source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  private static string Diagnostics(string source) => string.Join("\n", KotlinFrontend.Import("Snippet.kt", Imports + source).Diagnostics.Select(diagnostic => diagnostic.ToString()));

  private static object? Run(string source, FixedHost host, params object[] arguments) => IrInterpreter.InstantiateHosted(Import(source), host).Call("f", arguments);

  private static object? Run(string source, params object[] arguments) => Run(source, new FixedHost([], _none), arguments);

  private const string Shape = "fun f(p: String): String {\n  val f = File(p)\n  return \"[${f.path}|${f.name}|${f.parent}|${f.isAbsolute}|${f.extension}|${f.nameWithoutExtension}|${f.isHidden}]\"\n}";

  // kotlinc's output for each path: the normalised path, the name, the parent, absolute, the extension, the name without it, hidden.
  [TestCase("", "[||null|false|||false]")]
  [TestCase("/", "[/||null|true|||false]")]
  [TestCase("//", "[/||null|true|||false]")]
  [TestCase("///", "[/||null|true|||false]")]
  [TestCase("a", "[a|a|null|false||a|false]")]
  [TestCase("a/", "[a|a|null|false||a|false]")]
  [TestCase("a//b", "[a/b|b|a|false||b|false]")]
  [TestCase("/a/b/", "[/a/b|b|/a|true||b|false]")]
  [TestCase("a/b/c.txt", "[a/b/c.txt|c.txt|a/b|false|txt|c|false]")]
  [TestCase("./x", "[./x|x|.|false||x|false]")]
  [TestCase("../y", "[../y|y|..|false||y|false]")]
  [TestCase("a\\b", "[a\\b|a\\b|null|false||a\\b|false]")]
  [TestCase(".hidden", "[.hidden|.hidden|null|false|hidden||true]")]
  [TestCase("a.b.c", "[a.b.c|a.b.c|null|false|c|a.b|false]")]
  [TestCase("noext.", "[noext.|noext.|null|false||noext|false]")]
  public void APath_IsNormalisedAndTakenApart_AsTheJdkDoes(string path, string expected)
    => Assert.That(Run(Shape, path), Is.EqualTo(expected));

  // A String parent, empty, the root, an empty child, an absolute child, none; a File parent.
  [TestCase("fun f(p: String): String = File(p, \"x\").path", "", "/x")]
  [TestCase("fun f(p: String): String = File(p, \"x\").path", "/", "/x")]
  [TestCase("fun f(p: String): String = File(p, \"\").path", "a", "a")]
  [TestCase("fun f(p: String): String = File(p, \"/b\").path", "a", "a/b")]
  [TestCase("fun f(p: String): String = File(p, \"/b\").path", "/", "/b")]
  [TestCase("fun f(p: String): String {\n  val parent: String? = null\n  return File(parent, p).path\n}", "q/", "q")]
  [TestCase("fun f(p: String): String = File(p.takeIf { it.isNotEmpty() }, \"q\").path", "", "q")]
  [TestCase("fun f(p: String): String = File(File(p), \"b/\").toString()", "a/", "a/b")]
  [TestCase("fun f(p: String): String = File(File(p), \"z\").path", "", "/z")]
  [TestCase("fun f(p: String): String {\n  val d: File? = if (p.isEmpty()) null else File(p)\n  return File(d, \"c\").path\n}", "", "c")]
  [TestCase("fun f(p: String): String {\n  val d: File? = if (p.isEmpty()) null else File(p)\n  return File(d, \"c\").path\n}", "d", "d/c")]
  [TestCase("fun f(p: String): String = \"<${File(p)}>\"", "a//b/", "<a/b>")]
  [TestCase("fun f(p: String): String = File(p).absolutePath", "rel", "/fixed/rel")]
  [TestCase("fun f(p: String): String = File(p).absolutePath", "", "/fixed")]
  [TestCase("fun f(p: String): String = File(p).absoluteFile.path", "/x//y", "/x/y")]
  public void AChild_IsResolvedAgainstItsParent(string source, string path, string expected)
    => Assert.That(Run(source, path), Is.EqualTo(expected));

  [TestCase("a/b/c", "<a/b/c><a/b><a>")]
  [TestCase("/x/y", "</x/y></x></>")]
  [TestCase("", "<>")]
  public void TheParents_EndAtTheFirstName(string path, string expected)
    => Assert.That(Run("fun f(p: String): String {\n  var f: File? = File(p)\n  var out = \"\"\n  while (f != null) {\n    out += \"<\" + f.path + \">\"\n    f = f.parentFile\n  }\n  return out\n}", path), Is.EqualTo(expected));

  // Two files are equal by their normalised paths; the hash is the path's xor 1234321.
  [TestCase("fun f(p: String): Boolean = File(p) == File(\"a\")", "a/", true)]
  [TestCase("fun f(p: String): Boolean = File(p) != File(\"a\")", "b", true)]
  [TestCase("fun f(p: String): Boolean = File(p) === File(p)", "a", false)]
  public void Files_AreEqualByTheirPaths(string source, string path, bool expected)
    => Assert.That(Run(source, path), Is.EqualTo(expected));

  [TestCase("a", 1234416)]
  [TestCase("/a/b", 268852)]
  [TestCase("", 1234321)]
  public void TheHash_IsThePathsXor1234321(string path, int expected)
    => Assert.That(Run("fun f(p: String): Int = File(p).hashCode()", path), Is.EqualTo(expected));

  [Test]
  public void AReferenceToTheConstructor_MakesAFile()
    => Assert.That(Run("fun f(p: String): String = listOf(p, \"\", \"c\").filter { it.isNotEmpty() }.map(::File).map { it.name }.joinToString() + (p.takeIf { it.length > 1 }?.let(::File)?.name ?: \"-\")", "a/b"), Is.EqualTo("b, cb"));

  // The directories and files of the host: kotlinc's run of the same sequence in a fresh directory.
  private const string Tree = "fun f(root: String): String {\n  val d = File(root)\n  var out = \"\"\n"
    + "  out += \"${d.exists()} ${d.mkdir()} ${d.mkdir()} \"\n"
    + "  out += \"${File(d, \"q/r\").mkdir()} ${File(d, \"q/r\").mkdirs()} ${File(d, \"q/r\").mkdirs()} \"\n"
    + "  val t = File(d, \"t.txt\")\n  t.writeText(\"h\\u00e9llo\\r\\nw\\u00f6rld\\n\")\n"
    + "  out += \"${t.length()} ${t.readText().length} ${t.isFile} ${t.isDirectory} \"\n"
    + "  out += \"${d.isDirectory} ${File(d, \"none\").length()} ${File(d, \"none\").lastModified()} ${t.lastModified() > 0} \"\n"
    + "  out += \"${d.listFiles()!!.map { it.name }} ${File(d, \"none\").listFiles() == null} ${d.list()!!.toList()} \"\n"
    + "  File(d, \"b.bin\").writeBytes(byteArrayOf(1, -2, 127, -128))\n"
    + "  out += File(d, \"b.bin\").readBytes().joinToString(\",\") + \" \"\n"
    + "  out += \"${t.renameTo(File(d, \"u.txt\"))} ${File(d, \"none\").renameTo(File(d, \"v\"))} \"\n"
    + "  out += \"${File(d, \"q\").delete()} ${File(d, \"u.txt\").delete()} ${File(d, \"u.txt\").delete()} \"\n"
    + "  out += \"${File(d, \"q/r\").delete()}${File(d, \"q\").delete()}${File(d, \"b.bin\").delete()}${d.delete()}\"\n"
    + "  return out\n}";

  [Test]
  public void TheFiles_OfTheHost_AreTheJdks() {
    var host = new FixedHost([], _none) { WallClock = 1_700_000_000_123_456_789 };
    Assert.That(Run(Tree, host, "play"), Is.EqualTo("false true false false true false 15 13 true false true 0 0 true [q, t.txt] true [q, t.txt] 1,-2,127,-128 true false false true false truetruetruetrue"));
    Assert.That(host.Files, Is.Empty);
  }

  // copyTo (#2977): a new file, a target that exists without and with overwrite, a missing source with and
  // without a target, the directories of the target made, a directory made for a directory and its files
  // left, a non-empty directory that cannot be replaced, a file replaced by a directory, arguments by name;
  // no FileNotFoundException clause selects its exceptions. kotlinc's output.
  private const string Copies = "fun attempt(action: () -> Unit): String = try {\n  action()\n  \"ok\"\n} catch (e: FileNotFoundException) {\n  \"fnf \" + e.message\n} catch (e: IOException) {\n  \"io \" + e.message\n}\n\nfun f(p: String): String {\n  val d = File(p)\n  d.mkdirs()\n  File(d, \"a.txt\").writeText(\"alpha\")\n  File(d, \"z.txt\").writeText(\"zz\")\n  var out = \"\"\n  val copied = File(d, \"a.txt\").copyTo(File(d, \"b.txt\"))\n  out += \"${copied.path} ${File(d, \"b.txt\").readText()} | \"\n  out += attempt { File(d, \"z.txt\").copyTo(File(d, \"b.txt\")) } + \" | \"\n  out += File(d, \"z.txt\").copyTo(File(d, \"b.txt\"), overwrite = true).name + \" \" + File(d, \"b.txt\").readText() + \" | \"\n  out += attempt { File(d, \"none\").copyTo(File(d, \"x.txt\")) } + \" | \"\n  out += attempt { File(d, \"none\").copyTo(File(d, \"b.txt\")) } + \" | \"\n  out += File(d, \"a.txt\").copyTo(File(d, \"sub/deep/c.txt\"), true, 4).readText() + \" | \"\n  File(d, \"dir/inner\").mkdirs()\n  File(d, \"dir/inner/f\").writeText(\"f\")\n  out += \"${File(d, \"dir\").copyTo(File(d, \"dir2\")).isDirectory} ${File(d, \"dir2\").list()!!.size} | \"\n  out += attempt { File(d, \"a.txt\").copyTo(File(d, \"dir\"), overwrite = true) } + \" | \"\n  out += \"${File(d, \"dir2\").copyTo(File(d, \"z.txt\"), overwrite = true).isDirectory} | \"\n  out += File(d, \"a.txt\").copyTo(target = File(d, \"n.txt\"), bufferSize = 2).readText() + \" | \"\n  out += attempt { File(d, \"dir2\").copyTo(File(d, \"dir\")) }\n  return out\n}";

  [Test]
  public void CopyTo_CopiesAsKotlinIoDoes() {
    var host = new FixedHost([], _none);
    Assert.That(Run(Copies, host, "play"), Is.EqualTo("play/b.txt alpha | io play/z.txt -> play/b.txt: The destination file already exists. | b.txt zz | io play/none: The source file doesn't exist. | io play/none: The source file doesn't exist. | alpha | true 0 | io play/a.txt -> play/dir: Tried to overwrite the destination, but failed to delete it. | true | alpha | io play/dir2 -> play/dir: The destination file already exists."));
    Assert.That((host.Files["play/sub/deep/c.txt"], host.IsDirectory("play/z.txt")), Is.EqualTo((new byte[] { 0x61, 0x6C, 0x70, 0x68, 0x61 }, true)));
  }

  [Test]
  public void LastModified_IsTheMillisecondsOfTheLastChange() {
    var host = new FixedHost([], _none);
    host.Open("t.txt", IrHostMode.Write).Close();
    host.Touch("t.txt", 1_700_000_000_123_456_789);
    Assert.That(Run("fun f(p: String): Long = File(p).lastModified()", host, "t.txt"), Is.EqualTo(1_700_000_000_123L));
  }

  [Test]
  public void TheText_IsReadAsUtf8_WithItsLineEnds() {
    var host = new FixedHost([], _none);
    var file = host.Open("t.txt", IrHostMode.Write);
    file.Write([0xEF, 0xBB, 0xBF, 0x61, 0x0D, 0x0A, 0xC3, 0xA9]);
    file.Close();
    Assert.That(Run("fun f(p: String): String = File(p).readText(Charsets.UTF_8).map { it.code }.joinToString()", host, "t.txt"), Is.EqualTo("65279, 97, 13, 10, 233"));
  }

  [Test]
  public void WriteText_ReplacesTheFile() {
    var host = new FixedHost([], _none);
    Run("fun f(p: String) {\n  File(p).writeText(\"long text\")\n  File(p).writeText(\"\\u00e9\", Charsets.UTF_8)\n}", host, "t.txt");
    Assert.That(host.Files["t.txt"], Is.EqualTo(new byte[] { 0xC3, 0xA9 }));
  }

  [Test]
  public void AnEmptyFile_HasNoBytes() {
    var host = new FixedHost([], _none);
    host.Open("e", IrHostMode.Write).Close();
    Assert.That(Run("fun f(p: String): String = \"${File(p).length()} ${File(p).readBytes().size} [${File(p).readText()}]\"", host, "e"), Is.EqualTo("0 0 []"));
  }

  [Test]
  public void MkdirsOfAPathThatExists_IsFalse_AndOfADeepOne_MakesEveryDirectory() {
    var host = new FixedHost([], _none);
    Assert.That(Run("fun f(p: String): String = \"${File(p).mkdirs()} ${File(p).mkdirs()} ${File(p).parentFile!!.isDirectory}\"", host, "a/b/c"), Is.EqualTo("true false true"));
    Assert.That((host.IsDirectory("a/b/c"), host.IsDirectory("/fixed/a/b")), Is.EqualTo((true, true)));
  }

  /// <summary>The root and the working directory exist, and a user without rights makes nothing beside the latter (#3801).</summary>
  [TestCase("/", "true true false")]
  [TestCase("/fixed", "true true false")]
  [TestCase("/fixed/a/b", "false false true")]
  [TestCase("/other", "false false false")]
  [TestCase("/other/a", "false false false")]
  public void AnAbsoluteFolder_IsAsOnLinux(string path, string expected)
    => Assert.That(Run("fun f(p: String): String = \"${File(p).isDirectory} ${File(p).exists()} ${File(p).mkdirs()}\"", path), Is.EqualTo(expected));

  [Test]
  public void AListing_IsInOrdinalOrder() {
    var host = new FixedHost([], _none);
    host.AddDirectory("d");
    foreach (var name in new[] { "b", "C", "a" })
      host.Open("d/" + name, IrHostMode.Write).Close();

    Assert.That(Run("fun f(p: String): String = File(p).listFiles()!!.joinToString { it.path }", host, "d"), Is.EqualTo("d/C, d/a, d/b"));
  }

  // The errors: a missing file and a directory read are a FileNotFoundException, as FileInputStream
  // throws one; a FileNotFoundException, an EOFException and an IOException thrown are caught as
  // kotlinc catches them; a RuntimeException clause selects none of them.
  private const string Read = "fun f(p: String): String = try {\n  File(p).readText()\n} catch (e: FileNotFoundException) {\n  \"not found\"\n} catch (e: IOException) {\n  \"io\"\n}";

  [Test]
  public void AMissingFile_IsNotFound()
    => Assert.That(Run(Read, "none"), Is.EqualTo("not found"));

  [Test]
  public void ADirectory_IsNotFound() {
    var host = new FixedHost([], _none);
    host.AddDirectory("d");
    Assert.That(Run(Read, host, "d"), Is.EqualTo("not found"));
  }

  [Test]
  public void ADeniedFile_IsNotFound() {
    var host = new FixedHost([], _none);
    host.Open("s", IrHostMode.Write).Close();
    host.Deny("s");
    Assert.That(Run(Read, host, "s"), Is.EqualTo("not found"));
  }

  private const string Thrown = "fun f(kind: Int): String = try {\n  when (kind) {\n    0 -> throw FileNotFoundException(\"gone\")\n    1 -> throw java.io.EOFException(\"short\")\n    2 -> throw IllegalStateException(\"state\")\n    else -> throw IOException(\"broken\")\n  }\n} catch (e: FileNotFoundException) {\n  \"fnf \" + e.message\n} catch (e: RuntimeException) {\n  \"runtime\"\n} catch (e: IOException) {\n  \"io \" + e.message\n}";

  [TestCase(0, "fnf gone")]
  [TestCase(1, "io short")]
  [TestCase(2, "runtime")]
  [TestCase(3, "io broken")]
  public void TheExceptionsOfJavaIo_AreCaughtAsKotlincCatchesThem(int kind, string expected)
    => Assert.That(Run(Thrown, kind), Is.EqualTo(expected));

  [Test]
  public void AFileNotFoundException_WithoutAClauseOfItsOwn_IsAnIOException()
    => Assert.That(Run("fun f(p: String): String = try {\n  File(p).readText()\n} catch (e: IOException) {\n  \"io\"\n}", "none"), Is.EqualTo("io"));

  [Test]
  public void AnIOException_PassesAFileNotFoundClause() {
    var thrown = Assert.Throws<IrException>(() => Run("fun f(p: String): String = try {\n  throw IOException(p)\n} catch (e: FileNotFoundException) {\n  \"fnf\"\n}", "x"))!;
    Assert.That((thrown.Class, thrown.Message), Is.EqualTo((IrExceptionClass.IoError, "x")));
  }

  [Test]
  public void AClassOfTheModule_DerivedFromIOException_IsCaughtAsOne()
    => Assert.That(Run("class Broken(m: String) : IOException(m)\nfun f(p: String): String = try {\n  throw Broken(p)\n} catch (e: FileNotFoundException) {\n  \"fnf\"\n} catch (e: IOException) {\n  \"io \" + e.message\n}", "x"), Is.EqualTo("io x"));

  [TestCase("fun f(p: String): String = File(p).canonicalPath", "the member 'canonicalPath' of java.io.File is outside the imported subset")]
  [TestCase("fun f(p: String): Boolean = File(p).setReadOnly()", "the member 'setReadOnly' of java.io.File is outside the imported subset")]
  [TestCase("fun f(p: String): String = File(p, \"a\", \"b\").path", "File of 3 arguments is outside the imported subset")]
  [TestCase("fun f(p: Int): String = File(p).path", "File of an Int, which is no String, is outside the imported subset")]
  [TestCase("fun f(p: Int): String = File(p, \"a\").path", "the parent of File, an Int, is outside the imported subset")]
  [TestCase("fun f(p: String): Boolean = File(p).renameTo(p)", "renameTo of a String, which is no File, is outside the imported subset")]
  [TestCase("fun f(p: String): Unit = File(p).writeBytes(p)", "writeBytes of a String, which is no ByteArray, is outside the imported subset")]
  [TestCase("fun f(p: String): Int = setOf(File(p)).size", "which Kotlin compares by equals and hashCode as the translated code does not")]
  [TestCase("fun f(p: String): File = File(p).copyTo(p)", "copyTo of a String, which is no File, is outside the imported subset")]
  [TestCase("fun f(p: String): File = File(p).copyTo(File(p), bufferSize = 0)", "copyTo with a bufferSize but a positive constant")]
  [TestCase("fun f(p: String, n: Int): File = File(p).copyTo(File(p), false, n)", "copyTo with a bufferSize but a positive constant")]
  [TestCase("fun f(p: String): File = File(p).copyTo(File(p), overwrite = true, overwrite = false)", "copyTo takes a target, overwrite and bufferSize, each once")]
  [TestCase("fun f(p: String): File = File(p).copyTo(overwrite = true)", "copyTo without a target")]
  [TestCase("fun f(p: String): Int = ProcessBuilder(p).start().waitFor()", "java.lang.ProcessBuilder and Process are outside the imported subset")]
  public void WhatTheSubsetDoesNotHave_IsRefused(string source, string message)
    => Assert.That(Diagnostics(source), Does.Contain(message));

  [Test]
  public void AFileWithoutTheImport_IsNoType()
    => Assert.That(KotlinFrontend.Import("Snippet.kt", "fun f(p: File): String = p.path").Diagnostics.Single().Message, Is.EqualTo("the type 'File' is outside the imported subset"));

  [Test]
  public void AClassOfTheFileNamedFile_IsItsOwn()
    => Assert.That(Run("class File(val path: String) {\n  fun exists(): Boolean = path == \"yes\"\n}\nfun f(p: String): Boolean = File(p).exists()", "yes"), Is.EqualTo(true));

  [Test]
  public void AnExtensionOfAFile_IsCalled()
    => Assert.That(Run("fun File.twice(): String = name + name\nval File.size: Int get() = name.length\nfun f(p: String): String = File(p).twice() + File(p).size", "a/bc"), Is.EqualTo("bcbc2"));

  [Test]
  public void TheModule_HasAClassFileHoldingThePath() {
    var module = Import("fun f(p: String): File = File(p)");
    Assert.That(module.Types.OfType<IrClassType>().Single(type => type.Name == "File").Fields.Select(field => (field.Name, field.Type)), Is.EqualTo(new[] { ("path", IrType.String) }));
  }

}
