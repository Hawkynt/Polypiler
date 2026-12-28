using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.Verification.Images;
using Polypiler.Core.Verification.Oracles;
using Polypiler.Core.Verification.Runners;
using Polypiler.Core.Verification.Running;

namespace Polypiler.Tests.Verification.Runners;

/// <summary>
/// The C++ runner (#412) without a compiler: its options, the declarations it reads from a
/// <c>clang</c> AST dump, the driver it generates, the trap table, the doctest report, and what it makes
/// of the results of its plans - a probe, a rejection, a build, driver runs that trap, die or disagree -
/// which a scripted cross-language runner replays.
/// </summary>
[TestFixture]
public sealed class CppRunnerUnitTests {

  private sealed class Scripted(params RunResult[] results) : ICrossLanguageRunner {

    private int _next;

    public List<RunPlan> Plans { get; } = [];

    public Task<RunResult> RunAsync(RunPlan plan, CancellationToken cancellationToken = default) {
      this.Plans.Add(plan);
      return Task.FromResult(results[Math.Min(this._next++, results.Length - 1)]);
    }

  }

  private static RunResult Result(RunOutcome outcome, int exitCode, string stdout = "", string stderr = "", params Diagnostic[] diagnostics)
    => new(outcome, exitCode, Encoding.UTF8.GetBytes(stdout), Encoding.UTF8.GetBytes(stderr), TimeSpan.Zero, TimeSpan.Zero, 0, IsolationLevel.Limited, diagnostics);

  private static RunResult BuildFailed(string compiler, string output)
    => Result(RunOutcome.BuildFailed, -1, "", "", Diagnostic.Create(RunnerDiagnostics.BuildFailed, null, compiler, 1) with { Cause = output });

  private static RunResult Built(string program)
    => Result(RunOutcome.Completed, 0) with { Collected = new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal) { [Exe(program)] = new byte[] { 0x7f, (byte)'E' } } };

  /// <summary>The file name of a program on this host: with <c>.exe</c> on Windows, as <see cref="CppRunnerOptions.Program"/> names it.</summary>
  private static string Exe(string program) => program + (OperatingSystem.IsWindows() ? ".exe" : "");

  /// <summary>How the runner names a status that ends the driver: a POSIX status above 128 is the signal's, a Windows one is the exit code.</summary>
  private static string Ended(int exitCode, int signal) => OperatingSystem.IsWindows() ? $"exit code {exitCode}" : $"signal {signal}";

  /// <summary>The status <c>abort()</c> ends a process with: 128 and <c>SIGABRT</c> on POSIX, 3 on Windows.</summary>
  private static int AbortStatus => OperatingSystem.IsWindows() ? 3 : 134;

  private static RunResult Probe(string type) => Result(RunOutcome.Completed, 0, "{\"id\":\"0x1\",\"kind\":\"VarDecl\",\"name\":\"" + CppSignatureReader.ProbeVariable + "\",\"type\":{\"qualType\":\"" + type + "\"}}");

  private static readonly CppRunnerOptions _one = CppRunnerOptions.Default with { Compilers = [CppRunner.Gcc], Configurations = [CppConfiguration.Sanitize] };

  private static readonly CppRunnerOptions _two = CppRunnerOptions.Default with { Configurations = [CppConfiguration.Sanitize] };

  private static readonly CallSignature _ints = new([new("a", ImageType.I32, ParameterMode.In), new("b", ImageType.I32, ParameterMode.In)], ImageType.I32);

  private const string Add = "#include <cstdint>\nint add(int a, int b) { return a + b; }\n";

  private const string Ready = CppDriverGenerator.ReadyLine + "\n";

  private static RunnerInput Input(string source = Add, CallSignature? signature = null, string export = "add", string profile = "cpp/cpp20")
    => new(new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal) { ["add.cpp"] = Encoding.UTF8.GetBytes(source), ["notes.txt"] = new byte[] { 1 } }, export, signature ?? _ints, profile, TrustLevel.Trusted);

  private string _workspace = "";

  [SetUp]
  public void Create() => this._workspace = Directory.CreateTempSubdirectory("polypiler-cpp-unit-").FullName;

  [TearDown]
  public void Delete() => Directory.Delete(this._workspace, true);

  private CppRunner Runner(ICrossLanguageRunner runner, CppRunnerOptions? options = null, string? doctest = null) => new(runner, this._workspace, options ?? _one, null, doctest);

  /// <summary>A build folder as <see cref="CppRunner.Compile"/> leaves it, with the given programs.</summary>
  private string Build(string export, params string[] programs) {
    var directory = Path.Combine(this._workspace, "built");
    Directory.CreateDirectory(directory);
    foreach (var program in programs)
      File.WriteAllBytes(Path.Combine(directory, program), [1]);
    File.WriteAllLines(Path.Combine(directory, "build.txt"), [export, .. programs]);
    return directory;
  }

  private static byte[][] Pairs(int count) => [.. Enumerable.Range(0, count).Select(index => new byte[] { (byte)index, 0, 0, 0, 1, 0, 0, 0 })];

  // ---- options ----

  [TestCase("cpp/cpp17", "cpp17", true)]
  [TestCase("cpp23/unsigned-char", "cpp23", false)]
  [TestCase("cpp/host/signed-char", "cpp20", true)]
  [TestCase("", "cpp20", true)]
  public void Options_TakeTheStandardAndTheCharFromTheProfile(string profile, string standard, bool signed) {
    var options = CppRunnerOptions.Default.ForProfile(profile);
    Assert.That((options.Standard, options.CharSigned), Is.EqualTo((standard, signed)));
  }

  [Test]
  public void Options_RefuseAStandardTheyDoNotKnow() {
    var options = CppRunnerOptions.Default with { Standard = "cpp98" };
    Assert.That(() => options.StandardSwitch, Throws.ArgumentException.With.Message.Contains("'cpp98' is not a C++ standard"));
  }

  [Test]
  public void Options_GiveEveryBuildItsSwitches() {
    var options = CppRunnerOptions.Default with { WarningsAsErrors = true, CharSigned = false, SystemIncludeDirectories = ["third"] };

    Assert.That(options.Switches(CppRunner.Clang, CppConfiguration.Sanitize), Is.EqualTo(new[] {
      "--driver-mode=g++", "-std=c++20", "-pedantic-errors", "-ffp-contract=off", "-funsigned-char", "-Wall", "-Wextra", "-Werror",
      "-O1", "-g", "-fno-omit-frame-pointer", "-fsanitize=address,undefined,float-cast-overflow", "-fno-sanitize-recover=all",
      "-I", ".", "-I", "include", "-isystem", "third" }));
    Assert.That(CppRunnerOptions.Default.Switches(CppRunner.Gcc, CppConfiguration.Release), Is.EqualTo(new[] {
      "-std=c++20", "-pedantic-errors", "-ffp-contract=off", "-fsigned-char", "-O2", "-I", ".", "-I", "include" }));
    Assert.That(CppRunnerOptions.Libraries(CppRunner.Gcc), Is.EqualTo(new[] { "-lstdc++", "-lm" }));
    Assert.That(CppRunnerOptions.Libraries(CppRunner.Clang), Is.Empty);
    Assert.That(CppRunnerOptions.Program(CppRunner.Clang, CppConfiguration.Release), Does.StartWith("driver-clang-release"));
    Assert.That(() => CppRunnerOptions.Default.Switches(null!, CppConfiguration.Release), Throws.ArgumentNullException);
    Assert.That(() => CppRunnerOptions.Default.ForProfile(null!), Throws.ArgumentNullException);
  }

  [Test]
  public void Options_LeaveOutTheSanitizingBuildsAPlatformLacks() {
    var options = CppRunnerOptions.Default with { WithoutSanitizers = new HashSet<string> { CppRunner.Clang } };

    Assert.That(options.Builds, Is.EqualTo(new[] { (CppRunner.Gcc, CppConfiguration.Sanitize), (CppRunner.Gcc, CppConfiguration.Release), (CppRunner.Clang, CppConfiguration.Release) }));
    Assert.That(options.Skipped, Is.EqualTo(new[] { (CppRunner.Clang, CppConfiguration.Sanitize) }));
    Assert.That((options with { Configurations = [CppConfiguration.Release] }).Skipped, Is.Empty);
  }

  // ---- declarations ----

  [TestCase("bool", "bool", "in")]
  [TestCase("char", "i8", "in")]
  [TestCase("signed char", "i8", "in")]
  [TestCase("unsigned char", "u8", "in")]
  [TestCase("short", "i16", "in")]
  [TestCase("unsigned short int", "u16", "in")]
  [TestCase("int", "i32", "in")]
  [TestCase("unsigned", "u32", "in")]
  [TestCase("long long", "i64", "in")]
  [TestCase("unsigned long long", "u64", "in")]
  [TestCase("std::int8_t", "i8", "in")]
  [TestCase("uint16_t", "u16", "in")]
  [TestCase("std::int32_t", "i32", "in")]
  [TestCase("std::uint64_t", "u64", "in")]
  [TestCase("char8_t", "u8", "in")]
  [TestCase("char16_t", "char16", "in")]
  [TestCase("char32_t", "u32", "in")]
  [TestCase("float", "f32", "in")]
  [TestCase("double", "f64", "in")]
  [TestCase("const int", "i32", "in")]
  [TestCase("const int &", "i32", "in")]
  [TestCase("int const &", "i32", "in")]
  [TestCase("int &", "i32", "inout,out,in")]
  [TestCase("std::vector<std::uint8_t>", "seq<u8>", "in")]
  [TestCase("const std::vector<int> &", "seq<i32>", "in")]
  [TestCase("std::vector<int> &", "seq<i32>", "inout,out,in")]
  [TestCase("std::array<int, 4>", "seq<i32>", "in")]
  [TestCase("std::array<double, 2UL>", "seq<f64>", "in")]
  [TestCase("std::span<const std::uint8_t>", "seq<u8>", "in")]
  [TestCase("std::span<std::uint8_t>", "seq<u8>", "inout,in")]
  [TestCase("std::string", "bytes", "in")]
  [TestCase("const std::string &", "bytes", "in")]
  [TestCase("std::basic_string<char>", "bytes", "in")]
  [TestCase("std::string_view", "bytes", "in")]
  [TestCase("std::basic_string_view<char>", "bytes", "in")]
  public void Types_MapToImagesAndModes(string spelling, string image, string modes) {
    var type = CppSignatureReader.TypeOf(spelling, true, false)!;
    Assert.That((type.Image.ToString(), string.Join(",", type.Modes.Select(Mode))), Is.EqualTo((image, modes)));
  }

  [Test]
  public void Types_OfThePlatformsDataModel() {
    Assert.That(CppSignatureReader.TypeOf("long", true, false)!.Image, Is.EqualTo(OperatingSystem.IsWindows() ? ImageType.I32 : ImageType.I64));
    Assert.That(CppSignatureReader.TypeOf("unsigned long int", true, false)!.Image, Is.EqualTo(OperatingSystem.IsWindows() ? ImageType.U32 : ImageType.U64));
    Assert.That(CppSignatureReader.TypeOf("std::size_t", true, false)!.Image, Is.EqualTo(IntPtr.Size == 8 ? ImageType.U64 : ImageType.U32));
    Assert.That(CppSignatureReader.TypeOf("ptrdiff_t", true, false)!.Image, Is.EqualTo(IntPtr.Size == 8 ? ImageType.I64 : ImageType.I32));
    Assert.That(CppSignatureReader.TypeOf("char", false, false)!.Image, Is.EqualTo(ImageType.U8));
  }

  [TestCase("int *", false)]
  [TestCase("const int *", false)]
  [TestCase("int &&", false)]
  [TestCase("int &", true)]
  [TestCase("wchar_t", false)]
  [TestCase("std::optional<int>", false)]
  [TestCase("std::vector<std::vector<int>>", false)]
  [TestCase("std::array<int, N>", false)]
  [TestCase("std::span<std::string>", false)]
  [TestCase("std::map<int, int>", false)]
  [TestCase("u32", false)]
  [TestCase("std::unsigned", false)]
  public void Types_WithoutAnImage_AreNone(string spelling, bool result) => Assert.That(CppSignatureReader.TypeOf(spelling, true, result), Is.Null);

  [Test]
  public void Declaration_IsReadFromTheProbesAstDump() {
    var dump = """
      {"kind":"VarDecl","name":"other","type":{"qualType":"int"}}
      {"kind":"VarDecl","name":"polypiler_probe_export","type":{"qualType":"std::uint32_t (*const)(std::uint32_t, std::uint8_t) noexcept"}}
      """;
    var declaration = CppSignatureReader.Read(dump, "kernels::rotl32", ["namespace kernels {\nstd::uint32_t rotl32(std::uint32_t x, std::uint8_t n = 1) { return x; }\n}"], true);

    Assert.That(declaration.Signature.ToString(), Is.EqualTo("(x: u32 in, n: u8 in) -> u32"));
    Assert.That(declaration.Parameters[0].Type.Shape, Is.EqualTo(CppShape.Scalar));
  }

  [Test]
  public void Declaration_OfAVoidFunctionWithoutParameters() {
    var declaration = CppSignatureReader.Read("""{"name":"polypiler_probe_export","type":{"qualType":"void (*const)()"}}""", "tick", ["void tick() {}"], true);
    Assert.That(declaration.Signature.ToString(), Is.EqualTo("() -> void"));
    Assert.That(CppSignatureReader.Read("""{"name":"polypiler_probe_export","type":{"qualType":"int (*const)(void)"}}""", "one", [], true).Parameters, Is.Empty);
  }

  [TestCase("", "has no function type")]
  [TestCase("not json", "has no function type")]
  [TestCase("""[1, 2]""", "has no function type")]
  [TestCase("""{"name":"polypiler_probe_export"}""", "has no function type")]
  [TestCase("""{"name":"polypiler_probe_export","type":{"qualType":"int"}}""", "which is no function the runner can call")]
  [TestCase("""{"name":"polypiler_probe_export","type":{"qualType":"int (*const)(int, ...)"}}""", "which is no function the runner can call")]
  [TestCase("""{"name":"polypiler_probe_export","type":{"qualType":"int (*const)(int *)"}}""", "the parameter 'p0' of 'f' has the type 'int *', which has no image")]
  [TestCase("""{"name":"polypiler_probe_export","type":{"qualType":"int * (*const)(int)"}}""", "the result of 'f' has the type 'int *', which has no image")]
  public void Declaration_ThatCannotBeRead_IsRefused(string dump, string reason)
    => Assert.That(() => CppSignatureReader.Read(dump, "f", [], true), Throws.TypeOf<CppSignatureException>().With.Message.Contains(reason));

  [TestCase("int f(int a, int b) { return a; }", "a,b")]
  [TestCase("int f(int, unsigned int) { return 0; }", "p0,p1")]
  [TestCase("static inline int f(const std::vector<int>& values, int n = 3);", "values,n")]
  [TestCase("int g() { return f(x, y); }\nint f(int left, int right);", "left,right")]
  [TestCase("int g() { return 1 + f (x, y); }", "p0,p1")]
  [TestCase("auto* p = &f; int q = sizeof f(1, 2);", "p0,p1")]
  [TestCase("int ns::f(int first, int second) {}", "first,second")]
  [TestCase("int f(int only);", "p0,p1")]
  [TestCase("int f(int a, int b", "p0,p1")]
  [TestCase("int f(std::array<int, 4> arr, int (*cb)(int, int)) {}", "arr,p1")]
  [TestCase("f(int a, int b)", "p0,p1")]
  [TestCase("std::vector<int> f(int a, int ::b) {}", "a,p1")]
  [TestCase("int f(int a, int 2) {}", "a,p1")]
  [TestCase("int f(a, int b) {}", "p0,b")]
  [TestCase("else f(a, b); case f(a, b); throw f(a, b); new f(a, b); delete f(a, b); co_return f(a, b); co_yield f(a, b); decltype f(a, b); typeid f(a, b);", "p0,p1")]
  public void Names_ComeFromTheDeclarationInTheSource(string source, string names) {
    var declaration = CppSignatureReader.Read("""{"name":"polypiler_probe_export","type":{"qualType":"int (*const)(int, int)"}}""", "f", [source], true);
    Assert.That(string.Join(",", declaration.Parameters.Select(parameter => parameter.Name)), Is.EqualTo(names));
  }

  [Test]
  public void Probe_IncludesTheSourcesAndTakesTheExportsAddress() {
    var probe = CppSignatureReader.ProbeSource(["a.cpp", "b.cpp"], "kernels::rotl32");
    Assert.That(probe, Is.EqualTo("#define main polypiler_source_main\n#include \"a.cpp\"\n#include \"b.cpp\"\n#undef main\nstatic auto* const polypiler_probe_export = &::kernels::rotl32;\n"));
    Assert.That(() => CppSignatureReader.ProbeSource(["a.cpp"], "a b"), Throws.TypeOf<CppSignatureException>().With.Message.EqualTo("'a b' is not the qualified name of a function"));
    Assert.That(() => CppSignatureReader.ProbeSource(null!, "f"), Throws.ArgumentNullException);
    Assert.That(() => CppSignatureReader.CheckExport(null!), Throws.ArgumentNullException);
  }

  [TestCase("a.cpp:3:1: error: expected ';'", null)]
  [TestCase("polypiler_probe.cpp:6:47: error: reference to overloaded function could not be resolved", "'f' is overloaded in the sources")]
  [TestCase("polypiler_probe.cpp:6:47: error: use of undeclared identifier 'f'", "'f' is not declared in the sources")]
  [TestCase("polypiler_probe.cpp:6:47: error: no member named 'f' in namespace 'k'", "'f' is not declared in the sources")]
  [TestCase("polypiler_probe.cpp:6:47: error: no type named 'f' in namespace 'k'", "'f' is not declared in the sources")]
  [TestCase("polypiler_probe.cpp:6:47: error: 'f' has not been declared", "'f' is not declared in the sources")]
  [TestCase("polypiler_probe.cpp:6:47: error: cannot take the address of an rvalue", "'f' is no function the runner can call: cannot take the address of an rvalue")]
  [TestCase("polypiler_probe.cpp:6:47: warning: unused", null)]
  public void ProbeFailures_SayWhatIsWrongWithTheExport(string errors, string? reason) => Assert.That(CppSignatureReader.ProbeFailure("f", errors), Is.EqualTo(reason));

  [Test]
  public void Check_NamesTheFirstDifference() {
    var declaration = CppSignatureReader.Read("""{"name":"polypiler_probe_export","type":{"qualType":"int (*const)(int &, std::span<int>)"}}""", "f", ["int f(int& x, std::span<int> s);"], true);

    Assert.That(() => CppSignatureReader.Check(new([new("x", ImageType.I32, ParameterMode.InOut)], ImageType.I32), declaration),
      Throws.TypeOf<CppSignatureException>().With.Message.Contains("has 1 parameter(s), 'f' declares 2"));
    Assert.That(() => CppSignatureReader.Check(new([new("x", ImageType.I64, ParameterMode.InOut), new("s", ImageType.Seq(ImageType.I32), ParameterMode.InOut)], ImageType.I32), declaration),
      Throws.TypeOf<CppSignatureException>().With.Message.EqualTo("parameter 1 ('x') of 'f' is 'int &', whose image is i32, not i64"));
    Assert.That(() => CppSignatureReader.Check(new([new("x", ImageType.I32, ParameterMode.Out), new("s", ImageType.Seq(ImageType.I32), ParameterMode.Out)], ImageType.I32), declaration),
      Throws.TypeOf<CppSignatureException>().With.Message.EqualTo("parameter 2 ('s') of 'f' is 'std::span<int>', which allows the modes inout, in, not out"));
    Assert.That(() => CppSignatureReader.Check(new([new("x", ImageType.I32, ParameterMode.Out), new("s", ImageType.Seq(ImageType.I32), ParameterMode.InOut)], null), declaration),
      Throws.TypeOf<CppSignatureException>().With.Message.EqualTo("the result of 'f' is 'int', whose image is i32, not void"));
    var tick = CppSignatureReader.Read("""{"name":"polypiler_probe_export","type":{"qualType":"void (*const)()"}}""", "tick", [], true);
    Assert.That(() => CppSignatureReader.Check(new([], ImageType.I32), tick),
      Throws.TypeOf<CppSignatureException>().With.Message.EqualTo("the result of 'tick' is 'void', whose image is void, not i32"));
    Assert.That(() => CppSignatureReader.Check(null!, declaration), Throws.ArgumentNullException);
    Assert.That(() => CppSignatureReader.Check(_ints, null!), Throws.ArgumentNullException);
    Assert.That(() => CppSignatureReader.Read(null!, "f", [], true), Throws.ArgumentNullException);
    Assert.That(() => CppSignatureReader.Read("", "f", null!, true), Throws.ArgumentNullException);
    Assert.That(() => CppSignatureReader.TypeOf(null!, true, false), Throws.ArgumentNullException);
    Assert.That(() => CppSignatureReader.ProbeFailure("f", null!), Throws.ArgumentNullException);
  }

  // ---- driver ----

  [Test]
  public void Driver_DecodesCallsAndWritesTheOutputImage() {
    var dump = """{"name":"polypiler_probe_export","type":{"qualType":"int (*const)(std::span<std::uint8_t>, std::string_view, int &, int &, std::array<int, 4>, const std::vector<int> &, const std::string &)"}}""";
    var declaration = CppSignatureReader.Read(dump, "k::f", ["int f(std::span<std::uint8_t> s, std::string_view v, int& o, int& io, std::array<int, 4> a, const std::vector<int>& w, const std::string& t);"], true);
    var signature = new CallSignature([
      new("s", ImageType.Seq(ImageType.U8), ParameterMode.InOut), new("v", ImageType.Bytes, ParameterMode.In), new("o", ImageType.I32, ParameterMode.Out),
      new("io", ImageType.I32, ParameterMode.InOut), new("a", ImageType.Seq(ImageType.I32), ParameterMode.In), new("w", ImageType.Seq(ImageType.I32), ParameterMode.In),
      new("t", ImageType.Bytes, ParameterMode.In)], ImageType.I32);
    var driver = CppDriverGenerator.Generate(["f.cpp"], declaration, signature, false);

    Assert.That(driver, Does.StartWith("#define main polypiler_source_main\n#include \"f.cpp\"\n#undef main\n"));
    Assert.That(driver, Does.Contain("std::vector<std::uint8_t> a0_store = polypiler_read_vector<std::uint8_t>(r); std::span<std::uint8_t> a0(a0_store);"));
    Assert.That(driver, Does.Contain("std::string a1_store = polypiler_read_string(r); std::string_view a1(a1_store);"));
    Assert.That(driver, Does.Contain("int a2{};"));
    Assert.That(driver, Does.Contain("int a3 = polypiler_read_scalar<int>(r);"));
    Assert.That(driver, Does.Contain("std::array<int, 4> a4 = polypiler_read_array<int, 4>(r);"));
    Assert.That(driver, Does.Contain("std::vector<int> a5 = polypiler_read_vector<int>(r);"));
    Assert.That(driver, Does.Contain("std::string a6 = polypiler_read_string(r);"));
    Assert.That(driver, Does.Contain("const auto result = ::k::f(a0, a1, a2, a3, a4, a5, a6);"));
    Assert.That(driver, Does.Contain("polypiler_write_sequence(out, a0_store);\n    polypiler_write_scalar(out, a2);\n    polypiler_write_scalar(out, a3);"));
    Assert.That(driver, Does.Contain("} catch (const std::out_of_range& e) {\n    out = polypiler_trap(\"bounds\", e);"));
    Assert.That(driver, Does.Contain("} catch (const std::underflow_error& e) {\n    out = polypiler_trap(\"overflow\", e);"));
    Assert.That(driver, Does.Contain("out = \"!other:UnknownException UnknownException\";"));
    Assert.That(driver, Does.Contain("std::fputs(\"the unit has no main\\n\", stderr);\n  return 97;"));
  }

  [Test]
  public void Driver_OfAVoidFunction_RunsTheUnitsMain() {
    var declaration = CppSignatureReader.Read("""{"name":"polypiler_probe_export","type":{"qualType":"void (*const)(std::string &, std::vector<int> &)"}}""", "g", [], true);
    var signature = new CallSignature([new("p0", ImageType.Bytes, ParameterMode.Out), new("p1", ImageType.Seq(ImageType.I32), ParameterMode.Out)], null);
    var driver = CppDriverGenerator.Generate(["g.cpp"], declaration, signature, true);

    Assert.That(driver, Does.Contain("    ::g(a0, a1);\n"));
    Assert.That(driver, Does.Contain("std::string a0{};"));
    Assert.That(driver, Does.Contain("std::vector<int> a1{};"));
    Assert.That(driver, Does.Contain("polypiler_write_string(out, a0);\n    polypiler_write_sequence(out, a1);"));
    Assert.That(driver, Does.Contain("return polypiler_run_main(&polypiler_source_main, argc, argv);"));
    Assert.That(() => CppDriverGenerator.Generate(["g.cpp"], declaration, _ints, true), Throws.TypeOf<CppSignatureException>());
    Assert.That(() => CppDriverGenerator.Generate(null!, declaration, signature, true), Throws.ArgumentNullException);
    Assert.That(() => CppDriverGenerator.Generate([], null!, signature, true), Throws.ArgumentNullException);
    Assert.That(() => CppDriverGenerator.Generate([], declaration, null!, true), Throws.ArgumentNullException);
  }

  [Test]
  public void Driver_GivesEveryKindOfOutArgumentItsStore() {
    var dump = """{"name":"polypiler_probe_export","type":{"qualType":"void (*const)(std::span<int> &, std::string_view &, std::array<int, 2> &)"}}""";
    var declaration = CppSignatureReader.Read(dump, "h", [], true);
    var signature = new CallSignature([new("p0", ImageType.Seq(ImageType.I32), ParameterMode.Out), new("p1", ImageType.Bytes, ParameterMode.Out), new("p2", ImageType.Seq(ImageType.I32), ParameterMode.Out)], null);
    var driver = CppDriverGenerator.Generate([], declaration, signature, false);

    Assert.That(driver, Does.Contain("std::vector<int> a0_store{}; std::span<int> a0(a0_store);"));
    Assert.That(driver, Does.Contain("std::string a1_store{}; std::string_view a1(a1_store);"));
    Assert.That(driver, Does.Contain("std::array<int, 2> a2{};"));
    Assert.That(driver, Does.Contain("polypiler_write_sequence(out, a0_store);\n    polypiler_write_string(out, a1_store);\n    polypiler_write_sequence(out, a2);"));
  }

  [TestCase("int main() { return 0; }", true)]
  [TestCase("int main(int argc, char** argv)", true)]
  [TestCase("int domain(int x)", false)]
  [TestCase("// main", false)]
  public void Driver_KnowsWhetherAUnitHasAMain(string source, bool defines) {
    Assert.That(CppDriverGenerator.DefinesMain(source), Is.EqualTo(defines));
    Assert.That(() => CppDriverGenerator.DefinesMain(null!), Throws.ArgumentNullException);
  }

  // ---- trap table ----

  [TestCase("ply_trap 1", 0, "divide-by-zero", "DivideByZero")]
  [TestCase("  ply_trap 2  ", 0, "overflow", "Overflow")]
  [TestCase("ply_trap 3", 0, "bounds", "IndexOutOfRange")]
  [TestCase("ply_trap 4", 0, "null", "NullReference")]
  [TestCase("ply_trap 5", 0, "unreachable", "Unreachable")]
  [TestCase("ply_trap 6", 0, "invalid-argument", "ContractViolation")]
  [TestCase("ply_trap 7", 0, "other:InvalidCast", "InvalidCast")]
  [TestCase("ply_trap 99", 0, "other:ply_trap_99", "ply_trap_99")]
  [TestCase("a.cpp:3:12: runtime error: signed integer overflow: 2147483647 + 1 cannot be represented in type 'int'", 0, "overflow", "UndefinedBehaviour")]
  [TestCase("a.cpp:3:12: runtime error: negation of -2147483648 cannot be represented in type 'int'", 0, "overflow", "UndefinedBehaviour")]
  [TestCase("a.cpp:3:12: runtime error: division of -2147483648 by -1 cannot be represented in type 'int'", 0, "overflow", "UndefinedBehaviour")]
  [TestCase("a.cpp:3:12: runtime error: 3e+09 is outside the range of representable values of type 'int'", 0, "overflow", "UndefinedBehaviour")]
  [TestCase("a.cpp:3:12: runtime error: division by zero", 0, "divide-by-zero", "UndefinedBehaviour")]
  [TestCase("a.cpp:3:12: runtime error: shift exponent 32 is too large for 32-bit type 'unsigned int'", 0, "invalid-shift", "UndefinedBehaviour")]
  [TestCase("a.cpp:3:12: runtime error: left shift of negative value -1", 0, "invalid-shift", "UndefinedBehaviour")]
  [TestCase("a.cpp:3:12: runtime error: index 4 out of bounds for type 'int[4]'", 0, "bounds", "UndefinedBehaviour")]
  [TestCase("a.cpp:3:12: runtime error: index 4 of a pointer", 0, "other:UndefinedBehaviour", "UndefinedBehaviour")]
  [TestCase("a.cpp:3:12: runtime error: load of null pointer of type 'int'", 0, "null", "UndefinedBehaviour")]
  [TestCase("a.cpp:3:12: runtime error: execution reached the end of a value-returning function without returning a value", 0, "unreachable", "UndefinedBehaviour")]
  [TestCase("a.cpp:3:12: runtime error: load of misaligned address", 0, "other:UndefinedBehaviour", "UndefinedBehaviour")]
  [TestCase("==1==ERROR: AddressSanitizer: SEGV on unknown address 0x000000000000 (pc 0x1 bp 0x2 sp 0x3 T0)", 11, "null", "MemoryError")]
  [TestCase("==1==ERROR: AddressSanitizer: SEGV on unknown address (nil)", 11, "null", "MemoryError")]
  [TestCase("==1==ERROR: AddressSanitizer: SEGV on unknown address 0x7f0012345678", 11, "bounds", "MemoryError")]
  [TestCase("==1==ERROR: AddressSanitizer: heap-buffer-overflow on address 0x502000000020", 0, "bounds", "MemoryError")]
  [TestCase("terminate called after throwing an instance of 'std::runtime_error'", 6, "other:Abort", "Abort")]
  [TestCase("", 15, "other:Signal", "Signal")]
  public void TrapTable_ReadsTheEvidence(string stderr, int signal, string trap, string native) {
    var death = CppTrapTable.Classify("polypiler-driver: ready\r\n" + stderr + "\n", signal, new Dictionary<int, string> { [1] = "DivideByZero", [2] = "Overflow", [3] = "IndexOutOfRange", [4] = "NullReference", [5] = "Unreachable", [6] = "ContractViolation", [7] = "InvalidCast" })!;
    Assert.That((death.Trap.ToString(), death.NativeName, death.IsUndefined), Is.EqualTo((trap, native, native is "UndefinedBehaviour" or "MemoryError")));
  }

  [Test]
  public void TrapTable_KnowsNothingOfANormalExit() {
    Assert.That(CppTrapTable.Classify("polypiler-driver: ready\n", 0, new Dictionary<int, string>()), Is.Null);
    Assert.That(() => CppTrapTable.Classify(null!, 0, new Dictionary<int, string>()), Throws.ArgumentNullException);
    Assert.That(() => CppTrapTable.Classify("", 0, null!), Throws.ArgumentNullException);
    Assert.That(CppTrapTable.Exceptions.Select(row => row.Trap), Is.EqualTo(new[] { TrapKind.Bounds, TrapKind.InvalidArgument, TrapKind.DivideByZero, TrapKind.Overflow }));
  }

  // ---- doctest report ----

  [Test]
  public void DoctestReport_CountsCasesAndNamesTheFailures() {
    var report = CppRunner.DoctestReport("""
      <?xml version="1.0" encoding="UTF-8"?>
      <doctest binary="tests">
        <TestSuite>
          <TestCase name="passes" filename="t.cpp" line="5">
            <OverallResultsAsserts successes="1" failures="0" test_case_success="true"/>
          </TestCase>
          <TestCase name="fails" filename="t.cpp" line="7">
            <Expression success="true" type="CHECK" filename="t.cpp" line="8"><Original>1 == 1</Original></Expression>
            <Expression success="false" type="CHECK" filename="t.cpp" line="9"><Original>1 == 2</Original><Expanded>1 == 2</Expanded></Expression>
            <OverallResultsAsserts successes="1" failures="1" test_case_success="false"/>
          </TestCase>
          <TestCase name="throws" filename="t.cpp" line="11">
            <Exception crash="false">boom</Exception>
            <OverallResultsAsserts successes="0" failures="0" test_case_success="false"/>
          </TestCase>
          <TestCase name="marked" filename="t.cpp" line="13">
            <OverallResultsAsserts successes="0" failures="0" test_case_success="false"/>
          </TestCase>
          <TestCase name="skipped" filename="t.cpp" line="15" skipped="true"/>
          <TestCase name="bare" filename="t.cpp" line="17"/>
          <TestCase filename="t.cpp" line="19">
            <Expression success="false" type="REQUIRE" filename="t.cpp" line="20"/>
            <OverallResultsAsserts successes="0" failures="1"/>
          </TestCase>
        </TestSuite>
      </doctest>
      """);

    Assert.That((report.Total, report.Passed, report.Failed, report.Skipped), Is.EqualTo((7, 2, 4, 1)));
    Assert.That(report.Failures.Select(failure => (failure.Name, failure.Message)), Is.EqualTo(new[] {
      ("fails", "CHECK( 1 == 2 ) is 1 == 2 at t.cpp:9"), ("throws", "threw boom"), ("marked", "failed"), ("", "REQUIRE(  ) is  at t.cpp:20") }));
  }

  [Test]
  public void DoctestReport_RefusesWhatIsNone() {
    Assert.That(() => CppRunner.DoctestReport("<doctest"), Throws.TypeOf<FormatException>().With.Message.StartsWith("the doctest report is no XML"));
    Assert.That(() => CppRunner.DoctestReport("<junit/>"), Throws.TypeOf<FormatException>().With.Message.EqualTo("the doctest report has no root element 'doctest'"));
    Assert.That(() => CppRunner.DoctestReport(null!), Throws.ArgumentNullException);
  }

  // ---- compiling ----

  [Test]
  public void Compile_ReadsTheDeclaration_BuildsTheDriverAndKeepsThePrograms() {
    var runner = new Scripted(Probe("int (*const)(int, int)"), Built("driver-gcc-sanitize"), Built("driver-clang-sanitize"));
    var compiled = this.Runner(runner, _two with { WithoutSanitizers = new HashSet<string> { "msvc" } }).Compile(Input());

    Assert.That(compiled.Outcome, Is.EqualTo(RunOutcome.Completed), string.Join("\n", compiled.Diagnostics));
    Assert.That(File.ReadAllLines(Path.Combine(compiled.Directory, "build.txt")), Is.EqualTo(new[] { "add", Exe("driver-gcc-sanitize"), Exe("driver-clang-sanitize") }));
    Assert.That(File.Exists(Path.Combine(compiled.Directory, Exe("driver-clang-sanitize"))), Is.True);
    var probe = runner.Plans[0];
    Assert.That(probe.Execute.Toolchain, Is.EqualTo(CppRunner.Clang));
    Assert.That(probe.Execute.Arguments, Does.Contain("-ast-dump-filter=polypiler_probe_export").And.Not.Contain("-O2").And.Not.Contain("-pedantic-errors"));
    Assert.That(probe.Files.Keys, Is.EquivalentTo(new[] { "add.cpp", "notes.txt", CppSignatureReader.ProbeFile }));
    var build = runner.Plans[1];
    Assert.That((build.Build[0].Toolchain, string.Join(" ", build.Build[0].Arguments.TakeLast(5))), Is.EqualTo((CppRunner.Gcc, CppDriverGenerator.FileName + " -o " + Exe("driver-gcc-sanitize") + " -lstdc++ -lm")));
    Assert.That(build.Files.Keys, Does.Contain(CppDriverGenerator.FileName));
    Assert.That(build.Collect, Is.EqualTo(new[] { Exe("driver-gcc-sanitize") }));
    Assert.That(runner.Plans[2].Build[0].Arguments[0], Is.EqualTo("--driver-mode=g++"));
  }

  [Test]
  public void Compile_NotesASkippedSanitizingBuild() {
    var runner = new Scripted(Probe("int (*const)(int, int)"), Built("driver-gcc-release"));
    var options = _one with { Configurations = [CppConfiguration.Sanitize, CppConfiguration.Release], WithoutSanitizers = new HashSet<string> { CppRunner.Gcc } };
    var compiled = this.Runner(runner, options).Compile(Input());

    Assert.That(compiled.Diagnostics.Select(diagnostic => (diagnostic.Code, diagnostic.Severity, diagnostic.Message)),
      Is.EqualTo(new[] { ("PLY1499", DiagnosticSeverity.Info, "the sanitize build of gcc was skipped: the platform has no sanitizers for it") }));
  }

  [Test]
  public void Compile_ReportsEveryCompilerThatRejectsTheDriver() {
    var runner = new Scripted(Probe("int (*const)(int, int)"), BuildFailed("gcc", "note: here\npolypiler_driver.cpp:9:1: error: no\n"), BuildFailed("clang", ""));
    var compiled = this.Runner(runner, _two).Compile(Input());

    Assert.That(compiled.Outcome, Is.EqualTo(RunOutcome.BuildFailed));
    Assert.That(compiled.Diagnostics.Where(diagnostic => diagnostic.Code == "PLY1491").Select(diagnostic => diagnostic.Message), Is.EqualTo(new[] {
      "gcc (sanitize) rejected the input: polypiler_driver.cpp:9:1: error: no", "clang (sanitize) rejected the input: the compiler printed nothing" }));
  }

  [Test]
  public void Compile_OfSourcesThatDoNotCompile_ReportsEveryCompilerThatRejectsThem() {
    var probe = Result(RunOutcome.Completed, 1, "", "add.cpp:2:1: error: expected ';'\n");
    var runner = new Scripted(probe, BuildFailed("gcc", "In file included\nadd.cpp:2:1: error: expected ';'"), Result(RunOutcome.Completed, 0), Result(RunOutcome.Completed, 0));
    var compiled = this.Runner(runner, CppRunnerOptions.Default with { Compilers = [CppRunner.Gcc, CppRunner.Clang, "icx"], Configurations = [CppConfiguration.Release] }).Compile(Input());

    Assert.That(compiled.Outcome, Is.EqualTo(RunOutcome.BuildFailed));
    Assert.That(compiled.Diagnostics.Select(diagnostic => diagnostic.Code), Is.EqualTo(new[] { "PLY0030", "PLY1491" }));
    Assert.That(compiled.Diagnostics[1].Message, Is.EqualTo("gcc (release) rejected the input: add.cpp:2:1: error: expected ';'"));
    Assert.That(runner.Plans[1].Build[0].Arguments, Does.Contain("-fsyntax-only").And.Contain("add.cpp").And.Not.Contain("notes.txt"));
  }

  [Test]
  public void Compile_OfSourcesTheProbeAloneRejects_IsPly1498() {
    var probe = Result(RunOutcome.Completed, 1, "", "add.cpp:2:1: error: something only clang says\n");
    var compiled = this.Runner(new Scripted(probe, Result(RunOutcome.Completed, 0))).Compile(Input());

    Assert.That(compiled.Diagnostics.Select(diagnostic => diagnostic.Message), Is.EqualTo(new[] { "clang cannot read the declaration of 'add': add.cpp:2:1: error: something only clang says" }));
  }

  [Test]
  public void Compile_OfSourcesThatTimeOut_KeepsTheLimit() {
    var timedOut = Result(RunOutcome.TimedOut, -1, "", "", Diagnostic.Create(RunnerDiagnostics.TimeLimitExceeded, null, "time", 1000L));
    var probeTimedOut = this.Runner(new Scripted(timedOut)).Compile(Input());
    Assert.That((probeTimedOut.Outcome, probeTimedOut.Diagnostics.Single().Code), Is.EqualTo((RunOutcome.TimedOut, "PLY0031")));

    var buildTimedOut = this.Runner(new Scripted(Probe("int (*const)(int, int)"), timedOut)).Compile(Input());
    Assert.That((buildTimedOut.Outcome, buildTimedOut.Diagnostics.Single().Code), Is.EqualTo((RunOutcome.TimedOut, "PLY0031")));
  }

  [TestCase("a b", "int (*const)(int, int)", null, "'a b' is not the qualified name of a function")]
  [TestCase("add", "int (*const)(int)", null, "has 2 parameter(s), 'add' declares 1")]
  [TestCase("add", "int * (*const)(int, int)", null, "has the type 'int *', which has no image")]
  [TestCase("add", null, "polypiler_probe.cpp:6:1: error: reference to overloaded function could not be resolved", "'add' is overloaded in the sources")]
  public void Compile_RefusesARequestThatDoesNotFit(string export, string? type, string? probeErrors, string reason) {
    var probe = type is null ? Result(RunOutcome.Completed, 1, "", probeErrors!) : Probe(type);
    var runner = new Scripted(probe);
    var compiled = this.Runner(runner).Compile(Input(export: export));

    Assert.That((compiled.Outcome, compiled.Directory), Is.EqualTo((RunOutcome.BuildFailed, "")));
    Assert.That(compiled.Diagnostics.Single().Code, Is.EqualTo("PLY1498"));
    Assert.That(compiled.Diagnostics.Single().Message, Does.Contain(reason));
    Assert.That(runner.Plans.Count(plan => plan.Build.Count > 0), Is.Zero, "nothing was built");
  }

  [Test]
  public void Derive_GivesTheDeclarationsSignature_OrFails() {
    var files = Input().Files;
    Assert.That(this.Runner(new Scripted(Probe("int (*const)(int, int)"))).Derive(files, "add", "cpp/cpp17").ToString(), Is.EqualTo("(a: i32 in, b: i32 in) -> i32"));

    var error = Assert.Throws<LanguageRunnerException>(() => this.Runner(new Scripted(Probe("int"))).Derive(files, "add", "cpp"))!;
    Assert.That(error.Diagnostics.Single().Code, Is.EqualTo("PLY1498"));
    Assert.That(() => this.Runner(new Scripted()).Derive(null!, "add", "cpp"), Throws.ArgumentNullException);
  }

  [Test]
  public void Execute_RunsTheFirstBuildsProgram() {
    var runner = new Scripted(Result(RunOutcome.Completed, 3, "hello\n"));
    var directory = this.Build("add", "driver-gcc-sanitize", "driver-gcc-release");
    var run = this.Runner(runner).Execute(new(RunOutcome.Completed, directory, [], Result(RunOutcome.Completed, 0)), ["x"]);

    Assert.That(run.ExitCode, Is.EqualTo(3));
    Assert.That(runner.Plans[0].Execute.Toolchain, Is.EqualTo(ProcessSpec.BuiltPrefix + "driver-gcc-sanitize"));
    Assert.That(runner.Plans[0].Execute.Arguments, Is.EqualTo(new[] { "x" }));
    Assert.That(() => this.Runner(runner).Execute(null!, []), Throws.ArgumentNullException);
    Assert.That(() => this.Runner(runner).Execute(new(RunOutcome.Completed, directory, [], run), null!), Throws.ArgumentNullException);
  }

  // ---- driver runs ----

  [Test]
  public void ExecuteFunction_RestartsAfterADeath_AndReturnsTheFirstBuildsOutcomes() {
    var first = Result(RunOutcome.Completed, 1, "03000000\n", Ready + "a.cpp:1:1: runtime error: shift exponent 32 is too large for 32-bit type 'unsigned int'\n");
    var rest = Result(RunOutcome.Completed, 0, "05000000\n", Ready);
    var release = Result(RunOutcome.Completed, 0, "03000000\n77000000\n05000000\n", Ready);
    var runner = new Scripted(first, rest, release);
    var cpp = this.Runner(runner);
    var directory = this.Build("add", "driver-gcc-sanitize", "driver-gcc-release");
    var outcomes = cpp.ExecuteFunction(directory, "add", _ints, Pairs(3));

    Assert.That(outcomes.Select(outcome => outcome.Trap?.ToString() ?? Convert.ToHexStringLower(outcome.Image!)), Is.EqualTo(new[] { "03000000", "invalid-shift", "05000000" }));
    Assert.That(outcomes[1].NativeTrapName, Is.EqualTo("UndefinedBehaviour"));
    Assert.That(cpp.DriverStarts, Is.EqualTo(3));
    Assert.That(runner.Plans[1].Execute.Arguments, Is.EqualTo(new[] { CppDriverGenerator.DriverSwitch, "inputs.hex", "2" }));
    Assert.That(runner.Plans[0].Execute.Environment["ASAN_OPTIONS"], Does.Contain("color=never"));
    Assert.That(cpp.LastEvidence, Is.EqualTo(new[] { null, "runtime error: shift exponent 32 is too large for 32-bit type 'unsigned int'", null }));
    Assert.That(cpp.LastLines["driver-gcc-release"][1], Is.EqualTo("77000000"), "the release build may answer an undefined call with anything");
  }

  [Test]
  public void ExecuteFunction_WithADeathAsTheLastCall_StartsTheDriverOnce() {
    var runner = new Scripted(Result(RunOutcome.Completed, AbortStatus, "03000000\n", Ready + "terminate called\n"));
    var cpp = this.Runner(runner);
    if (OperatingSystem.IsWindows()) {
      // A Windows status carries no signal, so an abort with nothing on standard error is no trap of the call.
      var error = Assert.Throws<LanguageRunnerException>(() => cpp.ExecuteFunction(this.Build("add", "driver-gcc-sanitize"), "add", _ints, Pairs(2)))!;
      Assert.That(error.Diagnostics.Last().Code, Is.EqualTo("PLY1492"));
      return;
    }

    var outcomes = cpp.ExecuteFunction(this.Build("add", "driver-gcc-sanitize"), "add", _ints, Pairs(2));

    Assert.That((outcomes[1].Trap!.ToString(), outcomes[1].NativeTrapName, cpp.DriverStarts), Is.EqualTo(("other:Abort", "Abort", 1)));
  }

  [Test]
  public void ExecuteFunction_FailsWhenTheBuildsDisagree() {
    var runner = new Scripted(Result(RunOutcome.Completed, 0, "00000000\n", Ready), Result(RunOutcome.Completed, 0, "01000000\n", Ready));
    var error = Assert.Throws<LanguageRunnerException>(() => this.Runner(runner, _two).ExecuteFunction(this.Build("add", "driver-gcc-sanitize", "driver-clang-sanitize"), "add", _ints, Pairs(1)))!;

    Assert.That(error.Diagnostics.Single().Message, Is.EqualTo("tuple 0: gcc/sanitize gives 00000000, clang/sanitize gives 01000000"));
  }

  [Test]
  public void ExecuteFunction_FailsOnUndefinedBehaviour_WhenItIsNotAllowed() {
    var runner = new Scripted(Result(RunOutcome.Completed, 1, "", Ready + "==7==ERROR: AddressSanitizer: heap-buffer-overflow on address 0x1\n"));
    var error = Assert.Throws<LanguageRunnerException>(() => this.Runner(runner, _one with { AllowUndefinedBehaviour = false }).ExecuteFunction(this.Build("add", "driver-gcc-sanitize"), "add", _ints, Pairs(1)))!;

    Assert.That(error.Diagnostics.Single().Message, Is.EqualTo("tuple 0 has undefined behaviour: ERROR: AddressSanitizer: heap-buffer-overflow on address 0x1"));
  }

  [TestCase(1, "", "", "the C++ driver died outside a call with exit code 1: ")]
  [TestCase(1, "03000000\n", Ready + "nothing to read", "the C++ driver died outside a call with exit code 1: polypiler-driver: ready\nnothing to read")]
  [TestCase(3, "", Ready + "exit 3", "the C++ driver died outside a call with exit code 3: polypiler-driver: ready\nexit 3")]
  [TestCase(97, "", Ready, "the driver could not read input line 1: it does not decode completely under the signature")]
  public void ExecuteFunction_ReportsADriverThatDiesOutsideACall(int exitCode, string stdout, string stderr, string message) {
    var runner = new Scripted(Result(RunOutcome.Completed, exitCode, stdout, stderr));
    var error = Assert.Throws<LanguageRunnerException>(() => this.Runner(runner).ExecuteFunction(this.Build("add", "driver-gcc-sanitize"), "add", _ints, Pairs(1)))!;

    Assert.That(error.Diagnostics.Last().Message, Is.EqualTo(message));
  }

  [Test]
  public void ExecuteFunction_ReportsADriverKilledOutsideACall_WithTheSignalOfThePlatform() {
    var runner = new Scripted(Result(RunOutcome.Completed, 134, "", "boom"));
    var error = Assert.Throws<LanguageRunnerException>(() => this.Runner(runner).ExecuteFunction(this.Build("add", "driver-gcc-sanitize"), "add", _ints, Pairs(1)))!;

    Assert.That(error.Diagnostics.Last().Message, Is.EqualTo($"the C++ driver died outside a call with {Ended(134, 6)}: boom"));
  }

  [Test]
  public void ExecuteFunction_FailsForAnotherExport_AndKeepsTheLimitOfADriver() {
    var other = Assert.Throws<LanguageRunnerException>(() => this.Runner(new Scripted()).ExecuteFunction(this.Build("sub", "driver-gcc-sanitize"), "add", _ints, Pairs(1)))!;
    Assert.That(other.Diagnostics.Single().Message, Is.EqualTo("the build drives 'sub', not 'add'"));

    var timedOut = Result(RunOutcome.TimedOut, -1, "", "", Diagnostic.Create(RunnerDiagnostics.TimeLimitExceeded, null, "time", 1000L));
    var limit = Assert.Throws<LanguageRunnerException>(() => this.Runner(new Scripted(timedOut)).ExecuteFunction(this.Build("add", "driver-gcc-sanitize"), "add", _ints, Pairs(1)))!;
    Assert.That(limit.Diagnostics.Single().Code, Is.EqualTo("PLY0031"));
  }

  [Test]
  public void ExecuteFunction_RefusesAnInputImageOutsideTheSignature() {
    var runner = new Scripted();
    var error = Assert.Throws<LanguageRunnerException>(() => this.Runner(runner).ExecuteFunction(this.Build("add", "driver-gcc-sanitize"), "add", _ints, [[1, 2, 3]]))!;

    Assert.That((error.Diagnostics.Single().Code, runner.Plans.Count), Is.EqualTo(("PLY1495", 0)));
  }

  [Test]
  public void ExecuteFunction_ReportsOutputOutsideTheProtocol() {
    var runner = new Scripted(Result(RunOutcome.Completed, 0, "hello\n", Ready));
    var error = Assert.Throws<LanguageRunnerException>(() => this.Runner(runner).ExecuteFunction(this.Build("add", "driver-gcc-sanitize"), "add", _ints, Pairs(1)))!;

    Assert.That(error.Diagnostics.Single().Message, Does.StartWith("the driver output does not follow the protocol: line 1"));
  }

  [Test]
  public void Explain_DetailsEveryFailedVector_AndTheSanitizerOutcomes() {
    var vectors = VectorFile.Parse("""
      {
        "schema": 1, "fixture": "unit",
        "provenance": {"kind":"published","source":"test","detail":"test","generatedBy":"hand"},
        "export": "add",
        "signature": {"parameters":[{"name":"a","type":"i32"},{"name":"b","type":"i32"}],"result":"i32"},
        "vectors": [
          {"name":"right","input":{"hex":"0000000001000000"},"expected":{"hex":"01000000"}},
          {"name":"wrong","input":{"hex":"0100000001000000"},"expected":{"hex":"03000000"}},
          {"name":"undefined","input":{"hex":"0200000001000000"},"expected":{"hex":"03000000"}},
          {"name":"trap","input":{"hex":"0300000001000000"},"expectedTrap":"overflow"}
        ]
      }
      """, "unit.vectors.json");
    var first = Result(RunOutcome.Completed, 1, "01000000\n02000000\n", Ready + "x.cpp:1:1: runtime error: signed integer overflow\n");
    var rest = Result(RunOutcome.Completed, 0, "05000000\n", Ready);
    var cpp = this.Runner(new Scripted(Probe("int (*const)(int, int)"), Built("driver-gcc-sanitize"), first, rest));
    var report = cpp.RunVectors(Input(), vectors);
    var diagnostics = cpp.Explain(report, vectors);

    Assert.That(diagnostics.Select(diagnostic => diagnostic.Code), Is.EqualTo(new[] { "PLY0051", "PLY1494", "PLY0051", "PLY1494", "PLY1497", "PLY0051", "PLY1494" }));
    Assert.That(diagnostics.Where(diagnostic => diagnostic.Code is "PLY1494" or "PLY1497").Select(diagnostic => diagnostic.Message), Is.EqualTo(new[] {
      "tuple 1: expected 3, actual 2", "tuple 2: expected 3, actual !overflow", "tuple 2 has undefined behaviour: runtime error: signed integer overflow", "tuple 3: expected !overflow, actual 5" }));
    Assert.That(() => cpp.Explain(null!, vectors), Throws.ArgumentNullException);
    Assert.That(() => cpp.Explain(report, null!), Throws.ArgumentNullException);
  }

  [Test]
  public void Explain_NeedsATypedVectorFile_AndDescribesWhatItCannotDecode() {
    var untyped = VectorFile.Parse("""{"schema":1,"fixture":"u","provenance":{"kind":"published","source":"t","detail":"t","generatedBy":"hand"},"vectors":[]}""", "u.vectors.json");
    Assert.Throws<ImageException>(() => this.Runner(new Scripted()).Explain(new ComparisonReport(0, 0, []), untyped));

    var voids = VectorFile.Parse("""
      {"schema":1,"fixture":"v","provenance":{"kind":"published","source":"t","detail":"t","generatedBy":"hand"},"export":"f",
       "signature":{"parameters":[{"name":"x","type":"i32","mode":"inout"}],"result":"void"},
       "vectors":[{"name":"a","input":{"hex":"01000000"},"expected":{"hex":"02000000"}},{"name":"b","input":{"hex":"01000000"},"expected":{"hex":"02000000"}},{"name":"c","input":{"hex":"01000000"},"expected":{"hex":"02000000"}}]}
      """, "v.vectors.json");
    var report = new ComparisonReport(3, 0, [new("a", false, 0, "02000000", "0300", null), new("b", false, 0, "02000000", "", null), new("c", false, 0, "02000000", "03000000", null)]);
    var messages = this.Runner(new Scripted()).Explain(report, voids).Where(diagnostic => diagnostic.Code == "PLY1494").Select(diagnostic => diagnostic.Message);
    Assert.That(messages, Is.EqualTo(new[] { "tuple 0: expected x=2, actual 0300", "tuple 1: expected x=2, actual nothing", "tuple 2: expected x=2, actual x=3" }));
  }

  // ---- tests ----

  [Test]
  public void RunTests_BuildsWithDoctestAndReadsItsReport() {
    var project = Path.Combine(this._workspace, "package");
    Directory.CreateDirectory(Path.Combine(project, "tests"));
    File.WriteAllText(Path.Combine(project, "tests", "t.cpp"), "#include <doctest.h>\nTEST_CASE(\"a\") { CHECK(true); }\n");
    var header = Path.Combine(this._workspace, "doctest.h");
    File.WriteAllText(header, "// doctest\n");
    var runner = new Scripted(Result(RunOutcome.Completed, 0, "[doctest] noise\n<doctest><TestSuite><TestCase name=\"a\"><OverallResultsAsserts failures=\"0\"/></TestCase></TestSuite></doctest>\n"));
    var report = this.Runner(runner, doctest: header).RunTests(project);

    Assert.That((report.Total, report.Passed), Is.EqualTo((1, 1)));
    var plan = runner.Plans[0];
    Assert.That(plan.Files.Keys, Is.EquivalentTo(new[] { "tests/t.cpp", "polypiler_doctest_main.cpp", "polypiler_doctest/doctest.h" }));
    Assert.That(plan.Build[0].Arguments, Does.Contain("-isystem").And.Contain("polypiler_doctest").And.Contain("tests/t.cpp").And.Contain("polypiler_doctest_main.cpp"));
    Assert.That(plan.Execute.Arguments, Is.EqualTo(new[] { "-r=xml", "--no-colors=true" }));
  }

  [Test]
  public void RunTests_KeepsAMainOfThePackage_AndReportsWhatWentWrong() {
    var project = Path.Combine(this._workspace, "package");
    Directory.CreateDirectory(project);
    File.WriteAllText(Path.Combine(project, "main.cpp"), "#define DOCTEST_CONFIG_IMPLEMENT\n#include <doctest.h>\n");
    var header = Path.Combine(this._workspace, "doctest.h");
    File.WriteAllText(header, "");

    var failing = new Scripted(BuildFailed("gcc", "main.cpp:1:1: error: nope"));
    var rejected = Assert.Throws<LanguageRunnerException>(() => this.Runner(failing, doctest: header).RunTests(project))!;
    Assert.That(rejected.Diagnostics.Select(diagnostic => diagnostic.Code), Is.EqualTo(new[] { "PLY0030", "PLY1491" }));
    Assert.That(failing.Plans[0].Files.Keys, Has.None.EqualTo("polypiler_doctest_main.cpp"));

    var timedOut = Result(RunOutcome.TimedOut, -1, "", "", Diagnostic.Create(RunnerDiagnostics.TimeLimitExceeded, null, "time", 1000L));
    Assert.That(Assert.Throws<LanguageRunnerException>(() => this.Runner(new Scripted(timedOut), doctest: header).RunTests(project))!.Diagnostics.Single().Code, Is.EqualTo("PLY0031"));

    var silent = Assert.Throws<LanguageRunnerException>(() => this.Runner(new Scripted(Result(RunOutcome.Completed, 139, "", "crashed\n")), doctest: header).RunTests(project))!;
    Assert.That(silent.Diagnostics.Single().Message, Is.EqualTo($"the C++ driver died outside a call with {Ended(139, 11)}: crashed"));

    Assert.That(() => this.Runner(new Scripted()).RunTests(project), Throws.TypeOf<LanguageRunnerException>().With.Message.EqualTo("the C++ runner was created without the doctest header"));
    Assert.That(() => this.Runner(new Scripted(), doctest: header).RunTests(" "), Throws.ArgumentException);
  }

  [Test]
  public void Runner_NamesItsLanguageAndToolchains_AndChecksItsArguments() {
    var runner = new CppRunner(new Scripted(), this._workspace);
    Assert.That((runner.Language, runner.Toolchains, runner.Options), Is.EqualTo(("cpp", new[] { "gcc", "clang", "doctest" }, CppRunnerOptions.Default)));
    Assert.That(() => new CppRunner(null!, this._workspace), Throws.ArgumentNullException);
    Assert.That(() => new CppRunner(new Scripted(), null!), Throws.ArgumentNullException);
    Assert.That(() => runner.Compile(null!), Throws.ArgumentNullException);
  }

  private static string Mode(ParameterMode mode) => mode switch { ParameterMode.In => "in", ParameterMode.InOut => "inout", _ => "out" };

}
