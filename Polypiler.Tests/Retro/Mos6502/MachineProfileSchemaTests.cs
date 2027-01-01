using System.IO;
using System.Text;
using System.Text.Json;
using Json.Schema;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.MachineSemantics.Profiles;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Retro.Mos6502;

/// <summary>
/// <c>spec/schemas/machine-profile.schema.json</c> checked by JsonSchema.Net, which shares no code with
/// <see cref="MachineProfiles"/>: the schema against the meta-schema, the built-in and fixture profiles
/// against it, and documents of every shape it refuses refused by the loader alike (#1024).
/// </summary>
[TestFixture]
public sealed class MachineProfileSchemaTests {

  private static readonly string _path = Path.Combine(PrototypeFixture.RepositoryRoot, "spec", "schemas", "machine-profile.schema.json");

  private static readonly JsonSchema _schema = JsonSchema.FromText(File.ReadAllText(_path));

  private static bool Valid(string json) {
    using var document = JsonDocument.Parse(json);
    return _schema.Evaluate(document.RootElement).IsValid;
  }

  [Test]
  public void Schema_IsValidAgainstTheMetaSchema() {
    using var document = JsonDocument.Parse(File.ReadAllText(_path));
    Assert.That(MetaSchemas.Draft202012.Evaluate(document.RootElement).IsValid, Is.True);
  }

  [TestCase("Polypiler.Core.MachineSemantics/Profiles/BuiltIn/c64.machine.json")]
  [TestCase("Polypiler.Core.MachineSemantics/Profiles/BuiltIn/mos6502-bare.machine.json")]
  [TestCase("Polypiler.Core.MachineSemantics/Profiles/BuiltIn/z80-bare.machine.json")]
  [TestCase("tests/fixtures/retro/mos6502/sum8.machine.json")]
  public void EveryProfileOfTheRepository_ConformsToTheSchema(string path)
    => Assert.That(Valid(File.ReadAllText(Path.Combine(PrototypeFixture.RepositoryRoot, path))), Is.True);

  [TestCase("{}")]
  [TestCase("{" + ProfileTests.Minimal + ", \"extra\": 1}")]
  [TestCase("{" + ProfileTests.Minimal + ", \"loadAddress\": \"C000\"}")]
  [TestCase("{" + ProfileTests.Minimal + ", \"loadAddress\": 49152}")]
  [TestCase("{" + ProfileTests.Minimal + ", \"initial\": { \"decimal\": true }}")]
  [TestCase("{" + ProfileTests.Minimal + ", \"initial\": { \"stackPointer\": \"1\", \"decimal\": 1 }}")]
  [TestCase("{\"id\": \"p\", \"cpu\": \"mos6502\", \"entryPoints\": [], \"regions\": [{ \"name\": \"r\", \"start\": \"0\", \"end\": \"1\", \"kind\": \"flash\" }]}")]
  [TestCase("{\"id\": \"p\", \"cpu\": \"mos6502\", \"entryPoints\": [{ \"name\": \"\", \"address\": \"1\" }], \"regions\": []}")]
  [TestCase("{\"id\": \"p\", \"cpu\": \"mos6502\", \"entryPoints\": [], \"regions\": [], \"externals\": [{ \"name\": \"X\", \"address\": \"1\" }]}")]
  public void ADocumentTheSchemaRefuses_TheLoaderRefusesToo(string json) {
    Assert.That(Valid(json), Is.False);
    Assert.That(MachineProfiles.Load(Encoding.UTF8.GetBytes(json), new DiagnosticBag()), Is.Null);
  }

}
