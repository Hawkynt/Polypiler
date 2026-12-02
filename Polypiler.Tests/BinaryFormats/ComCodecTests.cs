using System;
using System.Linq;
using System.Security.Cryptography;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.BinaryFormats;
using Polypiler.Core.MachineSemantics;

namespace Polypiler.Tests.BinaryFormats;

[TestFixture]
public sealed class ComCodecTests {

  [Test]
  public void RegistryOnlySelectsComExplicitly() {
    byte[] bytes = [0xc3];
    var registry = BinaryCodecRegistry.CreateDefault();
    var selected = registry.Select(bytes, "com", "ret.com");
    Assert.That(selected.Succeeded, Is.True, string.Join("\n", selected.Problems));
    Assert.That(selected.Value!.Id, Is.EqualTo("com"));
    Assert.That(selected.Value.CanRead(bytes), Is.False);
    Assert.That(registry.Detect(bytes), Is.Null);
    Assert.That(registry.Select(bytes, null, "ret.com").Problems.Single().Code, Is.EqualTo("PLY4059"));
    Assert.That(registry.Select(bytes, "raw", "ret.com").Value!.Id, Is.EqualTo("raw"));
  }

  [TestCase("0x100", 0x100UL)]
  [TestCase("0x1100", 0x1100UL)]
  public void ComRetainsEveryByteAndItsEntryAddress(string address, ulong expected) {
    byte[] bytes = [0xb8, 0x2a, 0x4c, 0xcd, 0x21];
    using var scratch = new BinaryTesting();
    var result = ImageBuilder.Load(scratch.Write("exit42.com", bytes), Manifest(bytes, address));
    Assert.That(result.Succeeded, Is.True, string.Join("\n", result.Problems));
    var loaded = result.Value!;
    var image = loaded.Image;
    var section = image.Sections.Single();
    Assert.Multiple(() => {
      Assert.That((image.Container, image.Isa, image.Mode, image.ByteOrder), Is.EqualTo(("com", "i8086", "real16", ByteOrder.Little)));
      Assert.That(image.Entries, Is.EqualTo(new[] { expected }));
      Assert.That(loaded.Entries.Single().Address, Is.EqualTo(expected));
      Assert.That((section.Address, section.Size, section.Readable, section.Writable, section.Executable),
        Is.EqualTo((expected, (ulong)bytes.Length, true, true, true)));
      Assert.That(section.Bytes.ToArray(), Is.EqualTo(bytes));
      Assert.That(image.Imports, Is.Empty);
      Assert.That(image.Relocations, Is.Empty);
      Assert.That(image.Symbols, Is.Empty);
      Assert.That(image.ByteAt(expected - 1), Is.Null);
      Assert.That(image.ByteAt(expected + (ulong)bytes.Length), Is.Null);
    });
  }

  [TestCase(0, false)]
  [TestCase(1, true)]
  [TestCase(65277, true)]
  [TestCase(65278, true)]
  [TestCase(65279, false)]
  public void PortableBoundIncludesSpaceForTheMandatoryStackWord(int length, bool admitted) {
    var bytes = new byte[length];
    var result = Codec().Read(bytes, Manifest(bytes));
    Assert.That(result.Succeeded, Is.EqualTo(admitted));
    if (admitted)
      Assert.That(result.Value!.Sections.Single().Size, Is.EqualTo((ulong)length));
    else
      Refused(result, "PLY3646", "1 to 65278 bytes", ExitCode.InvalidSource);
  }

  [TestCase("4d5ab82a4ccd21", 25, true)]
  [TestCase("5a4db82a4ccd21", 25, true)]
  [TestCase("4d5ab82a4ccd21", 26, false)]
  [TestCase("5a4db82a4ccd21", 26, false)]
  [TestCase("4d5a33000100010002001100ffff020000010000000000001c000000030000000e5ab8000039d07505b82a4ccd21b8014ccd21", 51, false)]
  public void DosHeaderRecognitionNeedsAtLeastTwentySixBytes(string prefix, int length, bool admitted) {
    var bytes = new byte[length];
    Convert.FromHexString(prefix).CopyTo(bytes, 0);
    var result = Codec().Read(bytes, Manifest(bytes));
    Assert.That(result.Succeeded, Is.EqualTo(admitted));
    if (admitted)
      Assert.That(result.Value!.Sections.Single().Bytes.ToArray(), Is.EqualTo(bytes));
    else
      Refused(result, "PLY3646", "EXE signature", ExitCode.InvalidSource);
  }

  [TestCase(null, 1, "loadAddress")]
  [TestCase("0xF0", 1, "PSP")]
  [TestCase("0x101", 1, "paragraph")]
  [TestCase("0xFFFF0", 15, null)]
  [TestCase("0xFFFF0", 16, null)]
  [TestCase("0xFFFF0", 17, "20-bit")]
  [TestCase("0x100000", 1, "20-bit")]
  [TestCase("0xFFFFFFFFFFFFFFF0", 1, "20-bit")]
  public void LinearEntryAndImageFitTheDeclaredDosAddressSpace(string? address, int size, string? error) {
    var bytes = new byte[size];
    var result = Codec().Read(bytes, Manifest(bytes, address));
    if (error is null)
      Assert.That(result.Succeeded, Is.True, string.Join("\n", result.Problems));
    else
      Refused(result, "PLY4055", error);
  }

  [TestCase("arm", "real16", null, "isa")]
  [TestCase("i8086", "protected32", null, "mode")]
  [TestCase("i8086", "real16", "big", "byteOrder")]
  public void ConflictingManifestFactsAreRefused(string isa, string mode, string? order, string field) {
    byte[] bytes = [0xc3];
    Refused(Codec().Read(bytes, Manifest(bytes, isa: isa, mode: mode, order: order)), "PLY4057", field);
  }

  [Test]
  public void TheComManifestMustBeExplicitAndItsShaMustMatch() {
    byte[] bytes = [0xc3];
    var codec = Codec();
    Refused(codec.Read(bytes, null), "PLY4055", "manifest");
    Refused(codec.Read(bytes, Manifest(bytes, container: "raw")), "PLY4055", "container");
    using var scratch = new BinaryTesting();
    var image = scratch.Write("ret.com", bytes);
    var result = ImageBuilder.Load(image, Manifest([0x90]));
    Assert.That(result.Value, Is.Null);
    Assert.That(result.Problems.Single().Code, Is.EqualTo("PLY4056"));
  }

  private static IBinaryCodec Codec() {
    var codec = BinaryCodecRegistry.CreateDefault().Find("com");
    Assert.That(codec, Is.Not.Null);
    return codec!;
  }

  private static BinaryManifest Manifest(byte[] bytes, string? address = "0x1100", string isa = "i8086",
    string mode = "real16", string? order = null, string container = "com") {
    var json = BinaryTesting.Json("min.json");
    json["image"]!["sha256"] = Convert.ToHexStringLower(SHA256.HashData(bytes));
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
    json["entries"]![0]!["address"] = address ?? "0x1100";
    var result = BinaryManifest.Parse(json.ToJsonString(), "com.json", ".");
    Assert.That(result.Succeeded, Is.True, string.Join("\n", result.Problems));
    return result.Value!;
  }

  private static void Refused(BinaryResult<BinaryImage> result, string code, string detail, ExitCode exit = ExitCode.EnvironmentError) {
    Assert.That(result.Value, Is.Null);
    var problem = result.Problems.Single();
    Assert.That(problem.Code, Is.EqualTo(code));
    Assert.That(problem.Message, Does.Contain(detail));
    Assert.That(problem.ExitCode, Is.EqualTo(exit));
  }

}
