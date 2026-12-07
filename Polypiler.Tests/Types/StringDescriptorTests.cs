using System;
using NUnit.Framework;
using Polypiler.Core.Types;

namespace Polypiler.Tests.Types;

/// <summary>The string types of the registry (#379): their spellings, the descriptor they become and what is no string type.</summary>
[TestFixture]
public sealed class StringDescriptorTests {

  [TestCase("string<utf8>", "utf8", true, 8)]
  [TestCase("string<ascii>", "ascii", true, 8)]
  [TestCase("string<latin1,unvalidated>", "latin1", false, 8)]
  [TestCase("string<utf16le,unvalidated>", "utf16le", false, 16)]
  public void Spelling_RoundTrips(string spelling, string encoding, bool validated, int bits) {
    var descriptor = StringDescriptor.Parse(spelling)!;
    Assert.Multiple(() => {
      Assert.That(descriptor, Is.EqualTo(new StringDescriptor(encoding, validated)));
      Assert.That((descriptor.Spelling, descriptor.ToString(), descriptor.CodeUnitBits), Is.EqualTo((spelling, spelling, bits)));
      var type = descriptor.ToTypeDescriptor();
      Assert.That((type.Id.Spelling, type.Family), Is.EqualTo((spelling, TypeFamily.EncodedText)));
      Assert.That(type.Parameters[StringDescriptor.ValidatedParameter], Is.EqualTo(validated ? "true" : "false"));
      Assert.That(StringDescriptor.Of(type), Is.EqualTo(descriptor));
      Assert.That(StringFamily.Instance.Parse(spelling)?.Id.Spelling, Is.EqualTo(spelling));
    });
  }

  [TestCase(null)]
  [TestCase("")]
  [TestCase("u8")]
  [TestCase("string<utf8")]
  [TestCase("str<utf8>")]
  [TestCase("string<>")]
  [TestCase("string<utf32>")]
  [TestCase("string<utf32,unvalidated>")]
  [TestCase("string<UTF8>")]
  public void Spelling_OfNoStringType_IsNull(string? spelling) {
    Assert.That(StringDescriptor.Parse(spelling), Is.Null);
    if (spelling is not null)
      Assert.That(StringFamily.Instance.Parse(spelling), Is.Null);
  }

  [Test]
  public void Of_ADescriptorOfAnotherFamily_IsNull()
    => Assert.That(StringDescriptor.Of(TypeRegistry.CreateDefault().Resolve("u8")!), Is.Null);

  [Test]
  public void Of_Null_Throws() => Assert.That(() => StringDescriptor.Of(null!), Throws.ArgumentNullException);

  [Test]
  public void CodeUnitBits_OfNoEncoding_Throws()
    => Assert.That(() => new StringDescriptor("utf32", true).CodeUnitBits, Throws.InvalidOperationException);

  [Test]
  public void Family_SaysItsPattern() => Assert.That(StringFamily.Instance.Pattern, Does.Contain("string<enc>"));

}
