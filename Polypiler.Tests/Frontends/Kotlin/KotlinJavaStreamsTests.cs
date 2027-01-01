using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// <c>java.io</c>'s input and output streams in the Kotlin frontend (#2745): what a snippet computes in the
/// interpreter against a fixed host, with what <c>kotlinc</c> 2.4.21 and its JDK printed for the same
/// snippet on Linux, and what is refused. The file <c>ten.bin</c> holds the bytes 0, 30, 60, … 270 as bytes.
/// </summary>
[TestFixture]
public sealed class KotlinJavaStreamsTests {

  private const string Imports = "import java.io.*\n";

  /// <summary>A body whose value is a text, or the class and the message of what it threw, as the probe printed them.</summary>
  private const string Wrapped = "fun f(): String = try {\n  \"\" + 0.let { _ ->\n{0}\n  }\n}"
    + " catch (e: FileNotFoundException) { \"FileNotFoundException: \" + e.message }"
    + " catch (e: IOException) { \"IOException: \" + e.message }"
    + " catch (e: IndexOutOfBoundsException) { \"IndexOutOfBoundsException\" + (if (e.message!!.startsWith(\"Range\")) \": \" + e.message else \"\") }"
    + " catch (e: IllegalArgumentException) { \"IllegalArgumentException\" + (if (e.message!!.startsWith(\"len\") || e.message!!.startsWith(\"Neg\")) \": \" + e.message else \"\") }";

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", Imports + source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  private static string Diagnostics(string source) => string.Join("\n", KotlinFrontend.Import("Snippet.kt", Imports + source).Diagnostics.Select(diagnostic => diagnostic.ToString()));

  /// <summary>A host whose directory holds <c>ten.bin</c>, <c>empty.bin</c> and the directory <c>d</c>.</summary>
  private static FixedHost Host() {
    var host = new FixedHost([], new Dictionary<string, string>());
    var ten = host.Open("ten.bin", IrHostMode.Write);
    ten.Write([.. Enumerable.Range(0, 10).Select(index => (byte)(index * 30))]);
    ten.Close();
    host.Open("empty.bin", IrHostMode.Write).Close();
    host.AddDirectory("d");
    return host;
  }

  private static object? Run(string body, FixedHost host) => IrInterpreter.InstantiateHosted(Import(Wrapped.Replace("{0}", body, StringComparison.Ordinal)), host).Call("f", []);

  private static object? Run(string body) => Run(body, Host());

  private const string Ten = "val p = File(\"ten.bin\")\n";

  // Each expected text is what the same body printed under kotlinc 2.4.21 and its JDK (scratch probe).
  [TestCase("fis read()", Ten + "FileInputStream(p).use { listOf(it.read(), it.read(), it.read()) }", "[0, 30, 60]")]
  [TestCase("fis read loop 4", Ten + "FileInputStream(p).use { s -> val b = ByteArray(4); val out = mutableListOf<Int>(); while (true) { val n = s.read(b, 0, 4); out.add(n); if (n < 0) break }; out }", "[4, 4, 2, -1]")]
  [TestCase("fis read len0", Ten + "FileInputStream(p).use { it.read(ByteArray(2), 0, 0) }", "0")]
  [TestCase("fis read len0 at end", "FileInputStream(File(\"empty.bin\")).use { it.read(ByteArray(2), 0, 0) }", "0")]
  [TestCase("fis read bad", Ten + "FileInputStream(p).use { it.read(ByteArray(2), 1, 2) }", "IndexOutOfBoundsException")]
  [TestCase("fis read neg off", Ten + "FileInputStream(p).use { it.read(ByteArray(2), -1, 1) }", "IndexOutOfBoundsException")]
  [TestCase("bais read bad", "ByteArrayInputStream(ByteArray(3)).read(ByteArray(2), 1, 2)", "IndexOutOfBoundsException: Range [1, 1 + 2) out of bounds for length 2")]
  [TestCase("bais read len0", "ByteArrayInputStream(ByteArray(3)).read(ByteArray(2), 0, 0)", "0")]
  [TestCase("bais read len0 at end", "ByteArrayInputStream(ByteArray(0)).read(ByteArray(2), 0, 0)", "-1")]
  [TestCase("bais read()", "val s = ByteArrayInputStream(byteArrayOf(-1, 5)); listOf(s.read(), s.read(), s.read())", "[255, 5, -1]")]
  [TestCase("fis after close read", Ten + "val s = FileInputStream(p); s.close(); s.read()", "IOException: Stream Closed")]
  [TestCase("fis after close readb", Ten + "val s = FileInputStream(p); s.close(); s.read(ByteArray(2))", "IOException: Stream Closed")]
  [TestCase("fis after close len0", Ten + "val s = FileInputStream(p); s.close(); s.read(ByteArray(2), 0, 0)", "0")]
  [TestCase("fis after close bad", Ten + "val s = FileInputStream(p); s.close(); s.read(ByteArray(2), 1, 2)", "IndexOutOfBoundsException")]
  [TestCase("fis after close skip", Ten + "val s = FileInputStream(p); s.close(); s.skip(1)", "IOException: Bad file descriptor")]
  [TestCase("fis after close available", Ten + "val s = FileInputStream(p); s.close(); s.available()", "IOException: Stream Closed")]
  [TestCase("fis after close readBytes", Ten + "val s = FileInputStream(p); s.close(); s.readBytes().size", "IOException: Stream Closed")]
  [TestCase("fis after close readNBytes", Ten + "val s = FileInputStream(p); s.close(); s.readNBytes(0).size", "0")]
  [TestCase("fis close twice", Ten + "val s = FileInputStream(p); s.close(); s.close(); \"ok\"", "ok")]
  [TestCase("bais after close", "val s = ByteArrayInputStream(byteArrayOf(7)); s.close(); s.read()", "7")]
  [TestCase("fis skip 3", Ten + "FileInputStream(p).use { \"\" + it.skip(3) + \" \" + it.read() }", "3 90")]
  [TestCase("fis skip neg", Ten + "FileInputStream(p).use { it.read(); it.read(); \"\" + it.skip(-1) + \" \" + it.read() }", "-1 30")]
  [TestCase("fis skip neg at 0", Ten + "FileInputStream(p).use { \"\" + it.skip(-1) + \" \" + it.read() }", "IOException: Invalid argument")]
  [TestCase("fis skip past", Ten + "FileInputStream(p).use { \"\" + it.skip(20) + \" \" + it.read() + \" \" + it.available() }", "20 -1 0")]
  [TestCase("bais skip", "val s = ByteArrayInputStream(ByteArray(5)); \"\" + s.skip(3) + \" \" + s.skip(5) + \" \" + s.skip(-1) + \" \" + s.read()", "3 2 0 -1")]
  [TestCase("fis available", Ten + "FileInputStream(p).use { listOf(it.available(), it.read(), it.available()) }", "[10, 0, 9]")]
  [TestCase("bais available", "val s = ByteArrayInputStream(ByteArray(5)); listOf(s.available(), s.read(), s.available())", "[5, 0, 4]")]
  [TestCase("fis readBytes", Ten + "FileInputStream(p).use { it.read(); it.readBytes().toList() }", "[30, 60, 90, 120, -106, -76, -46, -16, 14]")]
  [TestCase("fis readNBytes", Ten + "FileInputStream(p).use { listOf(it.readNBytes(3).toList(), it.readNBytes(100).toList(), it.readNBytes(1).toList()) }", "[[0, 30, 60], [90, 120, -106, -76, -46, -16, 14], []]")]
  [TestCase("readNBytes neg", "ByteArrayInputStream(ByteArray(3)).readNBytes(-1).size", "IllegalArgumentException: len < 0")]
  [TestCase("readNBytes 0", "ByteArrayInputStream(ByteArray(3)).readNBytes(0).size", "0")]
  [TestCase("bais offlen", "val s = ByteArrayInputStream(byteArrayOf(1, 2, 3, 4, 5), 1, 2); s.readBytes().toList()", "[2, 3]")]
  [TestCase("bais off past", "val s = ByteArrayInputStream(byteArrayOf(1, 2, 3), 5, 1); listOf(s.read(), s.available())", "[-1, -2]")]
  [TestCase("bais len neg", "val s = ByteArrayInputStream(byteArrayOf(1, 2, 3), 1, -1); listOf(s.read(), s.available())", "[-1, -1]")]
  [TestCase("missing", "FileInputStream(File(\"nope.bin\")).use { it.read() }", "FileNotFoundException: nope.bin (No such file or directory)")]
  [TestCase("missing fnf", "try { FileInputStream(\"nope.bin\"); \"open\" } catch (x: FileNotFoundException) { \"fnf\" }", "fnf")]
  [TestCase("dir", "FileInputStream(File(\"d\")).use { it.read() }", "FileNotFoundException: d (Is a directory)")]
  [TestCase("seek", Ten + "FileInputStream(p).use { it.channel.position(5); \"\" + it.read() + \" \" + it.channel.position() }", "150 6")]
  [TestCase("seek end", Ten + "FileInputStream(p).use { it.channel.position(10); listOf(it.read(), it.available()) }", "[-1, 0]")]
  [TestCase("seek past", Ten + "FileInputStream(p).use { it.channel.position(20); \"\" + it.read() + \" \" + it.read(ByteArray(3), 0, 3) + \" \" + it.read(ByteArray(3), 0, 0) + \" \" + it.available() + \" \" + it.skip(2) }", "-1 -1 0 0 2")]
  [TestCase("seek neg", Ten + "FileInputStream(p).use { it.channel.position(-1); 0 }", "IllegalArgumentException")]
  [TestCase("seek after close", Ten + "val s = FileInputStream(p); val c = s.channel; s.close(); c.position(1); 0", "IOException: I/O error occurred.")]
  [TestCase("position after close", Ten + "val s = FileInputStream(p); val c = s.channel; s.close(); c.position()", "IOException: I/O error occurred.")]
  [TestCase("inputStream also", Ten + "p.inputStream().also { it.channel.position(3) }.use { it.read() }", "90")]
  [TestCase("read exact remaining", Ten + "FileInputStream(p).use { val b = ByteArray(10); listOf(it.read(b), it.read(b)) }", "[10, -1]")]
  [TestCase("read more than remaining", Ten + "FileInputStream(p).use { val b = ByteArray(16); listOf(it.read(b, 2, 14), it.read(b)) }", "[10, -1]")]
  [TestCase("empty file", "FileInputStream(File(\"empty.bin\")).use { listOf(it.read(), it.read(ByteArray(3)), it.available(), it.readBytes().size) }", "[-1, -1, 0, 0]")]
  [TestCase("baos", "val o = ByteArrayOutputStream(); o.write(65); o.write(byteArrayOf(1, 2, 3)); o.write(byteArrayOf(9, 8, 7, 6), 1, 2); o.write(300); o.flush(); o.close(); o.write(-1); \"\" + o.size() + \" \" + o.toByteArray().toList()", "8 [65, 1, 2, 3, 8, 7, 44, -1]")]
  [TestCase("baos bad", "ByteArrayOutputStream().write(ByteArray(2), 1, 2)", "IndexOutOfBoundsException: Range [1, 1 + 2) out of bounds for length 2")]
  [TestCase("baos neg", "ByteArrayOutputStream(-1); \"made\"", "IllegalArgumentException: Negative initial size: -1")]
  [TestCase("baos cap", "ByteArrayOutputStream(4).also { it.write(ByteArray(9)) }.size()", "9")]
  [TestCase("baos empty", "ByteArrayOutputStream(0).toByteArray().size", "0")]
  [TestCase("fos", "val o = FileOutputStream(File(\"out.bin\")); o.write(65); o.write(byteArrayOf(1, 2, 3)); o.write(byteArrayOf(9, 8, 7, 6), 1, 2); o.write(-200); o.flush(); o.close(); File(\"out.bin\").readBytes().toList()", "[65, 1, 2, 3, 8, 7, 56]")]
  [TestCase("fos after close", "val o = FileOutputStream(File(\"out.bin\")); o.close(); o.write(1)", "IOException: Stream Closed")]
  [TestCase("fos after close arr", "val o = FileOutputStream(File(\"out.bin\")); o.close(); o.write(ByteArray(1))", "IOException: Stream Closed")]
  [TestCase("fos after close flush", "val o = FileOutputStream(File(\"out.bin\")); o.close(); o.close(); o.flush(); \"ok\"", "ok")]
  [TestCase("fos bad", "FileOutputStream(File(\"out.bin\")).use { it.write(ByteArray(2), 1, 2) }", "IndexOutOfBoundsException")]
  [TestCase("fos dir", "FileOutputStream(File(\"d\")); \"made\"", "FileNotFoundException: d (Is a directory)")]
  [TestCase("fos nodir", "FileOutputStream(\"nodir/x\"); \"made\"", "FileNotFoundException: nodir/x (No such file or directory)")]
  [TestCase("outputStream", "File(\"o2.bin\").outputStream().use { it.write(byteArrayOf(4, 5)) }; File(\"o2.bin\").readBytes().toList()", "[4, 5]")]
  [TestCase("fos len0 closed", "val o = FileOutputStream(File(\"out.bin\")); o.close(); o.write(ByteArray(2), 0, 0); \"ok\"", "ok")]
  [TestCase("EOF", "throw EOFException(\"x ends at 3\")", "IOException: x ends at 3")]
  [TestCase("use returns", "ByteArrayInputStream(byteArrayOf(1, 2)).use { it.readBytes().size }", "2")]
  [TestCase("ioobe class", "try { \"\" + ByteArrayInputStream(ByteArray(1)).read(ByteArray(1), 2, 0) } catch (x: IndexOutOfBoundsException) { \"caught \" + x.message }", "caught Range [2, 2 + 0) out of bounds for length 1")]
  [TestCase("qualified", "java.io.ByteArrayInputStream(byteArrayOf(3)).read() + java.io.ByteArrayOutputStream().size()", "3")]
  public void AStream_DoesWhatTheJdkDoes(string name, string body, string expected)
    => Assert.That(Run(body), Is.EqualTo(expected), name);

  [Test]
  public void AFileReadInPieces_ReadsTenBytesAndThenMinusOne()
    => Assert.That(Run("val s = FileInputStream(\"ten.bin\")\nval buf = ByteArray(4)\nvar total = 0\nvar n = s.read(buf, 0, 4)\nwhile (n >= 0) { total += n; n = s.read(buf, 0, 4) }\ns.close()\n\"$total $n\""), Is.EqualTo("10 -1"));

  [Test]
  public void AWrittenFile_IsTheHostsOnceClosed() {
    var host = Host();
    Assert.That(Run("FileOutputStream(\"w.bin\").use { it.write(byteArrayOf(1, -1)); it.write(7) }; \"\"", host), Is.EqualTo(""));
    Assert.That(host.Files["w.bin"], Is.EqualTo(new byte[] { 1, 255, 7 }));
  }

  [Test]
  public void AStream_IsATypeOfParametersAndFields()
    => Assert.That(IrInterpreter.InstantiateHosted(Import("class Reader(private val open: () -> InputStream) : AutoCloseable {\n  private var stream: InputStream? = null\n  fun next(): Int { if (stream == null) stream = open(); return stream!!.read() }\n  override fun close() { stream?.close(); stream = null }\n}\nfun first(s: InputStream): Int = s.read()\nfun g(): String {\n  val r = Reader { FileInputStream(\"ten.bin\") }\n  val a = r.next()\n  val b = r.next()\n  r.close()\n  val out: OutputStream = ByteArrayOutputStream()\n  out.write(first(ByteArrayInputStream(byteArrayOf(9))))\n  return \"$a $b \" + (out as ByteArrayOutputStream).size()\n}"), Host()).Call("g", []), Is.EqualTo("0 30 1"));

  [TestCase("fun f(s: InputStream): Int { s.mark(1); return 0 }", "the member 'mark' of java.io.InputStream is outside the imported subset")]
  [TestCase("fun f(s: InputStream): Boolean = s.markSupported()", "the member 'markSupported' of java.io.InputStream is outside the imported subset")]
  [TestCase("fun f(s: OutputStream): Unit = s.write(1, 2)", "the member 'write' of java.io.OutputStream is outside the imported subset")]
  [TestCase("fun f(s: InputStream): Long = s.channel.size()", "the member 'size' of java.nio.channels.FileChannel is outside the imported subset")]
  [TestCase("fun f(s: InputStream): Int = s.fd", "the member 'fd' of java.io.InputStream is outside the imported subset")]
  [TestCase("fun f(): OutputStream = FileOutputStream(File(\"a\"), true)", "FileOutputStream of 2 arguments is outside the imported subset")]
  [TestCase("fun f(): InputStream = FileInputStream(1)", "FileInputStream of an Int, which is no File and no String, is outside the imported subset")]
  [TestCase("fun f(): InputStream = ByteArrayInputStream(\"a\")", "ByteArrayInputStream of a String, which is no ByteArray, is outside the imported subset")]
  [TestCase("fun f(): InputStream = ByteArrayInputStream(buf = ByteArray(1))", "ByteArrayInputStream with named, spread or trailing arguments is outside the imported subset")]
  [TestCase("fun f(s: InputStream): String = BufferedReader(InputStreamReader(s)).readLine()", "PLY1630")]
  [TestCase("class S : InputStream() {\n  override fun read(): Int = -1\n}\nfun f(): Int = S().read()", "the supertype 'InputStream' is outside the imported subset")]
  public void WhatTheSubsetDoesNotHave_IsRefused(string source, string message)
    => Assert.That(Diagnostics(source), Does.Contain(message));

  [Test]
  public void AStreamWithoutTheImport_IsNoType()
    => Assert.That(KotlinFrontend.Import("Snippet.kt", "fun f(s: InputStream): Int = s.read()").Diagnostics.Single().Message, Is.EqualTo("the type 'InputStream' is outside the imported subset"));

  [Test]
  public void AStreamOfItsQualifiedName_IsAType()
    => Assert.That(IrInterpreter.InstantiateHosted(KotlinFrontend.Import("Snippet.kt", "fun f(): Int {\n  val s: java.io.InputStream = java.io.ByteArrayInputStream(byteArrayOf(4))\n  return s.read()\n}").Module!, Host()).Call("f", []), Is.EqualTo(4));

  [Test]
  public void AClassOfTheFileNamedInputStream_IsItsOwn()
    => Assert.That(IrInterpreter.InstantiateHosted(Import("class ByteArrayInputStream(val n: Int) {\n  fun read(): Int = n\n}\nfun f(): Int = ByteArrayInputStream(6).read()"), Host()).Call("f", []), Is.EqualTo(6));

  [Test]
  public void TheModule_ReadsAFileAsAHostStream() {
    var module = Import("fun f(): Int = FileInputStream(\"ten.bin\").read()");
    var nodes = module.Functions.SelectMany(function => IrTree.Nodes(function.Body)).ToList();
    Assert.That(nodes.OfType<IrHost>().Select(host => (host.Op, host.Type)), Is.EquivalentTo(new[] { (IrHostOp.StreamOpen, IrHostFiles.ReadStreamType) }));
    Assert.That(nodes.OfType<IrIntrinsic>().Select(intrinsic => intrinsic.Op).Where(IrStreams.Operations.Contains).Distinct(), Is.EqualTo(new[] { IrIntrinsicOp.StreamRead }));
  }

}
