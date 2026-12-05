using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Json.Schema;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.Types;
using Polypiler.Prototype.Testing;
using Polypiler.Tooling.Spec;

namespace Polypiler.Tests.Types;

/// <summary>
/// The semantic type registry (#133): spellings, the integer family, aliases, conversion contracts and
/// representation bindings, and the refusals PLY0200 to PLY0204. The rows of the work order's test
/// design are named in the comments.
/// </summary>
[TestFixture]
public sealed class RegistryTests {

  private static readonly string _types = Path.Combine(PrototypeFixture.RepositoryRoot, "spec", "types");

  private static TypeDescriptor Descriptor(string id, int storage = 32, int alignment = 32, TypeFamily family = TypeFamily.Opaque, ComputeClass compute = ComputeClass.Opaque, (string Name, string Value)[]? parameters = null)
    => new(new(id), family, storage, alignment, false, compute, (parameters ?? []).ToImmutableDictionary(parameter => parameter.Name, parameter => parameter.Value));

  private static TypeRegistry Integers() {
    var registry = new TypeRegistry();
    registry.RegisterFamily(IntegerFamily.Instance);
    return registry;
  }

  private static string Code(TestDelegate action) => Assert.Throws<TypeRegistryException>(action)!.Diagnostic.Code;

  // Row 1: the happy path.
  [Test]
  public void U32_IsAnIntegerOf32BitsAligned32() {
    var u32 = TypeRegistry.CreateDefault().Require("u32");
    Assert.Multiple(() => {
      Assert.That(u32.Id, Is.EqualTo(new TypeId("u32")));
      Assert.That(u32.Family, Is.EqualTo(TypeFamily.Integer));
      Assert.That(u32.StorageBits, Is.EqualTo(32));
      Assert.That(u32.AlignmentBits, Is.EqualTo(32));
      Assert.That(u32.ByteOrderSensitive, Is.True);
      Assert.That(u32.Compute, Is.EqualTo(ComputeClass.Arithmetic));
      Assert.That(u32.IsSigned, Is.False);
      Assert.That(u32.Parameter(TypeDescriptor.Signed), Is.EqualTo("false"));
    });
  }

  // Row 2: each built-in.
  [TestCase("void", TypeFamily.Void)]
  [TestCase("bool", TypeFamily.Boolean)]
  [TestCase("iptr", TypeFamily.Integer)]
  [TestCase("uptr", TypeFamily.Integer)]
  [TestCase("exception", TypeFamily.Opaque)]
  [TestCase("scope", TypeFamily.Opaque)]
  public void Builtin_IsRegisteredWithItsFamily(string spelling, TypeFamily family)
    => Assert.That(TypeRegistry.CreateDefault().Require(spelling).Family, Is.EqualTo(family));

  [Test]
  public void PointerSizedIntegers_LeaveTheirWidthToTheTarget() {
    var registry = TypeRegistry.CreateDefault();
    Assert.Multiple(() => {
      Assert.That(registry.Require("iptr").IsSigned, Is.True);
      Assert.That(registry.Require("uptr").IsSigned, Is.False);
      Assert.That(registry.Require("iptr").Parameter(TypeDescriptor.Width), Is.EqualTo(TypeDescriptor.TargetWidth));
      Assert.That(registry.Require("iptr").StorageBits, Is.Zero);
    });
  }

  // Row 3: each alias namespace resolves to what aliases.yaml states.
  [Test]
  public void EveryAliasOfTheFile_ResolvesToItsTarget() {
    var registry = TypeRegistry.CreateDefault();
    var aliases = TypeSpec.Aliases();
    Assert.That(aliases.Select(alias => alias.Namespace).Distinct(), Is.EquivalentTo(new[] { "bitbench", "c", "csharp", "go", "java", "pascal", "pb", "python", "rust" }));
    Assert.That(registry.Namespaces, Is.EqualTo(new[] { "bitbench", "c", "csharp", "go", "java", "pascal", "pb", "python", "rust" }));
    Assert.Multiple(() => {
      foreach (var (ns, name, target) in aliases)
        Assert.That(registry.ResolveAlias(ns, name)?.Id, Is.EqualTo(target), $"{ns}:{name}");
    });
  }

  [Test]
  public void NamesFromFourLanguages_MeetInOneType() {
    var registry = TypeRegistry.CreateDefault();
    var u32 = registry.Require("u32");
    Assert.That(new[] { ("csharp", "uint"), ("c", "uint32_t"), ("pb", "DWORD"), ("bitbench", "dword") }.Select(alias => registry.RequireAlias(alias.Item1, alias.Item2)), Is.All.SameAs(u32));
  }

  [Test]
  public void AliasNames_AreExact() {
    var registry = TypeRegistry.CreateDefault();
    Assert.Multiple(() => {
      Assert.That(registry.ResolveAlias("pb", "dword"), Is.Null);
      Assert.That(registry.ResolveAlias("csharp", "UInt"), Is.Null);
      Assert.That(registry.ResolveAlias("nowhere", "uint"), Is.Null);
      Assert.That(Code(() => registry.RequireAlias("pb", "dword")), Is.EqualTo("PLY0200"));
      Assert.That(Assert.Throws<TypeRegistryException>(() => registry.RequireAlias("pb", "dword"))!.Diagnostic.Message, Is.EqualTo("unknown type 'pb:dword'"));
    });
  }

  [Test]
  public void AnAliasWithoutNamespace_ResolvesWhenAllNamespacesAgree() {
    var registry = TypeRegistry.CreateDefault();
    Assert.Multiple(() => {
      Assert.That(registry.ResolveAlias(null, "uint32_t")?.Id.Spelling, Is.EqualTo("u32"));
      Assert.That(registry.ResolveAlias(null, "short")?.Id.Spelling, Is.EqualTo("i16"), "c, csharp, java and bitbench all say i16");
      Assert.That(registry.ResolveAlias(null, "nothing"), Is.Null);
      Assert.That(Code(() => registry.RequireAlias(null, "nothing")), Is.EqualTo("PLY0200"));
    });
  }

  // Row 4: each exactness class.
  [TestCase(Exactness.Exact, "ZeroExtend")]
  [TestCase(Exactness.Rounded, "Round")]
  [TestCase(Exactness.Lossy, "Truncate")]
  [TestCase(Exactness.Partial, "CheckedNarrow")]
  public void AContract_IsReturnedUnchanged(Exactness exactness, string opcode) {
    var registry = Integers();
    var contract = new ConversionContract(new("u16"), new("u32"), exactness, opcode);
    registry.RegisterConversion(contract);
    Assert.Multiple(() => {
      Assert.That(registry.Conversion(new("u16"), new("u32")), Is.SameAs(contract));
      Assert.That(registry.RequireConversion(new("u16"), new("u32")), Is.SameAs(contract));
      Assert.That(registry.Conversion(new("u32"), new("u16")), Is.Null, "a contract has a direction");
    });
  }

  // Row 5: integer widths on and just outside the limits.
  [TestCase("u1", 1, 8)]
  [TestCase("i1", 1, 8)]
  [TestCase("u8", 8, 8)]
  [TestCase("u17", 17, 32)]
  [TestCase("i64", 64, 64)]
  [TestCase("u128", 128, 64)]
  [TestCase("u4096", 4096, 64)]
  [TestCase("u65536", 65536, 64)]
  public void IntegerWidths_ResolveOnTheLimits(string spelling, int bits, int alignment) {
    var type = Integers().Require(spelling);
    Assert.Multiple(() => {
      Assert.That(type.StorageBits, Is.EqualTo(bits));
      Assert.That(type.AlignmentBits, Is.EqualTo(alignment));
      Assert.That(type.IsSigned, Is.EqualTo(spelling[0] == 'i'));
      Assert.That(type.ByteOrderSensitive, Is.EqualTo(bits > 8));
    });
  }

  [TestCase("u0")]
  [TestCase("u65537")]
  [TestCase("u99999")]
  [TestCase("u100000")]
  [TestCase("u032")]
  [TestCase("u")]
  [TestCase("x32")]
  [TestCase("u3x")]
  [TestCase("q99.zz")]
  public void SpellingsOutsideTheFamily_AreUnknown(string spelling) {
    var registry = Integers();
    Assert.Multiple(() => {
      Assert.That(registry.Resolve(spelling), Is.Null);
      Assert.That(Code(() => registry.Require(spelling)), Is.EqualTo("PLY0200"));
    });
  }

  [Test]
  public void AFamilyInstance_IsMadeOnceAndKept() {
    var registry = Integers();
    var first = registry.Require("u33");
    Assert.That(registry.Require("u33"), Is.SameAs(first));
  }

  [Test]
  public void IntegerFamily_RefusesWidthsOutsideItsRange() {
    Assert.Multiple(() => {
      Assert.That(() => IntegerFamily.Of(0, false), Throws.InstanceOf<ArgumentOutOfRangeException>());
      Assert.That(() => IntegerFamily.Of(IntegerFamily.MaxBits + 1, true), Throws.InstanceOf<ArgumentOutOfRangeException>());
      Assert.That(IntegerFamily.Instance.Pattern, Is.EqualTo("u<N>, i<N>"));
    });
  }

  // Row 6: spellings are exact.
  [TestCase("U32")]
  [TestCase(" u32")]
  [TestCase("u32 ")]
  public void Spellings_AreExact(string spelling) {
    var registry = TypeRegistry.CreateDefault();
    Assert.Multiple(() => {
      Assert.That(registry.Resolve(spelling), Is.Null);
      Assert.That(Assert.Throws<TypeRegistryException>(() => registry.Require(spelling))!.Diagnostic.Message, Is.EqualTo($"unknown type '{spelling}'"));
    });
  }

  // Row 7: alignment 1, 8 and 12.
  [TestCase(1)]
  [TestCase(8)]
  public void PowerOfTwoAlignments_AreAccepted(int alignment) {
    var registry = new TypeRegistry();
    registry.Register(Descriptor("odd", alignment: alignment));
    Assert.That(registry.Require("odd").AlignmentBits, Is.EqualTo(alignment));
  }

  [TestCase(12)]
  [TestCase(0)]
  [TestCase(-8)]
  public void OtherAlignments_AreInvalid(int alignment) {
    var exception = Assert.Throws<TypeRegistryException>(() => new TypeRegistry().Register(Descriptor("odd", alignment: alignment)))!;
    Assert.Multiple(() => {
      Assert.That(exception.Diagnostic.Code, Is.EqualTo("PLY0202"));
      Assert.That(exception.Diagnostic.Message, Is.EqualTo($"invalid descriptor for 'odd': alignment {alignment} is not a power of two"));
      Assert.That(exception.Message, Is.EqualTo($"PLY0202: invalid descriptor for 'odd': alignment {alignment} is not a power of two"));
    });
  }

  // Row 8: unknown, duplicate and invalid.
  [Test]
  public void Duplicates_AreRefused() {
    var registry = TypeRegistry.CreateDefault();
    var exception = Assert.Throws<TypeRegistryException>(() => registry.Register(IntegerFamily.Of(32, false)))!;
    Assert.Multiple(() => {
      Assert.That(exception.Diagnostic.Code, Is.EqualTo("PLY0201"));
      Assert.That(exception.Diagnostic.Message, Is.EqualTo("type 'u32' is already registered"));
      Assert.That(exception.Diagnostic.ExitCode, Is.EqualTo(ExitCode.InternalError));
      Assert.That(Code(() => registry.Register(Descriptor("scope"))), Is.EqualTo("PLY0201"), "a registered type, not one of a family");
    });
  }

  [TestCase("Upper", 8, "the spelling is not lower-case ASCII")]
  [TestCase("", 8, "the spelling is not lower-case ASCII")]
  [TestCase("neg", -1, "storage bits -1 are negative")]
  public void InvalidDescriptors_AreRefused(string id, int storage, string reason)
    => Assert.That(Assert.Throws<TypeRegistryException>(() => new TypeRegistry().Register(Descriptor(id, storage: storage, alignment: 8)))!.Diagnostic.Message, Is.EqualTo($"invalid descriptor for '{id}': {reason}"));

  [Test]
  public void ADefaultIdentity_IsInvalid()
    => Assert.That(Code(() => new TypeRegistry().Register(Descriptor("x") with { Id = default })), Is.EqualTo("PLY0202"));

  [Test]
  public void UndefinedEnumerations_AreInvalid() {
    Assert.Multiple(() => {
      Assert.That(Descriptor("x", family: (TypeFamily)99).Problem(), Is.EqualTo("family 99 is not defined"));
      Assert.That(Descriptor("x", compute: (ComputeClass)99).Problem(), Is.EqualTo("compute class 99 is not defined"));
    });
  }

  [Test]
  public void AnIntegerWithoutSignedness_IsInvalid() {
    Assert.Multiple(() => {
      Assert.That(Descriptor("int", family: TypeFamily.Integer).Problem(), Is.EqualTo("parameter 'signed' is missing"));
      Assert.That(Descriptor("int", family: TypeFamily.Integer, parameters: [("signed", "yes")]).Problem(), Is.EqualTo("parameter 'signed' is 'yes', expected true or false"));
      Assert.That(Descriptor("int", family: TypeFamily.Integer, parameters: [("signed", "true")]).Problem(), Is.Null);
      Assert.That(Descriptor("int", family: TypeFamily.Integer, parameters: [("signed", "true")]).IsSigned, Is.True);
      Assert.That(Descriptor("int", parameters: [("signed", "true")]).IsSigned, Is.False, "only an integer is signed");
    });
  }

  // Row 9: a missing conversion.
  [Test]
  public void SameSize_DoesNotMeanConvertible() {
    var registry = TypeRegistry.CreateDefault();
    registry.Register(Descriptor("opaque32"));
    var exception = Assert.Throws<TypeRegistryException>(() => registry.RequireConversion(new("u32"), new("opaque32")))!;
    Assert.Multiple(() => {
      Assert.That(registry.Conversion(new("u32"), new("opaque32")), Is.Null);
      Assert.That(exception.Diagnostic.Code, Is.EqualTo("PLY0203"));
      Assert.That(exception.Diagnostic.Message, Is.EqualTo("no conversion from u32 to opaque32 is defined"));
      Assert.That(exception.Diagnostic.ExitCode, Is.EqualTo(ExitCode.UnsupportedConstruct));
    });
  }

  [Test]
  public void InvalidContracts_AreRefused() {
    var registry = Integers();
    registry.RegisterConversion(new(new("u8"), new("u16"), Exactness.Exact, "ZeroExtend"));
    string Reason(ConversionContract contract) => Assert.Throws<TypeRegistryException>(() => registry.RegisterConversion(contract))!.Diagnostic.Message;
    Assert.Multiple(() => {
      Assert.That(Reason(new(new("u8"), new("u8"), Exactness.Exact, "Copy")), Is.EqualTo("invalid descriptor for 'u8': a conversion from a type to itself"));
      Assert.That(Reason(new(new("u8"), new("u32"), (Exactness)9, "ZeroExtend")), Is.EqualTo("invalid descriptor for 'u8': exactness 9 is not defined"));
      Assert.That(Reason(new(new("u8"), new("u32"), Exactness.Exact, " ")), Is.EqualTo("invalid descriptor for 'u8': the conversion to u32 names no opcode"));
      Assert.That(Reason(new(new("u8"), new("u16"), Exactness.Exact, "ZeroExtend")), Is.EqualTo("invalid descriptor for 'u8': a conversion to u16 is already registered"));
      Assert.That(Reason(new(new("q7.8"), new("u16"), Exactness.Exact, "X")), Is.EqualTo("unknown type 'q7.8'"));
      Assert.That(Reason(new(new("u16"), new("q7.8"), Exactness.Exact, "X")), Is.EqualTo("unknown type 'q7.8'"));
      Assert.That(Reason(new(default, new("u16"), Exactness.Exact, "X")), Is.EqualTo("unknown type ''"));
    });
  }

  // Row 10: an ambiguous alias.
  [Test]
  public void AnAliasOfDifferentTypes_NeedsItsNamespace() {
    var registry = Integers();
    registry.RegisterAlias("csharp", "long", new("i64"));
    registry.RegisterAlias("pb", "long", new("i32"));
    var exception = Assert.Throws<TypeRegistryException>(() => registry.ResolveAlias(null, "long"))!;
    Assert.Multiple(() => {
      Assert.That(exception.Diagnostic.Code, Is.EqualTo("PLY0204"));
      Assert.That(exception.Diagnostic.Message, Is.EqualTo("alias 'long' is ambiguous without a namespace: csharp:long, pb:long"));
      Assert.That(registry.ResolveAlias("pb", "long")?.Id.Spelling, Is.EqualTo("i32"));
    });
  }

  [Test]
  public void TheDefaultAliases_AreAmbiguousWhereLanguagesDisagree()
    => Assert.That(Code(() => TypeRegistry.CreateDefault().ResolveAlias(null, "byte")), Is.EqualTo("PLY0204"), "byte is u8 in C# and i8 in Java");

  [Test]
  public void InvalidAliases_AreRefused() {
    var registry = Integers();
    registry.RegisterAlias("c", "unsigned char", new("u8"));
    string Reason(string ns, string name, TypeId target) => Assert.Throws<TypeRegistryException>(() => registry.RegisterAlias(ns, name, target))!.Diagnostic.Message;
    Assert.Multiple(() => {
      Assert.That(Reason("C", "x", new("u8")), Is.EqualTo("invalid descriptor for 'C:x': the namespace is not lower-case ASCII"));
      Assert.That(Reason("", "x", new("u8")), Is.EqualTo("invalid descriptor for ':x': the namespace is not lower-case ASCII"));
      Assert.That(Reason("1c", "x", new("u8")), Is.EqualTo("invalid descriptor for '1c:x': the namespace is not lower-case ASCII"));
      Assert.That(Reason("c-x", "x", new("u8")), Is.EqualTo("invalid descriptor for 'c-x:x': the namespace is not lower-case ASCII"));
      Assert.That(Reason("c", "", new("u8")), Is.EqualTo("invalid descriptor for 'c:': the name is empty, has a ':' or white space at an end"));
      Assert.That(Reason("c", "a:b", new("u8")), Is.EqualTo("invalid descriptor for 'c:a:b': the name is empty, has a ':' or white space at an end"));
      Assert.That(Reason("c", " x", new("u8")), Is.EqualTo("invalid descriptor for 'c: x': the name is empty, has a ':' or white space at an end"));
      Assert.That(Reason("c", "x ", new("u8")), Is.EqualTo("invalid descriptor for 'c:x ': the name is empty, has a ':' or white space at an end"));
      Assert.That(Reason("c", "x", new("q7.8")), Is.EqualTo("unknown type 'q7.8'"));
      Assert.That(Reason("c", "x", default), Is.EqualTo("unknown type ''"));
      Assert.That(Reason("c", "unsigned char", new("u8")), Is.EqualTo("type 'c:unsigned char' is already registered"));
      Assert.That(Reason("c", "unsigned char", new("i8")), Is.EqualTo("type 'c:unsigned char' is already registered"));
    });
  }

  [Test]
  public void AnAlias_NeverMakesAType() {
    var registry = Integers();
    registry.RegisterAlias("pb", "DWORD", new("u32"));
    Assert.Multiple(() => {
      Assert.That(registry.Resolve("DWORD"), Is.Null);
      Assert.That(registry.Resolve("pb:DWORD"), Is.Null);
      Assert.That(registry.RequireAlias("pb", "DWORD"), Is.EqualTo(registry.Require("u32")));
    });
  }

  // Row 11: the descriptor file.
  [Test]
  public void TheBuiltinFile_ValidatesAgainstTheSchema() {
    var schema = JsonSchema.FromText(File.ReadAllText(Path.Combine(_types, "type.schema.json")));
    var json = YamlToJson.Read(File.ReadAllText(Path.Combine(_types, "builtin.yaml")), out _)!.ToJsonString();
    using var document = JsonDocument.Parse(json);
    Assert.That(schema.Evaluate(document.RootElement).IsValid, Is.True, json);
  }

  [Test]
  public void TheRegistry_HoldsWhatTheBuiltinFileSays() {
    var registry = TypeRegistry.CreateDefault();
    var json = YamlToJson.Read(File.ReadAllText(Path.Combine(_types, "builtin.yaml")), out _)!;
    var rows = json["types"]!.AsArray();
    Assert.That(rows.Select(row => (string)row!["id"]!), Is.EqualTo(new[] { "void", "bool", "iptr", "uptr", "exception", "scope" }));
    Assert.Multiple(() => {
      foreach (var row in rows) {
        var type = registry.Require((string)row!["id"]!);
        Assert.That(type.Family.ToString(), Is.EqualTo((string)row["family"]!));
        Assert.That(type.StorageBits, Is.EqualTo((long)row["storageBits"]!));
        Assert.That(type.AlignmentBits, Is.EqualTo((long)row["alignmentBits"]!));
        Assert.That(type.ByteOrderSensitive, Is.EqualTo((bool)row["byteOrderSensitive"]!));
        Assert.That(type.Compute.ToString(), Is.EqualTo((string)row["compute"]!));
        Assert.That(type.Parameters.OrderBy(entry => entry.Key, StringComparer.Ordinal).Select(entry => $"{entry.Key}={entry.Value}"),
          Is.EqualTo(row["parameters"]!.AsObject().OrderBy(entry => entry.Key, StringComparer.Ordinal).Select(entry => $"{entry.Key}={(string)entry.Value!}")));
      }
    });
  }

  [Test]
  public void TheIntegerDocumentsOfSpecTypes_AgreeWithTheRegistry() {
    var registry = TypeRegistry.CreateDefault();
    var documents = Directory.GetFiles(Path.Combine(_types, "integer"), "*.yaml");
    Assert.That(documents, Has.Length.EqualTo(8));
    Assert.Multiple(() => {
      foreach (var path in documents) {
        var body = YamlToJson.Read(File.ReadAllText(path), out _)!["spec"]!;
        var type = registry.Require(Path.GetFileNameWithoutExtension(path));
        Assert.That(type.StorageBits, Is.EqualTo((long)body["bits"]!), path);
        Assert.That(type.AlignmentBits, Is.EqualTo((long)body["layout"]!["alignment"]! * 8), path);
        Assert.That(type.IsSigned, Is.EqualTo((string)body["signedness"]! == "signed"), path);
      }
    });
  }

  // The representation binding.
  [Test]
  public void ABinding_DefaultsToTheSemanticTypeOnEveryLayer() {
    var binding = RepresentationBinding.Of(TypeRegistry.CreateDefault().Require("i64"));
    Assert.Multiple(() => {
      Assert.That(binding.MinimumBits, Is.EqualTo(64));
      Assert.That(new[] { binding.Semantic, binding.Storage, binding.Execution, binding.Abi }, Is.All.EqualTo(new TypeId("i64")));
      Assert.That(() => RepresentationBinding.Of(null!), Throws.ArgumentNullException);
    });
  }

  // Families of other parsers.
  [Test]
  public void AFamilyThatAnswersForAnotherSpelling_IsIgnored() {
    var registry = new TypeRegistry();
    registry.RegisterFamily(new Fixed(_ => Descriptor("other")));
    Assert.That(registry.Resolve("asked"), Is.Null);
  }

  [Test]
  public void AFamilyThatMakesAnInvalidDescriptor_IsIgnored() {
    var registry = new TypeRegistry();
    registry.RegisterFamily(new Fixed(spelling => Descriptor(spelling, alignment: 3)));
    registry.RegisterFamily(new Fixed(spelling => Descriptor(spelling, alignment: 16)));
    Assert.That(registry.Require("asked").AlignmentBits, Is.EqualTo(16), "the next family answers");
    Assert.That(registry.Families, Has.Count.EqualTo(2));
  }

  [Test]
  public void ARegisteredType_WinsOverAFamily() {
    var registry = new TypeRegistry();
    registry.Register(Descriptor("u7", storage: 8, alignment: 8));
    registry.RegisterFamily(IntegerFamily.Instance);
    Assert.That(registry.Require("u7").Family, Is.EqualTo(TypeFamily.Opaque));
  }

  [Test]
  public void NullArguments_AreRefused() {
    var registry = new TypeRegistry();
    Assert.Multiple(() => {
      Assert.That(() => registry.Resolve(null!), Throws.ArgumentNullException);
      Assert.That(() => registry.ResolveAlias(null, null!), Throws.ArgumentNullException);
      Assert.That(() => registry.Register(null!), Throws.ArgumentNullException);
      Assert.That(() => registry.RegisterFamily(null!), Throws.ArgumentNullException);
      Assert.That(() => registry.RegisterAlias(null!, "x", new("u8")), Throws.ArgumentNullException);
      Assert.That(() => registry.RegisterAlias("c", null!, new("u8")), Throws.ArgumentNullException);
      Assert.That(() => registry.RegisterConversion(null!), Throws.ArgumentNullException);
      Assert.That(() => TypeRegistryExtensions.Require(null!, "u8"), Throws.ArgumentNullException);
      Assert.That(() => TypeRegistryExtensions.RequireAlias(null!, "c", "int"), Throws.ArgumentNullException);
      Assert.That(() => TypeRegistryExtensions.RequireConversion(null!, new("u8"), new("u16")), Throws.ArgumentNullException);
    });
  }

  [Test]
  public void TheRegistry_ResolvesFromSeveralThreads() {
    var registry = TypeRegistry.CreateDefault();
    var widths = Enumerable.Range(1, 512).ToArray();
    Parallel.ForEach(widths, width => registry.Require($"u{width}"));
    Assert.That(widths.Select(width => registry.Require($"u{width}").StorageBits), Is.EqualTo(widths));
  }

  // The identity.
  [Test]
  public void Identities_CompareOrdinally() {
    Assert.Multiple(() => {
      Assert.That(new TypeId("u32"), Is.EqualTo(new TypeId(new string("u32".ToCharArray()))));
      Assert.That(new TypeId("u32"), Is.Not.EqualTo(new TypeId("U32")));
      Assert.That(new TypeId("u32").GetHashCode(), Is.EqualTo(new TypeId(new string("u32".ToCharArray())).GetHashCode()));
      Assert.That(default(TypeId).GetHashCode(), Is.Zero);
      Assert.That(default(TypeId), Is.EqualTo(new TypeId(null!)));
      Assert.That(default(TypeId).ToString(), Is.Empty);
      Assert.That(new TypeId("posit<16,1>").ToString(), Is.EqualTo("posit<16,1>"));
    });
  }

  [TestCase("u32", true)]
  [TestCase("q7.8", true)]
  [TestCase("posit<16,1>", true)]
  [TestCase("map<k,v>", true)]
  [TestCase("a_b", true)]
  [TestCase("", false)]
  [TestCase(null, false)]
  [TestCase("7u", false)]
  [TestCase("_u", false)]
  [TestCase("U32", false)]
  [TestCase("u 32", false)]
  [TestCase("u-32", false)]
  [TestCase("ü32", false)]
  public void Spellings_AreLowerCaseAscii(string? text, bool expected) => Assert.That(TypeId.IsSpelling(text), Is.EqualTo(expected));

  [Test]
  public void Descriptors_CompareByContent() {
    var a = IntegerFamily.Of(16, true);
    var b = IntegerFamily.Of(16, true);
    Assert.Multiple(() => {
      Assert.That(a, Is.EqualTo(b));
      Assert.That(a.GetHashCode(), Is.EqualTo(b.GetHashCode()));
      Assert.That(a, Is.Not.EqualTo(IntegerFamily.Of(16, false)));
      Assert.That(a, Is.Not.EqualTo(a with { Id = new("x") }));
      Assert.That(a, Is.Not.EqualTo(a with { Family = TypeFamily.Opaque }));
      Assert.That(a, Is.Not.EqualTo(a with { StorageBits = 17 }));
      Assert.That(a, Is.Not.EqualTo(a with { AlignmentBits = 32 }));
      Assert.That(a, Is.Not.EqualTo(a with { ByteOrderSensitive = false }));
      Assert.That(a, Is.Not.EqualTo(a with { Compute = ComputeClass.StorageOnly }));
      Assert.That(a, Is.Not.EqualTo(a with { Parameters = a.Parameters.Add("extra", "1") }));
      Assert.That(a, Is.Not.EqualTo(a with { Parameters = ImmutableDictionary<string, string>.Empty.Add("other", "true") }));
      Assert.That(a, Is.Not.EqualTo(a with { Parameters = ImmutableDictionary<string, string>.Empty.Add(TypeDescriptor.Signed, "false") }));
      Assert.That(a.Parameter("missing"), Is.Null);
      Assert.That(a.Equals(null), Is.False);
    });
  }

  [Test]
  public void TheDiagnostics_CarryTheirRegisteredCodes() {
    Assert.Multiple(() => {
      Assert.That(new[] { TypeDiagnostics.Unknown, TypeDiagnostics.Duplicate, TypeDiagnostics.Invalid, TypeDiagnostics.NoConversion, TypeDiagnostics.Ambiguous }.Select(descriptor => descriptor.Code),
        Is.EqualTo(new[] { "PLY0200", "PLY0201", "PLY0202", "PLY0203", "PLY0204" }));
      Assert.That(new TypeRegistryException(TypeDiagnostics.Unknown, "x").Diagnostic.Rule, Is.EqualTo("types.registry.unknown"));
    });
  }

  private sealed class Fixed(Func<string, TypeDescriptor?> parse) : ITypeFamilyParser {

    public string Pattern => "test";

    public TypeDescriptor? Parse(string spelling) => parse(spelling);

  }

}
