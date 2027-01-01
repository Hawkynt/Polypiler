using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.BinaryFormats;
using Polypiler.Core.BinaryFormats.Dos;
using Polypiler.Core.MachineSemantics;
using Polypiler.Prototype.Testing;
using Polypiler.Tooling.Fuzz;

namespace Polypiler.Tests.BinaryFormats;

[TestFixture]
public sealed class MzReaderTests {

  private static string LoaderFixture(string name)
    => Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "retro", "x86-16", "loader", name);

  private static string MzFixture(string name)
    => Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "retro", "x86-16", "mz-reader", name);

  [Test]
  public void RealHeaderAndRelocationFixturesAreReadUntouched() {
    var exitBytes = File.ReadAllBytes(LoaderFixture("EXIT42.EXE"));
    var exitResult = MzReader.Read(exitBytes, "EXIT42.EXE");
    Assert.That(exitResult.Succeeded, Is.True, string.Join("\n", exitResult.Problems));
    var exit = exitResult.Value!;
    Assert.Multiple(() => {
      Assert.That(exitResult.Problems, Is.Empty);
      Assert.That(exit.Header, Is.EqualTo(new MzHeader(
        Signature: MzReader.MzSignature,
        LastPageBytes: 37,
        Pages: 1,
        RelocationCount: 0,
        HeaderParagraphs: 2,
        MinExtraParagraphs: 0x0011,
        MaxExtraParagraphs: 0xFFFF,
        InitialSS: 1,
        InitialSP: 0x0100,
        Checksum: 0,
        InitialIP: 0,
        InitialCS: 0,
        RelocationTableOffset: 0x001C,
        OverlayNumber: 0)));
      Assert.That((exit.Header.MinExtraParagraphs, exit.Header.MaxExtraParagraphs, exit.Header.InitialSP, exit.Header.Checksum),
        Is.EqualTo(((ushort)0x0011, (ushort)0xFFFF, (ushort)0x0100, (ushort)0)));
      Assert.That(exit.Relocations, Is.Empty);
      Assert.That(exit.HeaderBytes.ToArray(), Is.EqualTo(exitBytes[..32]));
      Assert.That(exit.LoadModule.ToArray(), Is.EqualTo(new byte[] { 0xB8, 0x2A, 0x4C, 0xCD, 0x21 }));
      Assert.That(exit.Overlay.IsEmpty, Is.True);
    });

    var relocBytes = File.ReadAllBytes(LoaderFixture("RELOC.EXE"));
    var relocResult = MzReader.Read(relocBytes, "RELOC.EXE");
    Assert.That(relocResult.Succeeded, Is.True, string.Join("\n", relocResult.Problems));
    var reloc = relocResult.Value!;
    Assert.Multiple(() => {
      Assert.That(relocResult.Problems, Is.Empty);
      Assert.That(reloc.Header.LastPageBytes, Is.EqualTo(51));
      Assert.That(reloc.Header.Pages, Is.EqualTo(1));
      Assert.That(reloc.Header.RelocationCount, Is.EqualTo(1));
      Assert.That(reloc.Header.InitialSS, Is.EqualTo(2));
      Assert.That(reloc.Relocations.Single(), Is.EqualTo(new MzRelocation(0x0000, 0x0003)));
      Assert.That(reloc.Relocations.Single().ModuleOffset, Is.EqualTo(3));
      Assert.That(reloc.HeaderBytes.ToArray(), Is.EqualTo(relocBytes[..32]));
      Assert.That(reloc.LoadModule.ToArray(), Is.EqualTo(relocBytes[32..]));
      Assert.That(reloc.LoadModule.Length, Is.EqualTo(19));
      Assert.That(reloc.Overlay.IsEmpty, Is.True);
    });

    var loaded = ImageBuilder.Load(BinaryManifest.Load(MzFixture("manifest.json")).Value!);
    Assert.That(loaded.Succeeded, Is.True, string.Join("\n", loaded.Problems));
    var image = loaded.Value!.Image;
    var section = image.Sections.Single();
    Assert.Multiple(() => {
      Assert.That((image.Container, image.Isa, image.Mode, image.ByteOrder), Is.EqualTo(("mz", "i8086", "real16", ByteOrder.Little)));
      Assert.That(image.Entries, Is.EqualTo(new[] { 0x1100UL }));
      Assert.That((section.Name, section.Address, section.Size, section.Readable, section.Writable, section.Executable, section.Allocated),
        Is.EqualTo(("mz", 0x1100UL, 19UL, true, true, true, true)));
      Assert.That(section.Bytes.ToArray(), Is.EqualTo(relocBytes[32..]));
      Assert.That(image.Relocations.Single(), Is.EqualTo(new ImageRelocation(0x1103UL, RelocationKind.SegmentBaseRelative, null, 0, 0)));
      Assert.That((image.ByteAt(0x1103UL), image.ByteAt(0x1104UL)), Is.EqualTo(((byte?)0x00, (byte?)0x00)));
    });
  }

  [Test]
  public void LegacyZmSignatureReadsIdenticalLoadModule() {
    var swapBytes = File.ReadAllBytes(MzFixture("SWAP.EXE"));
    Assert.That(Convert.ToHexStringLower(SHA256.HashData(swapBytes)),
      Is.EqualTo("983f3455df5923a821b3a4a6c31e60ead468c23880a8d96c9fb2cdb416207502"));

    var parsed = MzReader.Read(swapBytes, "SWAP.EXE");
    Assert.That(parsed.Succeeded, Is.True, string.Join("\n", parsed.Problems));
    Assert.Multiple(() => {
      Assert.That(parsed.Value!.Header.Signature, Is.EqualTo(MzReader.ZmSignature));
      Assert.That(parsed.Value.LoadModule.ToArray(), Is.EqualTo(new byte[] { 0xB8, 0x2A, 0x4C, 0xCD, 0x21 }));
    });

    using var scratch = new BinaryTesting();
    var file = scratch.Write("SWAP.EXE", swapBytes);
    var loaded = ImageBuilder.Load(file, Manifest(swapBytes, container: null));
    Assert.That(loaded.Succeeded, Is.True, string.Join("\n", loaded.Problems));
    Assert.That(loaded.Value!.Image.Container, Is.EqualTo("mz"));
    Assert.That(loaded.Value.Image.Sections.Single().Bytes.ToArray(), Is.EqualTo(new byte[] { 0xB8, 0x2A, 0x4C, 0xCD, 0x21 }));
  }

  [Test]
  public void PageCountBoundariesComputeExactDeclaredExtents() {
    var partial = BuildMz(479);
    Assert.That(partial.Length, Is.EqualTo(511));
    var partialResult = MzReader.Read(partial, "partial.exe");
    Assert.That(partialResult.Succeeded, Is.True);
    Assert.Multiple(() => {
      Assert.That(partialResult.Value!.Header.Pages, Is.EqualTo(1));
      Assert.That(partialResult.Value.Header.LastPageBytes, Is.EqualTo(511));
      Assert.That(partialResult.Value.LoadModule.Length, Is.EqualTo(479));
    });

    var fullBytes = File.ReadAllBytes(MzFixture("FULL.EXE"));
    Assert.That(fullBytes.Length, Is.EqualTo(512));
    var fullResult = MzReader.Read(fullBytes, "FULL.EXE");
    Assert.That(fullResult.Succeeded, Is.True);
    Assert.Multiple(() => {
      Assert.That(fullResult.Value!.Header.Pages, Is.EqualTo(1));
      Assert.That(fullResult.Value.Header.LastPageBytes, Is.EqualTo(0));
      Assert.That(fullResult.Value.LoadModule.Length, Is.EqualTo(480));
      Assert.That(fullResult.Value.Overlay.IsEmpty, Is.True);
    });

    var page2Bytes = File.ReadAllBytes(MzFixture("PAGE2.EXE"));
    Assert.That(page2Bytes.Length, Is.EqualTo(513));
    var page2Result = MzReader.Read(page2Bytes, "PAGE2.EXE");
    Assert.That(page2Result.Succeeded, Is.True);
    Assert.Multiple(() => {
      Assert.That(page2Result.Value!.Header.Pages, Is.EqualTo(2));
      Assert.That(page2Result.Value.Header.LastPageBytes, Is.EqualTo(1));
      Assert.That(page2Result.Value.LoadModule.Length, Is.EqualTo(481));
      Assert.That(page2Result.Value.Overlay.IsEmpty, Is.True);
    });
  }

  [TestCase("OVR.EXE", 0x2A)]
  [TestCase("OVRCTRL.EXE", 0x01)]
  public void TrailingOverlayBytesArePreservedWithWarning(string fixture, byte firstOverlayByte) {
    var bytes = File.ReadAllBytes(MzFixture(fixture));
    Assert.That(bytes.Length, Is.EqualTo(53));

    var parsed = MzReader.Read(bytes, fixture);
    Assert.That(parsed.Succeeded, Is.True);
    Assert.Multiple(() => {
      Assert.That(parsed.Value!.LoadModule.Length, Is.EqualTo(18));
      Assert.That(parsed.Value.Overlay.ToArray(), Is.EqualTo(new byte[] { firstOverlayByte, 0x55, 0xAA }));
      Assert.That(parsed.Problems.Single().Code, Is.EqualTo("PLY3645"));
      Assert.That(parsed.Problems.Single().Severity, Is.EqualTo(DiagnosticSeverity.Warning));
    });

    using var scratch = new BinaryTesting();
    var path = scratch.Write(fixture, bytes);
    var loaded = ImageBuilder.Load(path, Manifest(bytes));
    Assert.That(loaded.Succeeded, Is.True, string.Join("\n", loaded.Problems));
    Assert.Multiple(() => {
      Assert.That(loaded.Problems.Single().Code, Is.EqualTo("PLY3645"));
      var sections = loaded.Value!.Image.Sections;
      Assert.That(sections.Length, Is.EqualTo(2));
      Assert.That((sections[0].Name, sections[0].Size, sections[0].Allocated), Is.EqualTo(("mz", 18UL, true)));
      Assert.That((sections[1].Name, sections[1].Size, sections[1].Allocated, sections[1].IsMapped), Is.EqualTo(("overlay", 3UL, false, false)));
      Assert.That(sections[1].Bytes.ToArray(), Is.EqualTo(new byte[] { firstOverlayByte, 0x55, 0xAA }));
      Assert.That(loaded.Value.Image.SectionAt(0x1100UL + 18), Is.Null);
      Assert.That(loaded.Value.AddressMap.Ranges.Single().End, Is.EqualTo(0x1100UL + 17));
    });
  }

  [Test]
  public void HeaderLengthMagicAndHeaderBoundsFailWithPly3640() {
    Assert.That(() => MzReader.Read(Array.Empty<byte>(), null!), Throws.ArgumentNullException);
    RefusedReader(Array.Empty<byte>(), "PLY3640", "at least 28 bytes");
    RefusedReader(new byte[27], "PLY3640", "at least 28 bytes");

    var foreign = new byte[40];
    "\u007FELF"u8.CopyTo(foreign);
    RefusedReader(foreign, "PLY3640", "unsupported signature");

    var exactly28 = new byte[28];
    "MZ"u8.CopyTo(exactly28);
    Put16(exactly28, 0x02, 28);
    Put16(exactly28, 0x04, 1);
    Put16(exactly28, 0x08, 1);
    RefusedReader(exactly28, "PLY3640", "smaller than the 28-byte");

    Put16(exactly28, 0x08, 2);
    RefusedReader(exactly28, "PLY3640", "exceeds declared size");

    var zeroHeader = BuildMz(5);
    Put16(zeroHeader, 0x08, 0);
    RefusedReader(zeroHeader, "PLY3640", "smaller than the 28-byte");

    var emptyBody = new byte[32];
    "MZ"u8.CopyTo(emptyBody);
    Put16(emptyBody, 0x02, 32);
    Put16(emptyBody, 0x04, 1);
    Put16(emptyBody, 0x08, 2);
    RefusedReader(emptyBody, "PLY3640", "empty");

    var headerPastDeclared = BuildMz(5);
    Put16(headerPastDeclared, 0x08, 3);
    RefusedReader(headerPastDeclared, "PLY3640", "exceeds declared size");
  }

  [Test]
  public void InvalidPageFieldsAndTruncatedDeclaredExtentFailWithPly3640() {
    var zeroPages = BuildMz(5);
    Put16(zeroPages, 0x04, 0);
    RefusedReader(zeroPages, "PLY3640", "page count");

    var badRemainder = BuildMz(5);
    Put16(badRemainder, 0x02, 512);
    RefusedReader(badRemainder, "PLY3640", "0..511");

    var truncated = BuildMz(5);
    Put16(truncated, 0x02, 38);
    RefusedReader(truncated, "PLY3640", "exceeds file length");

    var truncatedFullPage = BuildMz(5);
    Put16(truncatedFullPage, 0x02, 0);
    Put16(truncatedFullPage, 0x04, 1);
    RefusedReader(truncatedFullPage, "PLY3640", "exceeds file length");
  }

  [Test]
  public void RelocationTableExtentBoundariesAreChecked() {
    var zeroCountWeirdOffset = BuildMz(5);
    Put16(zeroCountWeirdOffset, 0x18, 0x0000);
    Assert.That(MzReader.Read(zeroCountWeirdOffset, "ok.exe").Succeeded, Is.True);

    var exactEnd = BuildMz(5, relocations: [(0, 1)], relocOffset: 28, headerParagraphs: 2);
    Assert.That(MzReader.Read(exactEnd, "exact.exe").Succeeded, Is.True);

    var startsAt27 = BuildMz(5, relocations: [(0, 1)], relocOffset: 28, headerParagraphs: 2);
    Put16(startsAt27, 0x18, 27);
    RefusedReader(startsAt27, "PLY3640", "overlaps the fixed header");

    var endsOnePastHeader = BuildMz(5, relocations: [(0, 1)], relocOffset: 28, headerParagraphs: 2);
    Put16(endsOnePastHeader, 0x18, 29);
    RefusedReader(endsOnePastHeader, "PLY3640", "exceeds header size");
  }

  [Test]
  public void RelocationTargetWordBoundariesAreChecked() {
    var atLastWord = BuildMz(19, relocations: [(0, 17)]);
    Assert.That(MzReader.Read(atLastWord, "ok.exe").Succeeded, Is.True);

    var splitWord = BuildMz(19, relocations: [(0, 18)]);
    RefusedReader(splitWord, "PLY3641", "0000:0012");

    var oneByteBody = BuildMz(1, relocations: [(0, 0)]);
    RefusedReader(oneByteBody, "PLY3641", "0000:0000");

    var segmentedOk = BuildMz(18, relocations: [(1, 0)]);
    Assert.That(MzReader.Read(segmentedOk, "seg.exe").Value!.Relocations.Single().ModuleOffset, Is.EqualTo(16));

    var segmentedBad = BuildMz(17, relocations: [(1, 0)]);
    RefusedReader(segmentedBad, "PLY3641", "0001:0000");
  }

  [Test]
  public void MultipleAndDuplicateRelocationsPreserveOrderAndOriginalBytes() {
    byte[] body = [0xB8, 0x34, 0x12, 0xBA, 0x78, 0x56, 0xC3];
    var bytes = BuildMz(body, relocations: [(0, 4), (0, 1), (0, 1)], headerParagraphs: 3);

    var parsed = MzReader.Read(bytes, "dup.exe");
    Assert.That(parsed.Succeeded, Is.True, string.Join("\n", parsed.Problems));
    Assert.Multiple(() => {
      Assert.That(parsed.Value!.Relocations, Is.EqualTo(new[] {
        new MzRelocation(0, 4),
        new MzRelocation(0, 1),
        new MzRelocation(0, 1)
      }));
      Assert.That(parsed.Value.LoadModule.ToArray(), Is.EqualTo(body));
    });

    var image = Codec().Read(bytes, Manifest(bytes), "dup.exe");
    Assert.That(image.Succeeded, Is.True, string.Join("\n", image.Problems));
    Assert.Multiple(() => {
      Assert.That(image.Value!.Relocations, Is.EqualTo(new[] {
        new ImageRelocation(0x1104UL, RelocationKind.SegmentBaseRelative, null, 0x5678, 0),
        new ImageRelocation(0x1101UL, RelocationKind.SegmentBaseRelative, null, 0x1234, 0),
        new ImageRelocation(0x1101UL, RelocationKind.SegmentBaseRelative, null, 0x1234, 0)
      }));
      Assert.That(image.Value.Sections.Single().Bytes.ToArray(), Is.EqualTo(body));
    });
  }

  [TestCase("4e45", "NE")]
  [TestCase("4c45", "LE")]
  [TestCase("4c58", "LX")]
  [TestCase("50450000", "PE")]
  public void RecognizedExtendedFormatIsRefusedWithPly3644(string markerHex, string format) {
    var marker = Convert.FromHexString(markerHex);
    var bytes = new byte[0x78 + marker.Length];
    "MZ"u8.CopyTo(bytes);
    Put16(bytes, 0x18, 0x0040);
    BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(0x3C), 0x78);
    marker.CopyTo(bytes, 0x78);

    RefusedReader(bytes, "PLY3644", $"is a {format} executable", ExitCode.UnsupportedConstruct);

    var codecResult = Codec().Read(bytes, Manifest(bytes, container: "mz"), "stub.exe");
    RefusedCodec(codecResult, "PLY3644", $"is a {format} executable", ExitCode.UnsupportedConstruct);

    using var scratch = new BinaryTesting();
    var path = scratch.Write("stub.exe", bytes);
    var loaded = ImageBuilder.Load(path, Manifest(bytes, container: "mz"));
    Assert.That(loaded.Succeeded, Is.False);
    Assert.That(loaded.Value, Is.Null);
    Assert.That(loaded.Problems.Single().Code, Is.EqualTo("PLY3644"));
    Assert.That(loaded.Problems.Single().Message, Does.Contain($"is a {format} executable"));
  }

  [TestCase(null, 16, "loadAddress")]
  [TestCase("0x1101", 16, "paragraph")]
  [TestCase("0xFFFE0", 16, null)]
  [TestCase("0xFFFF0", 16, null)]
  [TestCase("0xFFFF0", 17, "20-bit")]
  [TestCase("0x100000", 1, "20-bit")]
  [TestCase("0xFFFFFFFFFFFFFFF0", 1, "20-bit")]
  public void LoadAddressAlignmentAndTwentyBitBoundsAreValidated(string? address, int bodySize, string? error) {
    var bytes = BuildMz(bodySize);
    var result = Codec().Read(bytes, Manifest(bytes, address));
    if (error is null)
      Assert.That(result.Succeeded, Is.True, string.Join("\n", result.Problems));
    else
      RefusedCodec(result, "PLY4055", error);
  }

  [Test]
  public void ModuleLargerThanTwentyBitAddressSpaceIsRefused() {
    var bytes = BuildMz(0x100001);
    RefusedCodec(Codec().Read(bytes, Manifest(bytes, "0x0")), "PLY4055", "20-bit");
  }

  [TestCase("arm", "real16", null, "isa")]
  [TestCase("i8086", "protected32", null, "mode")]
  [TestCase("i8086", "real16", "big", "byteOrder")]
  public void ConflictingManifestMetadataIsRefused(string isa, string mode, string? order, string field) {
    var bytes = BuildMz(5);
    RefusedCodec(Codec().Read(bytes, Manifest(bytes, isa: isa, mode: mode, order: order)), "PLY4057", field);
  }

  [Test]
  public void ManifestPresenceContainerAndExplicitLittleEndianAreHandled() {
    var bytes = BuildMz(5);
    RefusedCodec(Codec().Read(bytes, null), "PLY4055", "manifest");
    RefusedCodec(Codec().Read(bytes, Manifest(bytes, container: "raw")), "PLY4055", "container");
    var explicitLittle = Codec().Read(bytes, Manifest(bytes, order: "little"));
    Assert.That(explicitLittle.Succeeded, Is.True, string.Join("\n", explicitLittle.Problems));
    Assert.That(explicitLittle.Value!.ByteOrder, Is.EqualTo(ByteOrder.Little));
  }

  [Test]
  public void EntryExtentAndOverlayNumberAreSeparatedBetweenTypedReaderAndCodec() {
    var lastByteEntry = BuildMz(20, initialCs: 1, initialIp: 3);
    Assert.That(MzReader.Read(lastByteEntry, "last.exe").Succeeded, Is.True);
    var lastResult = Codec().Read(lastByteEntry, Manifest(lastByteEntry, entryAddress: "0x1113"));
    Assert.That(lastResult.Succeeded, Is.True, string.Join("\n", lastResult.Problems));
    Assert.That(lastResult.Value!.Entries, Is.EqualTo(new[] { 0x1113UL }));

    var trailingEntry = BuildMz(18, initialCs: 0, initialIp: 18, overlay: [0x2A, 0x55, 0xAA]);
    var typedTrailing = MzReader.Read(trailingEntry, "trail.exe");
    Assert.That(typedTrailing.Succeeded, Is.True);
    Assert.That((typedTrailing.Value!.Header.InitialCS, typedTrailing.Value.Header.InitialIP), Is.EqualTo(((ushort)0, (ushort)18)));
    RefusedCodec(Codec().Read(trailingEntry, Manifest(trailingEntry)), "PLY4058", "0x00001112");

    var overlayRole = BuildMz(5, overlayNumber: 2);
    var typedOverlay = MzReader.Read(overlayRole, "ovl2.exe");
    Assert.That(typedOverlay.Succeeded, Is.True);
    Assert.That(typedOverlay.Value!.Header.OverlayNumber, Is.EqualTo(2));
    RefusedCodec(Codec().Read(overlayRole, Manifest(overlayRole)), "PLY3640", "overlay number 2", ExitCode.InvalidSource);
  }

  [Test]
  public void RegistryDispatchesMzAndModelEqualityWorks() {
    var bytes = File.ReadAllBytes(LoaderFixture("EXIT42.EXE"));
    var registry = BinaryCodecRegistry.CreateDefault();
    var codec = registry.Detect(bytes);
    Assert.Multiple(() => {
      Assert.That(codec, Is.InstanceOf<MzCodec>());
      Assert.That(codec!.CanRead(bytes), Is.True);
      Assert.That(codec.CanRead("ZM"u8), Is.True);
      Assert.That(codec.CanRead("\u007FELF"u8), Is.False);
      Assert.That(registry.Select(bytes, null, "EXIT42.EXE").Value, Is.SameAs(codec));
      Assert.That(registry.Select(bytes, "mz", "EXIT42.EXE").Value, Is.SameAs(codec));
    });

    var first = MzReader.Read(bytes, "EXIT42.EXE").Value!;
    var second = MzReader.Read(bytes, "EXIT42.EXE").Value!;
    var different = MzReader.Read(File.ReadAllBytes(LoaderFixture("RELOC.EXE")), "RELOC.EXE").Value!;
    Assert.Multiple(() => {
      Assert.That(first, Is.EqualTo(second));
      Assert.That(first.GetHashCode(), Is.EqualTo(second.GetHashCode()));
      Assert.That(first, Is.Not.EqualTo(different));
      Assert.That(first.Equals(null), Is.False);
    });
  }

  [Test]
  public void BoundedFuzzTargetHandlesSeedCorpusAndMutationsWithoutThrowing() {
    var target = new DosMzReadFuzzTarget();
    Assert.That(target.Id, Is.EqualTo("dos-mz-read"));
    var corpusDir = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "fuzz", "dos-mz-read", "corpus");
    var seeds = Directory.GetFiles(corpusDir).Select(File.ReadAllBytes).ToArray();
    Assert.That(seeds, Is.Not.Empty);
    foreach (var seed in seeds)
      Assert.DoesNotThrow(() => target.Execute(seed));

    var rng = new Random(3640);
    for (var iteration = 0; iteration < 256; ++iteration) {
      var sample = (byte[])seeds[iteration % seeds.Length].Clone();
      var mutations = 1 + rng.Next(4);
      for (var m = 0; m < mutations; ++m)
        sample[rng.Next(sample.Length)] = (byte)rng.Next(256);
      Assert.DoesNotThrow(() => target.Execute(sample));
    }
  }

  private static IBinaryCodec Codec() {
    var codec = BinaryCodecRegistry.CreateDefault().Find("mz");
    Assert.That(codec, Is.Not.Null);
    return codec!;
  }

  private static byte[] BuildMz(int bodyLength, (ushort Segment, ushort Offset)[]? relocations = null,
    ushort relocOffset = 0x1C, ushort headerParagraphs = 2, ushort initialCs = 0, ushort initialIp = 0,
    ushort overlayNumber = 0, byte[]? overlay = null) {
    var body = new byte[bodyLength];
    if (bodyLength > 0)
      body[0] = 0xC3;
    return BuildMz(body, relocations, relocOffset, headerParagraphs, initialCs, initialIp, overlayNumber, overlay);
  }

  private static byte[] BuildMz(byte[] body, (ushort Segment, ushort Offset)[]? relocations = null,
    ushort relocOffset = 0x1C, ushort headerParagraphs = 2, ushort initialCs = 0, ushort initialIp = 0,
    ushort overlayNumber = 0, byte[]? overlay = null) {
    relocations ??= [];
    overlay ??= [];
    var headerSize = headerParagraphs * 16;
    var declaredSize = headerSize + body.Length;
    var pages = (declaredSize + 511) / 512;
    var lastPage = declaredSize % 512;
    var file = new byte[declaredSize + overlay.Length];
    "MZ"u8.CopyTo(file);
    Put16(file, 0x02, (ushort)lastPage);
    Put16(file, 0x04, (ushort)pages);
    Put16(file, 0x06, (ushort)relocations.Length);
    Put16(file, 0x08, headerParagraphs);
    Put16(file, 0x0A, 0x0011);
    Put16(file, 0x0C, 0xFFFF);
    Put16(file, 0x0E, 1);
    Put16(file, 0x10, 0x0100);
    Put16(file, 0x14, initialIp);
    Put16(file, 0x16, initialCs);
    Put16(file, 0x18, relocOffset);
    Put16(file, 0x1A, overlayNumber);
    for (var index = 0; index < relocations.Length; ++index) {
      var entry = relocOffset + index * 4;
      Put16(file, entry, relocations[index].Offset);
      Put16(file, entry + 2, relocations[index].Segment);
    }
    body.CopyTo(file, headerSize);
    overlay.CopyTo(file, declaredSize);
    return file;
  }

  private static void Put16(byte[] buffer, int offset, ushort value)
    => BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(offset, sizeof(ushort)), value);

  private static BinaryManifest Manifest(byte[] bytes, string? address = "0x1100", string isa = "i8086",
    string mode = "real16", string? order = null, string? container = "mz", string? entryAddress = null) {
    var json = BinaryTesting.Json("min.json");
    json["image"]!["sha256"] = Convert.ToHexStringLower(SHA256.HashData(bytes));
    if (container is null)
      json.Remove("container");
    else
      json["container"] = container;
    json["isa"] = isa;
    json["mode"] = mode;
    if (address is null)
      json.Remove("loadAddress");
    else
      json["loadAddress"] = address;
    if (order is null)
      json.Remove("byteOrder");
    else
      json["byteOrder"] = order;
    json["entries"]![0]!["address"] = entryAddress ?? address ?? "0x1100";
    var result = BinaryManifest.Parse(json.ToJsonString(), "mz.json", ".");
    Assert.That(result.Succeeded, Is.True, string.Join("\n", result.Problems));
    return result.Value!;
  }

  private static void RefusedReader(byte[] file, string code, string detail, ExitCode exit = ExitCode.InvalidSource) {
    var result = MzReader.Read(file, "test.exe");
    Assert.That(result.Succeeded, Is.False);
    Assert.That(result.Value, Is.Null);
    var problem = result.Problems.Single();
    Assert.That(problem.Code, Is.EqualTo(code));
    Assert.That(problem.Message, Does.Contain(detail));
    Assert.That(problem.ExitCode, Is.EqualTo(exit));
  }

  private static void RefusedCodec(BinaryResult<BinaryImage> result, string code, string detail, ExitCode exit = ExitCode.EnvironmentError) {
    Assert.That(result.Succeeded, Is.False);
    Assert.That(result.Value, Is.Null);
    var problem = result.Problems.Single();
    Assert.That(problem.Code, Is.EqualTo(code));
    Assert.That(problem.Message, Does.Contain(detail));
    Assert.That(problem.ExitCode, Is.EqualTo(exit));
  }

}
