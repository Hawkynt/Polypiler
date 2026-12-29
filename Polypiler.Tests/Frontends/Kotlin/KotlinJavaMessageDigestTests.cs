using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// <c>java.security.MessageDigest</c> (#2993) over the digests of the host: <c>getInstance</c> of a constant
/// name, <c>update</c> of an array, a range and a byte, <c>digest</c> with and without bytes, <c>reset</c>,
/// <c>algorithm</c> and <c>digestLength</c>. The outcomes are those of <c>kotlinc</c> 2.4.21 on the JDK.
/// </summary>
[TestFixture]
public sealed class KotlinJavaMessageDigestTests {

  // The hex of the hash and the bytes of an ASCII text, written without toString(16) and toByteArray, which the subset lacks.
  private const string Hex = "import java.security.MessageDigest\n\nfun hex(b: ByteArray): String {\n  val digits = \"0123456789abcdef\"\n  var out = \"\"\n  for (x in b) {\n    val v = x.toInt() and 0xff\n    out += digits[v shr 4]\n    out += digits[v and 15]\n  }\n  return out\n}\nfun bytes(s: String): ByteArray = ByteArray(s.length) { s[it].code.toByte() }\n";

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", Hex + source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  private static string Run(string source, params object[] arguments) => PrototypeFixture.InterpretedOutcome(Import(source), new PrototypeCall("f", arguments));

  private static string Refusal(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", Hex + source);
    Assert.That(result.Module, Is.Null);
    return string.Join(Environment.NewLine, result.Diagnostics.Select(diagnostic => diagnostic.Message));
  }

  // The name as the program gave it and the length of the hash, for each spelling the JDK takes: the names, their aliases and their object identifiers.
  [TestCase("MD5", "MD5 16")]
  [TestCase("md5", "md5 16")]
  [TestCase("SHA-1", "SHA-1 20")]
  [TestCase("sha-1", "sha-1 20")]
  [TestCase("SHA1", "SHA1 20")]
  [TestCase("SHA", "SHA 20")]
  [TestCase("SHA-256", "SHA-256 32")]
  [TestCase("SHA256", "SHA256 32")]
  [TestCase("sha-256", "sha-256 32")]
  [TestCase("SHA-384", "SHA-384 48")]
  [TestCase("SHA-512", "SHA-512 64")]
  [TestCase("SHA512", "SHA512 64")]
  [TestCase("SHA384", "SHA384 48")]
  [TestCase("1.2.840.113549.2.5", "1.2.840.113549.2.5 16")]
  [TestCase("OID.1.3.14.3.2.26", "OID.1.3.14.3.2.26 20")]
  [TestCase("oid.1.3.14.3.2.26", "oid.1.3.14.3.2.26 20")]
  [TestCase("2.16.840.1.101.3.4.2.1", "2.16.840.1.101.3.4.2.1 32")]
  [TestCase("OID.2.16.840.1.101.3.4.2.2", "OID.2.16.840.1.101.3.4.2.2 48")]
  [TestCase("2.16.840.1.101.3.4.2.3", "2.16.840.1.101.3.4.2.3 64")]
  public void GetInstance_KeepsTheNameAndTheLength(string name, string expected)
    => Assert.That(Run($"fun f(): String {{\n  val d = MessageDigest.getInstance(\"{name}\")\n  return d.algorithm + \" \" + d.digestLength\n}}"), Is.EqualTo(expected));

  // The getters by their Java names, and the class by its qualified name.
  [Test]
  public void TheGettersAndTheQualifiedName_AreThoseOfTheProperties()
    => Assert.That(Run("fun f(): String {\n  val d = java.security.MessageDigest.getInstance(\"Sha-384\")\n  return d.getAlgorithm() + \" \" + d.getDigestLength()\n}"), Is.EqualTo("Sha-384 48"));

  private const string Sequence = "fun f(): String {\n  val d = MessageDigest.getInstance(\"SHA-256\")\n  var out = hex(d.digest())\n  d.update(bytes(\"ab\")); d.update('c'.code.toByte())\n  out += \" \" + hex(d.digest())\n  out += \" \" + hex(d.digest())\n  d.update(bytes(\"zz\"))\n  out += \" \" + hex(d.digest(bytes(\"abc\")))\n  d.update(bytes(\"zz\")); d.reset()\n  out += \" \" + hex(d.digest(bytes(\"abc\")))\n  val buf = bytes(\"xabcx\")\n  d.update(buf, 1, 3)\n  return out + \" \" + hex(d.digest())\n}";

  // The empty hash; "ab" and a byte; a digest after a digest; bytes before digest(b); reset; a range.
  [Test]
  public void UpdateDigestAndReset_HashAsTheJdk()
    => Assert.That(Run(Sequence), Is.EqualTo(string.Join(" ",
      "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855", "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad",
      "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855", "9040120ca7d0db62e4e4f47f6985dd8588d5c59f32f80d4c4318043aabbd109f",
      "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad", "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad")));

  private const string Ranges = "fun f(o: Int, l: Int): String {\n  val d = MessageDigest.getInstance(\"SHA-256\")\n  val buf = bytes(\"xabcx\")\n  return try {\n    d.update(buf, o, l)\n    \"ok \" + hex(d.digest()).take(8)\n  } catch (e: IndexOutOfBoundsException) {\n    \"aioobe \" + e.message\n  } catch (e: IllegalArgumentException) {\n    \"iae \" + e.message\n  }\n}";

  // Empty ranges at the start, at the end and before it; too few bytes after the offset; a range outside the array,
  // the JDK's ArrayIndexOutOfBoundsException, which a catch of its superclass selects.
  [TestCase(0, 0, "ok e3b0c442")]
  [TestCase(5, 0, "ok e3b0c442")]
  [TestCase(-1, 0, "ok e3b0c442")]
  [TestCase(1, 3, "ok ba7816bf")]
  [TestCase(0, 6, "iae Input buffer too short")]
  [TestCase(2, 4, "iae Input buffer too short")]
  [TestCase(6, 0, "iae Input buffer too short")]
  [TestCase(-1, 2, "aioobe Range [-1, -1 + 2) out of bounds for length 5")]
  [TestCase(1, -1, "aioobe Range [1, 1 + -1) out of bounds for length 5")]
  [TestCase(6, -1, "aioobe Range [6, 6 + -1) out of bounds for length 5")]
  public void AnUpdateOfARange_ChecksAsTheJdk(int offset, int length, string expected)
    => Assert.That(Run(Ranges, offset, length), Is.EqualTo(expected));

  // MD5, SHA-1 and SHA-512 of "abc"; a million 'a' in a thousand updates; "abc" in two updates.
  [TestCase("hex(MessageDigest.getInstance(\"MD5\").digest(bytes(\"abc\")))", "900150983cd24fb0d6963f7d28e17f72")]
  [TestCase("hex(MessageDigest.getInstance(\"SHA-1\").digest(bytes(\"abc\")))", "a9993e364706816aba3e25717850c26c9cd0d89d")]
  [TestCase("hex(MessageDigest.getInstance(\"SHA-512\").digest(bytes(\"abc\")))", "ddaf35a193617abacc417349ae20413112e6fa4e89a97ea20a9eeee64b55d39a2192992a274fc1a836ba3c23a3feebbd454d4423643ce80e2a9ac94fa54ca49f")]
  [TestCase("{ val m = MessageDigest.getInstance(\"SHA-1\"); val a = ByteArray(1000) { 'a'.code.toByte() }; repeat(1000) { m.update(a) }; hex(m.digest()) }()", "34aa973cd4c4daa4f61eeb2bdbad27316534016f")]
  [TestCase("{ val m = MessageDigest.getInstance(\"SHA-1\"); m.update(bytes(\"a\")); m.update(bytes(\"bc\")); hex(m.digest()) }()", "a9993e364706816aba3e25717850c26c9cd0d89d")]
  public void EachAlgorithm_HashesAsTheJdk(string expression, string expected)
    => Assert.That(Run($"fun f(): String = {expression}"), Is.EqualTo(expected));

  // The hash as signed bytes, as the JDK gives them.
  [Test]
  public void TheHash_IsAByteArrayOfSignedBytes()
    => Assert.That(Run("fun f(): String {\n  val d = MessageDigest.getInstance(\"MD5\")\n  d.update(byteArrayOf(1, -1, 127, -128))\n  return d.digest().joinToString(\",\") { \"$it\" }\n}"),
      Is.EqualTo(MdSigned));

  private const string MdSigned = "-124,-79,-9,38,-57,74,42,-6,-19,-8,18,116,-7,-91,-68,-106";

  // The translation into C# hashes as the interpreter.
  [Test]
  public void TheCSharp_HashesAsTheInterpreter() {
    var module = Import(Sequence);
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(module, CSharpProfile.Net100)[0].Content, false);
    Assert.That(compiled.Outcome(new PrototypeCall("f", [])), Is.EqualTo(PrototypeFixture.InterpretedOutcome(module, new PrototypeCall("f", []))));
  }

  private const string Chunks = "fun f(): String {\n  val md = MessageDigest.getInstance(\"SHA-256\")\n  java.io.File(\"ten.bin\").inputStream().use { input ->\n    val buf = ByteArray(4)\n    while (true) {\n      val n = input.read(buf)\n      if (n < 0) break\n      md.update(buf, 0, n)\n    }\n  }\n  return hex(md.digest())\n}";

  // A file of the ten bytes 0, 30, ... 270 hashed in chunks of four, the last one short: the digests and the streams (#2745) of the host together.
  [Test]
  public void AFileReadInChunks_HashesAsTheJdk() {
    var host = new FixedHost([], new Dictionary<string, string>());
    var ten = host.Open("ten.bin", IrHostMode.Write);
    ten.Write([.. Enumerable.Range(0, 10).Select(index => (byte)(index * 30))]);
    ten.Close();
    Assert.That(IrInterpreter.InstantiateHosted(Import(Chunks), host).Call("f", []), Is.EqualTo("8d204732870ec8e9e96ffacdd02c4eb348e94d16abbbb417c902e1311555b337"));
  }

  private const string Two = "fun f(): String {\n  val a = MessageDigest.getInstance(\"MD5\")\n  val b = MessageDigest.getInstance(\"MD5\")\n  a.update(bytes(\"abc\"))\n  a.reset()\n  b.update(bytes(\"abc\"))\n  return hex(a.digest()) + \" \" + hex(b.digest()) + \" \" + hex(b.digest())\n}";

  // Two digests of one algorithm keep their own bytes, and a reset whose hash nothing reads still drops them, also in the C#.
  [Test]
  public void TwoDigestsOfOneAlgorithm_AreApart() {
    const string Expected = "d41d8cd98f00b204e9800998ecf8427e 900150983cd24fb0d6963f7d28e17f72 d41d8cd98f00b204e9800998ecf8427e";
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(Import(Two), CSharpProfile.Net100)[0].Content, false);
    Assert.Multiple(() => {
      Assert.That(Run(Two), Is.EqualTo(Expected));
      Assert.That(compiled.Outcome(new PrototypeCall("f", [])), Is.EqualTo(Expected));
    });
  }

  // The module format (the files a translation is given with --kotlin-with): a digest of the host is a class of the library, which it writes by its name.
  [Test]
  public void TheModuleFormat_KeepsADigest() {
    var module = Import(Sequence);
    var read = IrModuleFormat.Read(IrModuleFormat.Write(module));
    Assert.That(PrototypeFixture.InterpretedOutcome(read, new PrototypeCall("f", [])), Is.EqualTo(Run(Sequence)));
  }

  // A known algorithm the subset lacks; a name the JDK has not; a name not known until the program runs; another member.
  [TestCase("fun f(): Int = MessageDigest.getInstance(\"SHA-224\").digestLength", "the digest 'SHA-224' is outside the imported subset, which has MD5, SHA-1, SHA-256, SHA-384 and SHA-512")]
  [TestCase("fun f(): Int = MessageDigest.getInstance(\"SHA3-256\").digestLength", "the digest 'SHA3-256' is outside the imported subset")]
  [TestCase("fun f(): Int = MessageDigest.getInstance(\"md2\").digestLength", "the digest 'md2' is outside the imported subset")]
  [TestCase("fun f(): Int = MessageDigest.getInstance(\"SHA-512/256\").digestLength", "the digest 'SHA-512/256' is outside the imported subset")]
  [TestCase("fun f(): Int = MessageDigest.getInstance(\"NOPE\").digestLength", "MessageDigest.getInstance(\"NOPE\") throws the JDK's NoSuchAlgorithmException, which the imported subset does not")]
  [TestCase("fun f(): Int = MessageDigest.getInstance(\" SHA-1\").digestLength", "MessageDigest.getInstance(\" SHA-1\") throws the JDK's NoSuchAlgorithmException")]
  [TestCase("fun f(): Int = MessageDigest.getInstance(\"\").digestLength", "MessageDigest.getInstance(\"\") throws the JDK's NoSuchAlgorithmException")]
  [TestCase("fun f(n: String): Int = MessageDigest.getInstance(n).digestLength", "MessageDigest.getInstance of a name not known when the program is translated is outside the imported subset")]
  [TestCase("fun f(): Int = MessageDigest.getInstance(\"MD5\", \"SUN\").digestLength", "MessageDigest.getInstance of 2 arguments is outside the imported subset")]
  [TestCase("fun f(): Boolean = MessageDigest.isEqual(ByteArray(1), ByteArray(1))", "MessageDigest.isEqual of 2 arguments is outside the imported subset")]
  [TestCase("fun f(): String = MessageDigest.getInstance(\"MD5\").toString()", "the member 'toString' of java.security.MessageDigest is outside the imported subset")]
  [TestCase("fun f(): String = MessageDigest.getInstance(\"MD5\").provider", "the member 'provider' of java.security.MessageDigest is outside the imported subset")]
  [TestCase("fun f(): Unit = MessageDigest.getInstance(\"MD5\").update(1)", "update of a i32, which is no ByteArray and no Byte, is outside the imported subset")]
  public void WhatTheSubsetLacks_IsRefused(string source, string expected)
    => Assert.That(Refusal(source), Does.Contain(expected));

}
