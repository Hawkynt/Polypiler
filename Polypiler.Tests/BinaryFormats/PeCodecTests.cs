using System;
using System.Buffers.Binary;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.BinaryFormats;
using Polypiler.Core.MachineSemantics;

namespace Polypiler.Tests.BinaryFormats;

/// <summary>Checks PE/COFF header detection, structure bounds and machine selection.</summary>
[TestFixture]
public sealed class PeCodecTests {

  [TestCase(false, 0x14c, "x86", "protected32", "PE32")]
  [TestCase(true, 0x8664, "x64", "long64", "PE32+")]
  [TestCase(false, 0x1c4, "arm32", "thumb", "PE32")]
  [TestCase(true, 0xaa64, "aarch64", "a64", "PE32+")]
  public void MapsExecutableSectionsAndTheEntry(bool wide, int machine, string isa, string mode, string type) {
    var file = Image(wide, machine);
    var image = Read(file).Value!;
    var text = image.Sections.Single();
    var address = wide ? 0x140001000UL : 0x401000UL;
    Assert.Multiple(() => {
      Assert.That((image.Isa, image.Mode, image.ObjectType, image.ByteOrder), Is.EqualTo((isa, mode, type, ByteOrder.Little)));
      Assert.That(image.Entries, Is.EqualTo(new[] { address }));
      Assert.That((text.Name, text.Address, text.Size, text.Bytes.Length, text.Readable, text.Writable, text.Executable),
        Is.EqualTo((".text", address, 0x300UL, 0x200, true, false, true)));
      Assert.That(image.ByteAt(address), Is.EqualTo((byte)0xC3));
      Assert.That(image.ByteAt(address + 0x200), Is.Zero);
      Assert.That(image.Imports, Is.Empty);
      Assert.That(image.Relocations, Is.Empty);
      Assert.That(image.Symbols.Any(symbol => symbol.Address == address && symbol.Kind == SymbolKind.Function), Is.True);
    });
  }

  [Test]
  public void RegistryFollowsASecondarySignatureBeyondTheOldPrefix() {
    var file = Image(peOffset: 8192);
    var registry = BinaryCodecRegistry.CreateDefault();
    Assert.That(registry.Detect(file)?.Id, Is.EqualTo("pe"));
    Assert.That(registry.Find("pe")!.CanRead(file), Is.True);
    Assert.That(registry.Find("pe")!.CanRead(file.AsSpan(0, 64)), Is.False);
    using var scratch = new BinaryTesting();
    var path = scratch.Write("late-signature.exe", file);
    Assert.That(ImageBuilder.Load(path, null).Value!.IsDecodable(0x401000), Is.True);
  }

  [Test]
  public void RawDataMayEndAtTheLastByte() {
    var file = Image();
    Assert.That(Read(file).Succeeded, Is.True);
    Refuses(file[..^1], "PLY4066", "section");
  }

  [TestCase(0)]
  [TestCase(1)]
  [TestCase(63)]
  [TestCase(127)]
  [TestCase(130)]
  public void TruncatedFilesAreRefused(int length)
    => Refuses(Image()[..length], "PLY4064", "PE/COFF");

  [Test]
  public void SignatureOffsetMustPointInsideTheFile() {
    var file = Image();
    Put32(file, 0x3c, 0x10000);
    Refuses(file, "PLY4064", "signature");
  }

  [Test]
  public void SignatureMustBeExactlyPeWithTwoZeroBytes() {
    var file = Image();
    file[130] = 1;
    Refuses(file, "PLY4064", "signature");
  }

  [Test]
  public void AnUnsupportedImageMachineIsRefused()
    => Refuses(Image(machine: 0x200), "PLY4065", "machine");

  [Test]
  public void APortableRomIsRefused() {
    var file = Image();
    Put16(file, 152, 0x107);
    Refuses(file, "PLY4065", "magic");
  }

  [Test]
  public void ManagedAssembliesPointToTheMsilFrontend()
    => Refuses(System.IO.File.ReadAllBytes(typeof(PeCodecTests).Assembly.Location), "PLY4065", "managed assembly");

  [Test]
  public void ImportDirectoryMustBeInAFileBackedSection() {
    var file = Image();
    Directory(file, 1, 0x8000, 20);
    Refuses(file, "PLY4066", "import");
  }

  [Test]
  public void ImportLookupTableMustTerminateBeforeItsSectionEnds() {
    var file = Image();
    Directory(file, 1, 0x1100, 40);
    Put32(file, 0x300, 0x11FC);
    Put32(file, 0x30C, 0x1140);
    Put32(file, 0x310, 0x1148);
    "foo.dll\0"u8.CopyTo(file.AsSpan(0x340));
    Put32(file, 0x3FC, 0x80000007);
    Refuses(file, "PLY4066", "import");
  }

  [TestCase(0)]
  [TestCase(7)]
  [TestCase(9)]
  public void BaseRelocationBlocksNeedAHeaderAndWholeEntries(int length) {
    var file = Image();
    Directory(file, 5, 0x1100, 12);
    Put32(file, 0x300, 0x1000);
    Put32(file, 0x304, (uint)length);
    Refuses(file, "PLY4066", "base relocation");
  }

  [TestCase(96, 0)]
  [TestCase(104, 1)]
  [TestCase(224, 0)]
  [TestCase(232, 17)]
  public void OptionalHeaderLengthAndDirectoryCountAreIndependent(int optionalSize, int directoryCount) {
    var file = Image();
    var section = file.AsSpan(152 + 224, 40).ToArray();
    file.AsSpan(152 + 96, 512 - 152 - 96).Clear();
    section.CopyTo(file.AsSpan(152 + optionalSize));
    Put16(file, 148, optionalSize);
    Put32(file, 152 + 92, (uint)directoryCount);
    if (directoryCount == 0 && optionalSize >= 224) {
      Directory(file, 1, 0x8000, 20);
      Directory(file, 14, 0x1100, 1);
    }
    var result = Read(file);
    Assert.That(result.Problems, Is.Empty, string.Join(" ", result.Problems.Select(problem => problem.Message)));
    Assert.That(result.Value!.Sections.Single().Name, Is.EqualTo(".text"));
    Assert.That(result.Value.Imports, Is.Empty);
  }

  [Test]
  public void MoreDirectoriesThanTheOptionalHeaderCanHoldAreRejected() {
    var file = Image();
    Put32(file, 152 + 92, 17);
    Refuses(file, "PLY4064", "data directories");
  }

  [Test]
  public void UnknownBaseRelocationIsRetainedAndWarns() {
    var file = Image();
    Directory(file, 5, 0x1100, 12);
    Put32(file, 0x300, 0x1000);
    Put32(file, 0x304, 12);
    Put16(file, 0x308, 0xb023);
    var result = Read(file);
    Assert.That(result.Succeeded, Is.True);
    Assert.That(result.Problems.Single().Code, Is.EqualTo("PLY4067"));
    Assert.That(result.Value!.Relocations.First(), Is.EqualTo(new ImageRelocation(0x401023, RelocationKind.Unsupported, null, 0, 11)));
    Assert.That(result.Value.Relocations.Last().Kind, Is.EqualTo(RelocationKind.Padding));
  }

  [TestCase(0, 0, "symbol")]
  [TestCase(1, 20, "symbol")]
  [TestCase(1, 6, "symbol")]
  [TestCase(0, 6, "target")]
  public void InvalidCoffRelocationsAreRefused(int symbol, int type, string detail) {
    var file = Object((uint)symbol, (ushort)type, type == 6 && symbol == 0 ? 2u : 0);
    if (symbol == 0 && type == 0)
      file[17 + 74] = 1;
    Refuses(file, "PLY4066", detail);
  }

  [Test]
  public void UnmodeledCoffRelocationKeepsItsTargetAndIndex() {
    var result = Read(Object(0, 0xaa, 2));
    Assert.That(result.Succeeded, Is.True);
    Assert.That(result.Problems.Single().Code, Is.EqualTo("PLY4067"));
    Assert.That(result.Value!.Relocations.Single(), Is.EqualTo(new ImageRelocation(2, RelocationKind.Unsupported, "target", 0, 0xaa) {
      CoffSymbolIndex = 0,
      TargetSection = ".text"
    }));
  }

  [TestCase(0x1c4)]
  [TestCase(0xaa64)]
  public void ArmCoffObjectsAreOutsideTheAdmittedObjectFormats(int machine) {
    var file = Object(0, 6, 0);
    Put16(file, 0, machine);
    Assert.That(BinaryCodecRegistry.CreateDefault().Detect(file), Is.Null);
    Refuses(file, "PLY4065", "machine");
  }

  [Test]
  public void BigObjIsDiagnosedExplicitly() {
    byte[] header = new byte[56];
    Put16(header, 2, 0xffff);
    Put16(header, 4, 2);
    Put16(header, 6, 0x8664);
    new Guid("D1BAA1C7-BAEE-4BA9-AF20-FAF66AA4DCB8").TryWriteBytes(header.AsSpan(12));
    Refuses(header, "PLY4065", "bigobj");
  }

  private static BinaryResult<BinaryImage> Read(byte[] file) {
    var codec = BinaryCodecRegistry.CreateDefault().Find("pe");
    Assert.That(codec, Is.Not.Null, "default PE codec");
    return codec!.Read(file, null);
  }

  private static void Refuses(byte[] file, string code, string fragment) {
    var result = Read(file);
    Assert.That(result.Succeeded, Is.False);
    var problem = result.Problems.Single();
    Assert.That(problem.Code, Is.EqualTo(code));
    Assert.That(problem.Message, Does.Contain(fragment));
  }

  private static byte[] Object(uint symbol, ushort type, uint offset) {
    var file = new byte[96];
    Put16(file, 0, 0x14c);
    Put16(file, 2, 1);
    Put32(file, 8, 74);
    Put32(file, 12, 1);
    ".text"u8.CopyTo(file.AsSpan(20));
    Put32(file, 36, 4);
    Put32(file, 40, 60);
    Put32(file, 44, 64);
    Put16(file, 52, 1);
    Put32(file, 56, 0x60000020);
    Put32(file, 64, offset);
    Put32(file, 68, symbol);
    Put16(file, 72, type);
    "target"u8.CopyTo(file.AsSpan(74));
    Put16(file, 86, 1);
    file[90] = 2;
    Put32(file, 92, 4);
    return file;
  }

  private static byte[] Image(bool wide = false, int machine = 0x14c, int peOffset = 0x80) {
    var optional = peOffset + 24;
    var optionalSize = wide ? 240 : 224;
    var section = optional + optionalSize;
    var raw = (section + 40 + 0x1ff) & ~0x1ff;
    var file = new byte[raw + 0x200];
    "MZ"u8.CopyTo(file);
    Put32(file, 0x3c, (uint)peOffset);
    "PE\0\0"u8.CopyTo(file.AsSpan(peOffset));
    Put16(file, peOffset + 4, machine);
    Put16(file, peOffset + 6, 1);
    Put16(file, peOffset + 20, optionalSize);
    Put16(file, peOffset + 22, wide ? 0x22 : 0x102);
    Put16(file, optional, wide ? 0x20b : 0x10b);
    Put32(file, optional + 16, 0x1000);
    Put32(file, optional + 20, 0x1000);
    if (wide)
      BinaryPrimitives.WriteUInt64LittleEndian(file.AsSpan(optional + 24), 0x140000000);
    else
      Put32(file, optional + 28, 0x400000);
    Put32(file, optional + 32, 0x1000);
    Put32(file, optional + 36, 0x200);
    Put32(file, optional + 56, 0x2000);
    Put32(file, optional + 60, (uint)raw);
    Put16(file, optional + 68, 3);
    Put32(file, optional + (wide ? 108 : 92), 16);
    ".text"u8.CopyTo(file.AsSpan(section));
    Put32(file, section + 8, 0x300);
    Put32(file, section + 12, 0x1000);
    Put32(file, section + 16, 0x200);
    Put32(file, section + 20, (uint)raw);
    Put32(file, section + 36, 0x60000020);
    file[raw] = 0xC3;
    return file;
  }

  private static void Directory(byte[] file, int index, uint rva, uint size) {
    var offset = 152 + 96 + index * 8;
    Put32(file, offset, rva);
    Put32(file, offset + 4, size);
  }

  private static void Put16(byte[] file, int offset, int value)
    => BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(offset), (ushort)value);

  private static void Put32(byte[] file, int offset, uint value)
    => BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(offset), value);

}
