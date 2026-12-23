using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.BinaryFormats.Mos6502;
using Polypiler.Core.IR;
using Polypiler.Core.MachineSemantics.Profiles;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tooling.Toolchains;

namespace Polypiler.Tests.Acceptance.Retro;

/// <summary>
/// The 6502 loaders against the independent assembler (#1024): the pinned <c>ca65</c> and <c>ld65</c> of
/// cc65 assemble the fixture sources again, and the listing loader must place exactly the bytes the
/// linker wrote, at the addresses it wrote them; the committed fixtures must be what the assembler makes
/// of their sources. The byte comparison is the test's, never Polypiler code's.
/// </summary>
[TestFixture, Category("ExternalInterop"), Layer("basic")]
[RequiresToolchain("cc65")]
public sealed class Mos6502AssemblerOracleTests {

  private static readonly string _fixtures = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "retro", "mos6502");

  private string _directory = "";

  [SetUp]
  public void CreateWorkingDirectory() => this._directory = Directory.CreateTempSubdirectory("polypiler-cc65-").FullName;

  [TearDown]
  public void DeleteWorkingDirectory() => Directory.Delete(this._directory, true);

  private string Run(params string[] argv) {
    var result = new ProcessRunner().Run(argv, TimeSpan.FromSeconds(30));
    Assert.That((result.ExitCode, result.TimedOut), Is.EqualTo((0, false)), result.StandardOutput + result.StandardError);
    return result.StandardOutput;
  }

  private string Assemble(string name) {
    var source = Path.Combine(this._directory, name + ".s");
    File.Copy(Path.Combine(_fixtures, name + ".s"), source);
    this.Run("ca65", "-l", Path.Combine(this._directory, name + ".lst"), "-o", Path.Combine(this._directory, name + ".o"), source);
    return Path.Combine(this._directory, name + ".lst");
  }

  private static MachineImage Load(byte[] listing, MachineProfile profile) {
    var sink = new DiagnosticBag();
    var image = ListingLoader.Load(listing, new SourceArtifact("Hawkynt/Polypiler", "HEAD", "tests/fixtures/retro/mos6502/listing", Convert.ToHexStringLower(SHA256.HashData(listing)), "mos6502"), profile, sink);
    Assert.That(sink.Items, Is.Empty, string.Join("; ", sink.Items));
    return image!;
  }

  private static MachineProfile Sum8() => MachineProfiles.Load(File.ReadAllBytes(Path.Combine(_fixtures, "sum8.machine.json")), new DiagnosticBag())!;

  [Test]
  public void TheListingLoader_PlacesTheBytesLd65Wrote() {
    var listing = this.Assemble("sum8");
    var binary = Path.Combine(this._directory, "sum8.bin");
    this.Run("ld65", "-C", Path.Combine(_fixtures, "sum8.cfg"), "-o", binary, Path.Combine(this._directory, "sum8.o"));
    var linked = File.ReadAllBytes(binary);

    var image = Load(File.ReadAllBytes(listing), Sum8());
    Assert.That(image.Segments.Single().Start, Is.EqualTo((ushort)0xC000));
    Assert.That(Enumerable.Range(0, linked.Length).Count(offset => image[(ushort)(0xC000 + offset)] != linked[offset]), Is.Zero, "differing bytes");
    Assert.That(image[(ushort)(0xC000 + linked.Length)], Is.Null);
    Assert.That(linked, Is.EqualTo(File.ReadAllBytes(Path.Combine(_fixtures, "sum8.bin"))), "the committed sum8.bin is what ld65 links");
  }

  [TestCase("sum8")]
  [TestCase("gaps")]
  public void TheCommittedListing_IsTheOneCa65Prints_ApartFromThePath(string name) {
    var printed = File.ReadAllLines(this.Assemble(name)).Skip(3);
    var committed = File.ReadAllLines(Path.Combine(_fixtures, name + ".lst")).Skip(3);
    Assert.That(printed, Is.EqualTo(committed));
  }

  [Test]
  public void TheGapsListing_LoadsAsTheAssemblerPlacedIt() {
    var profile = Sum8() with { EntryPoints = [new("first", 0xC000), new("second", 0xC100)] };
    var image = Load(File.ReadAllBytes(this.Assemble("gaps")), profile);
    Assert.That(image.Segments.Select(segment => (segment.Start, segment.End)), Is.EqualTo(new[] { ((ushort)0xC000, (ushort)0xC00A), ((ushort)0xC100, (ushort)0xC100), ((ushort)0xC103, (ushort)0xC110) }));
  }

}
