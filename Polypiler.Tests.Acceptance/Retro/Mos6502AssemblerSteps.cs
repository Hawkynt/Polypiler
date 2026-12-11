using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.Backends.Mos6502.Assembly;
using Polypiler.Core.MachineSemantics.Mos6502;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Retro;

/// <summary>
/// The items of the feature's text, <c>LDA #$01</c>, <c>loop: CLC</c>, <c>LDA a:$0010</c>, read into
/// <see cref="AsmItem"/>s: the syntax of the operand gives the mode (an absolute one for every address, which the
/// assembler shrinks), a branch takes a label. The assembler itself parses no text; this is the test's reading.
/// </summary>
internal static partial class AsmItemText {

  private static readonly HashSet<string> _branches = ["BCC", "BCS", "BEQ", "BMI", "BNE", "BPL", "BVC", "BVS"];

  [GeneratedRegex(@"^(?:(?<label>\w+):\s*)?(?<mnemonic>[A-Z]{3})?(?:\s+(?<operand>.+))?$")]
  private static partial Regex Item();

  public static IEnumerable<AsmItem> Parse(string text) {
    var directive = text.Trim().Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
    switch (directive[0]) {
      case ".res":
        yield return new Reserve(int.Parse(directive[1], CultureInfo.InvariantCulture));
        yield break;
      case ".org":
        yield return new Origin((ushort)Value(directive[1].Trim()).Offset);
        yield break;
    }

    var match = Item().Match(text.Trim());
    if (!match.Success)
      throw new FormatException($"no item: {text}");
    if (match.Groups["label"].Success)
      yield return new LabelDef(match.Groups["label"].Value);
    if (!match.Groups["mnemonic"].Success)
      yield break;

    var mnemonic = Enum.Parse<Mnemonic>(match.Groups["mnemonic"].Value);
    var operand = match.Groups["operand"].Success ? match.Groups["operand"].Value.Trim() : "";
    if (_branches.Contains(mnemonic.ToString())) {
      yield return new Instruction(mnemonic, AddressingMode.Relative, Operand.Of(operand));
      yield break;
    }

    var force = operand.StartsWith("a:", StringComparison.Ordinal);
    operand = force ? operand[2..] : operand;
    var (mode, value) = operand switch {
      "" => (AddressingMode.Implied, ""),
      "A" => (AddressingMode.Accumulator, ""),
      _ when operand.StartsWith('#') => (AddressingMode.Immediate, operand[1..]),
      _ when operand.EndsWith(",X)", StringComparison.Ordinal) => (AddressingMode.IndexedIndirectX, operand[1..^3]),
      _ when operand.EndsWith("),Y", StringComparison.Ordinal) => (AddressingMode.IndirectIndexedY, operand[1..^3]),
      _ when operand.StartsWith('(') => (AddressingMode.Indirect, operand[1..^1]),
      _ when operand.EndsWith(",X", StringComparison.Ordinal) => (AddressingMode.AbsoluteX, operand[..^2]),
      _ when operand.EndsWith(",Y", StringComparison.Ordinal) => (AddressingMode.AbsoluteY, operand[..^2]),
      _ => (AddressingMode.Absolute, operand)
    };
    yield return new Instruction(mnemonic, mode, Value(value)) { ForceAbsolute = force };
  }

  private static Operand Value(string text) => text switch {
    "" => default,
    _ when text.StartsWith('<') => Value(text[1..]).Low,
    _ when text.StartsWith('>') => Value(text[1..]).High,
    _ when text.StartsWith('$') => Operand.Number(int.Parse(text[1..], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture)),
    _ => Operand.Of(text)
  };

}

/// <summary>The steps of <c>tests/features/retro/isa-6502-encode.feature</c> (#1019).</summary>
[Binding, Scope(Feature = "MOS 6502 assembler")]
public sealed class Mos6502AssemblerSteps {

  private static readonly string _fixtures = Path.Combine(Polypiler.Prototype.Testing.PrototypeFixture.RepositoryRoot, "tests", "fixtures", "retro", "mos6502");

  private readonly DiagnosticBag _sink = new();
  private readonly List<AsmItem> _items = [];
  private AssembledObject? _object;
  private byte[] _external = [];

  private static ushort Address(string text) => ushort.Parse(text.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);

  private static byte[] Hex(string text) => Convert.FromHexString(text.Replace(" ", "", StringComparison.Ordinal));

  private byte[] Code => [.. this._object!.Segments[BranchRelaxation.DefaultSegment].Bytes];

  [When("^the item \"([^\"]+)\" is assembled at (0x[0-9A-F]{4})$")]
  public void AssembleOneAt(string item, string address) {
    this._items.Add(new Origin(Address(address)));
    this.AssembleOne(item);
  }

  [When("^the item \"([^\"]+)\" is assembled$")]
  public void AssembleOne(string item) {
    this._items.AddRange(AsmItemText.Parse(item));
    this.Assemble();
  }

  [Given("^the items (.+) assembled at (0x[0-9A-F]{4})$")]
  public void Items(string list, string address) {
    this._items.Add(new Origin(Address(address)));
    foreach (Match item in Regex.Matches(list, "\"([^\"]+)\""))
      this._items.AddRange(AsmItemText.Parse(item.Groups[1].Value));
  }

  [Given("^the item \"([^\"]+)\" at (0x[0-9A-F]{4}) and the label \"(\\w+)\" at (0x[0-9A-F]{4})$")]
  public void ItemAndLabel(string item, string address, string label, string labelAddress) {
    this._items.Add(new Origin(Address(address)));
    this._items.AddRange(AsmItemText.Parse(item));
    this._items.Add(new Origin(Address(labelAddress)));
    this._items.Add(new LabelDef(label));
  }

  [Given("^the items of the checksum routine \"sum8\"$")]
  public void Sum8() => this._items.AddRange(Mos6502AssemblerCrossTests.Sum8);

  [When("^the object is assembled$")]
  public void Assemble() => this._object = new Mos6502Assembler().Assemble(this._items, this._sink);

  [When("^the object is assembled and its text is assembled by ca65 and ld65 at (0x[0-9A-F]{4})$")]
  public void AssembleBoth(string address) {
    new RequiresToolchainAttribute("cc65").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    Assert.That(Address(address), Is.EqualTo((ushort)0xC000), "sum8.cfg loads CODE at $C000");
    this.Assemble();
    this._external = Mos6502AssemblerCrossTests.Ca65(this._items, Path.Combine(_fixtures, "sum8.cfg"));
  }

  [Then("^the bytes are \"([0-9A-F ]+)\"$")]
  public void BytesAre(string bytes) {
    Assert.That(this._sink.Items, Is.Empty, string.Join("; ", this._sink.Items));
    Assert.That(this.Code, Is.EqualTo(Hex(bytes)));
  }

  [Then("^the bytes at (0x[0-9A-F]{4}) are \"([0-9A-F ]+)\"$")]
  public void BytesAt(string address, string bytes) {
    Assert.That(this._sink.Items, Is.Empty, string.Join("; ", this._sink.Items));
    Assert.That(this._object!.Segments[BranchRelaxation.DefaultSegment].Origin, Is.EqualTo((ushort?)Address(address)));
    Assert.That(this.Code[..Hex(bytes).Length], Is.EqualTo(Hex(bytes)));
  }

  [Then("^both byte sequences are \"([0-9A-F ]+)\"$")]
  public void Both(string bytes) {
    this.BytesAre(bytes);
    Assert.That(this._external, Is.EqualTo(Hex(bytes)));
  }

  [Then("^the diagnostic (PLY\\d{4}) is reported with \"([^\"]+)\"$")]
  public void Reported(string code, string message) {
    var diagnostic = this._sink.Items.Single();
    Assert.That((diagnostic.Code, diagnostic.Message, diagnostic.ExitCode), Is.EqualTo((code, message, (ExitCode?)ExitCode.InternalError)));
  }

}
