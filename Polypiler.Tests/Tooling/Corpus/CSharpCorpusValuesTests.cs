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
/// Entries of the C# corpus that list the values of a parameter and the types a class uses (#3858),
/// with a runner that stands in for polypiler and the toolchains: the combinations, the streams an
/// encoder makes with the values of its decoder, the types cut with a class, and everything refused.
/// </summary>
[TestFixture]
public sealed class CSharpCorpusValuesTests {

  private string _root = "";
  private CorpusManifest _manifest = null!;

  [SetUp]
  public void CreateRoot() {
    this._root = Scratch.Create("polypiler-corpus-csharp-");
    this._manifest = CSharpMiniCorpus.Create(this._root);
  }

  [TearDown]
  public void DeleteRoot() => Scratch.Delete(this._root);

  /// <summary>Answers every call of <c>Pack</c> with its marker and its bytes, and <c>Unpack</c> with the bytes behind the marker.</summary>
  private sealed class MarkedRunner : IProcessRunner {

    public ProcessResult Run(IReadOnlyList<string> argv, TimeSpan timeout) {
      if (argv.Contains("translate")) {
        Directory.CreateDirectory(argv[argv.ToList().IndexOf("--output") + 1]);
        return new(0, "", "", false);
      }

      var folder = Path.GetDirectoryName(argv.First(argument => argument.EndsWith("Driver.csproj", StringComparison.Ordinal)))!;
      File.WriteAllLines(Path.Combine(folder, CSharpCorpusDriver.Results), File.ReadAllLines(Path.Combine(folder, CSharpCorpusDriver.Cases)).Select(line => line.Split(' ')).Select(Answer));
      return new(0, "", "", false);
    }

    private static string Answer(string[] part) => part[0] == "Pack" ? $"{int.Parse(part[2]):x2}{part[1].TrimStart('-')}" : part[1].Length == 2 ? "-" : part[1].TrimStart('-') is { Length: > 2 } data ? data[2..] : "-";

  }

  private static Dictionary<string, IReadOnlyList<string>> Values(params (string Name, string[] Texts)[] values) => values.ToDictionary(value => value.Name, value => (IReadOnlyList<string>)value.Texts);

  private static CSharpCorpusSignature Signature(params (string Type, string Name)[] parameters) => new("M", [.. parameters.Select(parameter => parameter.Type)], "int") { Names = [.. parameters.Select(parameter => parameter.Name)] };

  private static CSharpCorpusEntry Entry(string type, IReadOnlyList<string>? uses, params CSharpCorpusMethod[] methods) => new("e", "mini.csharp", type, methods, uses);

  private static IReadOnlyList<CSharpCorpusCase> Cases(CSharpCorpusMethod method, CSharpCorpusSignature signature, params CSharpCorpusStream[] streams)
    => CSharpCorpusCases.Of(Entry("A", null, method), [signature], streams.Length == 0 ? null : new Dictionary<string, IReadOnlyList<CSharpCorpusStream>> { ["M"] = streams });

  private static void Refused(Action action, string reason) {
    var exception = Assert.Throws<CorpusException>(() => action());
    Assert.That(exception!.Diagnostics.Single().Code, Is.EqualTo(CorpusDiagnostics.ManifestInvalid));
    Assert.That(exception.Message, Does.Contain(reason));
  }

  // --- the list ----------------------------------------------------------------------------------------

  [Test]
  public void List_ReadsValuesAndUses_AndLeavesThemOutOtherwise() {
    var entries = CSharpCorpusList.Load(this._root).Entries;
    var marked = entries.Single(entry => entry.Id == "mini.marked");
    Assert.That(marked.Uses, Is.EqualTo(new[] { "Runs" }));
    Assert.That(marked.Methods.Select(method => method.Values!["marker"]), Is.All.EqualTo(new[] { "0", "0xFF" }));
    var mixer = entries.Single(entry => entry.Id == "mini.mixer");
    Assert.That((mixer.Uses, mixer.Methods[0].Values), Is.EqualTo(((IReadOnlyList<string>?)null, (IReadOnlyDictionary<string, IReadOnlyList<string>>?)null)));
  }

  // --- the inputs --------------------------------------------------------------------------------------

  /// <summary>Test design 1: every listed value meets every generated input, and nothing else is given for its parameter.</summary>
  [Test]
  public void ListedValue_MeetsEveryGeneratedInput() {
    var made = Cases(new("M", [], Values: Values(("size", ["32", "0x40"]))), Signature((CSharpCorpusSource.Span, "data"), ("int", "size")));
    var spans = CSharpCorpusCases.Spans();
    Assert.That(made.Select(checking => checking.Line), Is.EqualTo(new[] { "32", "64" }.SelectMany(size => spans.Select(span => $"M {span} {size}"))));
  }

  [Test]
  public void ListedValues_OfSeveralParameters_AreCombined() {
    var made = Cases(new("M", [], Values: Values(("b", ["3", "4"]), ("a", ["0102", ""]))), Signature((CSharpCorpusSource.Span, "a"), ("byte", "b")));
    Assert.That(made.Select(checking => checking.Line), Is.EqualTo(new[] { "M 0102 3", "M - 3", "M 0102 4", "M - 4" }));
  }

  [Test]
  public void PublishedValue_MayHaveAnotherValueThanTheListed() {
    var vector = new CSharpCorpusVector(["7"], "1", "s");
    Assert.That(Cases(new("M", [vector], Values: Values(("a", ["1"]))), Signature(("int", "a"))).Select(checking => checking.Line), Is.EqualTo(new[] { "M 7", "M 1" }));
  }

  [TestCase("other", "1", "M has no parameter 'other'")]
  [TestCase("a", "", "M lists no value for 'a'")]
  [TestCase("a", "256", "M lists '256' for 'a', which is no byte")]
  [TestCase("a", "x", "M lists 'x' for 'a', which is no byte")]
  public void ListedValue_ThatDoesNotFit_IsRefused(string name, string texts, string reason)
    => Refused(() => Cases(new("M", [], Values: Values((name, texts.Split(',', StringSplitOptions.RemoveEmptyEntries)))), Signature(("byte", "a"))), reason);

  /// <summary>Test design 3: a stream goes to the decoder with the value it was made with; a value the encoder does not take goes with every stream.</summary>
  [Test]
  public void Stream_IsDecoded_WithTheValuesItWasMadeWith() {
    CSharpCorpusStream Stream(string data, string marker) => new(data, 3) { Values = new Dictionary<string, string> { ["marker"] = marker } };
    var method = new CSharpCorpusMethod("M", [], Values: Values(("marker", ["1", "2"]), ("fast", ["0", "1"])));
    var made = Cases(method, Signature((CSharpCorpusSource.Span, "data"), ("byte", "marker"), ("int", "length"), ("byte", "fast")), Stream("0a", "1"), Stream("0b", "2"));
    Assert.That(made.Select(checking => checking.Line), Is.EqualTo(new[] { "M 0a 1 3 0", "M 0a 1 3 1", "M 0b 2 3 0", "M 0b 2 3 1" }));
  }

  // --- the cut -----------------------------------------------------------------------------------------

  [Test]
  public void Cut_PutsTheUsedTypesBehindTheClass_InItsNamespace() {
    const string first = "using N.Tools; using System.Numerics; namespace N; public static class A { public static int M(int x) => B.F(x); } public static class Unused { }";
    const string second = "using System.Text; namespace N.Tools { using System.Buffers; internal static partial class B { internal static int F(int x) => x; } internal enum K { One } }";
    const string third = "namespace N.Tools; static partial class B { } delegate int D(int x); struct S { }";
    var source = CSharpCorpusSource.Cut(Entry("A", ["B", "K", "D", "S"], new CSharpCorpusMethod("M", [])), first, "MIT", [second, third]);
    Assert.That((source.Namespace, source.Type, source.Methods[0].Names.Single()), Is.EqualTo(("N", "A", "x")));
    Assert.That(source.Text, Does.EndWith("using System.Numerics;\nusing System.Text;\nusing System.Buffers;\n\nnamespace N;\n\npublic static class A { public static int M(int x) => B.F(x); }\n\n"
      + "internal static partial class B { internal static int F(int x) => x; }\n\nstatic partial class B { }\n\ninternal enum K { One }\n\ndelegate int D(int x);\n\nstruct S { }\n"));
    Assert.That(source.Text, Does.Not.Contain("N.Tools").And.Not.Contain("Unused"));
  }

  /// <summary>An alias of a tuple names no namespace, and a file without one takes no using away.</summary>
  [Test]
  public void Cut_KeepsAnAlias_BesideAFileWithoutANamespace() {
    const string text = "using Pair = (int A, int B); namespace N; public static class A { public static int M(int x) => new Pair(x, x).A; }";
    Assert.That(CSharpCorpusSource.Cut(Entry("A", ["B"], new CSharpCorpusMethod("M", [])), text, "MIT", ["enum B { One }"]).Text, Does.Contain("using Pair = (int A, int B);"));
  }

  /// <summary>A class alone keeps the usings of its file, that of a namespace the corpus has too.</summary>
  [Test]
  public void Cut_WithoutUsedTypes_IsNotChangedByTheOtherFiles() {
    const string text = "using N.Tools; namespace N; public static class A { public static int M(int x) => x; }";
    var entry = Entry("A", null, new CSharpCorpusMethod("M", []));
    var alone = CSharpCorpusSource.Cut(entry, text, "MIT").Text;
    Assert.That(CSharpCorpusSource.Cut(entry, text, "MIT", ["namespace N.Tools; class B { }"]).Text, Is.EqualTo(alone));
    Assert.That(alone, Does.Contain("using N.Tools;"));
  }

  [TestCase("public", "C", "no file of the fixture declares the type 'C' it uses")]
  [TestCase("public", "A", "the type 'A' is named twice")]
  [TestCase("public", "B,B", "the type 'B' is named twice")]
  [TestCase("internal", "B", "the used class 'B' is public and 'A' is not: the translation would be named after 'B'")]
  public void UsedType_ThatCannotBeTakenAlong_IsRefused(string access, string uses, string reason)
    => Refused(() => CSharpCorpusSource.Cut(Entry("A", uses.Split(','), new CSharpCorpusMethod("M", [])), access + " static class A { public static int M(int x) => x; } public static class B { }", "MIT"), reason);

  [TestCase("internal static class B { }")]
  [TestCase("public struct B { }")]
  public void InternalClass_MayUseWhatDoesNotNameTheModule(string used)
    => Assert.That(CSharpCorpusSource.Cut(Entry("A", ["B"], new CSharpCorpusMethod("M", [])), "static class A { public static int M(int x) => x; } " + used, "MIT").Text, Does.EndWith(used + "\n"));

  // --- the harness and the report -----------------------------------------------------------------------

  [Test]
  public void Entry_IsChecked_WithTheStreamsOfEveryListedValue() {
    var entry = CSharpCorpusList.Load(this._root).Entries.Single(listed => listed.Id == "mini.marked");
    entry = entry with { Methods = [.. entry.Methods.Select(method => method with { Vectors = [] })] };
    var row = new CSharpCorpusHarness(new MarkedRunner(), ["polypiler"], this._manifest, this._root, Path.Combine(this._root, "work")).Check(entry, [KatTarget.CSharp]);
    Assert.That((row.Targets[0].AllPassed, row.Targets[0].Passed), Is.EqualTo((true, row.Cases)));
    var folder = Path.Combine(this._root, "work", "mini.marked");
    Assert.That(File.ReadAllLines(Path.Combine(folder, "Marked.Pack", CSharpCorpusDriver.Cases)), Has.Length.EqualTo(2 * CSharpCorpusCases.Spans().Count));
    // The one byte 0xFF is among the spans.
    var calls = File.ReadAllLines(Path.Combine(folder, "csharp", CSharpCorpusDriver.Cases));
    Assert.That(new[] { "Pack ff 0", "Pack ff 255", "Unpack 00ff 0 1", "Unpack ffff 255 1", "Unpack 00ff 0 -1" }.Except(calls), Is.Empty);
    Assert.That(calls, Does.Not.Contain("Unpack 00ff 255 1"));
    Assert.That(File.ReadAllText(Path.Combine(folder, "Marked.cs")), Does.Contain("internal static class Runs {"));
    Assert.That(CSharpCorpusReport.Markdown([row], [KatTarget.CSharp], "# T"), Does.Contain("| `mini.marked` | `Marked` with `Runs` | `Pack`, `Unpack` |"));
  }

  /// <summary>Test design 6: the encoder takes a parameter the decoder lists no value for.</summary>
  [Test]
  public void EncoderWithAParameterTheDecoderDoesNotList_IsRefused() {
    var decoder = new CSharpCorpusMethod("Decode", [], true, "Marked.Pack");
    Refused(() => new CSharpCorpusHarness(new MarkedRunner(), ["polypiler"], this._manifest, this._root, Path.Combine(this._root, "work")).Check(Entry("Pairs", null, decoder), [KatTarget.CSharp]),
      "names the encoder 'Marked.Pack', which does not make byte[] of ReadOnlySpan<byte> and parameters whose values Decode lists");
  }

}
