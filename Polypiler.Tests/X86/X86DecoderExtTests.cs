using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.X86;
using Polypiler.Tooling.Fuzz;

namespace Polypiler.Tests.X86;

/// <summary>The string, bit and BMI groups of the protected32 decoder and their CPU-feature gating (#933).</summary>
[TestFixture]
public sealed class X86DecoderExtTests {

  private const X86Features All = X86Features.Popcnt | X86Features.Lzcnt | X86Features.Bmi1 | X86Features.Bmi2 | X86Features.Movbe;

  private readonly X86Decoder _decoder = new();

  private X86DecodeResult Decode(string hex, X86Features features = X86Features.None)
    => this._decoder.Decode(X86DecoderTests.Bytes(hex), 0x00401000, X86Mode.Protected32, features);

  private X86Instruction Decoded(string hex, X86Features features = X86Features.None) {
    var result = this.Decode(hex, features);
    Assert.That(result.Diagnostics, Is.Empty, hex);
    return result.Instruction!;
  }

  [TestCase("A4", "movsb", RepeatPrefix.None)]
  [TestCase("A5", "movsd", RepeatPrefix.None)]
  [TestCase("66 A5", "movsw", RepeatPrefix.None)]
  [TestCase("AA", "stosb", RepeatPrefix.None)]
  [TestCase("AB", "stosd", RepeatPrefix.None)]
  [TestCase("AC", "lodsb", RepeatPrefix.None)]
  [TestCase("A6", "cmpsb", RepeatPrefix.None)]
  [TestCase("AE", "scasb", RepeatPrefix.None)]
  [TestCase("F3 A4", "rep movsb", RepeatPrefix.Rep)]
  [TestCase("F3 A5", "rep movsd", RepeatPrefix.Rep)]
  [TestCase("F3 66 A5", "rep movsw", RepeatPrefix.Rep)]
  [TestCase("F3 AA", "rep stosb", RepeatPrefix.Rep)]
  [TestCase("F3 AB", "rep stosd", RepeatPrefix.Rep)]
  [TestCase("F3 AC", "rep lodsb", RepeatPrefix.Rep)]
  [TestCase("F3 A6", "repe cmpsb", RepeatPrefix.RepE)]
  [TestCase("F3 AE", "repe scasb", RepeatPrefix.RepE)]
  [TestCase("F2 A4", "repne movsb", RepeatPrefix.RepNE)]
  [TestCase("F2 A6", "repne cmpsb", RepeatPrefix.RepNE)]
  [TestCase("F2 AE", "repne scasb", RepeatPrefix.RepNE)]
  public void StringInstructionsCarryTheirRepeatKind(string hex, string text, RepeatPrefix repeat) {
    var instruction = this.Decoded(hex);
    Assert.That((instruction.ToString(), instruction.Repeat, instruction.Group, instruction.Length),
      Is.EqualTo((text, repeat, "string", X86DecoderTests.Bytes(hex).Length)));
    Assert.That(instruction.Operands.OfType<X86Operand.Memory>().Select(memory => memory.Base), Is.SubsetOf(new[] { "esi", "edi" }));
  }

  [Test]
  public void ARepeatPrefixOnAnotherInstructionIsNoRepeat() {
    Assert.That(this.Decoded("F3 0F BD C1").Repeat, Is.EqualTo(RepeatPrefix.None));
    Assert.That(this.Decoded("01 D8").Repeat, Is.EqualTo(RepeatPrefix.None));
  }

  [Test]
  public void AnOverriddenStringOperandIsSpelledOut()
    => Assert.That(this.Decoded("2E A4").ToString(), Is.EqualTo("movsb byte [es:edi], byte [cs:esi]"));

  [TestCase("0F C8", "bswap eax")]
  [TestCase("0F BC C1", "bsf eax, ecx")]
  [TestCase("0F BD C1", "bsr eax, ecx")]
  [TestCase("0F A3 C8", "bt eax, ecx")]
  [TestCase("0F AB C8", "bts eax, ecx")]
  [TestCase("0F B3 C8", "btr eax, ecx")]
  [TestCase("0F BB C8", "btc eax, ecx")]
  [TestCase("0F BA E0 00", "bt eax, 0x00")]
  [TestCase("0F BA E0 1F", "bt eax, 0x1F")]
  [TestCase("0F BA E0 20", "bt eax, 0x20")]
  [TestCase("0F BA 20 07", "bt dword [eax], 0x07")]
  public void BitInstructionsNeedNoFeature(string hex, string text) {
    var instruction = this.Decoded(hex);
    Assert.That((instruction.ToString(), instruction.Group, instruction.RequiredFeature), Is.EqualTo((text, "bit", X86Features.None)));
  }

  [TestCase("F3 0F BD C1", X86Features.Lzcnt, "lzcnt eax, ecx", "bsr eax, ecx")]
  [TestCase("F3 0F BC C1", X86Features.Bmi1, "tzcnt eax, ecx", "bsf eax, ecx")]
  public void TheF3FormsDependOnTheirFeature(string hex, X86Features feature, string with, string without) {
    var enabled = this.Decoded(hex, feature);
    Assert.That((enabled.ToString(), enabled.Length, enabled.RequiredFeature, enabled.Prefixes.RepeatIgnored), Is.EqualTo((with, 4, feature, false)));
    var plain = this.Decoded(hex, All & ~feature);
    Assert.That((plain.ToString(), plain.Length, plain.RequiredFeature, plain.Prefixes.RepeatIgnored), Is.EqualTo((without, 4, X86Features.None, true)));
    Assert.That(plain.Bytes, Is.EqualTo(X86DecoderTests.Bytes(hex)));
  }

  [TestCase("C4 E2 60 F2 C1", X86Features.Bmi1, "andn eax, ebx, ecx")]
  [TestCase("C4 E2 70 F7 C3", X86Features.Bmi1, "bextr eax, ebx, ecx")]
  [TestCase("C4 E2 78 F3 D9", X86Features.Bmi1, "blsi eax, ecx")]
  [TestCase("C4 E2 78 F3 D1", X86Features.Bmi1, "blsmsk eax, ecx")]
  [TestCase("C4 E2 78 F3 C9", X86Features.Bmi1, "blsr eax, ecx")]
  [TestCase("C4 E2 70 F5 C3", X86Features.Bmi2, "bzhi eax, ebx, ecx")]
  [TestCase("C4 E2 63 F5 C1", X86Features.Bmi2, "pdep eax, ebx, ecx")]
  [TestCase("C4 E2 62 F5 C1", X86Features.Bmi2, "pext eax, ebx, ecx")]
  [TestCase("C4 E3 7B F0 C1 08", X86Features.Bmi2, "rorx eax, ecx, 0x08")]
  [TestCase("C4 E2 72 F7 C3", X86Features.Bmi2, "sarx eax, ebx, ecx")]
  [TestCase("C4 E2 71 F7 C3", X86Features.Bmi2, "shlx eax, ebx, ecx")]
  [TestCase("C4 E2 73 F7 C3", X86Features.Bmi2, "shrx eax, ebx, ecx")]
  [TestCase("C4 E2 63 F6 C1", X86Features.Bmi2, "mulx eax, ebx, ecx")]
  [TestCase("F3 0F B8 C1", X86Features.Popcnt, "popcnt eax, ecx")]
  [TestCase("0F 38 F0 01", X86Features.Movbe, "movbe eax, dword [ecx]")]
  [TestCase("0F 38 F1 01", X86Features.Movbe, "movbe dword [ecx], eax")]
  public void FeatureGatedInstructionsDecodeOnlyWithTheirFeature(string hex, X86Features feature, string text) {
    var instruction = this.Decoded(hex, feature);
    Assert.That((instruction.ToString(), instruction.RequiredFeature), Is.EqualTo((text, feature)));
    var refused = this.Decode(hex, All & ~feature);
    Assert.That(refused.Instruction, Is.Null);
    Assert.That(refused.Diagnostics.Single().Code, Is.EqualTo("PLY3705"));
    Assert.That(refused.Diagnostics.Single().Message, Does.Contain($"'{X86FeatureNames.NameOf(feature)}'").And.Contain("0x401000"));
  }

  [Test]
  public void TwoAndThreeByteVexDecodeTheSameInstruction() {
    // The BMI instructions live in maps 0F38 and 0F3A, which only C4 reaches; a C5-encodable form is spelled both ways
    // with map 0F: vaddps xmm0, xmm0, xmm1.
    var two = this.Decode("C5 F8 58 C1", All).Instruction!;
    var three = this.Decode("C4 E1 78 58 C1", All).Instruction!;
    Assert.That((three.Mnemonic, three.Operands, three.Group), Is.EqualTo((two.Mnemonic, two.Operands, "float-simd")));
    // VEX.W is ignored by the 32-bit BMI forms.
    var andn = this.Decoded("C4 E2 60 F2 C1", X86Features.Bmi1);
    var wide = this.Decoded("C4 E2 E0 F2 C1", X86Features.Bmi1);
    Assert.That((wide.Mnemonic, wide.Operands), Is.EqualTo((andn.Mnemonic, andn.Operands)));
  }

  [TestCase("66 0F C8", "bswap", "undefined-result")]
  [TestCase("0F AB 08", "bts", "bit-string")]
  [TestCase("0F A3 08", "bt", "bit-string")]
  [TestCase("6C", "insb", "io-string")]
  [TestCase("6F", "outsd", "io-string")]
  [TestCase("8F E9 78 01 C9", "blcfill", "other-extension")]
  public void DiagnosedGroupsAreOpaque(string hex, string mnemonic, string group) {
    var result = this.Decode(hex, All);
    Assert.That(result.Diagnostics.Single().Code, Is.EqualTo("PLY3703"));
    Assert.That((result.Instruction!.Mnemonic.Name, result.Instruction.Group), Is.EqualTo((mnemonic, group)));
  }

  [TestCase("C4 E2 64 F2 C1", "PLY3700")]
  [TestCase("C4 E2 60", "PLY3701")]
  [TestCase("F3 0F B8", "PLY3701")]
  public void UndefinedAndTruncatedVexFormsAreRefused(string hex, string code) {
    var result = this.Decode(hex, All);
    Assert.That(result.Instruction, Is.Null);
    Assert.That(result.Diagnostics.Single().Code, Is.EqualTo(code));
  }

  [Test]
  public void EveryLineOfTheInvalidFixtureIsRefused() {
    var path = System.IO.Path.Combine(Polypiler.Prototype.Testing.PrototypeFixture.RepositoryRoot, "tests", "fixtures", "native", "x86", "decode", "ext-invalid.hex.txt");
    var rows = System.IO.File.ReadAllLines(path).Where(line => line.Length > 0 && line[0] != '#').Select(line => line.Split('|', StringSplitOptions.TrimEntries)).ToList();
    Assert.That(rows, Has.Count.EqualTo(8));
    foreach (var (hex, names, code) in rows.Select(row => (row[0], row[1], row[2]))) {
      var features = X86Features.Parse(names.Split(',', StringSplitOptions.RemoveEmptyEntries)).Value;
      var result = this.Decode(hex, features);
      Assert.That((result.Instruction, result.Diagnostics.Single().Code), Is.EqualTo(((X86Instruction?)null, code)), hex);
    }
  }

  [Test]
  public void ThePlainDecodeEnablesNoFeature() {
    var result = this._decoder.Decode(X86DecoderTests.Bytes("F3 0F B8 C1"), 0, X86Mode.Protected32);
    Assert.That(result.Diagnostics.Single().Code, Is.EqualTo("PLY3705"));
    Assert.That(this._decoder.Decode(X86DecoderTests.Bytes("F3 0F BD C1"), 0, X86Mode.Protected32).Instruction!.ToString(), Is.EqualTo("bsr eax, ecx"));
  }

  [Test]
  public void FeatureNamesParse() {
    var parsed = X86Features.Parse(["popcnt", "bmi2", "popcnt"]);
    Assert.That((parsed.Succeeded, parsed.Value, parsed.Error), Is.EqualTo((true, X86Features.Popcnt | X86Features.Bmi2, (Polypiler.Core.Diagnostic?)null)));
    Assert.That(X86Features.Parse([]).Value, Is.EqualTo(X86Features.None));
    Assert.That(X86Features.Parse(["popcnt", "lzcnt", "bmi1", "bmi2", "movbe"]).Value, Is.EqualTo(All));
    var unknown = X86Features.Parse(["popcnt", "BMI1"]);
    Assert.That((unknown.Succeeded, unknown.Error!.Code), Is.EqualTo((false, "PLY3705")));
    Assert.That(unknown.Error.Message, Is.EqualTo("'BMI1' is not an x86 CPU feature known to the decoder (known: popcnt, lzcnt, bmi1, bmi2, movbe)"));
    Assert.That(() => X86Features.Parse(null!), Throws.ArgumentNullException);
    Assert.That(X86FeatureNames.NameOf(X86Features.Popcnt | X86Features.Bmi1), Is.Null);
  }

  [Test]
  public void PrefixesAndInstructionsCompareTheNewFields() {
    var plain = new X86Prefixes([0xF3]);
    Assert.That(plain, Is.Not.EqualTo(plain with { RepeatIgnored = true }));
    var instruction = this.Decoded("F3 A4");
    Assert.That(instruction, Is.Not.EqualTo(instruction with { Repeat = RepeatPrefix.None }));
    Assert.That(instruction, Is.Not.EqualTo(instruction with { RequiredFeature = X86Features.Bmi1 }));
  }

  [Test]
  public void TheFuzzTargetChecksEveryFeatureSet() {
    var target = new X86DecodeFuzzTarget();
    foreach (var hex in new[] { "F3 0F BD C1", "C4 E2 64 F2 C1", "F3 0F B8 C1", "0F 38 F0 01", "F3 A4", "C4 E2 60" })
      Assert.DoesNotThrow(() => target.Execute(X86DecoderTests.Bytes(hex)), hex);
  }

}
