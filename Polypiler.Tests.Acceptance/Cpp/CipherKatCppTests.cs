using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tooling.Cipher;
using Polypiler.Tooling.Toolchains;

namespace Polypiler.Tests.Acceptance.Cpp;

/// <summary>
/// The C++ target of <c>polypiler-tooling cipher kat</c> (#3203) on the pinned g++, beside the scenarios
/// of <c>tests/features/infra/infra-cipher-kat-cpp.feature</c>: every recorded kind of value reaches the
/// stand-in translation of <c>tests/fixtures/infra/cipher-mini/cpp</c> as the type it declares, or is
/// refused; results that are no bytes, or too many or too few; and a program that ends before a vector
/// ran and in the middle of them.
/// </summary>
[TestFixture, Layer("native")]
[Category("Acceptance"), Category("EndToEnd")]
[Parallelizable(ParallelScope.All), FixtureLifeCycle(LifeCycle.InstancePerTestCase)]
public sealed class CipherKatCppTests {

  /// <summary>The fixture: a file of the shape of Cipher's, its golden files and its stand-in translations.</summary>
  internal static readonly string Mini = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "infra", "cipher-mini");

  private readonly string _work = Directory.CreateTempSubdirectory("polypiler-cipher-kat-cpp-").FullName;

  [TearDown]
  public void DeleteWork() => Directory.Delete(this._work, true);

  /// <summary>Polypiler for the translation, which writes the stand-in files, perhaps changed; g++ and the program as they are.</summary>
  internal sealed class StandIn(Action<string>? change = null) : IProcessRunner {

    private readonly ProcessRunner _real = new();

    public ProcessResult Run(IReadOnlyList<string> argv, TimeSpan timeout) {
      if (!argv.Contains("translate"))
        return this._real.Run(argv, timeout);

      var output = argv[argv.ToList().IndexOf("--output") + 1];
      Directory.CreateDirectory(output);
      foreach (var file in Directory.EnumerateFiles(Path.Combine(Mini, "cpp")))
        File.Copy(file, Path.Combine(output, Path.GetFileName(file)));
      change?.Invoke(output);
      return new(0, "", "", false);
    }

  }

  private KatTargetResult Check(string goldens, Action<string>? change = null)
    => new KatHarness(new StandIn(change), ["polypiler"], Mini, Path.Combine(Mini, goldens), this._work).Check("checksum/xorsum.js", [KatTarget.Cpp]).Targets[0];

  /// <summary>Changes a text of a file of the stand-in, which must hold it.</summary>
  private static Action<string> Replacing(string name, string text, string by) => output => {
    var file = Path.Combine(output, name);
    var source = File.ReadAllText(file).ReplaceLineEndings("\n");
    Assert.That(source, Does.Contain(text));
    File.WriteAllText(file, source.Replace(text, by, StringComparison.Ordinal));
  };

  [Test]
  [RequiresToolchain("gcc")]
  public void RecordedValues_ReachTheTranslationAsTheTypeItDeclares_OrAreRefused() {
    var result = this.Check("cpp-values");
    Assert.That(result.Failures, Is.EqualTo(new[] {
      "XorSum-0 #10: the number 256 is given where the translation takes uint8_t",
      "XorSum-0 #11: the number -1 is given where the translation takes uint8_t",
      "XorSum-0 #12: the number -129 is given where the translation takes int8_t",
      "XorSum-0 #13: the number 3402823669209384634633746074317682114560 is given where the translation takes uint8_t",
      "XorSum-0 #14: the number 1.5 is given where the translation takes int32_t",
      "XorSum-0 #15: the number Infinity is given where the translation takes int32_t",
      "XorSum-0 #16: a recorded value of the kind 'number' cannot be given as bool",
      "XorSum-0 #17: a recorded value of the kind 'null' cannot be given as int32_t",
      "XorSum-0 #18: a recorded value of the kind 'undefined' cannot be given as int32_t",
      "XorSum-0 #19: a sequence of 3 elements is given where the translation takes std::array<uint8_t, 2>",
      "XorSum-0 #20: a recorded value of the kind 'symbol' cannot be given as int32_t",
      "XorSum-0 #21: a recorded value of the kind 'bool' cannot be given as std::variant<uint8_t, std::string, std::vector<uint8_t>>",
      "XorSum-0 #22: a recorded value of the kind 'wide-string' cannot be given as std::variant<uint8_t, std::string, std::vector<uint8_t>>",
      "XorSum-0 #23: a recorded value of the kind 'number' cannot be given as xorsum::PlyBox<int>",
      "XorSum-0 #24: the translation of XorSumInstance has no method 'setKey' of 2 arguments",
      "XorSum-0 #25: the translation of XorSumInstance has no property 'hidden' to set",
      "XorSum-0 #26: the translation of XorSumInstance has no method 'vanish' of 0 arguments",
      "XorSum-0 #27: the translation threw int",
      "XorSum-0 #28: the translation registers no algorithm named 'Nope'",
      "XorSum-0 #29: the instance of XorSum-0, a XorSumInstance, cannot be given as std::shared_ptr<XorSum>",
      "XorSum-99 #1: CreateInstance gave no instance"
    }), result.Reason);
    Assert.That((result.Stage, result.Passed), Is.EqualTo((KatStage.Ran, 10)));
  }

  private const string ByteResult = "return std::vector<std::uint8_t>{static_cast<std::uint8_t>(sum)};";

  /// <summary>What a result may be, and how one that is no answer fails.</summary>
  [TestCase("std::vector<std::uint8_t>", "return {};", "first differing byte at 0: expected 1 bytes, got 0")]
  [TestCase("std::vector<std::uint8_t>", "return {static_cast<std::uint8_t>(sum), 0};", "first differing byte at 1: expected 1 bytes, got 2")]
  [TestCase("std::optional<std::vector<std::uint8_t>>", "return std::nullopt;", "Result gave nothing, not a sequence of bytes")]
  [TestCase("std::shared_ptr<std::vector<double>>", "return std::make_shared<std::vector<double>>(1, sum);", null)]
  [TestCase("std::array<std::int64_t, 1>", "return {sum};", null)]
  [TestCase("std::variant<bool, std::vector<std::optional<std::int32_t>>>", "return std::vector<std::optional<std::int32_t>>{sum};", null)]
  [TestCase("std::vector<std::optional<std::int32_t>>", "return {std::nullopt};", "Result gave nothing at 0, which is no byte")]
  [TestCase("std::vector<std::variant<std::int32_t, bool>>", "return {sum};", null)]
  [TestCase("std::int32_t", "return sum;", "Result gave int32_t, not a sequence of bytes")]
  [TestCase("void", "", "Result gave nothing, not a sequence of bytes")]
  [TestCase("std::vector<std::string>", "return {\"a\"};", "Result gave std::string at 0, which is no byte")]
  [TestCase("std::vector<std::int32_t>", "return {sum + 256};", "Result gave 256 at 0, which is no byte")]
  [TestCase("std::vector<double>", "return {0.5};", "Result gave 0.5 at 0, which is no byte")]
  [TestCase("std::vector<double>", "return {NAN};", "Result gave nan at 0, which is no byte")]
  [RequiresToolchain("gcc")]
  public void Result_IsASequenceOfBytes_OrFails(string type, string body, string? failure) {
    var result = this.Check("goldens", output => {
      Replacing("xorsum.hpp", "std::vector<std::uint8_t> result()", $"{type} result()")(output);
      Replacing("xorsum.cpp", "std::vector<std::uint8_t> XorSumInstance::result()", $"{type} XorSumInstance::result()")(output);
      Replacing("xorsum.cpp", ByteResult, body)(output);
    });
    Assert.That(result.Stage, Is.EqualTo(KatStage.Ran), result.Reason);
    if (failure is null)
      Assert.That((result.Passed, result.Failures), Is.EqualTo((3, new List<string>())));
    else
      Assert.That(result.Failures[0], Is.EqualTo("XorSum-0 #1: " + failure));
  }

  /// <summary>An algorithm may give its name through a method or a getter, or as an optional, and its CreateInstance may take nothing.</summary>
  [TestCase("  std::string label{};\n  std::string name() const { return this->label; }\n", "label")]
  [TestCase("  std::string label{};\n  std::optional<std::string> get_name() const { return this->label; }\n", "label")]
  [TestCase("  std::optional<std::string> name{};\n", "name")]
  [RequiresToolchain("gcc")]
  public void Algorithm_WithAnotherFormOfItsName_AndACreateInstanceWithoutParameters_IsReached(string members, string field) {
    var result = this.Check("goldens", output => {
      Replacing("xorsum.hpp", "  std::string name{};\n", members)(output);
      Replacing("xorsum.hpp", "create_instance(bool is_inverse)", "create_instance()")(output);
      Replacing("xorsum.cpp", "create_instance([[maybe_unused]] bool is_inverse)", "create_instance()")(output);
      Replacing("xorsum.cpp", "is_inverse ? this->seed ^ 1 : this->seed", "this->seed")(output);
      Replacing("xorsum.cpp", "this->name = name;", $"this->{field} = name;")(output);
    });
    Assert.That((result.Stage, result.Passed, result.Failures), Is.EqualTo((KatStage.Ran, 3, new List<string>())), result.Reason);
  }

  /// <summary>A name in UTF-16 is the recorded one up to U+00FF, the last unit a recorded name holds; the algorithm of any other is not found (#4078).</summary>
  [TestCase("\u00E8", @"\350", 3)]
  [TestCase("\u00FF", @"\377", 3)]
  [TestCase("\u00E8", @"\u2013", 1)]
  [RequiresToolchain("gcc")]
  public void Algorithm_WithANameInUtf16_IsReached(string recorded, string given, int passed) {
    var goldens = Path.Combine(this._work, "goldens", "checksum");
    Directory.CreateDirectory(goldens);
    var golden = File.ReadAllText(Path.Combine(Mini, "goldens", "checksum", "xorsum.kat.json"));
    File.WriteAllText(Path.Combine(goldens, "xorsum.kat.json"), golden.Replace("\"XorSum-0\"", $"\"XorSum-{recorded}\"", StringComparison.Ordinal));
    var result = this.Check(Path.GetDirectoryName(goldens)!, output => {
      Replacing("xorsum.hpp", "  std::string name{};\n", "  std::u16string name{};\n")(output);
      Replacing("xorsum.cpp", "this->name = name;", $"this->name = name == \"XorSum-0\" ? u\"XorSum-{given}\" : u\"XorSum-7\";")(output);
    });
    Assert.That((result.Stage, result.Passed), Is.EqualTo((KatStage.Ran, passed)), result.Reason);
  }

  /// <summary>A field beside a setter without a getter takes what its type holds, the setter anything else, down to its own refusal (#4433).</summary>
  [TestCase("255", "00", null)]
  [TestCase("256", "ef", null)]
  [TestCase("true", "ff", "XorSum-0 #2: a recorded value of the kind 'bool' cannot be given as int32_t")]
  [RequiresToolchain("gcc")]
  public void Property_WithASetterAlone_IsSetThroughItWhereItsFieldHasAnotherType(string value, string expected, string? failure) {
    var goldens = Path.Combine(this._work, "goldens", "checksum");
    Directory.CreateDirectory(goldens);
    var golden = File.ReadAllText(Path.Combine(Mini, "goldens", "checksum", "xorsum.kat.json"));
    var step = $"{{\"set\":\"width\",\"value\":{{\"t\":\"{(value == "true" ? "bool" : "number")}\",\"v\":{value}}}}}";
    const string called = """{"call":"setKey","args":[{"t":"number","v":16}]}""";
    Assert.That(golden, Does.Contain(called).And.Contain("\"v\":\"ef\""));
    File.WriteAllText(Path.Combine(goldens, "xorsum.kat.json"), golden.Replace(called, step, StringComparison.Ordinal).Replace("\"v\":\"ef\"", $"\"v\":\"{expected}\"", StringComparison.Ordinal));
    var result = this.Check(Path.GetDirectoryName(goldens)!, Replacing("xorsum.hpp", "  void set_key(std::int32_t key);\n", "  void set_key(std::int32_t key);\n  void set_width(std::int32_t bits) { this->key = bits - 240; }\n"));
    Assert.That((result.Stage, result.Failures), Is.EqualTo((KatStage.Ran, failure is null ? new List<string>() : [failure])), result.Reason);
  }

  /// <summary>A Number goes to the method a setter of a BigInt has for it, any other kind where it went, down to the refusal (#4913).</summary>
  [TestCase("number", "17", "ef", null)]
  [TestCase("bigint", "\"17\"", "ee", null)]
  [TestCase("bool", "true", "ff", "XorSum-0 #2: a recorded value of the kind 'bool' cannot be given as int32_t")]
  [RequiresToolchain("gcc")]
  public void Property_WithAMethodForANumber_IsSetThroughItByANumberAlone(string kind, string value, string expected, string? failure) {
    var goldens = Path.Combine(this._work, "goldens", "checksum");
    Directory.CreateDirectory(goldens);
    var golden = File.ReadAllText(Path.Combine(Mini, "goldens", "checksum", "xorsum.kat.json"));
    var step = $"{{\"set\":\"width\",\"value\":{{\"t\":\"{kind}\",\"v\":{value}}}}}";
    const string called = """{"call":"setKey","args":[{"t":"number","v":16}]}""";
    Assert.That(golden, Does.Contain(called).And.Contain("\"v\":\"ef\""));
    File.WriteAllText(Path.Combine(goldens, "xorsum.kat.json"), golden.Replace(called, step, StringComparison.Ordinal).Replace("\"v\":\"ef\"", $"\"v\":\"{expected}\"", StringComparison.Ordinal));
    var result = this.Check(Path.GetDirectoryName(goldens)!, Replacing("xorsum.hpp", "  void set_key(std::int32_t key);\n", "  void set_key(std::int32_t key);\n  void set_width(std::int32_t bits) { this->width = bits; }\n  void set_width_number(double bits) { this->key = static_cast<std::int32_t>(bits) - 1; }\n"));
    Assert.That((result.Stage, result.Failures), Is.EqualTo((KatStage.Ran, failure is null ? new List<string>() : [failure])), result.Reason);
  }

  private const string RegistryType = "std::vector<std::shared_ptr<Algorithm>>";

  /// <summary>The registry of a translation that shares its lists stands behind a pointer (#3206).</summary>
  [Test]
  [RequiresToolchain("gcc")]
  public void Registry_BehindAPointer_IsReached() {
    var result = this.Check("goldens", output => {
      Replacing("xorsum.cpp", $"{RegistryType} ply_g_algorithms{{}};", $"std::shared_ptr<{RegistryType}> ply_g_none{{}};\nstd::shared_ptr<{RegistryType}> ply_g_algorithms = std::make_shared<{RegistryType}>();")(output);
      Replacing("xorsum.cpp", "ply_g_algorithms.push_back", "ply_g_algorithms->push_back")(output);
    });
    Assert.That((result.Stage, result.Passed, result.Failures), Is.EqualTo((KatStage.Ran, 3, new List<string>())), result.Reason);
  }

  [Test]
  [RequiresToolchain("gcc")]
  public void Registry_ThatIsNull_HoldsNoAlgorithm() {
    var result = this.Check("goldens", output => {
      Replacing("xorsum.cpp", $"{RegistryType} ply_g_algorithms{{}};", $"std::shared_ptr<{RegistryType}> ply_g_none{{}};")(output);
      Replacing("xorsum.cpp", "ply_g_algorithms.push_back", "static_cast<void>")(output);
    });
    Assert.That((result.Stage, result.Passed), Is.EqualTo((KatStage.Ran, 0)), result.Reason);
    Assert.That(result.Failures[0], Is.EqualTo("XorSum-0 #1: the translation registers no algorithm named 'XorSum-0'"));
  }

  [Test]
  [RequiresToolchain("gcc")]
  public void TranslationThatThrowsWhileItLoads_IsNotRun() {
    var result = this.Check("goldens", Replacing("xorsum.cpp", "static void initialize() {\n", "static void initialize() {\n  throw std::runtime_error(\"no tables\");\n"));
    Assert.That((result.Stage, result.Reason), Is.EqualTo((KatStage.BuildFailed, (string?)"std::runtime_error: no tables")));
  }

  /// <summary>A signal ends the program: the vector before it counts, the others name it.</summary>
  [Test]
  [RequiresToolchain("gcc")]
  public void RecursionWithoutAnEnd_KeepsTheVectorsBeforeIt() {
    var result = this.Check("goldens", Replacing("xorsum.cpp", "this->key = key & 0x7F;", "this->key = this->recurse(key);"));
    Assert.That((result.Stage, result.Passed), Is.EqualTo((KatStage.Ran, 1)), result.Reason);
    Assert.That(result.Failures, Is.EqualTo(new[] { "XorSum-0 #2: did not run: SIGSEGV", "XorSum-7 #1: did not run: SIGSEGV" }));
  }

  /// <summary>A translation that allocates without an end meets the limit of the driver, not that of the machine.</summary>
  [Test]
  [RequiresToolchain("gcc")]
  public void AllocationWithoutAnEnd_FailsItsVectorAlone() {
    var result = this.Check("goldens", Replacing("xorsum.cpp", "this->key = key & 0x7F;", "this->input.resize(std::size_t{5} << 30);"));
    Assert.That((result.Stage, result.Passed), Is.EqualTo((KatStage.Ran, 2)), result.Reason);
    Assert.That(result.Failures, Is.EqualTo(new[] { "XorSum-0 #2: the translation threw std::bad_alloc: std::bad_alloc" }));
  }

}
