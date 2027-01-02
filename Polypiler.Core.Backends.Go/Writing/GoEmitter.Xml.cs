using Polypiler.Core.Backends.Go.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go;

public static partial class GoEmitter {

  // The XML of the IR (#4861, docs/reference/xml.md): a document and its nodes are structs of the package, a parse is
  // a helper, and every read of the tree is a field or an element, which no program can change.
  private sealed partial class Writer {

    /// <summary>Whether a type is the one of a document or of a node.</summary>
    private static bool IsXml(IrType type) => type == IrXml.DocumentType || type == IrXml.NodeType;

    /// <summary>The pointer to a document or a node, <c>*plyXmlDocument</c> or <c>*plyXmlNode</c>.</summary>
    private GoStar XmlType(IrType type) => new(this.XmlHelper(type == IrXml.DocumentType ? GoHelpers.XmlDocument : GoHelpers.XmlNode));

    /// <summary>A helper of XML and those it needs.</summary>
    private GoIdent XmlHelper(string name) {
      foreach (var part in GoHelpers.PartsOfXml(name))
        this.Helper(part);

      return this.Helper(name);
    }

    /// <summary>An operation on XML, or <see langword="null"/> for any other.</summary>
    private GoExpr? XmlOperation(IrIntrinsic operation) {
      if (!IrXml.IsXml(operation.Op))
        return null;

      var operands = this.Operands(operation.Arguments);
      GoSelector Of(string field) => new(operands[0], field) { Type = operation.Type };
      GoCall Count(string field) => Call(Name("int32"), Call(Name("len"), new GoSelector(operands[0], field))) with { Type = operation.Type };
      GoIndex At(string field) => new(new GoSelector(operands[0], field), operands[1]) { Type = operation.Type };
      return operation.Op switch {
        IrIntrinsicOp.XmlParse => new GoCall(this.XmlHelper(GoHelpers.ParseXml), operands) { Type = operation.Type },
        IrIntrinsicOp.XmlParseEncoded => new GoCall(this.XmlHelper(GoHelpers.ParseXmlBytes), operands) { Type = operation.Type },
        IrIntrinsicOp.XmlFailed => Of("failed"),
        IrIntrinsicOp.XmlRefusedEncoding => Of("refused"),
        IrIntrinsicOp.XmlRoot => Of("root"),
        IrIntrinsicOp.XmlKind => Of("kind"),
        IrIntrinsicOp.XmlName => Of("name"),
        IrIntrinsicOp.XmlValue => Of("value"),
        IrIntrinsicOp.XmlParent => Of("parent"),
        IrIntrinsicOp.XmlChildCount => Count("children"),
        IrIntrinsicOp.XmlAttributeCount => Count("attributes"),
        IrIntrinsicOp.XmlChild => At("children"),
        IrIntrinsicOp.XmlAttributeName => new GoSelector(At("attributes") with { Type = null }, "name") { Type = operation.Type },
        _ => new GoSelector(At("attributes") with { Type = null }, "value") { Type = operation.Type }
      };
    }

  }

}
