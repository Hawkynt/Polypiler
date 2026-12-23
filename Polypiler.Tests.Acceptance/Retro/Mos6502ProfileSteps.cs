using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.BinaryFormats.Mos6502;
using Polypiler.Core.IR;
using Polypiler.Core.MachineSemantics.Profiles;
using Polypiler.Prototype.Testing;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Retro;

/// <summary>
/// The steps of <c>tests/features/retro/isa-6502-profile.feature</c> (#1024): the fixtures of
/// <c>tests/fixtures/retro/mos6502</c> loaded under machine profiles.
/// </summary>
[Binding, Scope(Feature = "MOS 6502 image loading under a machine profile")]
public sealed class Mos6502ProfileSteps {

  private static readonly string _fixtures = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "retro", "mos6502");

  private readonly DiagnosticBag _sink = new();
  private byte[] _content = [];
  private MachineProfile? _profile;
  private MachineImage? _image;

  private static byte[] Fixture(string name) => File.ReadAllBytes(Path.Combine(_fixtures, name));

  private static MachineProfile Profile(string name) {
    var sink = new DiagnosticBag();
    var profile = MachineProfiles.Load(Fixture(name), sink);
    Assert.That(sink.Items, Is.Empty, string.Join("; ", sink.Items));
    return profile!;
  }

  private static ushort Address(string text) {
    Assert.That(MachineProfiles.TryParseAddress(text, out var address), Is.True, text);
    return (ushort)address;
  }

  private static ushort Hex(string text) => ushort.Parse(text, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);

  private void Run(Func<ReadOnlyMemory<byte>, SourceArtifact, MachineProfile, IDiagnosticSink, MachineImage?> loader)
    => this._image = loader(this._content, new("Hawkynt/Polypiler", "HEAD", "tests/fixtures/retro/mos6502/input", Convert.ToHexStringLower(SHA256.HashData(this._content)), "mos6502"), this._profile!, this._sink);

  [Given("^the (\\d+)-byte file \"([^\"]+)\" and the profile \"([^\"]+)\" with loadAddress \"([^\"]+)\" and entry \"([^\"]+)\"$")]
  public void FileAndProfile(int length, string file, string profile, string load, string entry) {
    this._content = Fixture(file);
    this._profile = Profile(profile);
    Assert.That((this._content.Length, this._profile.LoadAddress, this._profile.EntryPoints.Single().Address), Is.EqualTo((length, (ushort?)Address(load), Address(entry))));
  }

  [Given("^the (\\d+)-byte file \"([^\"]+)\" starting with the bytes ([0-9A-F]{2}) ([0-9A-F]{2}) and a profile without loadAddress$")]
  public void PrgWithoutLoadAddress(int length, string file, string low, string high) {
    this._content = Fixture(file);
    Assert.That((this._content.Length, this._content[0], this._content[1]), Is.EqualTo((length, (byte)Hex(low), (byte)Hex(high))));
    this._profile = Profile("sum8.machine.json") with { LoadAddress = null };
  }

  [Given("^the listing \"([^\"]+)\" produced by the cc65 toolchain from \"([^\"]+)\"$")]
  public void Listing(string listing, string source) {
    Assert.That(File.Exists(Path.Combine(_fixtures, source)), Is.True);
    this._content = Fixture(listing);
    Assert.That(System.Text.Encoding.ASCII.GetString(this._content), Does.StartWith("ca65 V").And.Contain("Main file   : " + source));
  }

  [Given("^the file \"([^\"]+)\" and a profile whose entryPoints list is empty$")]
  public void WithoutEntryPoints(string file) {
    this._content = Fixture(file);
    this._profile = Profile("sum8.machine.json") with { EntryPoints = [] };
  }

  [Given("^a (\\d+)-byte raw file and a profile with loadAddress \"([^\"]+)\"$")]
  public void RawFileAt(int length, string load) {
    this._content = new byte[length];
    this._profile = Profile("sum8.machine.json") with { LoadAddress = Address(load), EntryPoints = [new("start", Address(load))] };
  }

  [Given("^the file \"([^\"]+)\" and a profile with loadAddress \"([^\"]+)\"$")]
  public void FileWithLoadAddress(string file, string load) {
    this._content = Fixture(file);
    this._profile = Profile("sum8.machine.json") with { LoadAddress = Address(load) };
  }

  [When("^the raw image loader runs$")]
  public void Raw() => this.Run(RawImageLoader.Load);

  [When("^the PRG image loader runs$")]
  public void Prg() => this.Run(PrgImageLoader.Load);

  [When("^the listing loader runs with the profile \"([^\"]+)\"$")]
  public void ListingLoaded(string profile) {
    this._profile = Profile(profile);
    this.Run(ListingLoader.Load);
  }

  [Then("^the image has one segment from 0x([0-9A-F]{4}) to 0x([0-9A-F]{4})$")]
  public void OneSegment(string start, string end) {
    Assert.That(this._sink.Items, Is.Empty, string.Join("; ", this._sink.Items));
    Assert.That(this._image!.Segments.Select(segment => (segment.Start, segment.End)), Is.EqualTo(new[] { (Hex(start), Hex(end)) }));
  }

  [Then("^image\\[0x([0-9A-F]{4})\\] is 0x([0-9A-F]{2}) and image\\[0x([0-9A-F]{4})\\] is 0x([0-9A-F]{2})$")]
  public void Bytes(string first, string firstValue, string second, string secondValue)
    => Assert.That((this._image![Hex(first)], this._image[Hex(second)]), Is.EqualTo(((byte?)Hex(firstValue), (byte?)Hex(secondValue))));

  [Then("^image\\[0x([0-9A-F]{4})\\] has no byte$")]
  public void NoByte(string address) => Assert.That(this._image![Hex(address)], Is.Null);

  [Then("^the image bytes from 0x([0-9A-F]{4}) to 0x([0-9A-F]{4}) equal the bytes of \"([^\"]+)\"$")]
  public void SameBytes(string start, string end, string file) {
    Assert.That(this._sink.Items, Is.Empty, string.Join("; ", this._sink.Items));
    var bytes = Enumerable.Range(Hex(start), Hex(end) - Hex(start) + 1).Select(address => this._image![(ushort)address]);
    Assert.That(bytes, Is.EqualTo(Fixture(file).Select(value => (byte?)value)));
  }

  [Then("^the source map of address 0x([0-9A-F]{4}) has the text \"([^\"]+)\"$")]
  public void SourceText(string address, string text) => Assert.That(this._image!.SourceTextAt(Hex(address)), Is.EqualTo(text));

  [Then("^the loader reports (PLY\\d{4}) with \"([^\"]+)\"$")]
  public void Reports(string code, string message) {
    Assert.That(this._sink.Items.Select(diagnostic => diagnostic.Code), Is.EqualTo(new[] { code }));
    Assert.That(this._sink.Items[0].Message, Does.EndWith(message));
  }

  [Then("^no image is returned$")]
  public void NoImage() => Assert.That(this._image, Is.Null);

}
