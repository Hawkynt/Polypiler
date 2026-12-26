using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Tooling.Cipher;
using Polypiler.Tooling.Corpus;

namespace Polypiler.Tests.Tooling.Corpus;

/// <summary>
/// The Java program around a translated class of the C# corpus (#3116): the type every argument and
/// every result has, and the command that runs it. The pinned JDK runs it in the acceptance tests.
/// </summary>
[TestFixture]
public sealed class CSharpCorpusJvmTests {

  private static CSharpCorpusSource Source(params CSharpCorpusSignature[] methods) => new("", "A", methods, "");

  [Test]
  public void Call_HasTheJvmTypeOfEveryParameter() {
    var source = Source(new CSharpCorpusSignature("M", [CSharpCorpusSource.Span, "byte", "sbyte", "ushort", "short", "uint", "int", "ulong", "long"], "int"));
    Assert.That(CSharpCorpusDriver.Jvm(source), Does.Contain(
      "      case \"M\" -> Integer.toString((int)invoke(part[0], bytes(part[1]), (byte)unsigned(part[2]), (byte)signed(part[3]), (char)unsigned(part[4]), (short)signed(part[5]), (int)unsigned(part[6]), (int)signed(part[7]), unsigned(part[8]), signed(part[9])));\n"));
  }

  /// <summary>Test design 3: the JVM has no unsigned integers but <c>char</c>, so the program writes the sign C# gives the result.</summary>
  [TestCase("byte", "Integer.toString(Byte.toUnsignedInt((byte)invoke(part[0])))")]
  [TestCase("sbyte", "Integer.toString((byte)invoke(part[0]))")]
  [TestCase("ushort", "Integer.toString((char)invoke(part[0]))")]
  [TestCase("short", "Integer.toString((short)invoke(part[0]))")]
  [TestCase("uint", "Integer.toUnsignedString((int)invoke(part[0]))")]
  [TestCase("int", "Integer.toString((int)invoke(part[0]))")]
  [TestCase("ulong", "Long.toUnsignedString((long)invoke(part[0]))")]
  [TestCase("long", "Long.toString((long)invoke(part[0]))")]
  [TestCase(CSharpCorpusSource.Bytes, "hexadecimal((byte[])invoke(part[0]))")]
  public void Result_IsWrittenWithTheSignOfCSharp(string returns, string call)
    => Assert.That(CSharpCorpusDriver.Jvm(Source(new CSharpCorpusSignature("M", [], returns))), Does.Contain($"      case \"M\" -> {call};\n"));

  /// <summary>Test design 8: the program looks every method up before the first call.</summary>
  [Test]
  public void Methods_AreNamedForTheLookup()
    => Assert.That(CSharpCorpusDriver.Jvm(Source(new CSharpCorpusSignature("M", [], "int"), new CSharpCorpusSignature("Compute1A_32", [], "int"))), Does.Contain("List.of(\"M\", \"Compute1A_32\")"));

  [Test]
  public void Program_IsWrittenBesideTheJar() {
    var folder = Scratch.Create("polypiler-corpus-jvm-");
    try {
      Scratch.Write(folder, "src/A.jar", "");
      Scratch.Write(folder, "src/polypiler.manifest.json", "{}\n");
      var argv = CSharpCorpusDriver.Write(folder, "jvm", Source(new CSharpCorpusSignature("First_b", [], "int")));
      var program = Path.Combine(folder, "corpus", "Driver.java");
      Assert.That(argv, Is.EqualTo(new[] {
        KatJvm.Executable(Environment.GetEnvironmentVariable(KatJvm.HomeVariable)), program,
        Path.Combine(folder, "src", "A.jar"), Path.Combine(folder, CSharpCorpusDriver.Cases), Path.Combine(folder, CSharpCorpusDriver.Results)
      }));
      Assert.That(File.ReadLines(program).First(), Is.EqualTo("package corpus;"));
      Assert.That(File.ReadAllText(program), Does.Contain("case \"First_b\" ->").And.Not.Contain("\r"));
    } finally {
      Scratch.Delete(folder);
    }
  }

}
