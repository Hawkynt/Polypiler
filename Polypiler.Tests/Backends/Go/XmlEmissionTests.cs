using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.Go;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;
using static Polypiler.Tests.Backends.Go.GoIr;

namespace Polypiler.Tests.Backends.Go;

/// <summary>
/// The XML of the IR in Go (#4861): a parse is a helper, a read of the tree a field or an element. What the parser
/// makes of a document is run by the Go layer (<c>be-go-xml.feature</c>).
/// </summary>
[TestFixture]
public sealed class XmlEmissionTests {

  private static readonly IrLocal _d = L("d", IrXml.DocumentType), _n = L("n", IrXml.NodeType), _s = L("s", IrType.String), _i = L("i", IrType.I32);

  [TestCase(IrIntrinsicOp.XmlFailed, "bool", "d.failed")]
  [TestCase(IrIntrinsicOp.XmlRefusedEncoding, "string", "d.refused")]
  [TestCase(IrIntrinsicOp.XmlRoot, "*plyXmlNode", "d.root")]
  public void AReadOfADocument_IsAField(IrIntrinsicOp op, string type, string read) {
    var text = Emit(Returning(IrXml.ResultOf(op), [_d], IrXml.Of(op, R(_d))));
    Assert.That(text, Does.Contain($"func F(d *plyXmlDocument) {type} {{\n\treturn {read}\n}}").And.Contain("type plyXmlDocument struct {").And.Contain("type plyXmlNode struct {"));
    Assert.That(text, Does.Not.Contain("plyXmlParser").And.Not.Contain("import"));
  }

  [TestCase(IrIntrinsicOp.XmlKind, "int32", "n.kind")]
  [TestCase(IrIntrinsicOp.XmlName, "string", "n.name")]
  [TestCase(IrIntrinsicOp.XmlValue, "string", "n.value")]
  [TestCase(IrIntrinsicOp.XmlParent, "*plyXmlNode", "n.parent")]
  [TestCase(IrIntrinsicOp.XmlChildCount, "int32", "int32(len(n.children))")]
  [TestCase(IrIntrinsicOp.XmlAttributeCount, "int32", "int32(len(n.attributes))")]
  public void AReadOfANode_IsAField(IrIntrinsicOp op, string type, string read)
    => Assert.That(Emit(Returning(IrXml.ResultOf(op), [_n], IrXml.Of(op, R(_n)))), Does.Contain($"func F(n *plyXmlNode) {type} {{\n\treturn {read}\n}}"));

  [TestCase(IrIntrinsicOp.XmlChild, "*plyXmlNode", "n.children[i]")]
  [TestCase(IrIntrinsicOp.XmlAttributeName, "string", "n.attributes[i].name")]
  [TestCase(IrIntrinsicOp.XmlAttributeValue, "string", "n.attributes[i].value")]
  public void AReadAtAnIndex_IsAnElement(IrIntrinsicOp op, string type, string read)
    => Assert.That(Emit(Returning(IrXml.ResultOf(op), [_n, _i], IrXml.Of(op, R(_n), R(_i)))), Does.Contain($"func F(n *plyXmlNode, i int32) {type} {{\n\treturn {read}\n}}"));

  [Test]
  public void AParse_IsAHelper_AndBytesHaveOneOfTheirOwn() {
    var text = Emit(Returning(IrXml.DocumentType, [_s], IrXml.Of(IrIntrinsicOp.XmlParse, R(_s), I(3))));
    Assert.That(text, Does.Contain("return plyParseXml(s, 3)").And.Contain("import (\n\t\"encoding/xml\"\n\t\"strings\"\n\t\"unicode/utf8\"\n)").And.Not.Contain("plyXmlText"));
    Assert.That(Emit(Returning(IrXml.DocumentType, [_s, _i], IrXml.Of(IrIntrinsicOp.XmlParseEncoded, R(_s), R(_i), I(0)))),
      Does.Contain("return plyParseXmlBytes(s, i, 0)").And.Contain("func plyParseXml(").And.Contain("func plyXmlText(").And.Contain("\t\"regexp\"\n").And.Contain("\t\"unicode/utf16\"\n"));
  }

  /// <summary>The package <c>encoding/xml</c> is imported for the parser alone, so a variable of a module without XML may be called as it is.</summary>
  [TestCase(false, "xml")]
  [TestCase(true, "xml2")]
  public void AVariableCalledXml_GivesWayToThePackageWhereThereIsOne(bool parses, string expected) {
    var global = new IrGlobal("xml", IrType.I32, I(1));
    var module = new IrModule("M", [Function("f", IrType.I32, [], new IrReturn(new IrGlobalRef(global))), .. parses ? new[] { Function("g", IrXml.DocumentType, [_s], new IrReturn(IrXml.Of(IrIntrinsicOp.XmlParse, R(_s), I(0)))) } : []]) { Globals = [global] };
    Assert.That(Emit(module), Does.Contain($"var {expected} int32 = 1").And.Contain($"return {expected}\n"));
  }

  [TestCase("go1.18")]
  [TestCase("go1.27")]
  public void EveryOperation_IsWrittenOnEveryProfile(string profile) {
    Assert.That(Problems(GoXmlCases.Module, profile), Is.Empty);
    Assert.That(GoProfile.All.SelectMany(each => Problems(GoXmlCases.Module, each.Name)), Is.Empty);
  }

  /// <summary>The recording has both outcomes of the JDK, and every option.</summary>
  [Test]
  public void TheRecording_HasTreesAndFailures() {
    var recorded = GoXmlCases.Recorded;
    Assert.That(recorded, Has.Count.EqualTo(207));
    Assert.That(recorded.Count(row => row.Tree == "failed"), Is.InRange(100, 150));
    Assert.That(recorded.Select(row => (int)row.Call.Arguments[1]!).Distinct().Order(), Is.EqualTo(new[] { 0, 2, 3, 4 }));
  }

}
