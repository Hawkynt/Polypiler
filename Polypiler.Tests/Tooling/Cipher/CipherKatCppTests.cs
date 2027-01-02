using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Tooling.Corpus;
using Polypiler.Tooling.Cipher;
using Polypiler.Tooling.Toolchains;

namespace Polypiler.Tests.Tooling.Cipher;

/// <summary>
/// The C++ side of <c>polypiler-tooling cipher kat</c> (#3203) without g++: the driver with what it
/// reads from the translated files, the vectors as words, the reading of what g++ and the program
/// report, and the harness around them. The real g++ runs in
/// <c>Polypiler.Tests.Acceptance/Cpp/CipherKatCppTests</c>.
/// </summary>
[TestFixture]
public sealed class CipherKatCppTests {

  private static readonly string _mini = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "infra", "cipher-mini");

  private string _root = "";

  [SetUp]
  public void CreateRoot() => this._root = Scratch.Create("polypiler-cipher-kat-cpp-");

  [TearDown]
  public void DeleteRoot() => Scratch.Delete(this._root);

  // --- what is written ---------------------------------------------------------------------------

  private const string Header = """
    #pragma once

    namespace a::b {

    class Adler;
    enum class Mode : int {
      Fast = 0
    };

    template <typename T>
    class PlyBox {
    };

    class Adler : public Algorithm {
    public:
      virtual ~Adler() = default;
      std::shared_ptr<Instance> create_instance(bool is_inverse) override;
    };

    struct Instance {
      std::int32_t rounds_{};
      void set_key(std::int32_t key);
      std::int32_t get_key() const;
      void set__key(std::int32_t key);
      void feed(const std::vector<std::uint8_t>& data);
    };

    } // namespace a::b
    """;

  private const string Source = """
    #include "adler.hpp"

    namespace a::b {

    namespace {

    constexpr std::int32_t ply_c_size = 4;
    std::vector<std::shared_ptr<Algorithm>> ply_g_algorithms = std::vector<std::shared_ptr<Algorithm>>{};
    std::int32_t ply_g_count{};
    Mode* ply_g_mode;

    } // namespace

    static void initialize() {
      std::int32_t ply_g_local = ply_g_count;
    }

    } // namespace a::b
    """;

  private static string Driver(params string[] names)
    => KatCpp.DriverSource(new Dictionary<string, string> { ["adler.cpp"] = Source.ReplaceLineEndings("\n"), ["adler.hpp"] = Header.ReplaceLineEndings("\n"), ["polypiler.manifest.json"] = "{}" }, names);

  [Test]
  public void Driver_IncludesTheTranslationInFrontOfEveryOtherHeader() {
    var text = Driver();
    Assert.That(text, Does.StartWith("#include \"src/adler.cpp\"\n\n// The known-answer tests").And.Not.Contain("\r"));
    Assert.That(text, Does.Not.Contain("adler.hpp").And.Not.Contain("manifest"));
  }

  [Test]
  public void Driver_ListsTheClassesAndTheVariablesOfTheTranslation() {
    var text = Driver();
    Assert.That(text, Does.Contain("using Classes = List<::a::b::Adler, ::a::b::Instance>;\n"));
    Assert.That(text, Does.Contain("void with_globals(F&& function) {\n  function(::a::b::ply_g_algorithms);\n  function(::a::b::ply_g_count);\n  function(::a::b::ply_g_mode);\n}\n"));
  }

  /// <summary>A name meets the C++ member that differs in case and underscores alone, the plain one of two; a word of the language is no member.</summary>
  [Test]
  public void Driver_NamesTheMembersTheVectorsReach() {
    var text = Driver("rounds", "key", "key", "setKey", "default", "a\"b\\c");
    Assert.That(text, Does.Contain("KAT_MEMBER(Member0, create_instance)\nKAT_MEMBER(Member1, feed)\nKAT_MEMBER(Member2, rounds_)\n"));
    Assert.That(text, Does.Contain(", set_key)\n").And.Contain(", get_key)\n").And.Not.Contain("set__key"));
    Assert.That(text, Does.Contain("  if (name == \"Result\")\n    return function(Named<NoMember, NoMember, NoMember, NoMember, NoMember, NoMember>{});\n"));
    Assert.That(text, Does.Contain("  if (name == \"default\")\n    return function(Named<NoMember, NoMember, NoMember, NoMember, NoMember, NoMember>{});\n"));
    Assert.That(text, Does.Contain("  if (name == \"a\\\"b\\\\c\")\n"));
    Assert.That(text.Split("if (name == \"key\")"), Has.Length.EqualTo(2));
  }

  /// <summary>The setter of a property has the name first: a method of that name has a second one (#3385).</summary>
  [TestCase("setKey", "void set_key(int value);\n  int get_key();\n  void set_key_2(int key);", "set_key_2")]
  [TestCase("setKey", "void set_key(int value);\n  int get_key();\n  void set_key2(int key);", null)]
  [TestCase("setKey", "void set_key(int value);\n  int get_key();", null)]
  [TestCase("setKey", "int get_key();\n  void set_key_2(int key);", null)]
  [TestCase("setMode", "void set_mode(int mode);\n  void set_mode_2(double mode);", null)]
  [TestCase("settle", "void settle();\n  int gettle();\n  void settle_2();", null)]
  [TestCase("set", "void set();\n  int get();\n  void set_2();", null)]
  public void Driver_NamesTheSecondMemberOfASetter(string name, string members, string? second) {
    var text = KatCpp.DriverSource(new Dictionary<string, string> { ["a.hpp"] = $"class A {{\npublic:\n  {members}\n}};\n" }, [name]);
    var last = text.Split($"if (name == \"{name}\")")[1].Split(">{}")[0].Split(", ")[^1];
    if (second is null)
      Assert.That(last, Is.EqualTo("NoMember"));
    else
      Assert.That(text, Does.Contain($"KAT_MEMBER({last}, {second})\n"));
  }

  /// <summary>A setter of a BigInt that takes a Number too has a method for it beside it (#4913).</summary>
  [TestCase("key", "void set_key(const PlyBigInt& v);\n  void set_key_number(double v);", "set_key_number")]
  [TestCase("keySize", "void set_key_size(const PlyBigInt& v);\n  void set_key_size_number(double v);", "set_key_size_number")]
  [TestCase("key", "void set_key(const PlyBigInt& v);", null)]
  [TestCase("key", "void set_key(const PlyBigInt& v);\n  void set_keys_number(double v);", null)]
  [TestCase("key", "void set_key(const PlyBigInt& v);\n  void set_key_numbers(double v);", null)]
  public void Driver_NamesTheNumberMethodOfASetter(string name, string members, string? number) {
    var text = KatCpp.DriverSource(new Dictionary<string, string> { ["a.hpp"] = $"class A {{\npublic:\n  {members}\n}};\n" }, [name]);
    var member = text.Split($"if (name == \"{name}\")")[1].Split(">{}")[0].Split(", ")[^2];
    if (number is null)
      Assert.That(member, Is.EqualTo("NoMember"));
    else
      Assert.That(text, Does.Contain($"KAT_MEMBER({member}, {number})\n"));
  }

  /// <summary>The members of a translation are in lower case: a type parameter of a helper is no member of its classes.</summary>
  [Test]
  public void Driver_PrefersTheMemberInLowerCase_ToATypeParameter() {
    var text = KatCpp.DriverSource(new Dictionary<string, string> { ["a.hpp"] = "template <typename K, typename V>\nstruct PlyMap {\n  K key{};\n  void clear() { this->key = K{}; }\n};\n\nclass A {\npublic:\n  std::int32_t k{};\n};\n" }, ["k"]);
    Assert.That(text, Does.Contain(", k)\n").And.Not.Contain(", K)\n"));
  }

  /// <summary>A constructor has the name of its class, which may be shorter than the member it hides.</summary>
  [Test]
  public void Driver_PrefersTheMemberInLowerCase_ToAClassOfThatName() {
    var text = KatCpp.DriverSource(new Dictionary<string, string> { ["a.hpp"] = "class KeySize {\npublic:\n  KeySize(std::int32_t least);\n};\n\nclass A {\npublic:\n  std::int32_t key_size{};\n};\n" }, ["KeySize"]);
    Assert.That(text, Does.Contain(", key_size)\n").And.Not.Contain(", KeySize)\n"));
  }

  [Test]
  public void Driver_OfNoTranslation_HasEmptyLists() {
    var text = KatCpp.DriverSource(new Dictionary<string, string> { ["a.hpp"] = "class A {\n};\n" }, []);
    Assert.That(text, Does.StartWith("\n// The known-answer tests").And.Contain("using Classes = List<::A>;\n").And.Contain("void with_globals(F&& function) {\n}\n"));
  }

  [Test]
  public void Write_PutsTheDriverAndTheVectorsBesideTheTranslation() {
    var altered = KatFile.Load(Path.Combine(_mini, "altered"), "checksum/xorsum.js").Vectors.ToList();
    var ids = KatCpp.Write(this._root, [.. KatFile.Load(Path.Combine(_mini, "goldens"), "checksum/xorsum.js").Vectors, altered[2]]);
    Assert.That(ids, Is.EqualTo(new[] { "XorSum-0 #1", "XorSum-0 #2", "XorSum-7 #1", "XorSum-0 #3" }));
    Assert.That(File.ReadAllText(Path.Combine(this._root, KatCpp.Driver)), Does.Contain("if (name == \"setKey\")").And.Contain("if (name == \"rounds\")"));
    Assert.That(File.ReadAllText(Path.Combine(this._root, KatCpp.Vectors)), Is.EqualTo(string.Join('\n',
      "4",
      "x586f7253756d2d30 0", "0", "bytes x010203", "x00",
      "x586f7253756d2d30 0", "1", "call x7365744b6579 1", "number 16", "bytes xff", "xef",
      "x586f7253756d2d37 0", "0", "bytes x010203", "x07",
      "x586f7253756d2d30 0", "1", "set x726f756e6473 1", "number 8", "bytes xff", "xff", "")));
  }

  [Test]
  public void Write_OfNoVector_WritesNone() {
    Assert.That(KatCpp.Write(Path.Combine(this._root, "new"), []), Is.Empty);
    Assert.That(File.ReadAllText(Path.Combine(this._root, "new", KatCpp.Vectors)), Is.EqualTo("0\n"));
  }

  /// <summary>Every recorded kind as words, and the names of the steps of an instance inside a value.</summary>
  [Test]
  public void Write_WritesEveryKindOfValue_AndTheNamesInsideInstances() {
    KatCpp.Write(this._root, [.. KatFile.Load(Path.Combine(_mini, "cpp-values"), "checksum/xorsum.js").Vectors]);
    var text = File.ReadAllText(Path.Combine(this._root, KatCpp.Vectors));
    Assert.That(text, Does.Contain("\nnumber 3\nnumber 1.5\nbool 1\nstring x6162e9\nbigint 18446744073709551615\nbigint -9223372036854775808\n"));
    Assert.That(text, Does.Contain("\ntyped 4\nnumber NaN\nnumber -Infinity\nnumber -0\nnumber 0.5\n"));
    Assert.That(text, Does.Contain("\narray 1\nbytes x09\n").And.Contain("\nnull\n").And.Contain("\nsymbol\n").And.Contain("\nwide-string x2013\n"));
    Assert.That(text, Does.Contain("\ninstance x586f7253756d2d30 0\n2\ncall x7365744b6579 1\nnumber 3\nset x7769647468 1\nnumber 1\n"));
    Assert.That(text, Does.Contain("\nx586f7253756d2d37 1\n0\nbytes x0102\nx05\n"));
    Assert.That(File.ReadAllText(Path.Combine(this._root, KatCpp.Driver)), Does.Contain("if (name == \"width\")"));
  }

  [Test]
  public void Names_OfAnInstanceInAnArray_AreReachedToo() {
    var golden = """
      {"schema":1,"file":"algorithms/a.js","algorithms":[{"name":"A","vectors":[{"text":"","inverse":false,"steps":[{"set":"list","value":{"t":"array","v":[
      {"t":"instance","file":"a.js","algorithm":"A","inverse":true,"steps":[{"call":"tune","args":[]}]}]}}],"input":{"t":"bytes","v":""},"expected":{"t":"bytes","v":""},"node":{"outcome":"passed","deterministic":true}}]}]}
      """;
    KatCpp.Write(this._root, [.. KatFile.Parse(golden).Vectors]);
    Assert.That(File.ReadAllText(Path.Combine(this._root, KatCpp.Driver)), Does.Contain("if (name == \"tune\")"));
    Assert.That(File.ReadAllText(Path.Combine(this._root, KatCpp.Vectors)), Is.EqualTo("1\nx41 0\n1\nset x6c697374 1\narray 1\ninstance x41 1\n1\ncall x74756e65 0\nbytes x\nx\n"));
  }

  // --- what is read ------------------------------------------------------------------------------

  [TestCase("In file included from /w/kat.cpp:1:\n/w/src/a.cpp: In function 'int f()':\n/w/src/a.cpp:3:10: error: 'x' was not declared in this scope\n    3 |   return x;\ncompilation terminated due to -fmax-errors=1.\n", "'x' was not declared in this scope")]
  [TestCase("/w/src/a.cpp:1:10: fatal error: a.hpp: No such file or directory\r\n", "a.hpp: No such file or directory")]
  [TestCase("/usr/bin/ld: /w/cc1.o: in function `f()':\nkat.cpp:(.text+0x5): undefined reference to `g()'\ncollect2: error: ld returned 1 exit status\n", "undefined reference to `g()'")]
  [TestCase("env: 'g++': No such file or directory\n", "env: 'g++': No such file or directory")]
  [TestCase("\n", "no output")]
  public void FirstError_IsTheCompilersMessage_ElseTheFirstLine(string text, string error) => Assert.That(KatCpp.FirstError(text), Is.EqualTo(error));

  [TestCase(0, "a warning\n", null)]
  [TestCase(134, "terminate called after throwing an instance of 'std::runtime_error'\n  what():  no tables\n", "std::runtime_error: no tables")]
  [TestCase(134, "terminate called after throwing an instance of 'int'\n", "int")]
  [TestCase(134, "", "SIGABRT")]
  [TestCase(136, "", "SIGFPE")]
  [TestCase(137, "", "SIGKILL")]
  [TestCase(139, "", "SIGSEGV")]
  [TestCase(3, "", "exit code 3")]
  public void Stop_IsWhatEndedTheProgram(int exitCode, string error, string? stop) => Assert.That(KatCpp.Stop(exitCode, error), Is.EqualTo(stop));

  [Test]
  public void Nothing_IsRefused() {
    Assert.That(() => KatCpp.DriverSource(null!, []), Throws.ArgumentNullException);
    Assert.That(() => KatCpp.DriverSource(new Dictionary<string, string>(), null!), Throws.ArgumentNullException);
    Assert.That(() => KatCpp.FirstError(null!), Throws.ArgumentNullException);
    Assert.That(() => KatCpp.Stop(1, null!), Throws.ArgumentNullException);
  }

  // --- the harness -------------------------------------------------------------------------------

  /// <summary>Stands in for polypiler, which writes nothing, g++, and the program, which writes the results it is told.</summary>
  private sealed class FakeCpp(string? results, ProcessResult? run = null, ProcessResult? build = null) : IProcessRunner {

    public List<IReadOnlyList<string>> Calls { get; } = [];

    public ProcessResult Run(IReadOnlyList<string> argv, TimeSpan timeout) {
      this.Calls.Add(argv);
      if (argv.Contains("translate"))
        return new(0, "", "", false);
      if (argv.Contains("g++"))
        return build ?? new(0, "", "", false);

      if (results is not null)
        File.WriteAllText(argv[2], results);
      return run ?? new(0, "", "", false);
    }

  }

  private KatTargetResult Check(FakeCpp runner)
    => new KatHarness(runner, ["polypiler"], _mini, Path.Combine(_mini, "goldens"), Path.Combine(this._root, "work")).Check("checksum/xorsum.js", [KatTarget.Cpp]).Targets[0];

  private const string FirstPassed = """{"index":0,"passed":true,"message":""}""" + "\n";

  [Test]
  public void Harness_Translates_BuildsWithGcc_Runs_AndCountsEveryVector() {
    var runner = new FakeCpp(FirstPassed + """{"index":1,"passed":false,"message":"the translation threw int"}""" + "\n");
    var result = this.Check(runner);
    var folder = Path.Combine(this._root, "work", "checksum", "xorsum", "cpp");
    Assert.That(runner.Calls[0].Skip(5), Is.EqualTo(new[] { "--to", "cpp", "--output", Path.Combine(folder, KatCpp.Sources) }));
    Assert.That(runner.Calls[1], Is.EqualTo(new[] { "env", "LC_ALL=C", "g++", "-std=c++20", "-O2", "-w", "-fmax-errors=1", "-o", Path.Combine(folder, "kat"), Path.Combine(folder, "kat.cpp") }));
    Assert.That(runner.Calls[2], Is.EqualTo(new[] { Path.Combine(folder, "kat"), Path.Combine(folder, "kats.txt"), Path.Combine(folder, "results.jsonl") }));
    Assert.That((result.Stage, result.Reason, result.Passed, result.AllPassed), Is.EqualTo((KatStage.Ran, (string?)null, 1, false)));
    Assert.That(result.Failures, Is.EqualTo(new[] { "XorSum-0 #2: the translation threw int", "XorSum-7 #1: did not run" }));
  }

  [TestCase(true, -1, "the tests timed out")]
  [TestCase(false, 139, "SIGSEGV")]
  public void Harness_KeepsTheVectorsDoneBeforeTheProgramStopped(bool timedOut, int exitCode, string reason) {
    var result = this.Check(new FakeCpp(FirstPassed, new(exitCode, "", "", timedOut)));
    Assert.That((result.Stage, result.Passed), Is.EqualTo((KatStage.Ran, 1)));
    Assert.That(result.Failures, Is.EqualTo(new[] { $"XorSum-0 #2: did not run: {reason}", $"XorSum-7 #1: did not run: {reason}" }));
  }

  [TestCase(false, "'x' was not declared")]
  [TestCase(true, "the build timed out")]
  public void Harness_NamesWhyTheDriverWasNotBuilt(bool timedOut, string reason) {
    var runner = new FakeCpp(null, build: new(1, "", "/w/a.cpp:1:2: error: 'x' was not declared\n", timedOut));
    var result = this.Check(runner);
    Assert.That((result.Stage, result.Reason, result.AllPassed), Is.EqualTo((KatStage.BuildFailed, (string?)reason, false)));
    Assert.That(runner.Calls, Has.Count.EqualTo(2));
  }

  [TestCase(139, "SIGSEGV")]
  [TestCase(0, "the tests wrote no result")]
  public void Harness_NamesWhatEndedAProgramBeforeItsFirstTest(int exitCode, string reason) {
    var result = this.Check(new FakeCpp(null, new(exitCode, "", "", false)));
    Assert.That((result.Stage, result.Reason), Is.EqualTo((KatStage.BuildFailed, (string?)reason)));
  }

}
