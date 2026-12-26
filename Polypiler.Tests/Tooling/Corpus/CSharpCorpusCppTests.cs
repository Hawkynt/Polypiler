using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Tooling.Corpus;

namespace Polypiler.Tests.Tooling.Corpus;

/// <summary>
/// The C++ program around a translated class of the C# corpus (#3333): the functions a header declares,
/// the name and the types of every call, and the command that builds and runs it. The pinned g++ runs it
/// in the acceptance tests.
/// </summary>
[TestFixture]
public sealed class CSharpCorpusCppTests {

  private static CSharpCorpusSource Source(params CSharpCorpusSignature[] methods) => new("", "A", methods, "");

  [Test]
  public void Call_HasTheCppTypeOfEveryParameter() {
    var source = Source(new CSharpCorpusSignature("M", [CSharpCorpusSource.Span, "byte", "sbyte", "ushort", "short", "uint", "int", "ulong", "long"], "int"));
    Assert.That(CSharpCorpusDriver.Cpp(source, ["::a::m"], ["a.cpp"]), Does.Contain(
      "    if (part[0] == \"M\")\n      return std::to_string(::a::m(bytes(part[1]), static_cast<std::uint8_t>(std::stoull(part[2])), static_cast<std::int8_t>(std::stoll(part[3])), static_cast<std::uint16_t>(std::stoull(part[4])), static_cast<std::int16_t>(std::stoll(part[5])), static_cast<std::uint32_t>(std::stoull(part[6])), static_cast<std::int32_t>(std::stoll(part[7])), static_cast<std::uint64_t>(std::stoull(part[8])), static_cast<std::int64_t>(std::stoll(part[9]))));\n"));
  }

  [Test]
  public void Call_ThatReturnsBytes_WritesThemInHexadecimal()
    => Assert.That(CSharpCorpusDriver.Cpp(Source(new CSharpCorpusSignature("M", [], CSharpCorpusSource.Bytes)), ["::a::m"], []), Does.Contain("      return hexadecimal(::a::m());\n"));

  /// <summary>Test design 10: C++ names are in snake case, a keyword has an underscore behind it; a method the header does not declare is called as C# names it, so that the compiler reports it.</summary>
  [TestCase("Compute1A_32", "::a::compute1_a_32")]
  [TestCase("Xor", "::a::xor_")]
  [TestCase("Missing", "::Missing")]
  public void Call_NamesTheFunctionOfTheHeader(string method, string function)
    => Assert.That(CSharpCorpusDriver.Cpp(Source(new CSharpCorpusSignature(method, [], "int")), ["::a::other", "::a::compute1_a_32", "::a::xor_"], []), Does.Contain($"    if (part[0] == \"{method}\")\n      return std::to_string({function}());\n"));

  /// <summary>Test design 5: members of classes, types and variables are no functions of the namespace.</summary>
  [TestCase("#pragma once\n\nnamespace a {\n\nclass B {\n  int inner(int x);\n};\n\nstruct C;\nextern const std::array<int, 2> table;\nstd::vector<std::uint8_t> encode(std::span<const std::uint8_t> data);\nstd::int32_t size_of();\n\n} // namespace a\n", new[] { "::a::encode", "::a::size_of" })]
  [TestCase("namespace a::b {\n\nint c();\n\n}\n", new[] { "::a::b::c" })]
  [TestCase("int c();\n", new[] { "::c" })]
  [TestCase("namespace a {\n\n}\n", new string[0])]
  public void Functions_AreTheDeclaredOnesWithTheirNamespace(string header, string[] functions) => Assert.That(CSharpCorpusDriver.CppFunctions(header), Is.EqualTo(functions));

  [Test]
  public void Program_IsWrittenBesideTheTranslation() {
    var folder = Scratch.Create("polypiler-corpus-cpp-");
    try {
      Scratch.Write(folder, "src/a.hpp", "namespace a {\n\nstd::int32_t first_b();\n\n}\n");
      Scratch.Write(folder, "src/a.cpp", "#include \"a.hpp\"\n");
      Scratch.Write(folder, "src/polypiler.manifest.json", "{}\n");
      var argv = CSharpCorpusDriver.Write(folder, "cpp", Source(new CSharpCorpusSignature("First_b", [], "int")));
      Assert.That((argv[0], argv[1]), Is.EqualTo(("sh", "-c")));
      Assert.That(argv[2], Does.Contain("-fsanitize=address,undefined").And.EndsWith("&& exec \"$1/driver\" \"$2\" \"$3\";"));
      Assert.That(argv.Skip(3), Is.EqualTo(new[] { "sh", folder, Path.Combine(folder, CSharpCorpusDriver.Cases), Path.Combine(folder, CSharpCorpusDriver.Results) }));
      var program = File.ReadAllText(Path.Combine(folder, "main.cpp"));
      Assert.That(program, Does.StartWith("#include \"src/a.cpp\"\n#include <").And.Contain("::a::first_b()"));
    } finally {
      Scratch.Delete(folder);
    }
  }

}
