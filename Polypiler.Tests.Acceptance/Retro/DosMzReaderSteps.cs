using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using NUnit.Framework;
using Polypiler.Core.BinaryFormats;
using Polypiler.Prototype.Testing;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Retro;

/// <summary>Checks passive DOS MZ reading and relocation preservation over pinned native bytes.</summary>
[Binding, Scope(Feature = "Read a DOS MZ executable without modifying its image bytes")]
public sealed class DosMzReaderSteps {

  private const string _relocHash = "b87c2afac2d9cbe71aae7fddc37a5a94903459f7aacc603190ce663aedd1d976";

  private byte[] _bytes = [];
  private BinaryResult<LoadedBinary> _result = null!;

  [Given("the pinned RELOC.EXE and a manifest loading its module at 0x1100")]
  public void PinnedReloc() {
    var path = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "retro", "x86-16", "loader", "RELOC.EXE");
    this._bytes = File.ReadAllBytes(path);
    Assert.That(Convert.ToHexStringLower(SHA256.HashData(this._bytes)), Is.EqualTo(_relocHash), path);
  }

  [Given("the same executable with its relocation offset changed to 18")]
  public void RelocationBeyondBody() {
    this.PinnedReloc();
    this._bytes = [.. this._bytes];
    BinaryPrimitives.WriteUInt16LittleEndian(this._bytes.AsSpan(0x1C), 18);
  }

  [When("the MZ image is read")]
  public void ReadImage() {
    var tempDir = Path.Combine(Path.GetTempPath(), "polypiler-mz-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(tempDir);
    try {
      var exePath = Path.Combine(tempDir, "RELOC.EXE");
      File.WriteAllBytes(exePath, this._bytes);
      var manifestPath = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "retro", "x86-16", "mz-reader", "manifest.json");
      var json = JsonNode.Parse(File.ReadAllText(manifestPath))!.AsObject();
      json["image"]!["path"] = "RELOC.EXE";
      json["image"]!["sha256"] = Convert.ToHexStringLower(SHA256.HashData(this._bytes));
      var manifest = BinaryManifest.Parse(json.ToJsonString(), manifestPath, tempDir);
      Assert.That(manifest.Succeeded, Is.True, string.Join("\n", manifest.Problems));
      this._result = ImageBuilder.Load(manifest.Value!);
    } finally {
      Directory.Delete(tempDir, recursive: true);
    }
  }

  [Then("its declared load module is exactly 19 bytes")]
  public void DeclaredLoadModule() {
    Assert.That(this._result.Succeeded, Is.True, string.Join("\n", this._result.Problems));
    var section = this._result.Value!.Image.Sections.Single();
    Assert.That((section.Address, section.Size, section.Readable, section.Writable, section.Executable),
      Is.EqualTo((0x1100UL, 19UL, true, true, true)));
    Assert.That(section.Bytes.ToArray(), Is.EqualTo(this._bytes[32..]));
  }

  [Then("the entry is 0x1100 and its recorded fixup is at 0x1103")]
  public void EntryAndFixup() {
    var image = this._result.Value!.Image;
    Assert.That(image.Entries, Is.EqualTo(new[] { 0x1100UL }));
    var fixup = image.Relocations.Single();
    Assert.That(fixup, Is.EqualTo(new ImageRelocation(0x1103UL, RelocationKind.SegmentBaseRelative, null, 0, 0)));
  }

  [Then("the original word at the fixup is still 0x0000")]
  public void OriginalWordIntact() {
    var image = this._result.Value!.Image;
    var low = image.ByteAt(0x1103UL);
    var high = image.ByteAt(0x1104UL);
    Assert.That((low, high), Is.EqualTo(((byte?)0x00, (byte?)0x00)));
  }

  [Then("reading fails with \"PLY3641\" and produces no image")]
  public void FailsWithPly3641() {
    Assert.That(this._result.Succeeded, Is.False);
    Assert.That(this._result.Value, Is.Null);
    Assert.That(this._result.Problems.Single().Code, Is.EqualTo("PLY3641"));
  }

}
