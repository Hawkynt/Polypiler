using System;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.BinaryFormats.Mos6502;
using Polypiler.Core.IR;
using Polypiler.Core.MachineSemantics.Profiles;
using Polypiler.Core.MachineSemantics.Regions;

namespace Polypiler.Tests.Retro.Mos6502;

/// <summary>
/// The 6502 image loaders of #1024, one test per row of the issue's test design, on the fixtures of
/// <c>tests/fixtures/retro/mos6502</c>: <c>sum8.bin</c> as ld65 of cc65 2.18 wrote it and the listings as
/// ca65 printed them, so every loaded byte is compared with what the independent assembler placed there.
/// </summary>
[TestFixture]
public sealed class LoaderTests {

  private delegate MachineImage? Loader(ReadOnlyMemory<byte> content, SourceArtifact source, MachineProfile profile, IDiagnosticSink sink);

  private static readonly byte[] _sum8 = File.ReadAllBytes(Path.Combine(ProfileTests.Fixtures, "sum8.bin"));

  private static readonly MachineProfile _profile = ProfileTests.Profile(File.ReadAllText(Path.Combine(ProfileTests.Fixtures, "sum8.machine.json")));

  private static SourceArtifact Source(string path, ReadOnlySpan<byte> content)
    => new("Hawkynt/Polypiler", "HEAD", path, Convert.ToHexStringLower(SHA256.HashData(content)), "mos6502");

  private static byte[] Fixture(string name) => File.ReadAllBytes(Path.Combine(ProfileTests.Fixtures, name));

  private static MachineImage Loaded(Loader loader, byte[] content, MachineProfile? profile = null) {
    var sink = new DiagnosticBag();
    var image = loader(content, Source("f", content), profile ?? _profile, sink);
    Assert.That(sink.Items, Is.Empty, string.Join("; ", sink.Items));
    return image!;
  }

  private static Diagnostic Refusal(Loader loader, byte[] content, MachineProfile? profile = null) {
    var sink = new DiagnosticBag();
    Assert.That(loader(content, Source("f", content), profile ?? _profile, sink), Is.Null);
    Assert.That(sink.Items, Has.Count.EqualTo(1));
    return sink.Items[0];
  }

  private static (ushort Start, ushort End)[] Spans(MachineImage image) => [.. image.Segments.Select(segment => (segment.Start, segment.End))];

  private static MachineProfile At(ushort load, params ushort[] entries)
    => _profile with { LoadAddress = load, EntryPoints = [.. entries.Select(entry => new EntryPoint("e", entry))] };

  private static byte[] Listing(params string[] lines) => Encoding.ASCII.GetBytes(string.Join("\n", lines) + "\n");

  // Row 1.
  [Test]
  public void ARawBinary_IsPlacedAtTheProfilesLoadAddress() {
    var image = Loaded(RawImageLoader.Load, _sum8);
    Assert.That(Spans(image), Is.EqualTo(new[] { ((ushort)0xC000, (ushort)0xC00D) }));
    Assert.That((image[0xC000], image[0xC00D], image[0xC00E], image[0xBFFF]), Is.EqualTo(((byte?)0xA9, (byte?)0x60, (byte?)null, (byte?)null)));
    Assert.That((image.ByteAt(0x1C000), image.Segments[0].Source.Path, image.SourceTextAt(0xC000)), Is.EqualTo(((byte?)null, "f", (string?)null)));
  }

  // Row 3.
  [Test]
  public void APrg_TakesItsLoadAddressFromTheHeader() {
    var image = Loaded(PrgImageLoader.Load, Fixture("sum8.prg"), _profile with { LoadAddress = null });
    Assert.That(Spans(image), Is.EqualTo(new[] { ((ushort)0xC000, (ushort)0xC00D) }));
    Assert.That(image.Segments[0].Bytes.ToArray(), Is.EqualTo(_sum8));
    Assert.That(Loaded(PrgImageLoader.Load, Fixture("sum8.prg")).Segments[0].Bytes.ToArray(), Is.EqualTo(_sum8), "a profile that states the same address");
  }

  // Row 4.
  [Test]
  public void TheCa65Listing_YieldsTheBytesLd65Wrote_WithTheSourceTextOfEachLine() {
    var image = Loaded(ListingLoader.Load, Fixture("sum8.lst"));
    Assert.That(Spans(image), Is.EqualTo(new[] { ((ushort)0xC000, (ushort)0xC00D) }));
    Assert.That(image.Segments[0].Bytes.ToArray(), Is.EqualTo(_sum8));
    Assert.That((image.SourceTextAt(0xC004), image.SourceTextAt(0xC000), image.SourceTextAt(0xC005)), Is.EqualTo(("adc ($fb),y", "sum8: lda #0", (string?)null)));
    Assert.That(image.SourceText, Has.Count.EqualTo(9));
  }

  // Row 5.
  [Test]
  public void AListingWithGaps_HasASegmentPerRun_AndReservedBytesAreNoBytes() {
    var image = Loaded(ListingLoader.Load, Fixture("gaps.lst"), At(0xC000, 0xC000, 0xC100));
    Assert.That(Spans(image), Is.EqualTo(new[] { ((ushort)0xC000, (ushort)0xC00A), ((ushort)0xC100, (ushort)0xC100), ((ushort)0xC103, (ushort)0xC110) }));
    Assert.That(image.Segments[0].Bytes.ToArray(), Is.EqualTo(new byte[] { 0xA9, 0x01, 1, 2, 3, 4, 5, 6, 7, 8, 9 }));
    Assert.That((image[0xC101], image[0xC102], image[0xC103], image[0xC104]), Is.EqualTo(((byte?)null, (byte?)null, (byte?)0x00, (byte?)0xC1)));
    Assert.That(Encoding.ASCII.GetString(image.Segments[2].Bytes.Span[2..]), Is.EqualTo("hello, world"));
    Assert.That(image.SourceTextAt(0xC006), Is.Null, "a continuation line has no text");
  }

  // Row 7.
  [Test]
  public void AnImageEndingExactlyAtFFFF_IsAccepted()
    => Assert.That(Spans(Loaded(RawImageLoader.Load, new byte[16], At(0xFFF0, 0xFFF0))), Is.EqualTo(new[] { ((ushort)0xFFF0, (ushort)0xFFFF) }));

  // Row 8.
  [TestCase(17, "image end $10000 lies outside the 16-bit address space")]
  [TestCase(32, "image end $1000F lies outside the 16-bit address space")]
  public void AnImageBeyondFFFF_IsPly3402(int length, string message) {
    var diagnostic = Refusal(RawImageLoader.Load, new byte[length], At(0xFFF0, 0xFFF0));
    Assert.That((diagnostic.Code, diagnostic.Message), Is.EqualTo(("PLY3402", message)));
  }

  // Row 9.
  [Test]
  public void AnEmptyFile_IsPly3402() => Assert.That(Refusal(RawImageLoader.Load, []).Message, Is.EqualTo("image is empty"));

  // Row 10.
  [TestCase(new byte[] { 0x00, 0xC0 }, "image is empty")]
  [TestCase(new byte[] { 0x00 }, "PRG header truncated")]
  [TestCase(new byte[0], "PRG header truncated")]
  public void APrgOfTwoBytesOrFewer_IsPly3402(byte[] content, string message) {
    var diagnostic = Refusal(PrgImageLoader.Load, content, _profile with { LoadAddress = null });
    Assert.That((diagnostic.Code, diagnostic.Message), Is.EqualTo(("PLY3402", message)));
  }

  // Row 11.
  [TestCase((ushort)0xC000)]
  [TestCase((ushort)0xC00D)]
  public void AnEntryPointOnTheFirstOrLastByte_IsAccepted(ushort entry) => Assert.That(Loaded(RawImageLoader.Load, _sum8, At(0xC000, entry)).Segments, Has.Length.EqualTo(1));

  [TestCase((ushort)0xC00E)]
  [TestCase((ushort)0xBFFF)]
  public void AnEntryPointOutsideTheImage_IsPly3402(ushort entry) {
    var diagnostic = Refusal(RawImageLoader.Load, _sum8, At(0xC000, entry));
    Assert.That((diagnostic.Code, diagnostic.Message), Is.EqualTo(("PLY3402", $"entry point 'e' {MachineProfiles.Hex(entry)} lies outside the image")));
  }

  // Row 14.
  [Test]
  public void AProfileOfAnotherCpu_IsPly3400() {
    var diagnostic = Refusal(RawImageLoader.Load, _sum8, _profile with { Cpu = "wdc65c02" });
    Assert.That((diagnostic.Code, diagnostic.Message), Is.EqualTo(("PLY3400", "machine profile 'sum8': cpu 'wdc65c02' is not mos6502")));
  }

  [Test]
  public void AProfileWithoutEntryPoints_IsPly3400_ForEveryLoader() {
    foreach (var (loader, content) in new (Loader, byte[])[] { (RawImageLoader.Load, _sum8), (PrgImageLoader.Load, Fixture("sum8.prg")), (ListingLoader.Load, Fixture("sum8.lst")) })
      Assert.That(Refusal(loader, content, _profile with { EntryPoints = [] }).Message, Is.EqualTo("machine profile 'sum8': entryPoints must not be empty"));
  }

  [Test]
  public void ARawImageWithoutLoadAddress_IsPly3400_NeverDefaulted()
    => Assert.That(Refusal(RawImageLoader.Load, _sum8, MachineProfiles.BuiltIn("mos6502-bare") with { EntryPoints = [new("e", 0xC000)] }).Message,
      Is.EqualTo("machine profile 'mos6502-bare': loadAddress is required for a raw image"));

  // Row 15.
  [Test]
  public void APrgHeaderThatContradictsTheProfile_IsPly3401() {
    var diagnostic = Refusal(PrgImageLoader.Load, Fixture("sum8.prg"), At(0x0801, 0xC000));
    Assert.That((diagnostic.Code, diagnostic.Message), Is.EqualTo(("PLY3401", "PRG load address $C000 differs from profile load address $0801")));
  }

  // Row 16.
  [Test]
  public void ARelocatableLineWithBytes_IsPly3403_ButOneWithoutBytesIsSkipped() {
    var diagnostic = Refusal(ListingLoader.Load, Listing("000000r 1  A9 01                lda #1"));
    Assert.That((diagnostic.Code, diagnostic.Message), Is.EqualTo(("PLY3403", "listing line 1: relocatable address 000000r; assemble with an absolute .org")));
    Assert.That(Loaded(ListingLoader.Load, Listing("000000r 1                       .org $C000", "00C000  1  60                   rts")).Segments, Has.Length.EqualTo(1));
  }

  // Row 17.
  [TestCase(":10C00000A900A81871FBC8C4FDD0F885FE60000000", "Intel HEX")]
  [TestCase("S113C000A900A81871FBC8C4FDD0F885FE6000004B", "Motorola S-record")]
  public void ATextContainer_IsPly3404_ForEveryLoader(string first, string format) {
    var content = Encoding.ASCII.GetBytes(first + "\r\n:00000001FF\r\n");
    foreach (var loader in new Loader[] { ListingLoader.Load, RawImageLoader.Load, PrgImageLoader.Load }) {
      var diagnostic = Refusal(loader, content);
      Assert.That((diagnostic.Code, diagnostic.Message, diagnostic.ExitCode), Is.EqualTo(("PLY3404", $"container format '{format}' is not supported for mos6502", (ExitCode?)ExitCode.UnsupportedConstruct)));
    }
  }

  [Test]
  public void AnO65Object_IsPly3404() => Assert.That(Refusal(RawImageLoader.Load, [0x01, 0x00, (byte)'o', (byte)'6', (byte)'5', 0x00]).Message, Does.Contain("'o65'"));

  [TestCase(":10")]
  [TestCase("S1")]
  [TestCase(":10C00000A900A81871FBC8C4FDD0F885FE6000000G")]
  public void BytesThatOnlyStartLikeAContainer_AreLoaded(string start) => Assert.That(Loaded(RawImageLoader.Load, Encoding.ASCII.GetBytes(start)).Segments, Has.Length.EqualTo(1));

  [TestCase("not a listing", "listing line 1: not a line of a ca65 listing")]
  [TestCase("00C000  1  60                   rts\nMain file   : x.s", "listing line 2: not a line of a ca65 listing")]
  [TestCase("00C000  1  ZZ                   rts", "listing line 1: 'ZZ' is not a hex byte")]
  [TestCase("00C000  1  A9 00 00 00 00        x", "listing line 1: the hex columns hold more than four bytes")]
  [TestCase("00C000  1  A9 00                lda #0\n00C001  1  60                   rts", "listing line 2: address $C001 is already filled by line 1")]
  public void AListingLineTheLoaderCannotTake_IsPly3403(string text, string message) {
    var diagnostic = Refusal(ListingLoader.Load, Listing(text));
    Assert.That((diagnostic.Code, diagnostic.Message), Is.EqualTo(("PLY3403", message)));
  }

  [Test]
  public void AListingAddressBeyondFFFF_IsPly3402()
    => Assert.That(Refusal(ListingLoader.Load, Listing("00FFFF  1  A9 00                lda #0")).Message, Is.EqualTo("listing line 1: address $10000 lies outside the 16-bit address space"));

  [Test]
  public void AListingWithoutBytes_IsAnEmptyImage()
    => Assert.That(Refusal(ListingLoader.Load, Listing("ca65 V2.18 - N/A", "", "000000r 1               ; nothing")).Message, Is.EqualTo("image is empty"));

  [Test]
  public void CarriageReturnsAndBlankLinesBetweenRecords_AreAccepted()
    => Assert.That(Spans(Loaded(ListingLoader.Load, Encoding.ASCII.GetBytes("00C000  1  A9 00                lda #0\r\n\r\n00C002  1  60\r\n00C003  1\n"))),
      Is.EqualTo(new[] { ((ushort)0xC000, (ushort)0xC002) }));

  [Test]
  public void TheImagesAddressMap_MakesRamWithImageBytesExecutable() {
    var c64 = MachineProfiles.BuiltIn("c64") with { LoadAddress = 0xC000, EntryPoints = [new("sum8", 0xC000)] };
    var map = Loaded(RawImageLoader.Load, _sum8, c64).AddressMap;
    Assert.That(map.Ranges.Where(range => range.Executable).Select(range => range.Name), Is.EqualTo(new[] { "ram-c000" }));
  }

  [Test]
  public void EveryLoader_RefusesNullArguments() {
    var sink = new DiagnosticBag();
    var source = Source("f", _sum8);
    foreach (var loader in new Loader[] { RawImageLoader.Load, PrgImageLoader.Load, ListingLoader.Load }) {
      Assert.Throws<ArgumentNullException>(() => loader(_sum8, null!, _profile, sink));
      Assert.Throws<ArgumentNullException>(() => loader(_sum8, source, null!, sink));
      Assert.Throws<ArgumentNullException>(() => loader(_sum8, source, _profile, null!));
    }
  }

  [Test]
  public void ASegment_KnowsItsLastAddress() {
    var segment = new ImageSegment(0xC000, new byte[] { 1, 2 }, Source("f", []));
    Assert.That((segment.End, segment.Contains(0xC001), segment.Contains(0xC002), segment.Contains(0xBFFF)), Is.EqualTo(((ushort)0xC001, true, false, false)));
    Assert.That(new MachineImage(_profile, ImmutableArray<ImageSegment>.Empty)[0xC000], Is.Null);
  }

}
