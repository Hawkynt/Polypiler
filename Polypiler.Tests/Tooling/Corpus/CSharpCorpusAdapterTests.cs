using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Tooling.Cipher;
using Polypiler.Tooling.Corpus;
using Polypiler.Tooling.Toolchains;

namespace Polypiler.Tests.Tooling.Corpus;

/// <summary>
/// Entries of the C# corpus that call their classes through an adapter written in C# (#4042): where it
/// stands, what is compiled and translated with it, and everything refused.
/// </summary>
[TestFixture]
public sealed class CSharpCorpusAdapterTests {

  private const string Members = "public static int One(ReadOnlySpan<byte> data) => A.F(data.Length);";
  private const string InN = "namespace N;\npublic static class A { public static int F(int i) => i; }";

  private string _root = "";
  private CorpusManifest _manifest = null!;

  [SetUp]
  public void CreateRoot() {
    this._root = Scratch.Create("polypiler-corpus-csharp-");
    this._manifest = CSharpMiniCorpus.Create(this._root);
  }

  [TearDown]
  public void DeleteRoot() => Scratch.Delete(this._root);

  /// <summary>Keeps what is compiled and translated; <c>Encode</c> gives its bytes behind a marker, <c>Decode</c> the bytes behind it.</summary>
  private sealed class KeepingRunner : IProcessRunner {

    public string Translated { get; private set; } = "";

    public List<string> Projects { get; } = [];

    public ProcessResult Run(IReadOnlyList<string> argv, TimeSpan timeout) {
      if (argv.Contains("translate")) {
        this.Translated = File.ReadAllText(argv[argv.ToList().IndexOf("translate") + 1]);
        Directory.CreateDirectory(argv[argv.ToList().IndexOf("--output") + 1]);
        return new(0, "", "", false);
      }

      var project = argv.First(argument => argument.EndsWith("Driver.csproj", StringComparison.Ordinal));
      this.Projects.Add(File.ReadAllText(project));
      var folder = Path.GetDirectoryName(project)!;
      File.WriteAllLines(Path.Combine(folder, CSharpCorpusDriver.Results), File.ReadAllLines(Path.Combine(folder, CSharpCorpusDriver.Cases)).Select(line => line.Split(' ')).Select(Answer));
      return new(0, "", "", false);
    }

    private static string Answer(string[] part) => part[0] == "Encode" ? "aa" + part[1].TrimStart('-') : part[1].Length > 2 ? part[1][2..] : "-";

  }

  private static CSharpCorpusEntry Entry(string type = "Host", IReadOnlyList<string>? uses = null) => new("e", "mini.csharp", type, [new("One", [])], uses);

  private static void Refused(TestDelegate action, string reason) {
    var exception = Assert.Throws<CorpusException>(action);
    Assert.That(exception!.Diagnostics.Single().Code, Is.EqualTo(CorpusDiagnostics.ManifestInvalid));
    Assert.That(exception.Message, Does.Contain(reason));
  }

  // --- the list ----------------------------------------------------------------------------------------

  /// <summary>Test design 3: an entry without an adapter has none.</summary>
  [Test]
  public void List_ReadsTheAdapter_AndLeavesItOutOtherwise() {
    var entries = CSharpCorpusList.Load(this._root).Entries;
    Assert.That(entries.Single(entry => entry.Id == "mini.adapted").Adapter, Does.StartWith("public static byte[] Encode("));
    Assert.That(entries.Where(entry => entry.Id is not ("mini.adapted" or "mini.decoder")).Select(entry => entry.Adapter), Is.All.Null);
  }

  // --- the file of the adapter -------------------------------------------------------------------------

  /// <summary>Test design 2: the adapter stands in the first namespace and sees each other one once.</summary>
  [TestCase("namespace N;\nclass A;", "namespace N;\npublic static class Host {\n")]
  [TestCase("namespace N;\nclass A;|namespace N;\nclass B;", "namespace N;\npublic static class Host {\n")]
  [TestCase("namespace N;\nclass A;|namespace M { class B; }|namespace M;\nclass C;", "using M;\nnamespace N;\npublic static class Host {\n")]
  [TestCase("class A;", "public static class Host {\n")]
  [TestCase("class A;|namespace M;\nclass B;", "using M;\npublic static class Host {\n")]
  [TestCase("namespace N;\nclass A;|class B;", "namespace N;\npublic static class Host {\n")]
  public void Adapter_StandsInTheNamespaceOfTheFirstFile(string files, string start)
    => Assert.That(CSharpCorpusSource.Adapter(Entry(), Members + "\n", files.Split('|')), Is.EqualTo($"{start}{Members}\n}}\n"));

  [Test]
  public void Adapter_IsCutInFrontOfTheTypesItUses() {
    var file = CSharpCorpusSource.Adapter(Entry(), Members, [InN]);
    var source = CSharpCorpusSource.Cut(Entry(uses: ["A"]), file, "MIT", [InN]);
    Assert.That((source.Namespace, source.Type, source.Methods.Single().Name), Is.EqualTo(("N", "Host", "One")));
    Assert.That(source.Text, Does.Match(@"(?s)namespace N;\s+public static class Host \{.*public static class A \{"));
  }

  /// <summary>A public method the entry does not list is compiled with the original only (#4221); what the listed ones share is translated.</summary>
  [Test]
  public void Adapter_IsCutWithoutThePublicMethodsTheEntryDoesNotList() {
    const string members = $"{Members}\npublic static byte[] Two(ReadOnlySpan<byte> data) => B.G(data);\nprivate static int Shared() => 1;\npublic const int Kept = 2;";
    var file = CSharpCorpusSource.Adapter(Entry(), members, [InN]);
    var entry = Entry(uses: ["A"]) with { Adapter = members };
    Assert.That(CSharpCorpusSource.Cut(entry, file, "MIT", [InN]).Text, Does.Contain("int One(").And.Contain("int Shared(").And.Contain("Kept").And.Not.Contain("Two("));
    Assert.That(CSharpCorpusSource.Cut(entry with { Adapter = null }, file, "MIT", [InN]).Text, Does.Contain("Two("), "an upstream class stays whole");
  }

  /// <summary>The types stand in one namespace, so a name that goes through one of the others loses it (#4221).</summary>
  [TestCase("M.N.B.G()", "return B.G()")]
  [TestCase("N.B.G()", "return B.G()")]
  [TestCase("new N.B().H", "return new B().H")]
  [TestCase("N.C.G()", "return N.C.G()")]
  [TestCase("O.B.G()", "return O.B.G()")]
  [TestCase("x.N.B", "return x.N.B")]
  [TestCase("x.B.G()", "return x.B.G()")]
  public void Cut_TakesTheNamespacesOfTheFixtureOutOfNames(string written, string expected) {
    var type = $"namespace M;\npublic static class Host {{ public static int One(int x) {{ return {written}; }} }}";
    var cut = CSharpCorpusSource.Cut(Entry(uses: ["B"]), type, "MIT", ["namespace M.N;\npublic class B;", "public class C;"]);
    Assert.That(cut.Text, Does.Contain($"{expected};"));
  }

  /// <summary>Test design 5.</summary>
  [TestCase("A", Members, "the adapter 'A' has the name of a type of the fixture")]
  [TestCase("Host", "public static int One( => 1;", "the adapter 'Host' is no C#: ")]
  [TestCase("Host", "} public static class Other {", "the adapter 'Host' declares something outside its class")]
  public void Adapter_ThatIsNoClassOfItsOwn_IsRefused(string type, string members, string reason)
    => Refused(() => CSharpCorpusSource.Adapter(Entry(type), members, [InN]), reason);

  // --- the harness -------------------------------------------------------------------------------------

  /// <summary>Test design 1 and 4: the original is the upstream file and the adapter, the translation the adapter and the used types, and the adapter's own encoder makes the streams.</summary>
  [Test]
  public void Check_CompilesTheAdapterWithTheOriginal_AndTranslatesItWithTheUsedTypes() {
    var runner = new KeepingRunner();
    var entry = CSharpCorpusList.Load(this._root).Entries.Single(candidate => candidate.Id == "mini.adapted");
    entry = entry with { Methods = [.. entry.Methods.Select(method => method with { Vectors = [] })] };
    var work = Path.Combine(this._root, "work");
    var row = new CSharpCorpusHarness(runner, ["polypiler"], this._manifest, this._root, work).Check(entry, [new("csharp", "csharp", null)]);
    Assert.That(row.Targets.Single().AllPassed, Is.True);
    Assert.That(File.ReadAllText(Path.Combine(work, "mini.adapted", "adapter", "Steps.cs")), Does.Contain("public static class Steps {"));
    Assert.That(runner.Projects, Has.Count.EqualTo(3), "the encoder, the original, the translation");
    Assert.That(runner.Projects.Take(2), Is.All.Contains("Steps.cs").And.All.Contains("Mini.cs"));
    Assert.That(runner.Projects[2], Does.Not.Contain("Mini.cs"));
    Assert.That(runner.Translated, Does.Match("(?s)class Steps.*class StepWriter.*class StepReader").And.Not.Contain("class Marked"));
    Assert.That(CSharpCorpusReport.Markdown([row], [new("csharp", "csharp", null)], "# T"), Does.Contain("| adapter `Steps` with `StepWriter`, `StepReader` |"));
  }

}
