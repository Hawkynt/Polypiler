using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.PowerBasic.Parsing;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.PowerBasic.Lowering;

/// <summary>
/// <c>FIELD</c> and the bare <c>GET</c> and <c>PUT</c> that move a record through its windows. Every window
/// of the program has a number; <c>FIELD</c> registers it for the file at run time, and a bare <c>GET</c> or
/// <c>PUT</c> passes the record through every window whose variable it can reach, those its file has no
/// registration for being left as they are.
/// </summary>
internal sealed partial class PbLowerer {

  /// <summary>The windows of the program's <c>FIELD</c> statements: the procedure they are in (empty for the main program) and their numbers.</summary>
  private readonly List<(string Owner, PbFieldItem Item, int Id)> _fieldItems = [];

  private readonly Dictionary<PbFieldItem, int> _fieldIds = new(ReferenceEqualityComparer.Instance);

  private void CollectFields(IReadOnlyList<PbStatement> statements) {
    void Add(string owner, IReadOnlyList<PbStatement> body) {
      // a variable a procedure links with SHARED is the main program's, wherever its FIELD is
      var shared = body.OfType<PbDim>().Where(dim => dim.Kind == PbDeclareKind.Shared).SelectMany(dim => dim.Variables).Select(variable => variable.Name).ToHashSet(System.StringComparer.OrdinalIgnoreCase);
      foreach (var item in body.OfType<PbField>().SelectMany(field => field.Items)) {
        var id = this._fieldItems.Count + 1;
        this._fieldItems.Add((item.Target is PbName name && shared.Contains(name.Name) ? "" : owner, item, id));
        this._fieldIds[item] = id;
      }
    }

    Add("", [.. Walk([.. statements.Where(statement => statement is not PbProcedure)])]);
    foreach (var procedure in statements.OfType<PbProcedure>())
      Add(procedure.Name, [.. Walk(procedure.Body)]);
  }

  /// <summary><c>FIELD #n, width AS name$, ...</c>: each variable a blank string of its width, its window registered.</summary>
  private void Field(PbField field, List<IrStmt> into) {
    var file = this.Kept(this.FileNumber(field.File), into);
    var first = true;
    foreach (var item in field.Items) {
      var place = this.FieldPlace(item);
      var blank = this.CallHelper("PlyFieldAdd", file, new(this.Index(item.Width), PbType.Long), new(Int32(this._fieldIds[item]), PbType.Long), new(Int32(first ? 1 : 0), PbType.Long));
      this.Store(place, blank, field.At, into);
      first = false;
    }
  }

  /// <summary>A bare <c>GET</c>: one record read and scattered into the windows; a bare <c>PUT</c>: gathered out of them, blank-padded, and written.</summary>
  private void FieldIo(PbRecordIo io, PbValue file, PbValue record, List<IrStmt> into) {
    file = this.Kept(file, into);
    var buffer = this._scope.Temporary(IrType.String);
    var start = io.Put ? this.CallHelper("PlyFieldBlank", file) : this.CallHelper("PlyFieldRead", file, record);
    into.AddRange(this.TakePending());
    into.Add(new IrAssign(buffer, start.Expr));
    var text = new PbValue(new IrLocalRef(buffer), PbType.String);
    foreach (var (item, id) in this.ReachableFields()) {
      var place = this.FieldPlace(item);
      var number = new PbValue(Int32(id), PbType.Long);
      if (io.Put) {
        var gathered = this.CallHelper("PlyFieldPut", file, number, text, new(place.Load(), PbType.String));
        into.AddRange(this.TakePending());
        into.Add(new IrAssign(buffer, gathered.Expr));
      } else {
        this.Store(place, this.CallHelper("PlyFieldGet", file, number, text, new(place.Load(), PbType.String)), io.At, into);
      }
    }

    if (io.Put)
      this.Helper(into, "PlyPut", file, record, text);
  }

  /// <summary>The windows a bare <c>GET</c> or <c>PUT</c> of this scope reaches: those of the scope, and those of a variable the main program shares.</summary>
  private IEnumerable<(PbFieldItem Item, int Id)> ReachableFields() {
    var owner = this._scope.IsMain ? "" : this._scope.Signature!.Name;
    foreach (var (where, item, id) in this._fieldItems) {
      if (where == owner)
        yield return (item, id);
      else if (item.Target is PbName name && this.SharedWithMain(name))
        yield return (item, id);
    }
  }

  /// <summary>Whether a name is the main program's variable both here and where its <c>FIELD</c> is: one it shares, or one this procedure links with <c>SHARED</c>.</summary>
  private bool SharedWithMain(PbName name) {
    var mainKey = this.KeyOf(this._main, name.Name, name.Suffix);
    if (this._main.Shared.Contains(mainKey))
      return true;
    return !this._scope.IsMain && this._main.Variables.TryGetValue(mainKey, out var main)
      && this._scope.Variables.TryGetValue(this.KeyOf(this._scope, name.Name, name.Suffix), out var here) && ReferenceEquals(main, here);
  }

  /// <summary>The variable of a window, which is a dynamic string.</summary>
  private PbPlace FieldPlace(PbFieldItem item) {
    var place = this.Target(item.Target);
    return place.Type.Kind == PbKind.String ? place : throw this.Unresolved(item.Target.At, $"FIELD takes a dynamic string, not a {place.Type}");
  }

  /// <summary>A value worked out once, into a temporary, for a statement that reads it again.</summary>
  private PbValue Kept(PbValue value, List<IrStmt> into) {
    if (value.Expr is IrConst)
      return value;
    var temporary = this._scope.Temporary(value.Expr.Type);
    into.AddRange(this.TakePending());
    into.Add(new IrAssign(temporary, value.Expr));
    return new(new IrLocalRef(temporary), value.Type);
  }
}
