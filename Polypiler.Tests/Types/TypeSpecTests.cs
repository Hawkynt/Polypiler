using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Types;
using Polypiler.Prototype.Testing;
using Polypiler.Tooling.Spec;

namespace Polypiler.Tests.Types;

/// <summary>The reader of the registry's data files (#133): their form, and what it refuses.</summary>
[TestFixture]
public sealed class TypeSpecTests {

  private const string Row = "  - {id: t, family: Opaque, storageBits: 0, alignmentBits: 8, byteOrderSensitive: false, compute: Opaque, parameters: {}}";

  [Test]
  public void ADescriptor_IsReadWithItsParameters() {
    var types = TypeSpec.ReadBuiltins("schema: 1\ntypes:\n  - {id: n, family: Integer, storageBits: 4, alignmentBits: 8, byteOrderSensitive: false, compute: StorageOnly, parameters: {signed: \"true\"}}\n");
    Assert.Multiple(() => {
      Assert.That(types, Has.Count.EqualTo(1));
      Assert.That(types[0].Id.Spelling, Is.EqualTo("n"));
      Assert.That(types[0].Family, Is.EqualTo(TypeFamily.Integer));
      Assert.That(types[0].Compute, Is.EqualTo(ComputeClass.StorageOnly));
      Assert.That(types[0].IsSigned, Is.True);
      Assert.That(types[0].Problem(), Is.Null);
    });
  }

  [Test]
  public void MissingParameters_AreNone()
    => Assert.That(TypeSpec.ReadBuiltins("schema: 1\ntypes:\n  - {id: t, family: Opaque, storageBits: 0, alignmentBits: 8, byteOrderSensitive: false, compute: Opaque}\n")[0].Parameters, Is.Empty);

  [TestCase("", "the file is empty")]
  [TestCase("schema: 2\ntypes: []\n", "schema 2 is not 1")]
  [TestCase("schema: 1\n", "'types' is missing")]
  [TestCase("schema: 1\ntypes:\n  - {family: Opaque}\n", "a type has no 'id'")]
  [TestCase("schema: 1\ntypes:\n  - {id: t}\n", "'t' has no 'family'")]
  [TestCase("schema: 1\ntypes:\n  - {id: t, family: Opaque}\n", "'t' has no 'storageBits'")]
  [TestCase("schema: 1\ntypes:\n  - {id: t, family: Opaque, storageBits: 0}\n", "'t' has no 'alignmentBits'")]
  [TestCase("schema: 1\ntypes:\n  - {id: t, family: Opaque, storageBits: 0, alignmentBits: 8}\n", "'t' has no 'byteOrderSensitive'")]
  [TestCase("schema: 1\ntypes:\n  - {id: t, family: Opaque, storageBits: 0, alignmentBits: 8, byteOrderSensitive: false}\n", "'t' has no 'compute'")]
  public void MalformedBuiltins_AreRefused(string yaml, string reason)
    => Assert.That(Assert.Throws<InvalidDataException>(() => TypeSpec.ReadBuiltins(yaml))!.Message, Is.EqualTo(reason));

  [TestCase("schema: 1\ntypes:\n" + Row + "\n  - {id: u, colour: red}\n")]
  [TestCase("schema: 1\ntypes:\n  - {id: t, family: Mystery}\n")]
  [TestCase("schema: 1\ntypes: [\n")]
  public void YamlThatDoesNotFit_IsRefused(string yaml)
    => Assert.That(() => TypeSpec.ReadBuiltins(yaml), Throws.InstanceOf<InvalidDataException>().With.InnerException.Not.Null);

  [Test]
  public void Aliases_AreReadInFileOrder()
    => Assert.That(TypeSpec.ReadAliases("schema: 1\nnamespaces:\n  b: {aliases: {y: u8, x: u16}}\n  a: {source: s, aliases: {z: i8}}\n"),
      Is.EqualTo(new[] { ("b", "y", new TypeId("u8")), ("b", "x", new TypeId("u16")), ("a", "z", new TypeId("i8")) }));

  [TestCase("schema: 1\n", "'namespaces' is missing")]
  [TestCase("schema: 1\nnamespaces:\n  c:\n", "namespace 'c' has no 'aliases'")]
  [TestCase("schema: 1\nnamespaces:\n  c: {source: s}\n", "namespace 'c' has no 'aliases'")]
  [TestCase("schema: 0\nnamespaces: {}\n", "schema 0 is not 1")]
  public void MalformedAliases_AreRefused(string yaml, string reason)
    => Assert.That(Assert.Throws<InvalidDataException>(() => TypeSpec.ReadAliases(yaml))!.Message, Is.EqualTo(reason));

  [Test]
  public void NullTexts_AreRefused() {
    Assert.Multiple(() => {
      Assert.That(() => TypeSpec.ReadBuiltins(null!), Throws.ArgumentNullException);
      Assert.That(() => TypeSpec.ReadAliases(null!), Throws.ArgumentNullException);
    });
  }

  [Test]
  public void TheDataFiles_AreNoSpecDocuments() {
    Assert.That(SpecTree.DataPaths, Is.EqualTo(new[] { "catalog/reserved-words.yaml", "types/aliases.yaml", "types/builtin.yaml", "types/families.yaml" }));
    var tree = SpecTree.Load(Path.Combine(PrototypeFixture.RepositoryRoot, "spec"));
    var paths = tree.Documents.Select(document => document.Path).ToList();
    Assert.Multiple(() => {
      Assert.That(paths, Has.Member("types/integer/u32.yaml"));
      Assert.That(paths, Has.No.Member("types/builtin.yaml").And.No.Member("types/aliases.yaml").And.No.Member("types/families.yaml"));
    });
  }

}
