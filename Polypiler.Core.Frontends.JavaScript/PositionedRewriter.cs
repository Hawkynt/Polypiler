using System.Runtime.CompilerServices;
using Acornima;
using Acornima.Ast;

namespace Polypiler.Core.Frontends.JavaScript;

/// <summary>
/// A pass over the syntax whose rebuilt nodes stand where the nodes they replace stood. Acornima makes a node anew for each one above
/// a change and gives it no position, yet the import orders declarations, finds their comments and tells the file's own functions
/// from those of the files it requires by where they stand.
/// </summary>
internal abstract class PositionedRewriter : AstRewriter {

  /// <inheritdoc/>
  public override object? Visit(Node node) {
    var visited = base.Visit(node);
    // The positions can only be set where a node is made, which is inside the library: the references to them are its read-only view.
    if (visited is Node rebuilt && rebuilt != node && rebuilt.Location == default) {
      Unsafe.AsRef(in rebuilt.RangeRef) = node.Range;
      Unsafe.AsRef(in rebuilt.LocationRef) = node.Location;
    }

    return visited;
  }

}
