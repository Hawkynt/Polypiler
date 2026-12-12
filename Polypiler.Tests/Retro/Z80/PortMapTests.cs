using System.Collections.Immutable;
using System.Linq;
using System.Text;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.MachineSemantics.Profiles;

namespace Polypiler.Tests.Retro.Z80;

/// <summary>The port map of a machine profile and the built-in <c>z80-bare</c> (#1052).</summary>
[TestFixture]
public sealed class PortMapTests {

  private static MachineProfile? Profile(string ports, DiagnosticBag sink)
    => MachineProfiles.Load(Encoding.UTF8.GetBytes($$"""{ "id": "spectrum", "cpu": "z80", "entryPoints": [], "regions": [{ "name": "ram", "start": "0", "end": "0xFFFF", "kind": "ram" }]{{ports}} }"""), sink);

  /// <summary>A Z80 profile names its port map; one that names none has an empty map.</summary>
  [Test]
  public void AZ80ProfileNamesItsPorts() {
    var sink = new DiagnosticBag();
    var profile = Profile(""", "ports": [{ "name": "ula", "start": "0xFE", "end": "$FE" }, { "name": "ay", "start": "0xFFFD", "end": "65533" }]""", sink)!;
    Assert.That(sink.Items, Is.Empty);
    Assert.That((profile.Cpu, profile.Ports), Is.EqualTo(("z80", ImmutableArray.Create(new PortRange("ula", 0xFE, 0xFE), new PortRange("ay", 0xFFFD, 0xFFFD)))).Using<(string, ImmutableArray<PortRange>)>((left, right) => left.Item1 == right.Item1 && left.Item2.SequenceEqual(right.Item2)));
    Assert.That(Profile("", sink)!.Ports, Is.Empty);

    var bare = MachineProfiles.BuiltIn("z80-bare");
    Assert.That((bare.Cpu, bare.Ports.IsEmpty, bare.Regions.Single().End), Is.EqualTo(("z80", true, 0xFFFFUL)));
  }

  /// <summary>A malformed port map is refused with its path.</summary>
  [TestCase(""", "ports": [{ "name": "ula", "start": "0xFE", "end": "0xFD" }]""", "ports[0]: end $00FD lies before start $00FE")]
  [TestCase(""", "ports": [{ "name": "a", "start": "1", "end": "1" }, { "name": "a", "start": "2", "end": "2" }]""", "port range 'a' is named twice")]
  [TestCase(""", "ports": [{ "name": "a", "start": "1", "end": "1", "kind": "io" }]""", "ports[0].kind: unknown property")]
  [TestCase(""", "ports": [{ "name": "a", "start": "1" }]""", "ports[0].end is required")]
  [TestCase(""", "ports": {}""", "ports: a list is required")]
  public void AMalformedPortMapIsRefused(string ports, string problem) {
    var sink = new DiagnosticBag();
    Assert.That(Profile(ports, sink), Is.Null);
    Assert.That(sink.Items.Single().Message, Is.EqualTo($"machine profile 'spectrum': {problem}"));
  }

  /// <summary>A port beyond the 16-bit port space is refused.</summary>
  [Test]
  public void APortBeyondSixteenBitsIsRefused() {
    var sink = new DiagnosticBag();
    Assert.That(Profile(""", "ports": [{ "name": "a", "start": "0x10000", "end": "0x10000" }]""", sink), Is.Null);
    Assert.That(sink.Items.Single().Message, Does.Contain("ports[0].start"));
  }

}
