using System.IO;
using NUnit.Framework;
using Polypiler.Tooling.Corpus;

namespace Polypiler.Tests.Tooling.Corpus;

/// <summary>
/// The Go program around a translated class of the C# corpus (#3324): the module that takes the
/// translation in, the name and the types of every call, and what it writes for a panic. The real go
/// runs it in the acceptance tests.
/// </summary>
[TestFixture]
public sealed class CSharpCorpusGoTests {

  private static CSharpCorpusSource Source(params CSharpCorpusSignature[] methods) => new("", "A", methods, "");

  [Test]
  public void Call_HasTheGoTypeOfEveryParameter() {
    var source = Source(new CSharpCorpusSignature("M", [CSharpCorpusSource.Span, "byte", "sbyte", "ushort", "short", "uint", "int", "ulong", "long"], "int"));
    Assert.That(CSharpCorpusDriver.Go(source, ["M"]), Does.Contain(
      "\tcase \"M\":\n\t\treturn fmt.Sprint(translation.M(data(part[1]), uint8(unsigned(part[2])), int8(signed(part[3])), uint16(unsigned(part[4])), int16(signed(part[5])), uint32(unsigned(part[6])), int32(signed(part[7])), unsigned(part[8]), signed(part[9])))\n"));
  }

  [Test]
  public void Call_ThatReturnsBytes_WritesThemInHexadecimal()
    => Assert.That(CSharpCorpusDriver.Go(Source(new CSharpCorpusSignature("M", [], CSharpCorpusSource.Bytes)), ["M"]), Does.Contain("\t\treturn hexadecimal(translation.M())\n"));

  /// <summary>Test design 10: Go names have no underscores; a method the package does not export is called as C# names it, so that the compiler reports it.</summary>
  [TestCase("Compute1A_32", "Compute1A32")]
  [TestCase("Crc32", "CRC32")]
  [TestCase("Missing", "Missing")]
  public void Call_NamesTheFunctionOfThePackage(string method, string function)
    => Assert.That(CSharpCorpusDriver.Go(Source(new CSharpCorpusSignature(method, [], "int")), ["Other", "Compute1A32", "CRC32"]), Does.Contain($"\tcase \"{method}\":\n\t\treturn fmt.Sprint(translation.{function}())\n"));

  [Test]
  public void Functions_AreTheExportedOnesOfThePackage()
    => Assert.That(CSharpCorpusDriver.GoFunctions("package a\n\nfunc Sum(data []uint8) uint32 {\n}\n\nfunc plySlice(n int) {\n}\n\nfunc (a *A) Method() {\n}\n\nfunc CRC32() uint32 {\n}\n"), Is.EqualTo(new[] { "Sum", "CRC32" }));

  /// <summary>Test design 5: the translation is required by a path no package of the standard library has.</summary>
  [Test]
  public void Module_TakesTheTranslationIn_WithItsVersionOfGo()
    => Assert.That(CSharpCorpusDriver.GoModule("module hash\n\ngo 1.27\n"), Is.EqualTo("module corpus-driver\n\ngo 1.27\n\nrequire translation v0.0.0\n\nreplace translation => ./src\n"));

  [Test]
  public void Program_IsWrittenBesideTheTranslation() {
    var folder = Scratch.Create("polypiler-corpus-go-");
    try {
      Scratch.Write(folder, "src/go.mod", "module a\n\ngo 1.27\n");
      Scratch.Write(folder, "src/a.go", "package a\n\nfunc FirstB() int32 {\n");
      Scratch.Write(folder, "src/polyrt.go", "package a\n\nfunc plyB() int32 {\n");
      var argv = CSharpCorpusDriver.Write(folder, "go", Source(new CSharpCorpusSignature("First_b", [], "int")));
      Assert.That(argv, Is.EqualTo(new[] { "go", "run", "-C", folder, ".", Path.Combine(folder, CSharpCorpusDriver.Cases), Path.Combine(folder, CSharpCorpusDriver.Results) }));
      Assert.That(File.ReadAllText(Path.Combine(folder, "go.mod")), Does.Contain("replace translation => ./src"));
      Assert.That(File.ReadAllText(Path.Combine(folder, "main.go")), Does.Contain("translation.FirstB()"));
    } finally {
      Scratch.Delete(folder);
    }
  }

}
