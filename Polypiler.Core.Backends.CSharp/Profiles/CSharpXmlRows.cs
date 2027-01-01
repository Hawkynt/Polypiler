using System.Collections.Generic;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.CSharp;

/// <summary>
/// The rows of the capability table for the XML of the IR (#2746): the nested class
/// <see cref="CSharpXml.Tree"/>, whose name a template's <c>{t}</c> stands for, over <c>System.Xml</c>.
/// <c>XmlTextReader.DtdProcessing</c>, which the parse sets, came with .NET Framework 4.0, so the first profile that has it is 4.6; an older profile
/// refuses the operations.
/// </summary>
internal static class CSharpXmlRows {

  private static readonly IrTypeKind[] _any = [];

  /// <summary>Every row of the XML.</summary>
  public static IEnumerable<CSharpCapability> All => [
    Row("XmlTree.Parse(String, Int32) over XmlDocument", IrIntrinsicOp.XmlParse, "{t}.Parse({0}, {1})"),
    Row("XmlTree.ParseEncoded(String, Int32, Int32) over Encoding", IrIntrinsicOp.XmlParseEncoded, "{t}.ParseEncoded({0}, {1}, {2})"),
    Row("XmlTree.Refused", IrIntrinsicOp.XmlRefusedEncoding, "{0}.Refused"),
    Row("XmlTree.Failed", IrIntrinsicOp.XmlFailed, "{0}.Failed"),
    Row("XmlTree.Root", IrIntrinsicOp.XmlRoot, "{0}.Root"),
    Row("XmlTree.Node.Kind", IrIntrinsicOp.XmlKind, "{0}.Kind"),
    Row("XmlTree.Node.Name", IrIntrinsicOp.XmlName, "{0}.Name"),
    Row("XmlTree.Node.Value", IrIntrinsicOp.XmlValue, "{0}.Value"),
    Row("XmlTree.Node.Parent", IrIntrinsicOp.XmlParent, "{0}.Parent"),
    Row("XmlTree.Node.Children.Count", IrIntrinsicOp.XmlChildCount, "{0}.Children.Count"),
    Row("XmlTree.Node.Child(Int32)", IrIntrinsicOp.XmlChild, "{0}.Child({1})"),
    Row("XmlTree.Node.Attributes", IrIntrinsicOp.XmlAttributeCount, "{0}.AttributeCount"),
    Row("XmlTree.Node.AttributeName(Int32)", IrIntrinsicOp.XmlAttributeName, "{0}.AttributeName({1})"),
    Row("XmlTree.Node.AttributeValue(Int32)", IrIntrinsicOp.XmlAttributeValue, "{0}.AttributeValue({1})")
  ];

  private static CSharpCapability Row(string name, IrIntrinsicOp op, string template)
    => CSharpCapability.OfOperation(name, CSharpProfile.Net46, op, _any, new CSharpForm(null, Template: template));

}
