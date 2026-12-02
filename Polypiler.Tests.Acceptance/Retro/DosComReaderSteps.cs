using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using NUnit.Framework;
using Polypiler.Core.BinaryFormats;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Batch;
using Polypiler.Tests.Acceptance.Infra;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Retro;

/// <summary>Checks the explicit COM profile over pinned DOS bytes.</summary>
[Binding, Scope(Feature = "Read DOS COM into a binary image")]
public sealed class DosComReaderSteps {

  private string _program = "";
  private byte[] _bytes = [];
  private BinaryResult<LoadedBinary> _result = null!;

  [Given("the pinned ORIGIN.COM and an explicit COM manifest with loadAddress 0x1100")]
  public void Origin() => this._program = Pinned("ORIGIN.COM", "20d17cf04f56fb242bdabb0635c1a3abfb61323831216ae5e2412750e6442a7d");

  [Given("the pinned 26-byte MZ input and an explicit COM manifest with loadAddress 0x1100")]
  public void ExeHeader() => this._program = Pinned("T26MZ.COM", "59dd9d6e7e077ef23511cb0d270c0f44b393731e2ccd13744514b2ed8dc2ce65");

  [When("ImageBuilder reads that COM manifest")]
  public void ReadManifest() {
    var path = Fixture("manifest.json");
    var json = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
    this._bytes = File.ReadAllBytes(this._program);
    json["image"]!["path"] = Path.GetFileName(this._program);
    json["image"]!["sha256"] = Convert.ToHexStringLower(SHA256.HashData(this._bytes));
    var manifest = BinaryManifest.Parse(json.ToJsonString(), path, Path.GetDirectoryName(path)!);
    Assert.That(manifest.Succeeded, Is.True, string.Join("\n", manifest.Problems));
    this._result = ImageBuilder.Load(manifest.Value!);
  }

  [Then("the image has the original bytes in a writable executable section at 0x1100")]
  public void OriginalSection() {
    Assert.That(this._result.Succeeded, Is.True, string.Join("\n", this._result.Problems));
    var section = this._result.Value!.Image.Sections.Single();
    Assert.That((section.Address, section.Readable, section.Writable, section.Executable), Is.EqualTo((0x1100UL, true, true, true)));
    Assert.That(section.Bytes.ToArray(), Is.EqualTo(this._bytes));
  }

  [Then("its entry is 0x1100")]
  public void EntryPoint() => Assert.That(this._result.Value!.Image.Entries, Is.EqualTo(new[] { 0x1100UL }));

  [Then("it reports PLY3646 and produces no image")]
  public void Refused() {
    Assert.That(this._result.Value, Is.Null);
    Assert.That(this._result.Problems.Single().Code, Is.EqualTo("PLY3646"));
  }

  internal static string Pinned(string name, string hash) {
    var path = Fixture(name);
    Assert.That(Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path))), Is.EqualTo(hash), path);
    return path;
  }

  private static string Fixture(string name)
    => Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "retro", "x86-16", "com", name);

}

/// <summary>Executes the same COM image used in the container acceptance tests.</summary>
[TestFixture, Layer("basic"), Category("Acceptance"), Category("ExternalInterop")]
public sealed class DosComOriginNativeTests {

  [Test]
  public void NativeDosLoadsTheWitnessAtItsDeclaredOrigin() {
    var program = DosComReaderSteps.Pinned("ORIGIN.COM", "20d17cf04f56fb242bdabb0635c1a3abfb61323831216ae5e2412750e6442a7d");
    var control = DosComReaderSteps.Pinned("RET.COM", "ae3f4619b0413d70d3004b9131c3752153074e45725be13b9a148978895e359e");
    var script = DosComReaderSteps.Pinned("NATIVE.BAT", "b9a83a50ed26d3eb86b6b9c7675cd55a6b5993a7c2bc1312a6837a7b34c93238");
    var expected = DosComReaderSteps.Pinned("NATIVE.TXT", "0a6fe3746cc371751b57faddc5edd285d2a4a4fb78a113c839b0fe304f5ec6e5");
    var run = DosCommandOracleTests.Guest().Run(script, [new(program, "ORIGIN.COM"), new(control, "RET.COM")], TimeSpan.FromSeconds(20));
    Assert.That(run.TimedOut, Is.False);
    Assert.That(run.Trace, Is.EqualTo(File.ReadAllText(expected)));
  }

}
