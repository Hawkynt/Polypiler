using System;
using System.Buffers.Binary;
using System.Collections.Immutable;
using NUnit.Framework;
using Polypiler.Core.BinaryFormats;
using Polypiler.Core.Frontends.Elf;
using Polypiler.Core.IR;
using Polypiler.Core.MachineSemantics;

namespace Polypiler.Tests.Frontends.Elf;

[TestFixture]
public sealed class ElfScalarDataflowTests {

  private const ulong Address = 0x401000;

  private static byte[] Leaf => [0xB8, 42, 0, 0, 0, 0xC3]; // mov eax, 42; ret

  [Test]
  public void FramelessLeafUsesDefinedRegistersAndSignedImmediates() {
    byte[] bytes = [0x41, 0xB8, 0xFF, 0xFF, 0xFF, 0xFF, // mov r8d, -1
      0x41, 0x8B, 0xC0,                                // mov eax, r8d
      0x83, 0xC0, 0xFE,                                // add eax, -2
      0x89, 0xC1,                                      // mov ecx, eax
      0x83, 0xC1, 0x05,                                // add ecx, 5 (dead)
      0xC3];
    Assert.That(Interpret(Image(bytes)), Is.EqualTo(-3));
  }

  [Test]
  public void RepeatedDirectCallsReuseTheLiftedCallee() {
    // push rbp; mov rbp, rsp; call leaf; call leaf; pop rbp; ret; leaf: mov eax, 42; ret
    byte[] entry = [0x55, 0x48, 0x89, 0xE5, 0xE8, 7, 0, 0, 0, 0xE8, 2, 0, 0, 0, 0x5D, 0xC3];
    byte[] bytes = [.. entry, .. Leaf];
    var image = Image(bytes) with {
      Symbols = [
        new("entry", Address, (ulong)entry.Length, SymbolKind.Function, null),
        new("leaf", Address + (ulong)entry.Length, (ulong)Leaf.Length, SymbolKind.Function, null)
      ]
    };
    Assert.That(Interpret(image), Is.EqualTo(42));
  }

  [TestCase(511, true)]
  [TestCase(512, true)]
  [TestCase(513, false)]
  public void FunctionByteBudget(int size, bool admitted) {
    // Exactly size bytes, including the return. Two-byte MOVs and a three-byte ADD
    // fill the middle while keeping all instructions inside the declared symbol.
    var bytes = new byte[size];
    Leaf.AsSpan(0, 5).CopyTo(bytes);
    var offset = 5;
    if ((size - 6) % 2 != 0) {
      bytes[offset++] = 0x83; // add eax, 0
      bytes[offset++] = 0xC0;
      bytes[offset++] = 0x00;
    }

    while (offset < size - 1) {
      bytes[offset++] = 0x89; // mov eax, eax
      bytes[offset++] = 0xC0;
    }

    bytes[offset] = 0xC3;
    var image = Image(bytes);
    if (admitted)
      Assert.That(Interpret(image), Is.EqualTo(42));
    else
      Refused(image, "512 file bytes");
  }

  [TestCase(31, true)]
  [TestCase(32, true)]
  [TestCase(33, false)]
  public void DistinctRoutineBudget(int count, bool admitted) {
    byte[] caller = [0x55, 0x48, 0x89, 0xE5, 0xE8, 2, 0, 0, 0, 0x5D, 0xC3];
    var bytes = new byte[(count - 1) * caller.Length + Leaf.Length];
    var symbols = ImmutableArray.CreateBuilder<ImageSymbol>();
    for (var index = 0; index < count - 1; ++index) {
      var offset = index * caller.Length;
      caller.CopyTo(bytes, offset);
      symbols.Add(new(index == 0 ? "entry" : $"f{index}", Address + (ulong)offset, (ulong)caller.Length, SymbolKind.Function, null));
    }

    Leaf.CopyTo(bytes, bytes.Length - Leaf.Length);
    symbols.Add(new("leaf", Address + (ulong)(bytes.Length - Leaf.Length), (ulong)Leaf.Length, SymbolKind.Function, null));
    var image = Image(bytes) with { Symbols = symbols.ToImmutable() };
    if (admitted)
      Assert.That(Interpret(image), Is.EqualTo(42));
    else
      Refused(image, "32 functions");
  }

  [TestCase("B82A000000", "end with a near RET")]
  [TestCase("B82A000000F3C3", "prefix")]
  [TestCase("B82A0000002EC3", "prefix")]
  [TestCase("B82A000000C390C3", "Ret")]
  [TestCase("B82A000000E800000000C3", "aligned RBP frame")]
  [TestCase("554889E5B82A00000090C3", "RBP must be restored")]
  [TestCase("B82A0000008B4500C3", "red-zone")]
  [TestCase("554889E5B82A0000008945FD5DC3", "red-zone")]
  [TestCase("554889E5B82A00000089457C5DC3", "red-zone")]
  [TestCase("B82A00000089C3C3", "register EBX")]
  [TestCase("89F8C3", "uninitialized register EDI")]
  public void InvalidNativeFramesAndOperandsAreRefused(string machineCode, string detail)
    => Refused(Image(Convert.FromHexString(machineCode)), detail);

  [TestCase(-128, true)]
  [TestCase(-4, true)]
  [TestCase(-132, false)]
  [TestCase(-3, false)]
  public void AlignedRedZoneSlotBoundaries(int displacement, bool admitted) {
    byte[] bytes = [0x55, 0x48, 0x89, 0xE5, 0xB8, 42, 0, 0, 0,
      0x89, 0x85, 0, 0, 0, 0, // mov [rbp + disp32], eax
      0x8B, 0x85, 0, 0, 0, 0, // mov eax, [rbp + disp32]
      0x5D, 0xC3];
    BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(11), displacement);
    BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(17), displacement);
    var image = Image(bytes);
    if (admitted)
      Assert.That(Interpret(image), Is.EqualTo(42));
    else
      Refused(image, "red-zone");
  }

  [Test]
  public void CallsInvalidateCallerSavedRegistersAndRedZoneSlots() {
    // mov edi,42; mov [rbp-4],edi; call leaf; mov eax,[rbp-4]; pop rbp; ret
    byte[] bytes = [0x55, 0x48, 0x89, 0xE5, 0xBF, 42, 0, 0, 0,
      0x89, 0x7D, 0xFC, 0xE8, 5, 0, 0, 0, 0x8B, 0x45, 0xFC, 0x5D, 0xC3, .. Leaf];
    var image = Image(bytes);
    image = image with { Symbols = [image.Symbols[0] with { Size = 22 }, new("leaf", Address + 22, (ulong)Leaf.Length, SymbolKind.Function, null)] };
    Refused(image, "uninitialized stack slot");
    bytes[18] = 0xC7; // mov eax, edi
    bytes[19] = 0x5D; // pop rbp
    bytes[20] = 0xC3; // ret (symbol ends here)
    Refused(image with { Symbols = [image.Symbols[0] with { Size = 21 }, image.Symbols[1]] }, "uninitialized register EDI");
  }

  [Test]
  public void ProfilesWithoutDefinedExecutableCodeAreRefused() {
    var image = Image(Leaf);
    Refused(image with { ObjectType = "ET_DYN" }, "ET_EXEC");
    Refused(image with { Isa = "x86", Mode = "protected32" }, "no protected32 x86 decoder");
    Refused(image with { ByteOrder = ByteOrder.Big }, "little-endian");
    Refused(image with { RequiresRuntimeLoader = true }, "dynamic");
    Refused(image with { Imports = [new(Address, "other", null, null)] }, "imports");
    Refused(image with { Symbols = [image.Symbols[0], image.Symbols[0] with { Address = Address + 1 }] }, "one function symbol");
    Refused(image with { Symbols = [image.Symbols[0] with { Size = 0 }] }, "file bytes");
    Refused(image with { Symbols = [image.Symbols[0] with { Address = ulong.MaxValue - 1 }] }, "file bytes");
    Refused(image with { Sections = [image.Sections[0] with { Writable = true }] }, "read-only code");
    Refused(image with { Sections = [image.Sections[0], image.Sections[0] with { Name = ".alt" }] }, "one file-backed");
    Refused(image with { Sections = [image.Sections[0] with { Bytes = Leaf[..^1] }] }, "file-backed");
    Refused(image with { Sections = [image.Sections[0] with { Bytes = ReadOnlyMemory<byte>.Empty }] }, "file-backed");
    Refused(image with { Relocations = [new(Address + 5, RelocationKind.Absolute, null, 0, 1)] }, "relocation");
    Assert.That(Interpret(image with { Relocations = [new(Address - 1, RelocationKind.Absolute, null, 0, 1), new(Address + 6, RelocationKind.Absolute, null, 0, 1)] }), Is.EqualTo(42));
  }

  private static BinaryImage Image(byte[] bytes)
    => new("elf", "x64", "long64", ByteOrder.Little,
        [new(".text", Address, bytes, (ulong)bytes.Length, true, false, true)],
        [new("entry", Address, (ulong)bytes.Length, SymbolKind.Function, null)], [], [], []) { ObjectType = "ET_EXEC" };

  private static object? Interpret(BinaryImage image) {
    var lifted = ElfScalarFrontend.ImportImage("test.elf", image, "entry");
    Assert.That(lifted.Diagnostics, Is.Empty);
    Assert.That(lifted.Module, Is.Not.Null);
    return IrInterpreter.Call(lifted.Module!, "Run", []);
  }

  private static void Refused(BinaryImage image, string detail) {
    var lifted = ElfScalarFrontend.ImportImage("test.elf", image, "entry");
    Assert.That(lifted.Module, Is.Null);
    Assert.That(lifted.Diagnostics, Has.Exactly(1).Matches<Polypiler.Core.Diagnostic>(
      diagnostic => diagnostic.Code == "PLY4091" && diagnostic.Message.Contains(detail, StringComparison.OrdinalIgnoreCase)));
  }

}
