using System.Collections.Generic;
using Polypiler.Core.Frontends.Perl.Ast;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Perl.Lowering;

/// <summary>
/// <c>sort keys %h</c> and <c>sort values %h</c> without a comparator (#1950, perlfunc <c>sort</c>,
/// <c>keys</c>): the keys, or the values, gathered into a new list and sorted stably in perl's default
/// order, their text compared by code point. The values keep their type; a value that is not a string is
/// compared by its text, as perl's <c>cmp</c> compares it. Without <c>sort</c> the order is perl's hash
/// order, which no target shares, so <c>keys</c> alone stays refused.
/// </summary>
internal sealed partial class PerlLowerer {

  /// <summary>The sorted keys or values of a hash, as a list.</summary>
  private IrExpr LowerSortedHash(PerlCall inspection) {
    var hash = this.LiftExpr(inspection.Arguments![0], PerlWant.Scalar);
    if (hash.Type.Kind != IrTypeKind.Map)
      throw this.Fail(PerlFrontend.ArrayUnsupported, $"sort {inspection.Name} of {hash.Type}");
    var values = inspection.Name == "values";
    var element = values ? hash.Type.Element! : hash.Type.Key!;
    var listType = IrType.List(element);
    var outerLocals = this._locals.Count;
    try {
      var gathered = this.TempLocal(listType, "_gathered");
      var key = this.TempLocal(hash.Type.Key!, "_key");
      var value = this.TempLocal(hash.Type.Element!, "_value");
      var item = this.TempLocal(element, "_item");
      // The parameter of the key function belongs to it, not to the function that gathers.
      this._locals.Remove(item);
      this._innerNames.Add(item.Name);
      var text = IrLambda.Of([item], IrType.String, [], new IrBlock([new IrReturn(this.ToStringExpr(new IrLocalRef(item)))]));
      var sorted = IrSequenceOps.Of(IrSequenceOp.OrderBy, IrSequenceOps.Of(IrSequenceOp.FromList, new IrLocalRef(gathered)), text);
      var body = new List<IrStmt> {
        new IrDeclare(gathered, new IrCollection(IrCollectionOp.ListNew, listType, [])),
        new IrForEachCollection(hash, EnumerationMode.Live, key, value,
          new([new IrExprStmt(new IrCollection(IrCollectionOp.ListAdd, IrType.Void, [new IrLocalRef(gathered), new IrLocalRef(values ? value : key)]))])),
        new IrReturn(IrSequenceOps.Of(IrSequenceOp.ToList, sorted))
      };
      var inner = this._locals.GetRange(outerLocals, this._locals.Count - outerLocals);
      foreach (var local in inner)
        this._innerNames.Add(local.Name);
      return new IrInvoke(listType, IrLambda.Of([], listType, inner, new IrBlock(body)), []);
    } finally {
      this._locals.RemoveRange(outerLocals, this._locals.Count - outerLocals);
    }
  }

}
