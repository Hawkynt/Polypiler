using Polypiler.Core.Backends.Rust.Emit;
using Polypiler.Core.Backends.Rust.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Rust;

public static partial class RustEmitter {

  private sealed partial class Writer {

    /// <summary>Which arrays of the module may be null.</summary>
    private ArrayNullness _arrayNulls = ArrayNullness.Of(new IrModule("module", []));

    /// <summary>Whether an array variable of the function being written may hold null: an <c>Option</c>.</summary>
    private bool IsNullableArray(IrLocal local) => local.Type.IsArray && this._arrayNulls.MayBeNull(this._function.Name, local);

    /// <summary>Whether an array value of the function being written may be null.</summary>
    private bool IsNullableArray(IrExpr value) => value.Type.IsArray && this._arrayNulls.MayBeNull(this._function.Name, value);

    /// <summary><c>Option&lt;&amp;[T]&gt;</c> of a borrowed array that may be null, <c>Option&lt;Vec&lt;T&gt;&gt;</c> of an owned one.</summary>
    private string NullableArrayType(IrType array, bool borrowed)
      => borrowed ? $"Option<&[{this.ElementType(array)}]>" : $"Option<Vec<{this.ElementType(array)}>>";

    /// <summary>
    /// An array value where a place that may hold null takes it: <c>None</c> of null, <c>Some(..)</c> of
    /// an array that is one, a variable that may be null as it is - borrowed (<c>as_deref()</c> of a
    /// vector) or owned (<c>map(&lt;[T]&gt;::to_vec)</c> of a borrow, <c>clone()</c> of a vector).
    /// </summary>
    private RsExpression NullableArray(IrExpr value, bool borrowed) {
      switch (value) {
        case IrNull:
          return new RsPath("None") { Type = value.Type };
        case IrThrowExpression thrown:
          return this.Throw(thrown.Exception);
        case IrConditional { WhenTrue: IrFieldLoad first, WhenFalse: IrFieldLoad second } choice when borrowed && this.IsNullableCell(first) && this.IsNullableCell(second):
          // Rust 2024 drops the temporaries of a branch at its end: the branches choose the cell, its guard outlives the choice.
          return this.Method(this.Method(this.Choice(choice, branch => new RsReference(false, this.FieldCell(((IrFieldLoad)branch).Target, ((IrFieldLoad)branch).Field))), "borrow", value.Type), "as_deref", value.Type);
        case IrConditional choice when borrowed && !BorrowsNoTemporary(choice):
          // A branch that borrows a temporary would lose it at its end: the choice is owned, and borrowed where it stands.
          return this.Method(this.Choice(choice, branch => this.NullableArray(branch, false)), "as_deref", value.Type);
        case IrConditional choice:
          return this.Choice(choice, branch => this.NullableArray(branch, borrowed));
        case IrBind bind:
          return this.Bound(bind, _ => this.NullableArray(new IrLocalRef(bind.Local), borrowed));
        case var _ when !this.IsNullableArray(value):
          // An owned variable moves into the Option where nothing reads it again, and is copied where something does.
          return new RsCall(new RsPath("Some"), [borrowed ? this.Borrow(value, false) : this.Vector(value, value is not IrLocalRef reference || this.IsLastUse(reference))]) { Type = value.Type };
        case IrLocalRef { Local: var guard } taken when this.IsOptionGuard(guard) && this._takenAliases.Contains(guard) && !borrowed:
          // The Option taken out of its field is the variable's own (#2549).
          return this.IsLastUse(taken) ? new RsPath(this._locals[guard]) { Type = value.Type } : new RsMethodCall(new RsPath(this._locals[guard]) { Type = value.Type }, "clone", []) { Type = value.Type };
        case IrLocalRef { Local: var guard } when this.IsOptionGuard(guard):
          // The guard of a field's Option lends the Option it derefs to; a copy would part the variable from the field, which .NET shares.
          return borrowed ? new RsMethodCall(new RsPath(this._locals[guard]) { Type = value.Type }, "as_deref", []) { Type = value.Type }
            : this.Refuse("a variable that names a field's array given away as a whole");
        case IrLocalRef { Local: var local }: {
          var path = new RsPath(this._locals[local]) { Type = value.Type };
          var held = this.IsReference(local);
          return (borrowed, held) switch {
            // A parameter the function writes is an exclusive borrow: lent shared, it stays the function's (#2510).
            (true, true) when this.IsExclusiveNullableParameter(local) => new RsMethodCall(path, "as_deref", []) { Type = value.Type },
            (true, true) => path,
            (true, false) => new RsMethodCall(path, "as_deref", []) { Type = value.Type },
            (false, true) => new RsMethodCall(path, "map", [new RsPath($"<[{this.ElementType(value.Type)}]>::to_vec")]) { Type = value.Type },
            _ => new RsMethodCall(path, "clone", []) { Type = value.Type }
          };
        }
        case IrCall call when this.LendsNullableArray(call):
          // The Option of a borrow a function hands back: lent as it is, copied where the place owns its array (#2551).
          return borrowed ? this.Expression(call) : new RsMethodCall(this.Expression(call), "map", [new RsPath($"<[{this.ElementType(value.Type)}]>::to_vec")]) { Type = value.Type };
        case IrCall or IrMethodCall when !borrowed:
          return this.Expression(value);
        case IrFieldLoad { Target.Type.IsObject: true } load:
          return new RsMethodCall(new RsMethodCall(this.FieldCell(load.Target, load.Field), "borrow", []), borrowed ? "as_deref" : "clone", []) { Type = value.Type };
        case IrCollection { Op: IrCollectionOp.ListGet } when !borrowed:
          return this.Expression(value);
        case IrCollection { Op: IrCollectionOp.ListGet } element:
          // The slot of a list whose arrays may be null, borrowed where it stands: rows[i].as_deref().
          return new RsMethodCall(this.Receiver(SlotReceiver(this.ListSlot(element, false))), "as_deref", []) { Type = value.Type };
        default:
          return this.Refuse("a borrow of an array that may be null and is made in place");
      }
    }

    /// <summary>Whether a variable is a parameter that may be null and that its function writes, <c>Option&lt;&amp;mut [T]&gt;</c>.</summary>
    private bool IsExclusiveNullableParameter(IrLocal local)
      => this._arrayParameters.TryGetValue(local, out var position) && this._arrayFacts.MutableParameters.Contains(position);

    /// <summary>Whether a field of an object, held in a cell, may hold null.</summary>
    private bool IsNullableCell(IrFieldLoad load) => load.Target.Type.IsObject && !this.IsPlain(load.Target.Type) && this._arrayNulls.MayBeNull(load.Field);

    /// <summary>
    /// An array that may be null lent to a parameter the result does not borrow from: the Option a call
    /// makes lives to the end of the statement, so <c>as_deref()</c> borrows it where it stands (#2551).
    /// </summary>
    private RsExpression LentNullableArray(IrExpr argument)
      => argument is IrCall or IrMethodCall && this.IsNullableArray(argument) && !(argument is IrCall call && this.LendsNullableArray(call))
        ? new RsMethodCall(this.Expression(argument), "as_deref", []) { Type = argument.Type }
        : this.NullableArray(argument, true);

    /// <summary>Whether a call hands back the Option of a borrow: a function whose array result is a parameter's that may be null.</summary>
    private bool LendsNullableArray(IrCall call)
      => this._arrays.TryGetValue(call.Function, out var callee) && callee.Result == ArrayHolder.Borrowed && this._arrayNulls.ReturnsNull(call.Function);

    /// <summary>Whether a choice of arrays borrows nothing that ends with its branch: each branch null or a variable.</summary>
    private static bool BorrowsNoTemporary(IrExpr value) => value is IrNull or IrLocalRef || value is IrConditional choice && BorrowsNoTemporary(choice.WhenTrue) && BorrowsNoTemporary(choice.WhenFalse);

    /// <summary>
    /// An array that may be null used as one, which traps with <c>NullReference</c> on null: the slice
    /// itself, <c>*ply_non_null(&amp;a)</c> of a borrow, <c>ply_non_null(&amp;a).as_slice()</c> of a
    /// vector; or, as the target of an index or of <c>len()</c>, <c>ply_non_null(&amp;a)</c>.
    /// </summary>
    private RsExpression NonNullArray(IrExpr value, bool slice) {
      switch (value) {
        case IrBind bind:
          return this.Bound(bind, _ => this.NonNullArray(new IrLocalRef(bind.Local), slice));
        case IrLocalRef { Local: var local }: {
          var nonNull = this.NonNull(new RsPath(this._locals[local]) { Type = value.Type });
          if (!slice)
            return nonNull;

          // The guard of a field's Option derefs to the Option itself, an owned vector.
          return this.IsReference(local) && !this.IsOptionGuard(local) ? new RsUnary("*", nonNull) { Type = value.Type } : new RsMethodCall(nonNull, "as_slice", []) { Type = value.Type };
        }
        case IrCall or IrMethodCall: {
          var made = this.Checked(this.Expression(value), IrTrap.NullReference);
          return slice ? new RsReference(false, made) { Type = value.Type } : made;
        }
        case IrFieldLoad { Target.Type.IsObject: true } load:
          return this.FieldArray(load, false);
        case IrCollection { Op: IrCollectionOp.ListGet } element:
          return this.ListElement(element, false);
        default:
          return this.Refuse("an array that may be null of the form " + value.GetType().Name[2..]);
      }
    }

    /// <summary>
    /// An array that may be null written through, which traps with <c>NullReference</c> on null:
    /// <c>ply_non_null_mut(&amp;mut a)</c> of a variable, the <c>Option&lt;&amp;mut [T]&gt;</c> of a
    /// parameter as much as the <c>Option&lt;Vec&lt;T&gt;&gt;</c> of a local.
    /// </summary>
    private RsExpression WrittenNullableArray(IrExpr value) => value switch {
      IrBind bind => this.Bound(bind, _ => this.WrittenNullableArray(new IrLocalRef(bind.Local))),
      IrLocalRef { Local: var local } => this.NonNullMut(new RsPath(this._locals[local]) { Type = value.Type }),
      _ => this.Refuse("an array that may be null and is written")
    };


    /// <summary>
    /// An array that may be null where a parameter the callee writes through takes it, <c>Option&lt;&amp;mut [T]&gt;</c>:
    /// <c>None</c>, <c>Some</c> of an exclusive borrow, the <c>as_deref_mut()</c> of a variable or a field that may be null.
    /// </summary>
    private RsExpression WrittenNullableArgument(IrExpr value) => value switch {
      IrNull => new RsPath("None") { Type = value.Type },
      _ when !this.IsNullableArray(value) => new RsCall(new RsPath("Some"), [this.Borrow(value, true)]) { Type = value.Type },
      IrLocalRef { Local: var local } => new RsMethodCall(new RsPath(this._locals[local]) { Type = value.Type }, "as_deref_mut", []) { Type = value.Type },
      IrFieldLoad { Target.Type.IsObject: true } load => new RsMethodCall(new RsMethodCall(this.FieldCell(load.Target, load.Field), "borrow_mut", []), "as_deref_mut", []) { Type = value.Type },
      IrCollection { Op: IrCollectionOp.ListGet, Arguments: [IrLocalRef { Local: var list }, _] } element when !this.IsSharedCollection(list.Type) => this.WrittenNullableRow(element),
      _ => this.Refuse("an array that may be null and is written")
    };

    /// <summary>
    /// The row of a list whose arrays may be null, lent to a parameter the callee writes through:
    /// <c>{ let at = ply_list_index(i, rows.len()); rows[at].as_deref_mut() }</c>, the position bound
    /// before the list is borrowed for the row (#2551).
    /// </summary>
    private RsExpression WrittenNullableRow(IrCollection element) {
      var at = this.Temporary("at");
      var bound = new RsLet(at, false, null, this.Helper("ply_list_index", IrType.U64, this.Expression(element.Arguments[1]), new RsMethodCall(this.CollectionPlace(element.Arguments[0]), "len", [])));
      var row = new RsIndex(this.CollectionPlace(element.Arguments[0], true), new RsPath(at) { Type = IrType.U64 }) { Type = element.Type };
      return new RsBlockExpression(new RsBlock([bound], new RsMethodCall(row, "as_deref_mut", []) { Type = element.Type })) { Type = element.Type };
    }

    /// <summary>A test of an array for null: <c>a.is_none()</c>, or <c>a.is_some()</c> negated; <c>false</c> of one that never is.</summary>
    private RsExpression ArrayIsNull(IrExpr value, bool negated) {
      if (value is IrNull)
        return new RsLiteral(negated ? "false" : "true") { Type = IrType.Bool };
      if (!this.IsNullableArray(value))
        return value is IrLocalRef ? new RsLiteral(negated ? "true" : "false") { Type = IrType.Bool } : this.Refuse("a test for null of an array that is made");
      if (value is IrFieldLoad { Target.Type.IsObject: true } load)
        return new RsMethodCall(new RsMethodCall(this.FieldCell(load.Target, load.Field), "borrow", []), negated ? "is_some" : "is_none", []) { Type = IrType.Bool };
      if (value is IrCollection { Op: IrCollectionOp.ListGet } element)
        return new RsMethodCall(this.Receiver(SlotReceiver(this.ListSlot(element, false))), negated ? "is_some" : "is_none", []) { Type = IrType.Bool };

      return this.Bound(value, place => new RsMethodCall(this.Receiver(place), negated ? "is_some" : "is_none", []) { Type = IrType.Bool });
    }

  }

}
