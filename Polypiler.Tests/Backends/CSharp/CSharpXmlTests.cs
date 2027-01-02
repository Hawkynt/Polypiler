using System;
using System.Collections;
using System.Linq;
using System.Text;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Xml;

namespace Polypiler.Tests.Backends.CSharp;

/// <summary>
/// The XML of the IR in C# (#2746): the nested class <see cref="CSharpXml.Tree"/> builds, for every text,
/// the tree <see cref="XmlRuntime"/> builds for the interpreter; the operations are its members; and a
/// profile before .NET Framework 4.6 refuses them.
/// </summary>
[TestFixture]
public sealed class CSharpXmlTests {

  /// <summary>One text per class of the runtime's tests: every kind of node, entities, the DTD, whitespace, namespaces and malformed input.</summary>
  private static readonly string[] _texts = [
    "<m>\n <t a=\"1\"> Heat &amp; &#x41;x</t><!--c--><?pi d?><![CDATA[z<]]>q\n</m>",
    "<!DOCTYPE m [<!ENTITY e \"EE\">]><m>a&e;b</m>",
    "<!DOCTYPE m [<!ATTLIST m d CDATA \"dv\" f (x|y) \"y\" t NMTOKENS #IMPLIED>]><m a=\"1\" t=\"  a   b \"/>",
    "<m a=\"x\ty\nz\r\nw\" b=\"&#9;&#10;&#13;\">a\r\nb\rc\n&#x1F600;</m>",
    "<?xml version=\"1.0\"?><!--c--><m xml:space=\"preserve\"> <a> </a></m><!--d-->",
    "<!DOCTYPE m SYSTEM \"http://example.invalid/x.dtd\"><m/>",
    "<a:b>x</a:b>",
    "<a:b xmlns:a=\"urn:a\">x</a:b>",
    "",
    "<movie><title></movie>",
    "<m>&#0;</m>",
    "\uFEFF<m>x</m>",
    "<m/><n/>"
  ];

  private static readonly int[] _options = [0, IrXml.ExternalEntitiesEmpty, IrXml.ExternalEntitiesEmpty | IrXml.Namespaces];

  private static IrExpr I32(int value) => new IrConst(IrType.I32, value);

  /// <summary>A module whose functions read the root element of the text in their parameter.</summary>
  private static IrModule Module() {
    var text = new IrLocal("text", IrType.String);
    IrExpr Root() => IrXml.Of(IrIntrinsicOp.XmlChild,
      IrXml.Of(IrIntrinsicOp.XmlRoot, IrXml.Of(IrIntrinsicOp.XmlParse, new IrLocalRef(text), I32(IrXml.ExternalEntitiesEmpty))), I32(0));
    IrFunction Function(string name, IrExpr body) => new(name, true, body.Type, [text], [], new IrBlock([new IrReturn(body)]));
    var document = IrXml.Of(IrIntrinsicOp.XmlParse, new IrLocalRef(text), I32(IrXml.ExternalEntitiesEmpty));
    return new IrModule("Xml", [
      Function("Failed", IrXml.Of(IrIntrinsicOp.XmlFailed, document)),
      Function("Kind", IrXml.Of(IrIntrinsicOp.XmlKind, Root())),
      Function("Name", IrXml.Of(IrIntrinsicOp.XmlName, Root())),
      Function("Value", IrXml.Of(IrIntrinsicOp.XmlValue, IrXml.Of(IrIntrinsicOp.XmlChild, Root(), I32(0)))),
      Function("Children", IrXml.Of(IrIntrinsicOp.XmlChildCount, Root())),
      Function("Attributes", IrXml.Of(IrIntrinsicOp.XmlAttributeCount, Root())),
      Function("AttributeName", IrXml.Of(IrIntrinsicOp.XmlAttributeName, Root(), I32(0))),
      Function("AttributeValue", IrXml.Of(IrIntrinsicOp.XmlAttributeValue, Root(), I32(0))),
      Function("Orphan", new IrIsNone(IrXml.Of(IrIntrinsicOp.XmlParent, IrXml.Of(IrIntrinsicOp.XmlRoot, document)))),
      Function("Parented", new IrIsNone(IrXml.Of(IrIntrinsicOp.XmlParent, Root()))),
      Function("Refused", IrXml.Of(IrIntrinsicOp.XmlRefusedEncoding, IrXml.Of(IrIntrinsicOp.XmlParseEncoded, new IrLocalRef(text), I32(IrXml.Utf16LittleEndian), I32(0)))),
      Function("Doctype", IrXml.Of(IrIntrinsicOp.XmlFailed, IrXml.Of(IrIntrinsicOp.XmlParse, new IrLocalRef(text), I32(IrXml.DoctypeRefused)))),
      Function("Charset", IrXml.Of(IrIntrinsicOp.XmlFailed, IrXml.Of(IrIntrinsicOp.XmlParseEncoded, new IrLocalRef(text), I32(7), I32(0))))
    ]);
  }

  private static string Dump(XmlTreeDocument document) {
    if (document.Failed)
      return "failed";

    var builder = new StringBuilder();
    void Walk(XmlTreeNode node, int depth) {
      builder.Append(depth).Append(' ').Append(node.Kind).Append(' ').Append(node.Name).Append(" [").Append(node.Value).Append(']');
      foreach (var (name, value) in node.Attributes)
        builder.Append(' ').Append(name).Append("=[").Append(value).Append(']');
      builder.Append('\n');
      foreach (var child in node.Children)
        Walk(child, depth + 1);
    }

    Walk(document.Root, 0);
    return builder.ToString();
  }

  /// <summary>The same walk over the generated class, by reflection.</summary>
  private static string Dump(object tree) {
    if ((bool)tree.GetType().GetField("Failed")!.GetValue(tree)!)
      return "failed";

    var builder = new StringBuilder();
    void Walk(object node, int depth) {
      object? Field(string name) => node.GetType().GetField(name)!.GetValue(node);
      builder.Append(depth).Append(' ').Append(Field("Kind")).Append(' ').Append(Field("Name")).Append(" [").Append(Field("Value")).Append(']');
      var names = (IList)Field("AttributeNames")!;
      var values = (IList)Field("AttributeValues")!;
      for (var index = 0; index < names.Count; ++index)
        builder.Append(' ').Append(names[index]).Append("=[").Append(values[index]).Append(']');
      builder.Append('\n');
      foreach (var child in (IEnumerable)Field("Children")!)
        Walk(child, depth + 1);
    }

    Walk(tree.GetType().GetField("Root")!.GetValue(tree)!, 0);
    return builder.ToString();
  }

  [Test, NonParallelizable]
  public void TheGeneratedTree_IsTheInterpretersTree_ForEveryTextAndOption() {
    var generated = GeneratedCSharp.Compile(CSharpEmitter.Emit(Module(), CSharpProfile.Net100).Single().Content, checkOverflow: true);
    var tree = generated.Type(generated.ClassName + "+" + CSharpXml.TreeName);
    var parse = tree.GetMethod("Parse")!;
    foreach (var text in _texts) {
      foreach (var options in _options)
        Assert.That(Dump(parse.Invoke(null, [text, options])!), Is.EqualTo(Dump(XmlRuntime.Parse(text, options))), $"{text} with {options}");
    }
  }

  /// <summary>The recorded documents of the JDK and those of <see cref="XmlDocuments"/>, which the interpreter's tests hold to the JDK (#4862).</summary>
  [Test, NonParallelizable]
  public void TheGeneratedTree_IsTheInterpretersTree_ForTheDocumentsOfTheJdk() {
    var generated = GeneratedCSharp.Compile(CSharpEmitter.Emit(Module(), CSharpProfile.Net100).Single().Content, checkOverflow: true);
    var parse = generated.Type(generated.ClassName + "+" + CSharpXml.TreeName).GetMethod("Parse")!;
    var documents = GoXmlCases.Recorded.Select(row => row.Call.Arguments).Concat(XmlDocuments.Rows().Select(row => row.Arguments)).Select(row => (Text: (string)row[0]!, Options: (int)row[1]!)).ToList();
    Assert.That(documents.Select(document => $"{document}: {Dump(parse.Invoke(null, [document.Text, document.Options])!)}"),
      Is.EqualTo(documents.Select(document => $"{document}: {Dump(XmlRuntime.Parse(document.Text, document.Options))}")));
  }

  [Test, NonParallelizable]
  public void TheGeneratedEncodedParse_IsTheInterpreters_ForEveryCharsetDeclarationAndMark() {
    var generated = GeneratedCSharp.Compile(CSharpEmitter.Emit(Module(), CSharpProfile.Net100).Single().Content, checkOverflow: true);
    var tree = generated.Type(generated.ClassName + "+" + CSharpXml.TreeName);
    var parse = tree.GetMethod("ParseEncoded")!;
    string[] declarations = ["", "UTF-8", "ISO-8859-1", "US-ASCII", "UTF-16", "UTF-16BE", "UTF-16LE", "latin1", "windows-1252"];
    string[] bodies = ["<m>a</m>", "<m>\u00e9\u20ac</m>", "<m>a\uD800b</m>", "<m>\uD800\U0001F600\U00010000\uDC00</m>"];
    for (var charset = IrXml.Utf8; charset <= IrXml.Ascii; ++charset) {
      foreach (var declaration in declarations) {
        foreach (var mark in new[] { "", "\uFEFF" }) {
          foreach (var body in bodies) {
            var text = mark + (declaration.Length == 0 ? "" : $"<?xml version=\"1.0\" encoding=\"{declaration}\"?>") + body;
            var made = parse.Invoke(null, [text, charset, 0])!;
            var expected = XmlRuntime.ParseEncoded(text, charset, 0);
            Assert.That((Dump(made), (string)made.GetType().GetField("Refused")!.GetValue(made)!), Is.EqualTo((Dump(expected), expected.Refused)), $"{text} in {charset}");
          }
        }
      }
    }
  }

  [TestCase("Failed", "<m a=\"1\">x</m>")]
  [TestCase("Failed", "<m>")]
  [TestCase("Refused", "<?xml version='1.0' encoding='windows-1252'?><m/>")]
  [TestCase("Refused", "<?xml version='1.0' encoding='UTF-16LE'?><m/>")]
  [TestCase("Doctype", "<!DOCTYPE m><m/>")]
  [TestCase("Doctype", "<m/>")]
  [TestCase("Charset", "<m/>")]
  [TestCase("Kind", "<m a=\"1\">x</m>")]
  [TestCase("Name", "<m a=\"1\">x</m>")]
  [TestCase("Value", "<m a=\"1\">x</m>")]
  [TestCase("Children", "<m a=\"1\">x<n/></m>")]
  [TestCase("Attributes", "<m a=\"1\" b=\"2\"/>")]
  [TestCase("AttributeName", "<m a=\"1\" b=\"2\"/>")]
  [TestCase("AttributeValue", "<m a=\"1\" b=\"2\"/>")]
  [TestCase("AttributeName", "<m/>")]
  [TestCase("Value", "<m/>")]
  [TestCase("Kind", "<m>")]
  [TestCase("Orphan", "<m/>")]
  [TestCase("Parented", "<m/>")]
  public void EveryOperation_GivesWhatTheInterpreterGives(string function, string text) {
    var module = Module();
    var call = new PrototypeCall(function, [text]);
    var generated = GeneratedCSharp.Compile(CSharpEmitter.Emit(module, CSharpProfile.Net100).Single().Content, checkOverflow: true);
    Assert.That(generated.Outcome(call), Is.EqualTo(PrototypeFixture.InterpretedOutcome(module, call)));
  }

  [Test]
  public void AProfileBeforeNet46_RefusesTheOperations() {
    Assert.That(CSharpEmitter.Check(Module(), CSharpProfile.Net35), Is.Not.Empty);
    Assert.That(CSharpEmitter.Check(Module(), CSharpProfile.Net46), Is.Empty);
  }

  [Test, Category("Slow")]
  public void EveryProfileFromNet46_CompilesTheTree() {
    foreach (var profile in CSharpProfile.All.Where(profile => CSharpEmitter.Check(Module(), profile).Count == 0)) {
      var text = CSharpEmitter.Emit(Module(), profile).Single().Content;
      Assert.That(GeneratedCSharp.ComplaintsFor(text, profile.Name, profile.LanguageVersionName), Is.Empty, profile.Name);
    }

    Assert.That(CSharpProfile.All.Count(profile => CSharpEmitter.Check(Module(), profile).Count == 0), Is.EqualTo(CSharpProfile.All.Count - 2));
  }

}
