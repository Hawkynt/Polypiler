using System.Linq;
using System.Text;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Xml;

/// <summary>
/// The parse of <see cref="IrIntrinsicOp.XmlParse"/> (#2746) as <see cref="XmlRuntime"/> computes it. Every
/// expected tree is the one the JDK's parser gave under kotlinc 2.x for the same text, namespaces off and
/// every external entity read as an empty text, written as <c>kind name [value] attributes</c> per node;
/// where the two differ the test says so.
/// </summary>
[TestFixture]
public sealed class XmlRuntimeTests {

  private const int Lenient = IrXml.ExternalEntitiesEmpty;

  private static string Dump(string text, int options = Lenient) {
    var document = XmlRuntime.Parse(text, options);
    if (document.Failed)
      return "failed";

    var builder = new StringBuilder();
    Dump(document.Root, 0, builder);
    return builder.ToString().TrimEnd('\n');
  }

  private static void Dump(XmlTreeNode node, int depth, StringBuilder builder) {
    var attributes = string.Join(" ", node.Attributes.Select(attribute => $"{attribute.Name}=[{Escaped(attribute.Value)}]"));
    builder.Append(new string(' ', depth * 2)).Append($"{node.Kind} {node.Name} [{Escaped(node.Value)}] {attributes}".TrimEnd()).Append('\n');
    foreach (var child in node.Children)
      Dump(child, depth + 1, builder);
  }

  private static string Escaped(string text)
    => string.Concat(text.Select(character => character is < ' ' or > '~' ? $"\\u{(int)character:x4}" : character.ToString()));

  [Test]
  public void EveryKindOfNode_IsCopied_AndTextAroundAnEntityIsOneNode()
    => Assert.That(Dump("<m>\n <t a=\"1\"> Heat &amp; &#x41;x</t><!--c--><?pi d?><![CDATA[z<]]>q\n</m>"), Is.EqualTo("""
      9 #document []
        1 m []
          3 #text [\u000a ]
          1 t [] a=[1]
            3 #text [ Heat & Ax]
          8 #comment [c]
          7 pi [d]
          4 #cdata-section [z<]
          3 #text [q\u000a]
      """.ReplaceLineEndings("\n")));

  [Test]
  public void AnInternalEntity_IsExpandedIntoTheTextAroundIt()
    => Assert.That(Dump("<!DOCTYPE m [<!ENTITY e \"EE\">]><m>a&e;b</m>"), Is.EqualTo("""
      9 #document []
        10 m []
        1 m []
          3 #text [aEEb]
      """.ReplaceLineEndings("\n")));

  [Test]
  public void TheDefaultsOfTheDtd_FollowTheAttributesWritten()
    => Assert.That(Dump("<!DOCTYPE m [<!ATTLIST m d CDATA \"dv\" f (x|y) \"y\">]><m a=\"1\"/>"), Is.EqualTo("""
      9 #document []
        10 m []
        1 m [] a=[1] d=[dv] f=[y]
      """.ReplaceLineEndings("\n")));

  [Test]
  public void AnAttributeOfATokenType_IsNormalised()
    => Assert.That(Dump("<!DOCTYPE m [<!ATTLIST m t NMTOKENS #IMPLIED>]><m t=\"  a   b \"/>"), Does.EndWith("1 m [] t=[a b]"));

  [Test]
  public void WhitespaceInAnAttribute_IsASpace_ButACharacterReferenceIsKept()
    => Assert.That(Dump("<m a=\"x\ty\nz\r\nw\" b=\"&#9;&#10;&#13;\"/>"), Does.EndWith(@"1 m [] a=[x y z w] b=[\u0009\u000a\u000d]"));

  [Test]
  public void TheEndsOfLines_AreLineFeeds()
    => Assert.That(Dump("<m>a\r\nb\rc\n</m>"), Does.EndWith(@"3 #text [a\u000ab\u000ac\u000a]"));

  [Test]
  public void AReferenceToACharacterOutsideTheBasicPlane_IsTwoCodeUnits()
    => Assert.That(Dump("<m>&#x1F600;</m>"), Does.EndWith(@"3 #text [\ud83d\ude00]"));

  [TestCase("preserve")]
  [TestCase("default")]
  public void Whitespace_IsKept_WhateverXmlSpaceSays(string space)
    => Assert.That(Dump($"<m xml:space=\"{space}\"> <a> </a></m>"), Is.EqualTo($"""
      9 #document []
        1 m [] xml:space=[{space}]
          3 #text [ ]
          1 a []
            3 #text [ ]
      """.ReplaceLineEndings("\n")));

  [Test]
  public void CommentsAroundTheRoot_AreChildrenOfTheDocument_AndTheDeclarationIsNone()
    => Assert.That(Dump("<?xml version=\"1.0\"?><!--c--><m/><!--d-->"), Is.EqualTo("""
      9 #document []
        8 #comment [c]
        1 m []
        8 #comment [d]
      """.ReplaceLineEndings("\n")));

  [Test]
  public void AnExternalDtd_IsReadAsEmpty_WithTheOption()
    => Assert.That(Dump("<!DOCTYPE m SYSTEM \"http://example.invalid/x.dtd\"><m/>"), Is.EqualTo("""
      9 #document []
        10 m []
        1 m []
      """.ReplaceLineEndings("\n")));

  [Test]
  public void AnExternalDtd_FailsTheParse_WithoutTheOption()
    => Assert.That(Dump("<!DOCTYPE m SYSTEM \"http://example.invalid/x.dtd\"><m/>", 0), Is.EqualTo("failed"));

  [Test]
  public void APrefix_IsPartOfTheName_WithoutNamespaces()
    => Assert.That(Dump("<a:b>x</a:b>"), Does.Contain("1 a:b []"));

  [TestCase("<a:b>x</a:b>")]
  [TestCase("<m a:x=\"1\"/>")]
  public void AnUnboundPrefix_FailsTheParse_WithNamespaces(string text)
    => Assert.That(Dump(text, Lenient | IrXml.Namespaces), Is.EqualTo("failed"));

  [Test]
  public void ABoundPrefix_IsKeptInTheName_WithNamespaces()
    => Assert.That(Dump("<a:b xmlns:a=\"urn:a\">x</a:b>", Lenient | IrXml.Namespaces), Does.Contain("1 a:b [] xmlns:a=[urn:a]"));

  /// <summary>The texts the JDK's parser refuses, each a failed document here.</summary>
  [TestCase("", TestName = "Malformed: empty")]
  [TestCase("<movie><title></movie>", TestName = "Malformed: mismatched end tag")]
  [TestCase("<m>\n<x>&bogus;</x></m>", TestName = "Malformed: undeclared entity")]
  [TestCase("<m x='1' x='2'/>", TestName = "Malformed: attribute twice")]
  [TestCase("<m>&#0;</m>", TestName = "Malformed: reference to U+0000")]
  [TestCase("<m>&#xFFFF;</m>", TestName = "Malformed: reference to U+FFFF")]
  [TestCase("<m>&#xD800;</m>", TestName = "Malformed: reference to a surrogate")]
  [TestCase("<m>a\u0001b</m>", TestName = "Malformed: raw control character")]
  [TestCase("\uFEFF<m>x</m>", TestName = "Malformed: byte order mark in the text")]
  [TestCase("\uFEFF<?xml version=\"1.0\"?><m>x</m>", TestName = "Malformed: byte order mark before the declaration")]
  [TestCase("  <?xml version=\"1.0\"?><m/>", TestName = "Malformed: whitespace before the declaration")]
  [TestCase("<m/>junk", TestName = "Malformed: text after the root")]
  [TestCase("<m/><n/>", TestName = "Malformed: two roots")]
  public void AMalformedText_FailsTheParse_AndLeavesTheRootWithoutChildren(string text) {
    var document = XmlRuntime.Parse(text, Lenient);
    Assert.That(document.Failed, Is.True);
    Assert.That(document.Root.Kind, Is.EqualTo(IrXml.DocumentNode));
    Assert.That(document.Root.Children, Is.Empty);
  }

  /// <summary>
  /// Known differences from the JDK, pinned so that a change shows: XML 1.1, which the JDK reads and
  /// System.Xml refuses, and an undeclared entity in a document with an external DTD, which the JDK drops
  /// and System.Xml refuses.
  /// </summary>
  [TestCase("<?xml version=\"1.1\"?><m>&#1;</m>")]
  [TestCase("<!DOCTYPE m SYSTEM \"http://example.invalid/x.dtd\"><m>&ext;</m>")]
  public void AKnownDifferenceFromTheJdk_FailsTheParse(string text)
    => Assert.That(Dump(text), Is.EqualTo("failed"));

  /// <summary>
  /// Entities that expand into one another end in a failed parse, never in memory without end: up to
  /// 10,000,000 characters are read, where the JDK counts expansions (64,000 on JDK 21, 2,500 on JDK 27).
  /// </summary>
  [TestCase(5, "text 100000")]
  [TestCase(8, "failed")]
  [TestCase(10, "failed")]
  public void EntitiesThatMultiply_AreBounded(int levels, string expected) {
    var entities = string.Concat(Enumerable.Range(0, levels).Select(level
      => $"<!ENTITY e{level} \"{string.Concat(Enumerable.Repeat(level == 0 ? "x" : $"&e{level - 1};", 10))}\">"));
    var document = XmlRuntime.Parse($"<!DOCTYPE m [{entities}]><m>&e{levels - 1};</m>", Lenient);
    Assert.That(document.Failed ? "failed" : "text " + document.Root.Children[^1].Children.Single().Value.Length, Is.EqualTo(expected));
  }

  /// <summary>The documents of <c>tests/fixtures/xml/trees.jdk.txt</c>, each with the tree the JDK made of it (#4862).</summary>
  [Test]
  public void EveryRecordedDocument_HasTheTreeOfTheJdk()
    => Assert.That(GoXmlCases.Recorded.Select(row => $"{row.Call}: {PrototypeFixture.InterpretedOutcome(GoXmlCases.Module, row.Call)}"), Is.EqualTo(GoXmlCases.Recorded.Select(row => $"{row.Call}: {row.Tree}")));

  /// <summary>The documents <see cref="XmlDocuments"/> holds beside the recording (#4862).</summary>
  [TestCaseSource(typeof(XmlDocuments), nameof(XmlDocuments.Rows))]
  public void ADocument_IsReadAsTheJdkReadsIt(string text, int options, string expected)
    => Assert.That(string.Join("|", Dump(text, options).Split('\n').Select(line => line.TrimStart(' '))), Is.EqualTo(expected));

  [Test]
  public void ANode_KnowsItsParentAndItsDocument() {
    var document = XmlRuntime.Parse("<m><t/></m>", Lenient);
    var root = document.Root.Children[0];
    var child = root.Children[0];
    Assert.That(child.Parent, Is.SameAs(root));
    Assert.That(root.Parent, Is.SameAs(document.Root));
    Assert.That(document.Root.Parent, Is.Null);
    Assert.That(child.Document, Is.SameAs(document));
  }

}
