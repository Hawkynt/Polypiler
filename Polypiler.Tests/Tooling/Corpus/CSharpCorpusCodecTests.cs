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
/// Codecs in the C# corpus harness (#2944) with a runner that stands in for polypiler and the
/// toolchains: results that are bytes, inputs the original rejects, streams its own encoder makes, whole
/// and damaged, and everything of it that is refused.
/// </summary>
[TestFixture]
public sealed class CSharpCorpusCodecTests {

  private string _root = "";
  private CorpusManifest _manifest = null!;

  [SetUp]
  public void CreateRoot() {
    this._root = Scratch.Create("polypiler-corpus-csharp-");
    this._manifest = CSharpMiniCorpus.Create(this._root);
  }

  [TearDown]
  public void DeleteRoot() => Scratch.Delete(this._root);

  /// <summary>Writes for every program the answers of the codec, changed by the test for the folder it names.</summary>
  private sealed class CodecRunner(Func<string, string, string, string?> change) : IProcessRunner {

    public ProcessResult Run(IReadOnlyList<string> argv, TimeSpan timeout) {
      if (argv.Contains("translate")) {
        var output = Directory.CreateDirectory(argv[argv.ToList().IndexOf("--output") + 1]).FullName;
        File.WriteAllText(Path.Combine(output, "Cargo.toml"), "name = \"pairs\"\n");
        return new(0, "", "", false);
      }

      var folder = Path.GetDirectoryName(argv.First(argument => Path.GetFileName(argument) is "Driver.csproj" or "Cargo.toml" or "driver.py" or "driver.pl"))!;
      var name = Path.GetFileName(folder);
      var lines = File.ReadAllLines(Path.Combine(folder, CSharpCorpusDriver.Cases)).Select(line => (Line: line, Answer: Answer(line))).Select(call => change(name, call.Line, call.Answer) ?? call.Answer);
      File.WriteAllLines(Path.Combine(folder, CSharpCorpusDriver.Results), lines);
      return new(0, "", "", false);
    }

  }

  /// <summary>What the class <c>Pairs</c> of <c>Mini.cs</c> gives, or the line of a driver that caught an exception.</summary>
  private static string Answer(string line) {
    var part = line.Split(' ');
    var data = part[1] == "-" ? [] : Convert.FromHexString(part[1]);
    if (part[0] == "Encode") {
      var made = new List<byte>();
      for (var at = 0; at < data.Length; ++at)
        if (made.Count > 0 && made[^1] == data[at] && made[^2] < 255)
          ++made[^2];
        else
          made.AddRange([1, data[at]]);

      return Hex([.. made]);
    }

    if (part[0] == "Size")
      return $"{data.Where((_, index) => index % 2 == 0).Sum(count => count)}";

    var plain = data.Chunk(2).SelectMany(pair => pair.Length == 2 ? Enumerable.Repeat(pair[1], pair[0]) : throw new InvalidDataException());
    try {
      byte[] decoded = [.. plain];
      return decoded.Length.ToString() == part[2] ? Hex(decoded) : "! InvalidOperationException: length";
    } catch (InvalidDataException) {
      return "! IndexOutOfRangeException: index";
    }
  }

  private static string Hex(byte[] data) => data.Length == 0 ? "-" : Convert.ToHexStringLower(data);

  private static CSharpCorpusEntry Entry(string type, params CSharpCorpusMethod[] methods) => new("e", "mini.csharp", type, methods);

  private CSharpCorpusRow Check(CSharpCorpusEntry entry, KatTarget target, Func<string, string, string, string?>? change = null)
    => new CSharpCorpusHarness(new CodecRunner(change ?? ((_, _, _) => null)), ["polypiler"], this._manifest, this._root, Path.Combine(this._root, "work")).Check(entry, [target]);

  private CSharpCorpusEntry Codec => CSharpCorpusList.Load(this._root).Entries.Single(entry => entry.Id == "mini.codec");

  private static string Text => File.ReadAllText(Path.Combine(PrototypeFixture.RepositoryRoot, CSharpMiniCorpus.Fixture, "Mini.cs"));

  private static void Refused(Action action, string reason) {
    var exception = Assert.Throws<CorpusException>(() => action());
    Assert.That((exception!.Diagnostics.Single().Code, exception.Message), Is.EqualTo((CorpusDiagnostics.ManifestInvalid, exception.Message)));
    Assert.That(exception.Message, Does.Contain(reason));
  }

  // --- the list, the cut and the inputs ---------------------------------------------------------------

  [Test]
  public void List_ReadsWhatACodecStates_AndLeavesItOutOtherwise()
    => Assert.That(this.Codec.Methods.Select(method => (method.Name, method.Throws, method.Decodes)),
      Is.EqualTo(new (string, bool, string?)[] { ("Encode", false, null), ("Decode", true, "Pairs.Encode"), ("Size", false, "Pairs.Encode") }));

  [Test]
  public void Cut_KnowsWhatAMethodReturns()
    => Assert.That(CSharpCorpusSource.Cut(this.Codec, Text, "MIT").Methods.Select(method => method.Returns), Is.EqualTo(new[] { "byte[]", "byte[]", "int" }));

  private static IReadOnlyList<CSharpCorpusCase> Cases(CSharpCorpusMethod method, string returns, IReadOnlyDictionary<string, IReadOnlyList<CSharpCorpusStream>>? streams, params string[] parameters)
    => CSharpCorpusCases.Of(Entry("A", method), [new(method.Name, parameters, returns)], streams);

  /// <summary>Test design 5: sequences a codec finds matches in, the same on every run.</summary>
  [Test]
  public void Spans_HoldSequencesWithRepetitions() {
    string[] Spans() => [.. Cases(new("M", []), "int", null, CSharpCorpusSource.Span).Select(checking => checking.Arguments[0])];
    var spans = Spans();
    var few = spans.Where(span => span.Length >= 32 && Convert.FromHexString(span).All(value => value >> 4 == 4)).ToList();
    Assert.That(few.Select(span => span.Length / 2), Is.EquivalentTo(new[] { 16, 64, 256, 1024, 5553, 65536 }));
    // Eight random bytes hardly ever occur twice; here most of them do.
    var longest = Convert.FromHexString(few[^1]);
    Assert.That(Enumerable.Range(0, longest.Length - 7).Select(at => BitConverter.ToUInt64(longest, at)).Distinct().Count(), Is.LessThan(longest.Length / 2));
    Assert.That(Spans(), Is.EqualTo(spans));
  }

  /// <summary>Test design 4: only a stream of 1 to 1024 bytes of input is damaged.</summary>
  [TestCase(0, 1)]
  [TestCase(1, 6)]
  [TestCase(1024, 6)]
  [TestCase(1025, 1)]
  public void Streams_AreDamaged_WhenShort(int length, int cases) {
    var streams = new Dictionary<string, IReadOnlyList<CSharpCorpusStream>> { ["M"] = [new("0a0b", length)] };
    var made = Cases(new("M", [], true, "A.B"), "byte[]", streams, CSharpCorpusSource.Span, "int").Select(checking => checking.Line).ToList();
    string[] all = [$"M 0a0b {length}", $"M 0a {length}", $"M ea0b {length}", $"M 0a0b {length - 1}", $"M 0a0b {length + 1}", "M 0a0b -1"];
    Assert.That(made, Is.EqualTo(all[..cases]));
  }

  /// <summary>Test design 7: a decoder without a length, a stream of one byte and one that may not throw.</summary>
  [Test]
  public void Streams_GoToADecoderWithoutALength_AndWholeToOneThatDoesNotThrow() {
    var streams = new Dictionary<string, IReadOnlyList<CSharpCorpusStream>> { ["M"] = [new("0a", 3)] };
    Assert.That(Cases(new("M", [], true, "A.B"), "byte[]", streams, CSharpCorpusSource.Span).Select(checking => checking.Line), Is.EqualTo(new[] { "M 0a", "M -", "M ea" }));
    Assert.That(Cases(new("M", [], false, "A.B"), "byte[]", streams, CSharpCorpusSource.Span, "int").Select(checking => checking.Line), Is.EqualTo(new[] { "M 0a 3" }));
  }

  [Test]
  public void PublishedValues_OfBytes_AreWrittenAsTheDriversWriteThem() {
    CSharpCorpusVector[] vectors = [new(["01"], "0AFF", "s"), new(["01"], "", "s"), new(["01"], "throws", "s")];
    Assert.That(Cases(new("M", vectors, true), "byte[]", null, CSharpCorpusSource.Span).Take(3).Select(checking => checking.Published), Is.EqualTo(new[] { "0aff", "-", "!" }));
  }

  [TestCase("byte[]", "123", false, "expects '123', which is neither bytes nor 'throws'")]
  [TestCase("byte[]", "zz", true, "expects 'zz', which is neither bytes nor 'throws'")]
  [TestCase("byte[]", "throws", false, "expects 'throws' of a method that is not listed with 'throws: true'")]
  [TestCase("int", "throws", false, "expects 'throws' of a method that is not listed with 'throws: true'")]
  public void PublishedValue_ThatIsNone_IsRefused(string returns, string expected, bool throws, string reason)
    => Refused(() => Cases(new("M", [new(["01"], expected, "s")], throws), returns, null, CSharpCorpusSource.Span), reason);

  // --- the drivers --------------------------------------------------------------------------------------

  [Test]
  public void Drivers_WriteBytesInHexadecimal() {
    var source = CSharpCorpusSource.Cut(this.Codec, Text, "MIT");
    Assert.That(CSharpCorpusDriver.CSharp(source), Does.Contain("""  "Encode" => Hex(global::Mini.Corpus.Pairs.Encode(Bytes(part[1]))),""")
      .And.Contain("""  "Size" => global::Mini.Corpus.Pairs.Size(Bytes(part[1])).ToString(CultureInfo.InvariantCulture),"""));
    Assert.That(CSharpCorpusDriver.Rust(source), Does.Contain("""        "Encode" => hex(&translation::pairs::encode(&bytes(part[1]))),"""));
    Assert.That(CSharpCorpusDriver.Python(source), Does.Contain("""    "Encode": lambda part: hexadecimal(translation.encode(view(part[1]))),"""));
    Assert.That(CSharpCorpusDriver.Perl(source), Does.Contain("""    'Encode' => sub { my @part = @_; hexadecimal(Pairs::encode(view($part[1]))) },"""));
  }

  // --- the comparison -----------------------------------------------------------------------------------

  private static IEnumerable<KatTarget> Targets => [KatTarget.CSharp, KatTarget.Rust, KatTarget.Python, KatTarget.Perl];

  [TestCaseSource(nameof(Targets))]
  public void SameBytesAndSameRejections_Pass_WhateverTheErrorIs(KatTarget target) {
    var row = this.Check(this.Codec, target, (folder, _, answer) => folder != "original" && answer.StartsWith('!') ? "! another error" : null);
    Assert.That((row.Vectors, row.Targets[0].AllPassed, row.Targets[0].Passed), Is.EqualTo((4, true, row.Cases)));
    // The one byte 0xFF is among the spans: its stream whole, damaged, and with other lengths.
    string[] ofOne = ["Decode 01ff 1", "Decode 01 1", "Decode e1ff 1", "Decode 01ff 0", "Decode 01ff 2", "Decode 01ff -1", "Size 01ff"];
    var calls = File.ReadAllLines(Path.Combine(this._root, "work", "mini.codec", target.Name, CSharpCorpusDriver.Cases));
    Assert.That(ofOne.Except(calls), Is.Empty);
    Assert.That(calls.Contains("Size 01"), Is.False);
  }

  /// <summary>Test design 6 and 8: what differs is named, and a crash of the program is no rejection.</summary>
  [TestCase("Encode 070707", "0308", "Encode(070707): expected 0307, got 0308")]
  [TestCase("Encode 070707", "! panicked", "Encode(070707): expected 0307, got ! panicked")]
  [TestCase("Decode 03 3", "070707", "Decode(03, 3): expected ! IndexOutOfRangeException: index, got 070707")]
  [TestCase("Decode 03 3", "? TypeError: int", "Decode(03, 3): expected ! IndexOutOfRangeException: index, got ? TypeError: int")]
  public void DifferentOutcome_Fails(string call, string given, string failure) {
    var result = this.Check(this.Codec, KatTarget.Rust, (folder, line, _) => folder == "rust" && line == call ? given : null).Targets[0];
    Assert.That((result.AllPassed, result.Failures), Is.EqualTo((false, result.Failures)));
    Assert.That(result.Failures, Is.EqualTo(new[] { failure }));
  }

  [TestCase("x", "expected byte 25 of 256 to be 01, got 78")]
  [TestCase("cut", "expected byte 25 of 256 to be 01, got the end")]
  [TestCase("more", "expected the end after byte 256, got 78")]
  [TestCase("throws", "! panicked")]
  public void DifferenceInALongResult_NamesTheFirstByte(string kind, string failure) {
    var entry = this.Codec;
    var plain = string.Concat(Enumerable.Range(0, 128).Select(value => $"{value:x2}"));
    entry = entry with { Methods = [entry.Methods[0] with { Vectors = [new([plain], Answer($"Encode {plain}"), "s")] }] };
    var result = this.Check(entry, KatTarget.Rust, (folder, line, answer) => folder != "rust" || line != $"Encode {plain}" ? null : kind switch {
      "x" => $"{answer[..48]}78{answer[50..]}",
      "cut" => answer[..48],
      "more" => answer + "78",
      _ => "! panicked"
    }).Targets[0];
    Assert.That(result.Failures.Single(), Does.EndWith(failure).And.Length.LessThan(200));
  }

  // --- what is refused -----------------------------------------------------------------------------------

  [TestCase("Encode", "names the encoder 'Encode', which is not <Type>.<Method>")]
  [TestCase("Pairs.", "names the encoder 'Pairs.', which is not <Type>.<Method>")]
  [TestCase(".Encode", "names the encoder '.Encode', which is not <Type>.<Method>")]
  [TestCase("Other.Encode", "names the encoder 'Other.Encode', whose class no file of 'mini.csharp' declares")]
  [TestCase("Pairs.Nothing", "Pairs.Nothing is not declared")]
  [TestCase("Pairs.Size", "names the encoder 'Pairs.Size', which does not make byte[] of ReadOnlySpan<byte>")]
  [TestCase("Pairs.Decode", "names the encoder 'Pairs.Decode', which does not make byte[] of ReadOnlySpan<byte>")]
  public void Encoder_ThatIsNone_IsRefused(string encoder, string reason)
    => Refused(() => this.Check(Entry("Pairs", new CSharpCorpusMethod("Size", [], false, encoder)), KatTarget.CSharp), reason);

  [TestCase("Mixer", "Blend")]
  [TestCase("Mixer", "Invert")]
  public void Decoder_ThatTakesNoStream_IsRefused(string type, string method)
    => Refused(() => this.Check(Entry(type, new CSharpCorpusMethod(method, [], false, "Pairs.Encode")), KatTarget.CSharp), $"{type}.{method} takes no stream: a decoder has the parameters ReadOnlySpan<byte> and, where it takes the decoded length, int");

  [Test]
  public void EncoderThatThrows_StopsTheEntry()
    => Refused(() => this.Check(this.Codec, KatTarget.CSharp, (folder, _, _) => folder == "Pairs.Encode" ? "! Exception: no" : null), "the original fails on Encode(-): Exception: no");

  [Test]
  public void OriginalThatThrowsUnlisted_OrAlways_StopsTheEntry() {
    Refused(() => this.Check(this.Codec, KatTarget.CSharp, (_, line, _) => line.StartsWith("Size", StringComparison.Ordinal) ? "! Exception: no" : null), "the original fails on Size(-): Exception: no");
    var always = Entry("Pairs", new CSharpCorpusMethod("Encode", [], true));
    Refused(() => this.Check(always, KatTarget.CSharp, (_, _, _) => "! Exception: no"), "the original returns for no input of Encode");
  }

  [Test]
  public void OriginalThatAcceptsAPublishedRejection_StopsTheEntry()
    => Refused(() => this.Check(this.Codec, KatTarget.CSharp, (_, line, _) => line == "Decode 03 3" ? "070707" : null), "the original gives 070707 for Decode(03, 3), the vector expects throws");

}
