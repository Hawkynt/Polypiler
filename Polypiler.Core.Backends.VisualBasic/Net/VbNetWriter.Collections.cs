using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.VisualBasic.Net;

internal sealed partial class VbNetWriter {

  /// <summary>
  /// An operation on a list as the members of <c>List(Of T)</c> (#3220), which every framework has. The
  /// last element is taken by a helper; so is what the list's own search does not find as the IR does:
  /// a floating-point number by <c>===</c>, and a structure or a record by its fields, which
  /// <c>ValueType.Equals</c> would compare by reflection. A map and a set are <see cref="Keyed"/>.
  /// </summary>
  private VnExpression Collection(IrCollection operation) {
    var op = operation.Op;
    if (IrCollections.Kind(op) != IrTypeKind.List)
      return this.Keyed(operation);

    var arguments = operation.Arguments.Select(this.Stored).ToList();
    switch (op) {
      case IrCollectionOp.ListNew or IrCollectionOp.ListFromArray:
        return new VnNew(this.TypeName(operation.Type), arguments);
      case IrCollectionOp.ListOf:
        return new VnNew(this.TypeName(operation.Type), [new VnNewArray(this.TypeName(operation.Type.Element!), null, arguments)]);
      case IrCollectionOp.ListCount:
        return new VnMember(arguments[0], "Count");
      case IrCollectionOp.ListGet:
        return new VnInvoke(arguments[0], [arguments[1]]);
      case IrCollectionOp.ListRemoveLast:
        return new VnInvoke(this.Helper(operation.Type.IsOptional ? VbNetHelpers.PopValue : VbNetHelpers.Pop), arguments);
      case IrCollectionOp.ListContains or IrCollectionOp.ListIncludesSameValueZero or IrCollectionOp.ListIndexOfEquals or IrCollectionOp.ListIndexOfStrict:
        return this.Search(op, operation.Arguments[0].Type.Element!, arguments);
      default:
        return Method(arguments[0], op switch {
          IrCollectionOp.ListAdd => "Add",
          IrCollectionOp.ListInsert => "Insert",
          IrCollectionOp.ListRemoveAt => "RemoveAt",
          IrCollectionOp.ListClear => "Clear",
          _ => "ToArray"
        }, [.. arguments.Skip(1)]);
    }
  }

  /// <summary>A search of a list, for whether it holds a value or for its first index.</summary>
  private VnExpression Search(IrCollectionOp op, IrType element, List<VnExpression> arguments) {
    var isTest = op is IrCollectionOp.ListContains or IrCollectionOp.ListIncludesSameValueZero;
    // A record is searched by its fields in C# and by identity in JavaScript, a structure always by its fields.
    if (element.IsStruct || (op is IrCollectionOp.ListContains or IrCollectionOp.ListIndexOfEquals) && ComparesByValue(element)) {
      var index = new VnInvoke(this.Helper(VbNetHelpers.IndexOfEqual(this.TypeName(element))), arguments);
      return isTest ? new VnBinary(index, ">=", new VnLiteral("0")) : index;
    }

    if (op == IrCollectionOp.ListIndexOfStrict && element is { IsOptional: true, Underlying.IsFloat: true })
      return this.Inexpressible($"{op} of {element}");
    if (op == IrCollectionOp.ListIndexOfStrict && element.IsFloat)
      return new VnInvoke(this.Helper(VbNetHelpers.IndexOfStrict(this.TypeName(element))), arguments);
    return Method(arguments[0], isTest ? "Contains" : "IndexOf", arguments[1]);
  }

  /// <summary>An operation as a statement: a write of an element as an assignment, a call as itself, any other value evaluated and dropped.</summary>
  private void CollectionStatement(IrCollection operation, List<VnStatement> statements) {
    var arguments = operation.Arguments;
    if (operation.Op is IrCollectionOp.ListSet or IrCollectionOp.MapPut) {
      var collection = this.Place(this.Expression(arguments[0]), arguments[0].Type, statements);
      statements.Add(new VnAssign(new VnInvoke(collection, [this.Expression(arguments[1])]), "=", this.Stored(arguments[2])));
      return;
    }

    var value = this.Collection(operation);
    var isCall = value is VnInvoke && operation.Op is not (IrCollectionOp.ListGet or IrCollectionOp.MapGet);
    statements.Add(new VnCallStatement(isCall ? value : new VnInvoke(this.Helper(VbNetHelpers.Discard), [value])));
  }

  /// <summary>
  /// A loop over a list. A checked one is <c>For Each</c>, whose enumerator throws after a change of
  /// the list as the IR traps. A live one is the same where its body cannot change a list, and
  /// otherwise an index that reads the count before every pass, stepped before the body so that a
  /// <c>continue</c> needs no label.
  /// </summary>
  private void ForEachList(IrForEachCollection loop, List<VnStatement> statements) {
    var list = this.Expression(loop.Collection);
    var element = loop.Element!;
    if (loop.Mode == EnumerationMode.Checked || LeavesLists(loop.Body)) {
      statements.Add(this.ForEach(element, list, loop.Body));
      return;
    }

    // The list is evaluated once: a variable stands for itself only while neither the body nor a closure assigns it.
    if (loop.Collection is not IrLocalRef { Local: var local } || this._captured.Contains(local) || IrBodies.Writes(loop.Body).ContainsKey(local)) {
      var held = this.Fresh("list");
      statements.Add(new VnDim(held, this.TypeName(loop.Collection.Type), list));
      list = new VnName(held);
    }

    var index = new VnName(this.Fresh("index"));
    statements.Add(new VnDim(index.Name, "Integer", new VnLiteral("0")));
    statements.Add(new VnDo(new VnBinary(index, "<", new VnMember(list, "Count")), false, this.Block(inside => {
      inside.Add(new VnDim(this.Declare(element), this.TypeName(element.Type), new VnInvoke(list, [index])));
      inside.Add(new VnAssign(index, "+=", new VnLiteral("1")));
      this.Framed(new Frame("Do", false), loop.Body, inside);
    })));
  }

  /// <summary><c>For Each element As T In source</c>; a closure that captures the element captures a copy where the language has one variable for all passes.</summary>
  private VnForEach ForEach(IrLocal element, VnExpression source, IrBlock loop) {
    var name = "";
    var body = this.Block(inside => {
      name = this.Declare(element);
      if (this._captured.Contains(element) && !this.Has(VbNetCapabilities.ForEachVariable)) {
        var item = this.Fresh("item");
        inside.Add(new VnDim(name, this.TypeName(element.Type), new VnName(item)));
        name = item;
      }

      this.Framed(new Frame("For", false), loop, inside);
    });
    return new VnForEach(name, this.TypeName(element.Type), source, body);
  }

  /// <summary>
  /// Whether a body certainly changes no list: it holds only operations that read or compute. Whatever
  /// runs other code - a call, a constructor, a function value - may change one.
  /// </summary>
  private static bool LeavesLists(IrBlock body) => body.Statements.SelectMany(IrTree.Nodes).All(node => node switch {
    IrCollection operation => !IrCollections.Mutates(operation.Op),
    IrConst or IrStrConst or IrLocalRef or IrGlobalRef or IrConstRef or IrUnary or IrBinary or IrConvert or IrConditional or IrStep or IrBind => true,
    IrArrayLoad or IrArrayLength or IrNewArray or IrFieldLoad or IrStructNew or IrStructDefault or IrStructEquals or IrIntrinsic => true,
    IrNull or IrIsNull or IrReferenceEquals or IrNone or IrSome or IrIsNone or IrUnwrap or IrCoalesce or IrTypeTest or IrCast or IrAsCast => true,
    _ => false
  });

}
