using System;
using System.IO;
using System.Linq;
using System.Text;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.MachineSemantics;
using Polypiler.Core.MachineSemantics.Profiles;
using Polypiler.Core.MachineSemantics.Regions;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Retro.Mos6502;

/// <summary>
/// The machine profile document of #1024: the built-in profiles, the fixture profile, address spellings
/// and every refusal of <see cref="MachineProfiles.Load"/>. The expected constants of <c>c64</c> are those
/// of the issue, from the memory map of the <i>Commodore 64 Programmer's Reference Guide</i>.
/// </summary>
[TestFixture]
public sealed class ProfileTests {

  internal static readonly string Fixtures = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "retro", "mos6502");

  internal const string Minimal = "\"id\": \"p\", \"cpu\": \"mos6502\", \"entryPoints\": [{ \"name\": \"e\", \"address\": \"$C000\" }], \"regions\": [{ \"name\": \"ram\", \"start\": \"0\", \"end\": \"0xFFFF\", \"kind\": \"ram\" }]";

  internal static MachineProfile Profile(string json) {
    var sink = new DiagnosticBag();
    var profile = MachineProfiles.Load(Encoding.UTF8.GetBytes(json), sink);
    Assert.That(sink.Items, Is.Empty, string.Join("; ", sink.Items));
    return profile!;
  }

  private static Diagnostic Refusal(string json) {
    var sink = new DiagnosticBag();
    Assert.That(MachineProfiles.Load(Encoding.UTF8.GetBytes(json), sink), Is.Null);
    Assert.That(sink.Items, Has.Count.EqualTo(1));
    return sink.Items[0];
  }

  private static string ProblemOf(string json) => Refusal(json).Message;

  // Row 2.
  [Test]
  public void TheC64Profile_HasItsMemoryMap_LoadAddress_AndFreeZeroPage() {
    var c64 = MachineProfiles.BuiltIn("c64");
    Assert.That((c64.Id, c64.Cpu, c64.LoadAddress, c64.Regions.Length, c64.FreeZeroPageCells), Is.EqualTo(("c64", "mos6502", (ushort?)0x0801, 7, 5)));
    Assert.That(c64.AddressMap.RangeAt(0xD020), Is.EqualTo(new AddressRange("io", 0xD000, 0xDFFF, AddressKind.Mmio, false)));
    Assert.That(c64.AddressMap.RangeAt(0xA000)!.Kind, Is.EqualTo(AddressKind.Rom));
    Assert.That(c64.Externals.Select(routine => (routine.Name, routine.Address)), Is.EqualTo(new[] { ("CHROUT", (ushort)0xFFD2), ("CHRIN", (ushort)0xFFCF), ("GETIN", (ushort)0xFFE4) }));
    Assert.That(c64.Externals[0], Is.EqualTo(new ExternalRoutine("CHROUT", 0xFFD2, "A", "none", "Device:screen")));
    Assert.That((c64.Initial, c64.EntryPoints.IsEmpty), Is.EqualTo((new InitialState(0xFF, null), true)));
    Assert.That(c64.UnstatedExecutable, Is.EquivalentTo(new[] { "zeropage", "ram", "ram-c000" }));
  }

  [Test]
  public void TheBareProfile_IsRamAroundTheStack_WithoutLoadAddressOrExternals() {
    var bare = MachineProfiles.BuiltIn("mos6502-bare");
    Assert.That((bare.LoadAddress, bare.Externals.IsEmpty, bare.FreeZeroPageCells), Is.EqualTo(((ushort?)null, true, 256)));
    Assert.That(bare.Regions.Select(region => (region.Kind, region.Start, region.End)),
      Is.EqualTo(new[] { (AddressKind.Ram, 0UL, 0xFFUL), (AddressKind.Stack, 0x100UL, 0x1FFUL), (AddressKind.Ram, 0x200UL, 0xFFFFUL) }));
  }

  [Test]
  public void AnUnknownBuiltIn_IsRefused() {
    Assert.That(Assert.Throws<ArgumentException>(() => MachineProfiles.BuiltIn("vic20"))!.Message, Does.Contain("c64, mos6502-bare"));
    Assert.Throws<ArgumentNullException>(() => MachineProfiles.BuiltIn(null!));
  }

  [Test]
  public void TheFixtureProfile_IsReadAsWritten() {
    var sum8 = Profile(File.ReadAllText(Path.Combine(Fixtures, "sum8.machine.json")));
    Assert.That((sum8.Id, sum8.LoadAddress, sum8.EntryPoints.Single(), sum8.Initial), Is.EqualTo(("sum8", (ushort?)0xC000, new EntryPoint("sum8", 0xC000), new InitialState(0xFF, false))));
    Assert.That(sum8.Regions.Single(region => region.Name == "code").Executable, Is.True);
    Assert.That(sum8.FreeZeroPage.Single(), Is.EqualTo(new ZeroPageSpan(0xFB, 0xFE)));
  }

  // Row 6.
  [TestCase("49152", 49152UL)]
  [TestCase("0xC000", 49152UL)]
  [TestCase("0Xc000", 49152UL)]
  [TestCase("$C000", 49152UL)]
  [TestCase("$c000", 49152UL)]
  [TestCase("0", 0UL)]
  public void AnAddress_IsDecimal_0xHex_OrDollarHex(string text, ulong expected) {
    Assert.That(MachineProfiles.TryParseAddress(text, out var address), Is.True);
    Assert.That(address, Is.EqualTo(expected));
  }

  [TestCase(null)]
  [TestCase("")]
  [TestCase("0x")]
  [TestCase("$")]
  [TestCase("C000")]
  [TestCase("-1")]
  [TestCase("+1")]
  [TestCase("1 ")]
  [TestCase("$G0")]
  [TestCase("99999999999999999999999")]
  public void AnythingElse_IsNoAddress(string? text) => Assert.That(MachineProfiles.TryParseAddress(text, out _), Is.False);

  [Test]
  public void InitialState_AndOptionalLists_HaveTheirDefaults() {
    var profile = Profile("{" + Minimal + "}");
    Assert.That((profile.Initial, profile.Externals.IsEmpty, profile.FreeZeroPage.IsEmpty, profile.LoadAddress), Is.EqualTo((new InitialState(0xFF, null), true, true, (ushort?)null)));
    Assert.That(Profile("{" + Minimal + ", \"initial\": { \"stackPointer\": \"$F0\", \"decimal\": true }}").Initial, Is.EqualTo(new InitialState(0xF0, true)));
    Assert.That(Profile("{" + Minimal + ", \"initial\": { \"stackPointer\": \"$F0\" }}").Initial, Is.EqualTo(new InitialState(0xF0, null)));
    Assert.That(Profile("{" + Minimal + ", \"initial\": { \"stackPointer\": \"1\", \"decimal\": null }}").Initial, Is.EqualTo(new InitialState(1, null)));
  }

  [Test]
  public void ARegion_StatesItsExecutability_OrLeavesItToTheImageWhenItIsRam() {
    var profile = Profile("{\"id\": \"p\", \"cpu\": \"mos6502\", \"entryPoints\": [], \"regions\": ["
      + "{ \"name\": \"a\", \"start\": \"0\", \"end\": \"9\", \"kind\": \"ram\" },"
      + "{ \"name\": \"b\", \"start\": \"10\", \"end\": \"19\", \"kind\": \"ram\", \"executable\": false },"
      + "{ \"name\": \"c\", \"start\": \"20\", \"end\": \"29\", \"kind\": \"rom\" },"
      + "{ \"name\": \"d\", \"start\": \"30\", \"end\": \"39\", \"kind\": \"rom\", \"executable\": true },"
      + "{ \"name\": \"e\", \"start\": \"40\", \"end\": \"49\", \"kind\": \"unmapped\" }]}");
    Assert.That(profile.UnstatedExecutable, Is.EquivalentTo(new[] { "a" }));
    Assert.That(profile.Regions.Select(region => region.Executable), Is.EqualTo(new[] { false, false, false, true, false }));
  }

  // Row 12.
  [TestCase("{}", "machine profile '(unnamed)': id is required")]
  [TestCase("{\"id\": \"p\", \"entryPoints\": [], \"regions\": []}", "machine profile 'p': cpu is required")]
  [TestCase("{\"id\": \"p\", \"cpu\": \"mos6502\", \"regions\": []}", "machine profile 'p': entryPoints is required")]
  [TestCase("{\"id\": \"p\", \"cpu\": \"mos6502\", \"entryPoints\": []}", "machine profile 'p': regions is required")]
  [TestCase("[]", "machine profile '(unnamed)': a JSON object is required")]
  [TestCase("{\"id\": \"\"}", "machine profile '(unnamed)': id: a non-empty string is required")]
  [TestCase("{\"id\": 1}", "machine profile '(unnamed)': id: a non-empty string is required")]
  [TestCase("{\"id\": \"p\", \"ram\": 1}", "machine profile 'p': ram: unknown property")]
  [TestCase("{\"id\": \"p\", \"id\": \"q\"}", "machine profile 'q': id: given twice")]
  public void AProfileWithoutItsRequiredProperties_IsPly3400(string json, string message) {
    var diagnostic = Refusal(json);
    Assert.That((diagnostic.Code, diagnostic.Message, diagnostic.ExitCode), Is.EqualTo(("PLY3400", message, (ExitCode?)ExitCode.InvalidSource)));
  }

  [Test]
  public void TextThatIsNotJson_IsPly3400() => Assert.That(ProblemOf("{"), Does.StartWith("machine profile '(unnamed)': not JSON: "));

  // Row 13.
  [Test]
  public void OverlappingRegions_ArePly3400NamingBoth()
    => Assert.That(ProblemOf("{\"id\": \"p\", \"cpu\": \"mos6502\", \"entryPoints\": [], \"regions\": [{ \"name\": \"zp\", \"start\": \"0x0000\", \"end\": \"0x00FF\", \"kind\": \"ram\" }, { \"name\": \"low\", \"start\": \"0x00F0\", \"end\": \"0x01FF\", \"kind\": \"ram\" }]}"),
      Does.StartWith("machine profile 'p': address ranges 'zp' and 'low' overlap at "));

  [TestCase("{ \"name\": \"r\", \"start\": \"$10\", \"end\": \"$0F\", \"kind\": \"ram\" }", "address range 'r' ends before it starts")]
  [TestCase("{ \"name\": \"r\", \"start\": \"0\", \"end\": \"$10000\", \"kind\": \"ram\" }", "regions[0].end: $10000 exceeds $FFFF")]
  [TestCase("{ \"name\": \"r\", \"start\": \"0\", \"end\": \"1\", \"kind\": \"flash\" }", "regions[0].kind: one of ram, rom, stack, mmio, unmapped is required")]
  [TestCase("{ \"name\": \"r\", \"start\": \"0\", \"end\": \"1\", \"kind\": 1 }", "regions[0].kind: one of ram, rom, stack, mmio, unmapped is required")]
  [TestCase("{ \"name\": \"r\", \"start\": \"0\", \"end\": \"1\", \"kind\": \"ram\", \"executable\": \"yes\" }", "regions[0].executable: true or false is required")]
  [TestCase("{ \"name\": \"r\", \"start\": 0, \"end\": \"1\", \"kind\": \"ram\" }", "regions[0].start: an address is required: a string of decimal digits, 0x and hex digits, or $ and hex digits")]
  [TestCase("{ \"name\": \"r\", \"end\": \"1\", \"kind\": \"ram\" }", "regions[0].start is required")]
  [TestCase("{ \"name\": \"r\", \"start\": \"0\", \"end\": \"1\", \"kind\": \"ram\", \"size\": 2 }", "regions[0].size: unknown property")]
  [TestCase("{ \"name\": \"r\", \"start\": \"0\", \"end\": \"1\", \"kind\": \"ram\" }, { \"name\": \"r\", \"start\": \"2\", \"end\": \"3\", \"kind\": \"ram\" }", "region 'r' is named twice")]
  [TestCase("1", "regions[0]: an object is required")]
  public void AMalformedRegion_IsPly3400(string region, string problem)
    => Assert.That(ProblemOf("{\"id\": \"p\", \"cpu\": \"mos6502\", \"entryPoints\": [], \"regions\": [" + region + "]}"), Is.EqualTo("machine profile 'p': " + problem));

  [TestCase(", \"entryPoints\": {}", "entryPoints: a list is required")]
  [TestCase(", \"initial\": { \"stackPointer\": \"$100\" }", "initial.stackPointer: $0100 exceeds $00FF")]
  [TestCase(", \"initial\": { }", "initial.stackPointer is required")]
  [TestCase(", \"initial\": { \"stackPointer\": \"1\", \"decimal\": 0 }", "initial.decimal: true, false or null is required")]
  [TestCase(", \"initial\": { \"stackPointer\": \"1\", \"carry\": true }", "initial.carry: unknown property")]
  [TestCase(", \"initial\": 1", "initial: an object is required")]
  [TestCase(", \"externals\": [{ \"name\": \"X\", \"address\": \"1\", \"reads\": \"A\", \"writes\": \"A\" }]", "externals[0].effect is required")]
  [TestCase(", \"externals\": [{ \"name\": \"X\", \"address\": \"$10000\", \"reads\": \"A\", \"writes\": \"A\", \"effect\": \"e\" }]", "externals[0].address: $10000 exceeds $FFFF")]
  [TestCase(", \"freeZeroPage\": [{ \"start\": \"$FE\", \"end\": \"$FB\" }]", "freeZeroPage[0]: end $00FB lies before start $00FE")]
  [TestCase(", \"freeZeroPage\": [{ \"start\": \"$FE\", \"end\": \"$100\" }]", "freeZeroPage[0].end: $0100 exceeds $00FF")]
  [TestCase(", \"freeZeroPage\": 2", "freeZeroPage: a list is required")]
  public void AMalformedPart_IsPly3400NamingItsPath(string extra, string problem)
    => Assert.That(ProblemOf("{\"id\": \"p\", \"cpu\": \"mos6502\", \"regions\": []" + (extra.Contains("entryPoints") ? "" : ", \"entryPoints\": []") + extra + "}"), Is.EqualTo("machine profile 'p': " + problem));

  [Test]
  public void AnEntryPointWithoutName_IsPly3400()
    => Assert.That(ProblemOf("{\"id\": \"p\", \"cpu\": \"mos6502\", \"regions\": [], \"entryPoints\": [{ \"address\": \"1\" }]}"), Is.EqualTo("machine profile 'p': entryPoints[0].name is required"));

  [TestCase("\"loadAddress\": \"$10000\"", "load address $10000 lies outside the 16-bit address space")]
  [TestCase("\"entryPoints\": [{ \"name\": \"e\", \"address\": \"65536\" }]", "entry point $10000 lies outside the 16-bit address space")]
  public void AnEntryPointOrLoadAddressBeyondTheAddressSpace_IsPly3402(string part, string message) {
    var json = "{\"id\": \"p\", \"cpu\": \"mos6502\", \"regions\": [], " + part + (part.Contains("entryPoints") ? "" : ", \"entryPoints\": []") + "}";
    var diagnostic = Refusal(json);
    Assert.That((diagnostic.Code, diagnostic.Message), Is.EqualTo(("PLY3402", message)));
  }

  [Test]
  public void Load_RefusesANullSink() => Assert.Throws<ArgumentNullException>(() => MachineProfiles.Load(Array.Empty<byte>(), null!));

  [Test]
  public void AProfileBuiltInCodeWithOverlappingRegions_HasNoAddressMap() {
    var profile = MachineProfiles.BuiltIn("c64") with { Regions = [new("a", 0, 10, AddressKind.Ram, false), new("b", 5, 20, AddressKind.Ram, false)] };
    Assert.Throws<MachineException>(() => _ = profile.AddressMap);
  }

  [Test]
  public void Hex_WritesAtLeastFourDigits() => Assert.That((MachineProfiles.Hex(0x801), MachineProfiles.Hex(0x1000F)), Is.EqualTo(("$0801", "$1000F")));

}
