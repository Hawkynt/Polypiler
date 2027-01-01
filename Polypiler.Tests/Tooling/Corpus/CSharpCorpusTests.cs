using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Prototype.Testing;
using Polypiler.Tooling.Cipher;
using Polypiler.Tooling.Corpus;
using Polypiler.Tooling.Toolchains;

namespace Polypiler.Tests.Tooling.Corpus;

/// <summary>
/// The C# corpus harness (#2886) with a runner that stands in for polypiler and the toolchains: the
/// entry list and what it refuses, the cut of a class, the inputs and their boundaries, the driver of
/// every target, every stage a target can end in, an original that cannot be trusted, the table and
/// every command line that is refused. The real toolchains run in the acceptance tests.
/// </summary>
[TestFixture]
public sealed class CSharpCorpusTests {

  private string _root = "";
  private CorpusManifest _manifest = null!;

  [SetUp]
  public void CreateRoot() {
    this._root = Scratch.Create("polypiler-corpus-csharp-");
    this._manifest = CSharpMiniCorpus.Create(this._root);
  }

  [TearDown]
  public void DeleteRoot() => Scratch.Delete(this._root);

  /// <summary>
  /// Answers a translation with its result and a program with the lines <c>Results</c> makes of its case
  /// file; <see langword="null"/> is a program that does not build.
  /// </summary>
  private sealed class FakeRunner : IProcessRunner {

    public List<IReadOnlyList<string>> Calls { get; } = [];

    public ProcessResult Translation { get; init; } = new(0, "", "", false);

    public ProcessResult Program { get; init; } = new(0, "", "", false);

    /// <summary>The lines a program writes, by the name of its folder: <c>original</c> or the target.</summary>
    public Func<string, string[], string[]?> Results { get; init; } = (_, cases) => [.. cases.Select(Answer)];

    /// <summary>The processor budgets and wall-clock ceilings of the programs that ran under one.</summary>
    public List<(TimeSpan Cpu, TimeSpan Wall)> Budgets { get; } = [];

    public ProcessResult Run(IReadOnlyList<string> argv, TimeSpan cpuBudget, TimeSpan wallCeiling) {
      lock (this.Calls)
        this.Budgets.Add((cpuBudget, wallCeiling));
      return this.Run(argv, wallCeiling);
    }

    public ProcessResult Run(IReadOnlyList<string> argv, TimeSpan timeout) {
      lock (this.Calls)
        this.Calls.Add(argv);
      if (argv.Contains("translate")) {
        var output = argv[argv.ToList().IndexOf("--output") + 1];
        Directory.CreateDirectory(output);
        File.WriteAllText(Path.Combine(output, "Cargo.toml"), "[package]\nname = \"mixer-crate\"\n");
        File.WriteAllText(Path.Combine(output, "go.mod"), "module mixer\n\ngo 1.27\n");
        File.WriteAllText(Path.Combine(output, "mixer.go"), "package mixer\n\nfunc Sum(data []uint8) uint32 {\n");
        File.WriteAllText(Path.Combine(output, "mixer.hpp"), "namespace mixer {\n\nstd::uint32_t sum(std::span<const std::uint8_t> data);\n\n}\n");
        File.WriteAllText(Path.Combine(output, "mixer.cpp"), "#include \"mixer.hpp\"\n");
        File.WriteAllText(Path.Combine(output, "Mixer.jar"), "");
        return this.Translation;
      }

      var folder = argv[0] == "go" ? argv[3] : argv[0] == "sh" ? argv[4] : argv[1].EndsWith(".java") ? Path.GetDirectoryName(Path.GetDirectoryName(argv[1]))! : Path.GetDirectoryName(argv.First(argument => argument.EndsWith("Driver.csproj") || argument.EndsWith("Cargo.toml") || argument.EndsWith("driver.py") || argument.EndsWith("driver.pl")))!;
      var lines = this.Results(Path.GetFileName(folder), File.ReadAllLines(Path.Combine(folder, CSharpCorpusDriver.Cases)));
      if (lines is not null)
        File.WriteAllLines(Path.Combine(folder, CSharpCorpusDriver.Results), lines);
      return this.Program;
    }

    /// <summary>The sum of the bytes, which is right for <c>Sum</c>, a stream of a codec, and a number for every other method.</summary>
    public static string Answer(string line) => line.StartsWith("Encode", StringComparison.Ordinal) || line.StartsWith("Pack", StringComparison.Ordinal) ? "0307" : line.Split(' ')[1] is var data && data.Length % 2 == 0 ? $"{Convert.FromHexString(data).Sum(value => value)}" : "0";

  }

  private CSharpCorpusEntry Entry(string id) => CSharpCorpusList.Load(this._root).Entries.Single(entry => entry.Id == id);

  private static CSharpCorpusEntry Entry(string type, params CSharpCorpusMethod[] methods) => new("e", "mini.csharp", type, methods);

  private CSharpCorpusHarness Harness(IProcessRunner runner) => new(runner, ["polypiler"], this._manifest, this._root, Path.Combine(this._root, "work"));

  private KatTargetResult Check(FakeRunner runner, KatTarget target, string id = "mini.mixer") => this.Harness(runner).Check(this.Entry(id), [target]).Targets[0];

  private static string Text => File.ReadAllText(Path.Combine(PrototypeFixture.RepositoryRoot, CSharpMiniCorpus.Fixture, "Mini.cs"));

  // --- the entry list ----------------------------------------------------------------------------

  [Test]
  public void List_OfTheRepository_NamesFixturesOfTheCorpusOnly() {
    var root = PrototypeFixture.RepositoryRoot;
    var corpus = CorpusManifest.Load(Path.Combine(root, CorpusManifest.RepositoryPath));
    var list = CSharpCorpusList.Load(root);
    Assert.That(list.Entries, Is.Not.Empty);
    Assert.That(list.Entries.Where(entry => corpus.Fixture(entry.Fixture) is null).Select(entry => entry.Id), Is.Empty);
  }

  [Test]
  public void List_IsRead_WithMethodsAndVectors() {
    var entry = this.Entry("mini.mixer");
    Assert.That((entry.Fixture, entry.Type), Is.EqualTo(("mini.csharp", "Mixer")));
    Assert.That(entry.Methods.Select(method => (method.Name, method.Vectors.Count)), Is.EqualTo(new[] { ("Sum", 1), ("Invert", 0), ("Blend", 0) }));
    var vector = entry.Methods[0].Vectors[0];
    Assert.That((vector.Arguments[0], vector.Expected, vector.Source), Is.EqualTo(("010203", "6", "arithmetic")));
  }

  [TestCase("schema: 2\nentries: []", "unsupported schema 2")]
  [TestCase("schema: 1", "entries")]
  [TestCase("schema: 1\nentries: []\nmore: 1", "more")]
  [TestCase("schema: 1\nentries: [{id: a, fixture: f, type: T}]", "methods")]
  [TestCase("schema: 1\nentries: [{id: a, fixture: f, type: T, methods: []}]", "entry 'a' names no method")]
  [TestCase("schema: 1\nentries: [{id: a, fixture: f, type: T, methods: [{name: M, vectors: []}]}, {id: a, fixture: f, type: U, methods: [{name: M, vectors: []}]}]", "entry 'a' is declared twice")]
  [TestCase("schema: 1\nentries: [{id: a, fixture: f, type: T, methods: [{name: M, vectors: [{arguments: [0102], expected: '1', source: s}]}]}]", "arguments")]
  [TestCase("schema: 1\nentries: [~]", "a value is missing")]
  [TestCase("schema: 1\nentries: {a: 1}", "entries")]
  [TestCase("", "a value is missing")]
  [TestCase("schema: [", "not valid YAML")]
  public void List_ThatIsNone_IsRefused(string text, string reason) => Refused(() => CSharpCorpusList.Parse(text), reason);

  [Test]
  public void List_ThatIsNotThere_IsRefused() => Refused(() => CSharpCorpusList.Load(Path.Combine(this._root, "nowhere")), "cannot be read");

  private static void Refused(Action action, string reason) {
    var exception = Assert.Throws<CorpusException>(() => action());
    Assert.That((exception!.Diagnostics.Single().Code, exception.Message), Is.EqualTo((CorpusDiagnostics.ManifestInvalid, exception.Message)));
    Assert.That(exception.Message, Does.Contain(reason));
  }

  // --- the cut of a class --------------------------------------------------------------------------

  [Test]
  public void Cut_KeepsTheTextOfTheClass_AndNothingOfTheOthers() {
    var source = CSharpCorpusSource.Cut(this.Entry("mini.mixer"), Text, "LGPL-3.0-or-later");
    Assert.That((source.Namespace, source.Type), Is.EqualTo(("Mini.Corpus", "Mixer")));
    Assert.That(source.Methods.Select(method => $"{method.Name}({string.Join(",", method.Parameters)})"),
      Is.EqualTo(new[] { "Sum(ReadOnlySpan<byte>)", "Invert(byte)", "Blend(ReadOnlySpan<byte>,int,ulong)" }));
    var text = Text.ReplaceLineEndings("\n");
    var start = text.IndexOf("/// <summary>One method", StringComparison.Ordinal);
    var body = text[start..text.IndexOf("/// <summary>Methods a driver", StringComparison.Ordinal)].TrimEnd();
    Assert.That(source.Text.ReplaceLineEndings("\n"), Is.EqualTo(
      "// SPDX-License-Identifier: LGPL-3.0-or-later\nusing System;\nusing System.Collections.Generic;\nusing System.IO;\nusing System.Linq;\nusing System.Threading;\nusing System.Threading.Tasks;\n\n"
      + "namespace Mini.Corpus;\n\n" + body + "\n"));
  }

  [Test]
  public void Cut_OfAClassWithoutANamespace_AndOfOneInABlockNamespace() {
    const string body = "public static class A { public static int M(int x) => x; }";
    var entry = Entry("A", new CSharpCorpusMethod("M", []));
    Assert.That(CSharpCorpusSource.Cut(entry, body, "MIT").Namespace, Is.Empty);
    Assert.That(CSharpCorpusSource.Cut(entry, body, "MIT").Text, Does.EndWith("using System.Threading.Tasks;\n\n" + body + "\n"));
    var nested = CSharpCorpusSource.Cut(entry, "namespace N { using System.Numerics; " + body + " }", "MIT");
    Assert.That((nested.Namespace, nested.Text), Is.EqualTo(("N", nested.Text)));
    Assert.That(nested.Text, Does.Contain("using System.Numerics;\n\nnamespace N;\n\n" + body));
  }

  [TestCase("Nowhere", "Sum", "the file declares no class 'Nowhere'")]
  [TestCase("Uncallable", "Nothing", "Uncallable.Nothing is not declared")]
  [TestCase("Uncallable", "Twice", "Uncallable.Twice is overloaded")]
  [TestCase("Uncallable", "Hidden", "Uncallable.Hidden is not public and static")]
  [TestCase("Uncallable", "Text", "Uncallable.Text returns string, neither an integer nor byte[]")]
  [TestCase("Uncallable", "Count", "Uncallable.Count takes byte[], neither ReadOnlySpan<byte> nor an integer")]
  [TestCase("Uncallable", "Swap", "Uncallable.Swap takes ref int, neither ReadOnlySpan<byte> nor an integer")]
  public void Cut_OfWhatADriverCannotCall_IsRefused(string type, string method, string reason)
    => Refused(() => CSharpCorpusSource.Cut(Entry(type, new CSharpCorpusMethod(method, [])), Text, "MIT"), reason);

  [Test]
  public void Cut_OfAMethodOfAnInstance_IsRefused()
    => Refused(() => CSharpCorpusSource.Cut(Entry("A", new CSharpCorpusMethod("M", [])), "public class A { public int M() => 1; }", "MIT"), "A.M is not public and static");

  // --- the inputs ------------------------------------------------------------------------------------

  private static IReadOnlyList<CSharpCorpusCase> Cases(params string[] parameters)
    => CSharpCorpusCases.Of(Entry("A", new CSharpCorpusMethod("M", [])), [new("M", parameters, "int")]);

  /// <summary>Test design 3: the lengths where loops change course, and the same bytes on every run.</summary>
  [Test]
  public void Spans_HaveTheBoundaryLengths_AndAreTheSameOnEveryRun() {
    var cases = Cases(CSharpCorpusSource.Span);
    var lengths = cases.Select(checking => checking.Arguments[0] == "-" ? 0 : checking.Arguments[0].Length / 2).ToList();
    Assert.That(new[] { 0, 1, 255, 256, 257, 5551, 5552, 5553, 65536 }, Is.SubsetOf(lengths));
    Assert.That(cases.Count(checking => checking.Arguments[0].Length > 1 && checking.Arguments[0].All(digit => digit == 'f')), Is.GreaterThanOrEqualTo(5));
    Assert.That(Cases(CSharpCorpusSource.Span).Select(checking => checking.Line), Is.EqualTo(cases.Select(checking => checking.Line)));
  }

  /// <summary>Test design 4: every byte, and the edges of the wider integers.</summary>
  [TestCase("byte", 256, "0", "255")]
  [TestCase("sbyte", 256, "-128", "127")]
  [TestCase("ushort", CSharpCorpusCases.Patterns, "0", "65535")]
  [TestCase("short", CSharpCorpusCases.Patterns, "-32768", "32767")]
  [TestCase("uint", CSharpCorpusCases.Patterns, "0", "4294967295")]
  [TestCase("int", CSharpCorpusCases.Patterns, "-2147483648", "2147483647")]
  [TestCase("ulong", CSharpCorpusCases.Patterns, "0", "18446744073709551615")]
  [TestCase("long", CSharpCorpusCases.Patterns, "-9223372036854775808", "9223372036854775807")]
  public void Integers_HoldTheirSmallestAndLargestValue(string type, int count, string smallest, string largest) {
    var values = Cases(type).Select(checking => checking.Arguments[0]).ToList();
    Assert.That(values, Has.Count.EqualTo(count).And.Contain(smallest).And.Contain(largest));
  }

  [Test]
  public void SeveralParameters_AreDrawnSideBySide_AndNoneIsOneCall() {
    var cases = Cases(CSharpCorpusSource.Span, "int");
    Assert.That(cases, Has.Count.EqualTo(CSharpCorpusCases.Patterns));
    Assert.That(cases.All(checking => checking.Arguments.Count == 2), Is.True);
    Assert.That(Cases().Select(checking => checking.Line), Is.EqualTo(new[] { "M" }));
  }

  [Test]
  public void PublishedValues_ComeFirst_InTheFormOfTheCaseFile() {
    CSharpCorpusVector[] vectors = [new(["0AFF", "0x10"], "1", "s"), new(["", "-1"], "0x2", "s")];
    var cases = CSharpCorpusCases.Of(Entry("A", new CSharpCorpusMethod("M", vectors)), [new("M", [CSharpCorpusSource.Span, "int"], "int")]);
    Assert.That(cases.Take(3).Select(checking => (checking.Vector, checking.Vector is null ? "" : checking.Line)), Is.EqualTo(new[] { (vectors[0], "M 0aff 16"), (vectors[1], "M - -1"), (null, "") }));
  }

  [TestCase("uint", "1", "1,2", "has 2 arguments, the method takes 1")]
  [TestCase("uint", "one", "1", "expects 'one', which is no number")]
  [TestCase("uint", "0x", "1", "expects '0x', which is no number")]
  [TestCase("uint", "0xg", "1", "expects '0xg', which is no number")]
  [TestCase("uint", "1", "4294967296", "gives '4294967296' for uint")]
  [TestCase("uint", "1", "-1", "gives '-1' for uint")]
  [TestCase("sbyte", "1", "-129", "gives '-129' for sbyte")]
  [TestCase("sbyte", "1", "128", "gives '128' for sbyte")]
  [TestCase("sbyte", "1", "x", "gives 'x' for sbyte")]
  [TestCase(CSharpCorpusSource.Span, "1", "123", "gives '123' for ReadOnlySpan<byte>")]
  [TestCase(CSharpCorpusSource.Span, "1", "zz", "gives 'zz' for ReadOnlySpan<byte>")]
  public void PublishedValue_ThatDoesNotFit_IsRefused(string type, string expected, string arguments, string reason)
    => Refused(() => CSharpCorpusCases.Of(Entry("A", new CSharpCorpusMethod("M", [new(arguments.Split(','), expected, "s")])), [new("M", [type], "int")]), reason);

  [TestCase("4294967295", "4294967295")]
  [TestCase("-128", "-128")]
  [TestCase("0xFFFFFFFFFFFFFFFF", "18446744073709551615")]
  public void Number_IsDecimalOrHexadecimal(string text, string number) => Assert.That(CSharpCorpusCases.Number(text)!.Value.ToString(), Is.EqualTo(number));

  [Test]
  public void Shown_CutsALongArgument()
    => Assert.That(new CSharpCorpusCase("M", [new string('a', 40), new string('b', 42), "7"], null).Shown, Is.EqualTo($"M({new string('a', 40)}, {new string('b', 32)}… 21 bytes, 7)"));

  // --- the drivers -------------------------------------------------------------------------------------

  /// <summary>Test design 6: a span, a byte, a signed and an unsigned integer in the call of every target.</summary>
  [Test]
  public void Drivers_CallEveryMethod_ByTheNameOfTheTarget() {
    var source = CSharpCorpusSource.Cut(this.Entry("mini.mixer"), Text, "MIT");
    Assert.That(CSharpCorpusDriver.CSharp(source), Does.Contain("""  "Blend" => global::Mini.Corpus.Mixer.Blend(Bytes(part[1]), int.Parse(part[2], CultureInfo.InvariantCulture), ulong.Parse(part[3], CultureInfo.InvariantCulture)).ToString(CultureInfo.InvariantCulture),"""));
    Assert.That(CSharpCorpusDriver.CSharp(source with { Namespace = "" }), Does.Contain("global::Mixer.Sum("));
    Assert.That(CSharpCorpusDriver.Rust(source), Does.Contain("""        "Blend" => translation::mixer::blend(&bytes(part[1]), part[2].parse().unwrap(), part[3].parse().unwrap()).to_string(),"""));
    Assert.That(CSharpCorpusDriver.Python(source), Does.Contain("""    "Blend": lambda part: translation.blend(view(part[1]), int(part[2]), int(part[3])),"""));
    Assert.That(CSharpCorpusDriver.Perl(source), Does.Contain("""    'Blend' => sub { my @part = @_; Mixer::blend(view($part[1]), 0 + $part[2], 0 + $part[3]) },"""));
  }

  [Test]
  public void Driver_OfAnUnknownLanguage_IsRefused()
    => Assert.That(() => CSharpCorpusDriver.Write(this._root, "cobol", CSharpCorpusSource.Cut(this.Entry("mini.mixer"), Text, "MIT")), Throws.ArgumentException);

  [TestCase("csharp", "x.cs(1,2): error CS1002: ; expected", "CS1002: ; expected")]
  [TestCase("rust", "error[E0425]: cannot find value", "E0425: cannot find value")]
  [TestCase("python", "Traceback (most recent call last):\nNameError: x", "NameError: x")]
  [TestCase("go", "# translation\nsrc/mixer.go:3:9: undefined: x", "undefined: x")]
  [TestCase("cpp", "src/mixer.cpp:3:9: error: 'x' was not declared in this scope", "'x' was not declared in this scope")]
  [TestCase("jvm", "WARNING: a notice of the launcher\nkat: java.lang.VerifyError: Bad type on operand stack", "java.lang.VerifyError: Bad type on operand stack")]
  [TestCase("perl", "Can't locate Mixer.pm in @INC", "Can't locate Mixer.pm in @INC")]
  public void FirstError_IsThatOfTheToolchain(string language, string text, string error) => Assert.That(CSharpCorpusDriver.FirstError(language, text), Does.StartWith(error));

  // --- the comparison -----------------------------------------------------------------------------------

  private static IEnumerable<KatTarget> Targets => [KatTarget.CSharp, KatTarget.Rust, KatTarget.Python, KatTarget.Perl, KatTarget.Go, KatTarget.Cpp, KatTarget.Jvm];

  [TestCaseSource(nameof(Targets))]
  public void EqualResults_PassOnEveryTarget(KatTarget target) {
    var runner = new FakeRunner();
    var row = this.Harness(runner).Check(this.Entry("mini.mixer"), [target]);
    Assert.That((row.Vectors, row.Cases), Is.EqualTo((1, 1 + 36 + 256 + 64)));
    Assert.That((row.Targets[0].Target, row.Targets[0].Stage, row.Targets[0].Passed, row.Targets[0].AllPassed), Is.EqualTo((target.Name, KatStage.Ran, row.Cases, true)));
    // The original is run first, on the file as it was imported.
    Assert.That(File.ReadAllText(Path.Combine(this._root, "work", "mini.mixer", "original", "Driver.csproj")), Does.Contain(Path.Combine("mini", "csharp@0123456789abcdef0123456789abcdef01234567", "src", "Mini.cs")));
    Assert.That(runner.Calls.Select(argv => argv.Contains("translate")), Is.EqualTo(new[] { false, true, false }));
  }

  [Test]
  public void Translation_IsAskedForWithTheProfileAndTheNamespace() {
    var runner = new FakeRunner();
    this.Harness(runner).Check(this.Entry("mini.mixer"), [KatTarget.CSharp, KatTarget.Rust]);
    var folder = Path.Combine(this._root, "work", "mini.mixer");
    var translations = runner.Calls.Where(argv => argv.Contains("translate")).ToList();
    Assert.That(translations[0], Is.EqualTo(new[] { "polypiler", "translate", Path.Combine(folder, "Mixer.cs"), "--from", "csharp", "--to", "csharp", "--output", Path.Combine(folder, "csharp", "src"), "--profile", "net10.0", "--namespace", "Mini.Corpus" }));
    Assert.That(translations[1], Is.EqualTo(new[] { "polypiler", "translate", Path.Combine(folder, "Mixer.cs"), "--from", "csharp", "--to", "rust", "--output", Path.Combine(folder, "rust", "src") }));
    Assert.That(File.ReadAllText(Path.Combine(folder, "rust", "Cargo.toml")), Does.Contain("translation = { path = \"src\", package = \"mixer-crate\" }"));
  }

  [Test]
  public void ClassWithoutANamespace_IsTranslatedWithoutOne() {
    var pin = this._manifest.Repositories[0];
    File.WriteAllText(CorpusImporter.FilePath(this._root, pin.Name, pin.Commit, "src/Mini.cs"), "public static class Mixer { public static uint Sum(ReadOnlySpan<byte> data) => 0; }");
    var runner = new FakeRunner();
    this.Harness(runner).Check(Entry("Mixer", new CSharpCorpusMethod("Sum", [])), [KatTarget.CSharp]);
    Assert.That(runner.Calls[1], Does.Contain("translate").And.Not.Contain("--namespace"));
  }

  /// <summary>Test design 7: a different, an erroneous and a missing result are failures, never passes.</summary>
  [Test]
  public void DifferentErroneousAndMissingResults_Fail() {
    var runner = new FakeRunner {
      Results = (folder, cases) => {
        string[] lines = [.. cases.Select(FakeRunner.Answer)];
        return folder == "original" ? lines : ["5", "! panicked", .. lines[2..^1]];
      }
    };
    var result = this.Check(runner, KatTarget.Rust);
    Assert.That((result.Stage, result.AllPassed), Is.EqualTo((KatStage.Ran, false)));
    Assert.That(result.Failures, Has.Count.EqualTo(3));
    Assert.That(result.Failures[0], Is.EqualTo("Sum(010203): expected 6, got 5"));
    Assert.That(result.Failures[1], Is.EqualTo("Sum(-): expected 0, got ! panicked"));
    Assert.That(result.Failures[2], Does.StartWith("Blend(").And.EndsWith(": did not run"));
    Assert.That(result.Passed, Is.EqualTo(357 - 3));
  }

  [TestCase(false, "x.cs(3,1): error PLY1002: 'a thing' is not supported yet", "PLY1002: 'a thing' is not supported yet")]
  [TestCase(true, "", "the translation timed out")]
  public void RefusedTranslation_NamesItsReason(bool timedOut, string error, string reason) {
    var result = this.Check(new FakeRunner { Translation = new(3, "", error, timedOut) }, KatTarget.Python);
    Assert.That((result.Stage, result.Reason, result.AllPassed), Is.EqualTo((KatStage.Refused, reason, false)));
  }

  [TestCase(false, "Program.cs(1,1): error CS0103: no name", "CS0103: no name")]
  [TestCase(true, "", "the build and the run timed out")]
  public void TranslationThatDoesNotBuild_NamesItsReason(bool timedOut, string output, string reason) {
    var runner = new FakeRunner { Results = (folder, cases) => folder == "original" ? [.. cases.Select(FakeRunner.Answer)] : null, Program = new(1, output, "", timedOut) };
    var result = this.Check(runner, KatTarget.CSharp);
    Assert.That((result.Stage, result.Reason, result.AllPassed), Is.EqualTo((KatStage.BuildFailed, reason, false)));
  }

  /// <summary>Python and Perl compute in the process that is started, so its processor time is their limit; a build has children, which nothing counts.</summary>
  [TestCase("python", 1)]
  [TestCase("perl", 1)]
  [TestCase("csharp", 0)]
  [TestCase("cpp", 0)]
  public void ProgramOfOneProcess_RunsUnderAProcessorBudget(string target, int budgets) {
    var runner = new FakeRunner();
    this.Check(runner, KatTarget.Known[target]);
    Assert.That(runner.Budgets, Is.EqualTo(Enumerable.Repeat((TimeSpan.FromMinutes(15), TimeSpan.FromMinutes(60)), budgets)));
  }

  [TestCase(ProcessLimit.Cpu, "the build and the run used their 15 min of CPU time")]
  [TestCase(ProcessLimit.Wall, "the build and the run outlived their 60 min wall-clock ceiling (hang guard)")]
  public void ProgramStoppedAtALimitOfItsBudget_NamesTheLimit(ProcessLimit limit, string reason) {
    var runner = new FakeRunner { Results = (folder, cases) => folder == "original" ? [.. cases.Select(FakeRunner.Answer)] : null, Program = new(-1, "", "", true, limit) };
    var result = this.Check(runner, KatTarget.Python);
    Assert.That((result.Stage, result.Reason), Is.EqualTo((KatStage.BuildFailed, reason)));
  }

  // --- an original that cannot be trusted (test design 9) ------------------------------------------------

  [Test]
  public void OriginalThatDoesNotBuild_StopsTheEntry()
    => Refused(() => this.Check(new FakeRunner { Results = (_, _) => null, Program = new(1, "Mini.cs(1,1): error CS0246: no type", "", false) }, KatTarget.CSharp), "entry 'mini.mixer': the original gives 0 of 357 results: CS0246: no type");

  [Test]
  public void OriginalThatThrows_StopsTheEntry()
    => Refused(() => this.Check(new FakeRunner { Results = (_, cases) => [.. cases.Select(_ => "! DivideByZeroException: zero")] }, KatTarget.CSharp, "mini.throws"), "the original fails on Divide(0): DivideByZeroException: zero");

  [Test]
  public void OriginalThatMissesAPublishedValue_StopsTheEntry()
    => Refused(() => this.Check(new FakeRunner(), KatTarget.CSharp, "mini.wrong-vector"), "the original gives 6 for Sum(010203), the vector expects 7");

  [Test]
  public void EntryOfAnUnknownFixture_AndOfOneNotImported_AreRefused() {
    var harness = this.Harness(new FakeRunner());
    Refused(() => harness.Check(Entry("Mixer", new CSharpCorpusMethod("Sum", [])) with { Fixture = "mini.other" }, []), "names the unknown fixture 'mini.other'");
    var pin = this._manifest.Repositories[0];
    File.Delete(CorpusImporter.FilePath(this._root, pin.Name, pin.Commit, "src/Mini.cs"));
    Refused(() => harness.Check(this.Entry("mini.mixer"), []), "is not imported; run 'polypiler-tooling corpus import --fixture mini.csharp'");
  }

  [Test]
  public void CheckingTwice_StartsFromAnEmptyFolder() {
    var stale = Scratch.Write(this._root, "work/mini.mixer/csharp/stale.txt", "x");
    this.Check(new FakeRunner(), KatTarget.CSharp);
    Assert.That(File.Exists(stale), Is.False);
  }

  // --- the table and the command ---------------------------------------------------------------------------

  private (int ExitCode, string Output, string Error) Run(IProcessRunner runner, params string[] args) {
    using var output = new StringWriter { NewLine = "\n" };
    using var error = new StringWriter { NewLine = "\n" };
    var exitCode = new CSharpCorpusCommand(runner, this._root).Run(args, output, error);
    return (exitCode, output.ToString(), error.ToString());
  }

  [Test]
  public void Report_CountsTheStages_AndHasARowPerEntry() {
    var entry = this.Entry("mini.mixer");
    KatTargetResult Result(string target, KatStage stage, string? reason, int passed, params string[] failures) => new(target, stage, reason, passed, failures);
    CSharpCorpusRow[] rows = [
      new(entry, 1, 3, [Result("csharp", KatStage.Ran, null, 3), Result("rust", KatStage.Refused, "PLY1550: 'a|b'", 0)]),
      new(entry with { Id = "mini.two" }, 0, 3, [Result("csharp", KatStage.Ran, null, 2, "Sum(-): expected 0, got 1"), Result("rust", KatStage.BuildFailed, "E1", 0)])
    ];
    Assert.That(CSharpCorpusReport.Markdown(rows, [KatTarget.CSharp, KatTarget.Rust], "# T\n"), Is.EqualTo("""
      # T

      ## Summary

      | Target | Entries | Translated | Built and run | Every case passes |
      | --- | ---: | ---: | ---: | ---: |
      | csharp | 2 | 2 | 2 | 1 |
      | rust | 2 | 1 | 0 | 0 |

      ## Entries

      | Entry | Class | Methods | Published / all cases | csharp | rust |
      | --- | --- | --- | ---: | --- | --- |
      | `mini.mixer` | `Mixer` | `Sum`, `Invert`, `Blend` | 1 / 3 | 3 / 3 pass | refused: PLY1550: 'a\|b' |
      | `mini.two` | `Mixer` | `Sum`, `Invert`, `Blend` | 0 / 3 | 2 / 3 pass; Sum(-): expected 0, got 1 | does not build: E1 |

      """.ReplaceLineEndings("\n")));
  }

  [Test]
  public void Command_PrintsTheRow_AndWritesTheReport() {
    var report = Path.Combine(this._root, "report.md");
    var work = Path.Combine(this._root, "elsewhere");
    var run = this.Run(new FakeRunner(), "mini.mixer", "mini.mixer", "--targets", "csharp,perl", "--require", "csharp", "--jobs", "2", "--polypiler", "tool", "--work", work, "--report", report);
    Assert.That(run, Is.EqualTo((0, "mini.mixer: 357 cases, 1 published; csharp 357 / 357 pass; perl 357 / 357 pass\n", "")));
    Assert.That(Directory.Exists(Path.Combine(work, "mini.mixer")), Is.True);
    Assert.That(File.ReadAllText(report), Does.StartWith("# C# corpus: mini/csharp\n\nClasses of `mini/csharp` at `0123456789abcdef0123456789abcdef01234567`").And.Contain("corpus csharp mini.mixer --targets csharp,perl --report").And.Contain("| `mini.mixer` |"));
  }

  /// <summary>With <c>--gates</c> the run is evidence (#4575); a translation that leaves none is refused, and without the option nobody asks for it.</summary>
  [Test]
  public void Command_RecordsTheEvidenceItIsAskedFor() {
    string[] line = ["mini.mixer", "--targets", "csharp", "--gates", Path.Combine(this._root, "corpus", "gates"), "--commit", "0123456789abcdef0123456789abcdef01234567"];
    var bare = this.Run(new FakeRunner(), line);
    Assert.That(bare.ExitCode, Is.EqualTo(Polypiler.Tooling.Program.Failure));
    Assert.That(bare.Error, Does.Contain("PLY0026").And.Contain("the translation to csharp left no valid manifest"));
    Assert.That(Directory.Exists(Path.Combine(this._root, "corpus", "gates")), Is.False);

    var run = this.Run(new EvidenceLeavingRunner(new FakeRunner()), line);
    Assert.That((run.ExitCode, run.Error), Is.EqualTo((0, "")));
    var record = Directory.GetFiles(Path.Combine(this._root, "corpus", "gates")).Single();
    Assert.That(Path.GetFileName(record), Does.StartWith("csharp--csharp--net10.0--"));
    Assert.That(File.ReadAllText(record), Does.Contain("\"fixture\": \"mini.mixer\"").And.Contain("\"state\": \"verified\"").And.Contain("\"refused\": []"));
  }

  [TestCase("--all")]
  [TestCase("--repository mini/csharp")]
  public void Selection_OfSeveralEntries_StandsInTheReport(string selection) {
    var list = Path.Combine(this._root, CSharpCorpusList.RepositoryPath);
    var text = File.ReadAllText(list).ReplaceLineEndings("\n");
    // From here on the mini corpus has entries the harness cannot check.
    File.WriteAllText(list, text[..text.IndexOf("  - id: mini.wrong-vector", StringComparison.Ordinal)]);
    var report = Path.Combine(this._root, "report.md");
    var run = this.Run(new FakeRunner(), [.. selection.Split(' '), "--targets", "csharp", "--report", report]);
    Assert.That((run.ExitCode, run.Error), Is.EqualTo((0, "")));
    Assert.That(File.ReadAllText(report), Does.Contain($"corpus csharp {selection} --targets csharp --report").And.Contain("| `mini.mixer` |").And.Contain("| `mini.refused` |"));
  }

  [Test]
  public void RepositoryNoEntryComesFrom_IsReported() {
    var run = this.Run(new FakeRunner(), "--repository", "mini/other");
    Assert.That((run.ExitCode, run.Output), Is.EqualTo((1, "")));
    Assert.That(run.Error, Does.Contain("PLY0026").And.Contain("no entry comes from the repository 'mini/other'"));
  }

  [Test]
  public void EntryOfAnUnknownFixture_ComesFromNoRepository() {
    var list = Path.Combine(this._root, CSharpCorpusList.RepositoryPath);
    File.WriteAllText(list, File.ReadAllText(list).Replace("mini.csharp", "mini.gone"));
    Assert.That(this.Run(new FakeRunner(), "--repository", "mini/csharp").Error, Does.Contain("no entry comes from the repository 'mini/csharp'"));
  }

  [TestCase("Hawkynt/CompressionWorkbench", "docs/corpus/compression.md")]
  [TestCase("Hawkynt/PNGCrushCS", "docs/corpus/images.md")]
  public void ReportOfTheRepository_HasARowForEveryEntry_AndNamesThePin(string repository, string path) {
    var root = PrototypeFixture.RepositoryRoot;
    var manifest = CorpusManifest.Load(Path.Combine(root, CorpusManifest.RepositoryPath));
    var report = File.ReadAllText(Path.Combine(root, path)).ReplaceLineEndings("\n");
    var list = CSharpCorpusList.Load(root);
    var entries = list.Entries.Concat(list.Folders!).Where(entry => manifest.Fixture(entry.Fixture)!.Repository == repository).Select(entry => entry.Id);
    Assert.That(report.Split('\n').Where(line => line.StartsWith("| `", StringComparison.Ordinal)).Select(line => line.Split('`')[1]), Is.EqualTo(entries), $"write it again: polypiler-tooling corpus csharp --repository {repository} --report {path}, and --folders for the whole folders");
    Assert.That(report, Does.Contain($"`{repository}` at `{manifest.Repository(repository)!.Commit}`"));
  }

  /// <summary>#3324, #3333: without <c>--targets</c> every target that has a driver is checked.</summary>
  [Test]
  public void CommandWithoutTargets_ChecksAllSix()
    => Assert.That(this.Run(new FakeRunner(), "mini.mixer").Output, Is.EqualTo("mini.mixer: 357 cases, 1 published; csharp 357 / 357 pass; rust 357 / 357 pass; python 357 / 357 pass; perl 357 / 357 pass; go 357 / 357 pass; cpp 357 / 357 pass; jvm 357 / 357 pass\n"));

  [Test]
  public void RequiredTargetThatFails_FailsTheCommand_AndAnotherDoesNot() {
    FakeRunner Failing() => new() { Translation = new(3, "", "a: error PLY1002: no", false) };
    Assert.That(this.Run(Failing(), "mini.mixer").ExitCode, Is.Zero);
    var required = this.Run(Failing(), "mini.mixer", "--require", "rust");
    Assert.That((required.ExitCode, required.Error), Is.EqualTo((1, "polypiler-tooling: mini.mixer does not pass every case on every required target\n")));
  }

  [Test]
  public void EntriesThatCannotBeChecked_AreAllReported_AfterTheOthersAreDone() {
    var run = this.Run(new FakeRunner { Results = (_, cases) => [.. cases.Select(line => line.StartsWith("Divide", StringComparison.Ordinal) ? "! zero" : FakeRunner.Answer(line))] }, "--all");
    Assert.That(run.ExitCode, Is.EqualTo(1));
    Assert.That(run.Output, Does.Contain("mini.mixer: ").And.Contain("mini.refused: "));
    Assert.That(run.Error, Does.Contain("entry 'mini.wrong-vector'").And.Contain("entry 'mini.throws'"));
  }

  [Test]
  public void UnknownEntry_IsReported() {
    var run = this.Run(new FakeRunner(), "mini.other");
    Assert.That((run.ExitCode, run.Error), Is.EqualTo((1, run.Error)));
    Assert.That(run.Error, Does.Contain("PLY0026").And.Contain("there is no entry 'mini.other'"));
  }

  [TestCase("", "needs one of the entries to check, '--all', '--folders' and '--repository'")]
  [TestCase("--all mini.mixer", "needs one of the entries to check, '--all', '--folders' and '--repository'")]
  [TestCase("--all --repository mini/csharp", "needs one of the entries to check, '--all', '--folders' and '--repository'")]
  [TestCase("mini.mixer --repository mini/csharp", "needs one of the entries to check, '--all', '--folders' and '--repository'")]
  [TestCase("--repository", "option '--repository' requires a value")]
  [TestCase("--all --what", "unknown option '--what'")]
  [TestCase("--all --targets", "option '--targets' requires a value")]
  [TestCase("--all --targets csharp,cobol", "unknown target 'cobol'")]
  [TestCase("--all --targets powerbasic", "unknown target 'powerbasic'")]
  [TestCase("--all --targets csharp --require rust", "the required target 'rust' is not checked")]
  [TestCase("--all --gates g --commit abc", "'--gates' needs the commit the run is of, 40 lower-case hexadecimal digits: '--commit <sha>' or GITHUB_SHA")]
  [TestCase("--all --commit abc", "'--commit' names the commit of the records of '--gates', which is not given")]
  [TestCase("--all --jobs 0", "--jobs needs a number of at least 1, not '0'")]
  [TestCase("--all --jobs two", "--jobs needs a number of at least 1, not 'two'")]
  public void CommandLine_ThatIsWrong_IsRefused(string line, string reason) {
    var run = this.Run(new FakeRunner(), line.Split(' ', StringSplitOptions.RemoveEmptyEntries));
    Assert.That((run.ExitCode, run.Output), Is.EqualTo((2, "")));
    Assert.That(run.Error, Does.Contain(reason));
  }

}
