using System;
using NUnit.Framework;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Xml;

/// <summary>
/// The operations of <see cref="IrXml"/> (#2746): their types, the verifier's check of them, the
/// interpreter's evaluation, the traps of an index outside the children or attributes, and the module
/// format's round trip of the two classes of the library.
/// </summary>
[TestFixture]
public sealed class IrXmlTests {

  private const string Text = "<m a=\"1\" b=\"two\"><t>x</t>y</m>";

  private static IrExpr I32(int value) => new IrConst(IrType.I32, value);

  private static IrExpr Document(string text = Text, int options = IrXml.ExternalEntitiesEmpty)
    => IrXml.Of(IrIntrinsicOp.XmlParse, new IrStrConst(text), I32(options));

  private static IrExpr Root(string text = Text) => IrXml.Of(IrIntrinsicOp.XmlChild, IrXml.Of(IrIntrinsicOp.XmlRoot, Document(text)), I32(0));

  private static IrModule Module(IrExpr body)
    => new("M", [new IrFunction("F", true, body.Type, [], [], new IrBlock([new IrReturn(body)]))]);

  private static object? Evaluated(IrExpr body) {
    var module = Module(body);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    return IrInterpreter.Call(module, "F", []);
  }

  [Test]
  public void EveryOperation_IsOneOnXml_AndHasItsTypes() {
    foreach (var op in IrXml.Operations) {
      Assert.That(IrXml.IsXml(op), Is.True);
      Assert.That(IrOperators.Accepts(op, IrXml.ResultOf(op), IrXml.OperandsOf(op)), Is.True, op.ToString());
    }

    Assert.That(IrXml.IsXml(IrIntrinsicOp.RegexExec), Is.False);
  }

  [Test]
  public void AnOperationOnOtherTypes_IsRefused() {
    Assert.That(IrOperators.Accepts(IrIntrinsicOp.XmlParse, IrXml.DocumentType, [IrType.String]), Is.False);
    Assert.That(IrOperators.Accepts(IrIntrinsicOp.XmlParse, IrXml.NodeType, [IrType.String, IrType.I32]), Is.False);
    Assert.That(IrOperators.Accepts(IrIntrinsicOp.XmlParse, IrXml.DocumentType, [IrType.String, IrType.I64]), Is.False);
    Assert.That(IrOperators.Accepts(IrIntrinsicOp.XmlKind, IrType.I32, [IrXml.DocumentType]), Is.False);
    Assert.That(IrOperators.Accepts(IrIntrinsicOp.XmlName, IrType.String, [IrXml.NodeType]), Is.True);
  }

  [Test]
  public void AnOperationThatIsNoneOnXml_HasNoTypes() {
    Assert.Throws<ArgumentOutOfRangeException>(() => IrXml.ResultOf(IrIntrinsicOp.RegexExec));
    Assert.Throws<ArgumentOutOfRangeException>(() => IrXml.OperandsOf(IrIntrinsicOp.RegexExec));
    Assert.Throws<ArgumentOutOfRangeException>(() => XmlRuntime.Evaluate(IrIntrinsicOp.RegexExec, []));
  }

  [Test]
  public void TheReadsOfANode_AreItsKindNameValueAndCounts() {
    Assert.That(Evaluated(IrXml.Of(IrIntrinsicOp.XmlKind, Root())), Is.EqualTo(IrXml.Element));
    Assert.That(Evaluated(IrXml.Of(IrIntrinsicOp.XmlName, Root())), Is.EqualTo("m"));
    Assert.That(Evaluated(IrXml.Of(IrIntrinsicOp.XmlValue, Root())), Is.EqualTo(""));
    Assert.That(Evaluated(IrXml.Of(IrIntrinsicOp.XmlChildCount, Root())), Is.EqualTo(2));
    Assert.That(Evaluated(IrXml.Of(IrIntrinsicOp.XmlAttributeCount, Root())), Is.EqualTo(2));
    Assert.That(Evaluated(IrXml.Of(IrIntrinsicOp.XmlAttributeName, Root(), I32(1))), Is.EqualTo("b"));
    Assert.That(Evaluated(IrXml.Of(IrIntrinsicOp.XmlAttributeValue, Root(), I32(1))), Is.EqualTo("two"));
    Assert.That(Evaluated(IrXml.Of(IrIntrinsicOp.XmlValue, IrXml.Of(IrIntrinsicOp.XmlChild, Root(), I32(1)))), Is.EqualTo("y"));
    Assert.That(Evaluated(IrXml.Of(IrIntrinsicOp.XmlFailed, Document())), Is.EqualTo(false));
    Assert.That(Evaluated(IrXml.Of(IrIntrinsicOp.XmlFailed, Document("<m>"))), Is.EqualTo(true));
  }

  [Test]
  public void TheParentOfTheDocumentNode_IsNone_AndThatOfTheRootIsTheDocumentNode() {
    var document = IrXml.Of(IrIntrinsicOp.XmlRoot, Document());
    Assert.That(Evaluated(new IrIsNone(IrXml.Of(IrIntrinsicOp.XmlParent, document))), Is.EqualTo(true));
    Assert.That(Evaluated(new IrIsNone(IrXml.Of(IrIntrinsicOp.XmlParent, Root()))), Is.EqualTo(false));
  }

  [TestCase(IrIntrinsicOp.XmlChild, -1)]
  [TestCase(IrIntrinsicOp.XmlChild, 2)]
  [TestCase(IrIntrinsicOp.XmlAttributeName, -1)]
  [TestCase(IrIntrinsicOp.XmlAttributeName, 2)]
  [TestCase(IrIntrinsicOp.XmlAttributeValue, -1)]
  [TestCase(IrIntrinsicOp.XmlAttributeValue, 2)]
  public void AnIndexOutsideTheNode_Traps(IrIntrinsicOp op, int index) {
    var body = op == IrIntrinsicOp.XmlChild ? IrXml.Of(IrIntrinsicOp.XmlKind, IrXml.Of(op, Root(), I32(index))) : IrXml.Of(op, Root(), I32(index));
    var trap = Assert.Throws<IrTrapException>(() => Evaluated(body));
    Assert.That(trap!.Trap, Is.EqualTo(IrTrap.IndexOutOfRange));
  }

  [TestCase(IrIntrinsicOp.XmlChild, 1)]
  [TestCase(IrIntrinsicOp.XmlAttributeName, 1)]
  [TestCase(IrIntrinsicOp.XmlAttributeValue, 0)]
  public void TheLastAndFirstIndex_AreInside(IrIntrinsicOp op, int index)
    => Assert.That(() => Evaluated(op == IrIntrinsicOp.XmlChild ? IrXml.Of(IrIntrinsicOp.XmlName, IrXml.Of(op, Root(), I32(index))) : IrXml.Of(op, Root(), I32(index))), Throws.Nothing);

  /// <summary>A parse reads nothing but its text and allocates a document of its own: two parses of one text are two documents, so no rule may merge them, as none merges two ArrayOf.</summary>
  [Test]
  public void AParse_IsPureButAllocates() {
    var effects = IrEffectQuery.Of(Module(Document()), "F");
    Assert.That(effects.Allocates, Is.True);
    Assert.That(effects.WritesAnything || effects.ReadsAnything, Is.False);
    Assert.That(IrPurity.IsSideEffectFree(Document()), Is.False);
    Assert.That(IrPurity.IsSideEffectFreeNode(IrXml.Of(IrIntrinsicOp.XmlName, new IrNull(IrXml.NodeType))), Is.True);
    Assert.That(Evaluated(new IrReferenceEquals(IrXml.Of(IrIntrinsicOp.XmlRoot, Document()), IrXml.Of(IrIntrinsicOp.XmlRoot, Document()))), Is.EqualTo(false));
  }

  [Test]
  public void AModuleOfXml_SurvivesTheModuleFormat() {
    var module = Module(IrXml.Of(IrIntrinsicOp.XmlName, Root()));
    var read = IrModuleFormat.Read(IrModuleFormat.Write(module));
    Assert.That(IrInterpreter.Call(read, "F", []), Is.EqualTo("m"));
  }

}
