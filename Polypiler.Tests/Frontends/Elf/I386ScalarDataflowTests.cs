using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core.BinaryFormats;
using Polypiler.Core.Frontends.Elf;
using Polypiler.Core.IR;
using Polypiler.Core.MachineSemantics;

namespace Polypiler.Tests.Frontends.Elf;

/// <summary>
/// The Linux i386 cdecl lowering of the ELF frontend (#1654) on hand-assembled protected32 images, decoded by the x86
/// decoder of #932 through the CLI adapter. Every function starts at a multiple of <see cref="Stride"/> from
/// <see cref="Address"/>, so that a call can name its target by index.
/// </summary>
[TestFixture]
public sealed class I386ScalarDataflowTests {

  private const ulong Address = 0x401000;
  private const int Stride = 0x40;

  private static readonly byte[] _frame = [0x55, 0x89, 0xE5];  // push ebp; mov ebp, esp
  private static readonly byte[] _unframe = [0x5D, 0xC3];      // pop ebp; ret
  private static readonly byte[] _reserve = [0x83, 0xEC, 0x08]; // sub esp, 8
  private static readonly byte[] _release = [0x83, 0xC4, 0x08]; // add esp, 8

  private static byte[] Leaf => [0xB8, 42, 0, 0, 0, 0xC3]; // mov eax, 42; ret

  /// <summary><c>add_values</c> of the oracle: <c>mov eax, [ebp+8]; add eax, [ebp+12]</c> in a frame.</summary>
  private static byte[] Add => [.. _frame, 0x8B, 0x45, 0x08, 0x03, 0x45, 0x0C, .. _unframe];

  private static byte[] StoreArgument(int slot, int value)
    => slot == 0 ? [0xC7, 0x04, 0x24, .. BitConverter.GetBytes(value)] : [0xC7, 0x44, 0x24, (byte)(4 * slot), .. BitConverter.GetBytes(value)];

  /// <summary>A framed caller at index <paramref name="self"/> that runs <paramref name="before"/>, calls the function at index <paramref name="callee"/> and runs <paramref name="after"/>.</summary>
  private static byte[] Caller(int self, int callee, byte[] before, byte[]? after = null) {
    byte[] head = [.. _frame, .. _reserve, .. before];
    var relative = Stride * (callee - self) - (head.Length + 5);
    return [.. head, 0xE8, .. BitConverter.GetBytes(relative), .. after ?? [], .. _release, .. _unframe];
  }

  [Test]
  public void FramelessRegisterLeaf() {
    // mov ecx, -1; mov edx, ecx; add edx, -2; mov eax, edx; add ecx, 5 (dead); ret
    byte[] bytes = [0xB9, 0xFF, 0xFF, 0xFF, 0xFF, 0x89, 0xCA, 0x83, 0xC2, 0xFE, 0x89, 0xD0, 0x83, 0xC1, 0x05, 0xC3];
    Assert.That(Interpret(Image(bytes)), Is.EqualTo(-3));
  }

  [Test]
  public void FramedZeroArgumentLeaf() => Assert.That(Interpret(Image([.. _frame, 0xB8, 7, 0, 0, 0, .. _unframe])), Is.EqualTo(7));

  [TestCase(-40, 7, -33)]
  [TestCase(int.MaxValue, 1, int.MinValue)]
  [TestCase(int.MinValue, -1, int.MaxValue)]
  [TestCase(-1, -1, -2)]
  public void TwoStackArguments(int first, int second, int expected) {
    var image = Image(Caller(0, 1, [.. StoreArgument(0, first), .. StoreArgument(1, second)]), Add);
    Assert.That(Interpret(image), Is.EqualTo(expected));
    var callee = Lift(image).Functions.Single(function => !function.IsPublic);
    Assert.That(callee.Parameters.Select(parameter => parameter.Type), Is.EqualTo(new[] { IrType.I32, IrType.I32 }));
  }

  [Test]
  public void OneStackArgument() {
    byte[] twice = [.. _frame, 0x8B, 0x45, 0x08, 0x03, 0x45, 0x08, .. _unframe]; // mov eax, [ebp+8]; add eax, [ebp+8]
    var image = Image(Caller(0, 1, StoreArgument(0, -21)), twice);
    Assert.That(Interpret(image), Is.EqualTo(-42));
    Assert.That(Lift(image).Functions.Single(function => !function.IsPublic).Parameters, Has.Count.EqualTo(1));
  }

  [Test]
  public void TheOutgoingAreaIsAlsoReachedThroughEbp() {
    // mov eax, 20; mov [ebp-8], eax; mov eax, 22; mov [ebp-4], eax; call add
    byte[] stores = [0xB8, 20, 0, 0, 0, 0x89, 0x45, 0xF8, 0xB8, 22, 0, 0, 0, 0x89, 0x45, 0xFC];
    Assert.That(Interpret(Image(Caller(0, 1, stores), Add)), Is.EqualTo(42));
  }

  [Test]
  public void TheResultOfACallFlowsIntoTheCaller() {
    // f0 calls f1 with 40 and 2 and adds 100 to the result; f1 = add.
    byte[] after = [0x83, 0xC0, 0x64];
    var image = Image(Caller(0, 1, [.. StoreArgument(0, 40), .. StoreArgument(1, 2)], after), Add);
    Assert.That(Interpret(image), Is.EqualTo(142));
  }

  [Test]
  public void RepeatedCallsReuseTheLiftedCallee() {
    byte[] second = [.. StoreArgument(0, 1), .. StoreArgument(1, 2), 0xE8];
    var caller = Caller(0, 1, [.. StoreArgument(0, 20), .. StoreArgument(1, 22)], second);
    // Patch the second call: it sits after the stores of `after`, at the end of the caller before release and unframe.
    var position = caller.Length - _release.Length - _unframe.Length - 1;
    caller = [.. caller[..(position + 1)], .. BitConverter.GetBytes(Stride - (position + 5)), .. caller[(position + 1)..]];
    var lifted = Lift(Image(caller, Add));
    Assert.That(lifted.Functions, Has.Count.EqualTo(2));
    Assert.That(IrInterpreter.Call(lifted, "Run", []), Is.EqualTo(3));
  }

  [TestCase(0, false)]
  [TestCase(1, false)]
  [TestCase(511, true)]
  [TestCase(512, true)]
  [TestCase(513, false)]
  public void FunctionByteBudget(int size, bool admitted) {
    var bytes = new byte[Math.Max(size, 1)];
    if (size >= 6) {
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
    }

    bytes[^1] = 0xC3;
    var image = Image(bytes);
    image = image with { Symbols = [image.Symbols[0] with { Size = (ulong)size }] };
    if (admitted)
      Assert.That(Interpret(image), Is.EqualTo(42));
    else
      Refused(image, size == 1 ? "at 0x401000: uninitialized register EAX" : "512 file bytes");
  }

  [TestCase(31, true)]
  [TestCase(32, true)]
  [TestCase(33, false)]
  public void DistinctRoutineBudget(int count, bool admitted) {
    var functions = Enumerable.Range(0, count - 1).Select(index => Caller(index, index + 1, [])).Append(Leaf).ToArray();
    var image = Image(functions);
    if (admitted)
      Assert.That(Interpret(image), Is.EqualTo(42));
    else
      Refused(image, "32 functions");
  }

  [TestCase(0x8B, 0x45, 0x08, null)]           // mov eax, [ebp+8]
  [TestCase(0x8B, 0x45, 0x0C, null)]           // mov eax, [ebp+12]
  [TestCase(0x8B, 0x45, 0x00, "memory operand")] // saved EBP
  [TestCase(0x8B, 0x45, 0x04, "memory operand")] // return address
  [TestCase(0x8B, 0x45, 0x10, "memory operand")] // a third argument
  [TestCase(0x8B, 0x45, 0x09, "memory operand")] // misaligned
  [TestCase(0x89, 0x45, 0x08, "an incoming parameter slot is read-only")] // mov [ebp+8], eax
  public void IncomingArgumentSlots(int opcode, int modrm, int displacement, string? refusal) {
    // The callee loads eax with 5 first, so that a store has a defined value.
    byte[] callee = [.. _frame, 0xB8, 5, 0, 0, 0, (byte)opcode, (byte)modrm, (byte)displacement, .. _unframe];
    var image = Image(Caller(0, 1, [.. StoreArgument(0, 20), .. StoreArgument(1, 22)]), callee);
    if (refusal is null)
      Assert.That(Interpret(image), Is.EqualTo(displacement == 8 ? 20 : 22));
    else
      Refused(image, $"at 0x{Address + Stride + 8:X}: {refusal}");
  }

  [TestCase(new byte[] { 0x8B, 0x04, 0x24 }, null)]             // mov eax, [esp]
  [TestCase(new byte[] { 0x8B, 0x44, 0x24, 0x04 }, null)]       // mov eax, [esp+4]
  [TestCase(new byte[] { 0x8B, 0x45, 0xF8 }, null)]             // mov eax, [ebp-8]
  [TestCase(new byte[] { 0x8B, 0x45, 0xFC }, null)]             // mov eax, [ebp-4]
  [TestCase(new byte[] { 0x8B, 0x44, 0x24, 0x08 }, "memory operand")] // above the area
  [TestCase(new byte[] { 0x8B, 0x44, 0x24, 0x02 }, "memory operand")] // misaligned
  [TestCase(new byte[] { 0x8B, 0x45, 0xF4 }, "memory operand")]       // below the area
  public void OutgoingArgumentSlots(byte[] load, string? refusal) {
    // Store 9 into both slots, then load one of them as the result.
    byte[] body = [.. _frame, .. _reserve, .. StoreArgument(0, 9), .. StoreArgument(1, 9), .. load, .. _release, .. _unframe];
    var image = Image(body);
    if (refusal is null)
      Assert.That(Interpret(image), Is.EqualTo(9));
    else
      Refused(image, $"at 0x{Address + 6 + 15:X}: {refusal}");
  }

  [Test]
  public void AnOutgoingSlotIsUndefinedBeforeItsStore() {
    byte[] body = [.. _frame, .. _reserve, 0x8B, 0x04, 0x24, .. _release, .. _unframe];
    Refused(Image(body), "at 0x401006: outgoing slot [esp+0] is undefined");
  }

  [Test]
  public void ACallNeedsEveryArgumentOfItsCallee() {
    var image = Image(Caller(0, 1, StoreArgument(0, 20)), Add);
    Refused(image, $"at 0x{Address + 13:X}: outgoing argument [esp+4] is undefined");
  }

  [Test]
  public void ACallInvalidatesVolatileRegistersAndTheOutgoingArea() {
    // mov ecx, 1 before the call, mov eax, ecx after it: ECX is undefined after the call.
    var image = Image(Caller(0, 1, [0xB9, 1, 0, 0, 0], [0x89, 0xC8]), Leaf);
    Refused(image, "uninitialized register ECX");
    image = Image(Caller(0, 1, StoreArgument(0, 3), [0x8B, 0x04, 0x24]), Leaf);
    Refused(image, "outgoing slot [esp+0] is undefined");
  }

  [TestCase("C3", "uninitialized register EAX")]
  [TestCase("B82A000000", "near RET")]
  [TestCase("B82A000000C20400", "near RET")]                      // ret 4 (callee pop)
  [TestCase("B82A000000E800000000C3", "outgoing area")]           // call in a frameless leaf
  [TestCase("5589E5B82A000000E8000000005DC3", "outgoing area")]   // call in a frame without the area
  [TestCase("5589E5B82A00000090C3", "EBP must be restored")]
  [TestCase("5589E583EC08B82A0000005DC3", "instruction 'sub'")]   // unmatched frame adjustment
  [TestCase("5589E583EC04B82A00000083C4045DC3", "instruction 'sub'")] // a four-byte area
  [TestCase("B82A000000FFD0C3", "direct near calls")]             // call eax
  [TestCase("B82A00000089C3C3", "register EBX")]
  [TestCase("89C8C3", "uninitialized register ECX")]
  [TestCase("B82A00000066C3", "prefix")]
  [TestCase("B82A000000CD80C3", "instruction 'int'")]
  [TestCase("B82A0000008B04248B0424C3", "memory operand")]       // stack access without a frame
  [TestCase("8B4508C3", "memory operand")]
  [TestCase("5589E58B45085DC3", "takes no parameters")]           // the entry reads a parameter
  public void ShapesOutsideTheProfileAreRefused(string machineCode, string detail)
    => Refused(Image(Convert.FromHexString(machineCode)), detail);

  [Test]
  public void CallTargetsMustBeOneLocalFunction() {
    var image = Image(Caller(0, 1, []), Leaf);
    Refused(image with { Symbols = [image.Symbols[0], image.Symbols[1] with { Address = Address + Stride + 1 }] }, "call target does not name one local function");
    Refused(image with { Symbols = [image.Symbols[0]] }, "call target");
    Refused(Image(Caller(0, 0, [])), "recursive call");
    Refused(Image(Caller(0, 1, []), Caller(1, 0, [])), "recursive call");
  }

  [Test]
  public void TruncatedAndInvalidBytesKeepTheDecoderDiagnostic() {
    var truncated = Lift(Image([0xB8, 42, 0]), succeed: false);
    Assert.That(truncated.Diagnostics, Has.Exactly(1).Matches<Polypiler.Core.Diagnostic>(diagnostic
      => diagnostic.Code == "PLY3701" && diagnostic.File == "test.elf" && diagnostic.Message.Contains("0x401000", StringComparison.Ordinal)));
    var invalid = Lift(Image([0xB8, 42, 0, 0, 0, 0x0F, 0x0B, 0xC3]), succeed: false); // ud2
    Assert.That(invalid.Diagnostics.Select(diagnostic => diagnostic.Code), Is.EqualTo(new[] { "PLY4091" }).Or.EqualTo(new[] { "PLY3700" }));
    Assert.That(invalid.Diagnostics.Single().Message, Does.Contain("0x401005").IgnoreCase);
  }

  [Test]
  public void ImagesOutsideTheProfileAreRefused() {
    var image = Image(Leaf);
    Refused(image with { Mode = "real16" }, "ET_EXEC image");
    Refused(image with { ObjectType = "ET_REL" }, "ET_EXEC image");
    Refused(image with { RequiresRuntimeLoader = true }, "dynamic");
    Refused(image with { Imports = [new(Address, "other", null, null)] }, "imports");
    Refused(image with { Symbols = [image.Symbols[0], image.Symbols[0] with { Address = Address + 1 }] }, "one function symbol");
    Refused(image with { Sections = [image.Sections[0] with { Writable = true }] }, "read-only code");
    Refused(image with { Relocations = [new(Address + 1, RelocationKind.Absolute, null, 0, 1)] }, "relocation");
    var unavailable = ElfScalarFrontend.ImportImage("test.elf", image, "entry");
    Assert.That(unavailable.Diagnostics.Single().Message, Does.Contain("no protected32 x86 decoder"));
  }

  [Test]
  public void TheAdapterCarriesEveryOperandOfTheDecoder() {
    var decoder = new X86Protected32Decoder();
    var store = decoder.Decode([0xC7, 0x44, 0x24, 0x04, 0xD8, 0xFF, 0xFF, 0xFF], Address).Instruction!;
    Assert.That(store, Is.EqualTo(new Protected32Instruction(Address, 8, "mov",
      [new NativeOperand.Memory("esp", null, 1, 4, null, 32), new NativeOperand.Immediate(0xFFFFFFD8, 32)], false)));
    Assert.That(decoder.Decode([0xE8, 0, 0, 0, 0], Address).Instruction!.Operands, Is.EqualTo(new NativeOperand[] { new NativeOperand.Relative(Address + 5) }));
    Assert.That(X86Protected32Decoder.Operand(new Polypiler.Core.Frontends.X86.X86Operand.FarPointer(8, 0, 32)), Is.InstanceOf<NativeOperand.Other>());
    Assert.That(decoder.Decode([0x66, 0x89, 0xC0], Address).Instruction!.Prefixed, Is.True); // mov ax, ax
    Assert.That(decoder.Decode([0x0F], Address).Instruction, Is.Null);
  }

  private static BinaryImage Image(params byte[][] functions) {
    var bytes = new byte[Stride * (functions.Length - 1) + functions[^1].Length];
    bytes.AsSpan().Fill(0xCC);
    var symbols = new List<ImageSymbol>();
    for (var index = 0; index < functions.Length; ++index) {
      functions[index].CopyTo(bytes, Stride * index);
      symbols.Add(new(index == 0 ? "entry" : $"f{index}", Address + (ulong)(Stride * index), (ulong)functions[index].Length, SymbolKind.Function, null));
    }

    return new("elf", "x86", "protected32", ByteOrder.Little,
      [new(".text", Address, bytes, (ulong)bytes.Length, true, false, true)], [.. symbols], [], [], []) { ObjectType = "ET_EXEC" };
  }

  private static IrModule Lift(BinaryImage image) {
    var lifted = Lift(image, succeed: true);
    return lifted.Module!;
  }

  private static ElfScalarImportResult Lift(BinaryImage image, bool succeed) {
    var lifted = ElfScalarFrontend.ImportImage("test.elf", image, "entry", new X86Protected32Decoder());
    if (succeed) {
      Assert.That(lifted.Diagnostics, Is.Empty);
      Assert.That(lifted.Module, Is.Not.Null);
    } else {
      Assert.That(lifted.Module, Is.Null);
    }

    return lifted;
  }

  private static object? Interpret(BinaryImage image) => IrInterpreter.Call(Lift(image), "Run", []);

  private static void Refused(BinaryImage image, string detail) {
    var lifted = Lift(image, succeed: false);
    Assert.That(lifted.Diagnostics, Has.Exactly(1).Matches<Polypiler.Core.Diagnostic>(
      diagnostic => diagnostic.Code == "PLY4091" && diagnostic.Message.Contains(detail, StringComparison.OrdinalIgnoreCase)),
      string.Join("; ", lifted.Diagnostics));
  }

}
