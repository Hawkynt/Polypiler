using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.Rust.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Rust;

public static partial class RustEmitter {

  private sealed partial class Writer {

    /// <summary>The collection types whose values are shared: an <c>Rc&lt;RefCell&lt;Vec&lt;…&gt;&gt;&gt;</c> every holder reads and changes.</summary>
    private HashSet<IrType> _sharedCollections = [];

    /// <summary>
    /// The shared collection types the module gives <c>null</c> or tests for it (#2448): their values are
    /// <c>Option&lt;Rc&lt;RefCell&lt;Vec&lt;…&gt;&gt;&gt;&gt;</c> everywhere, <c>None</c> the null of the source.
    /// </summary>
    private HashSet<IrType> _nullableCollections = [];

    /// <summary>
    /// Finds the collection types a module shares (#1422). A collection of .NET is an object: a field, a
    /// global, an element of another collection or an array, an optional value or a function value that
    /// holds one hands on the same collection to everyone who reads it, and a change through any of them
    /// is seen by all. Such a type - and every collection type named inside it - is shared: its values are
    /// <c>Rc&lt;RefCell&lt;Vec&lt;T&gt;&gt;&gt;</c>, cloned as the <c>Rc</c> where a place takes one. A
    /// collection only variables hold stays the vector one variable owns.
    /// </summary>
    private void SharedCollections(IrModule module) {
      var shared = new HashSet<IrType>();
      void Mark(IrType type) {
        if (type.IsCollection) {
          if (!shared.Add(type))
            return;

          Mark(type.Element!);
          if (type.Key is { } key)
            Mark(key);
        } else {
          Inside(type);
        }
      }

      // The collection types named inside a type: those of its elements, of an optional, of a function's signature.
      void Inside(IrType type) {
        if (type.IsCollection) {
          Mark(type.Element!);
          if (type.Key is { } key)
            Mark(key);
        } else if (type.IsArray && type.Element is { } element) {
          Mark(element);
        } else if (type.IsOptional && type.Underlying is { } underlying) {
          Mark(underlying);
        } else if (type.Signature is { } signature) {
          foreach (var parameter in signature.Parameters)
            Mark(parameter);
          Mark(signature.Result);
        }
      }

      foreach (var declaration in module.Types) {
        if (declaration is IrClassType classType)
          foreach (var field in classType.Fields)
            Mark(field.Type);
        else if (declaration is IrStructType structType)
          foreach (var field in structType.Fields)
            Mark(field.Type);
      }

      foreach (var global in module.Globals)
        Mark(global.Type);

      // A collection type that may be null is shared: null is a value of the reference, which a vector a variable owns has not.
      var nullable = new HashSet<IrType>();
      foreach (var node in module.Functions.SelectMany(function => IrTree.Nodes(function.Body))) {
        var type = node switch {
          IrNull { Type.IsCollection: true } empty => empty.Type,
          IrIsNull { Value.Type.IsCollection: true } test => test.Value.Type,
          _ => null
        };
        if (type is not null && nullable.Add(type))
          Mark(type);
      }

      this._nullableCollections = nullable;

      foreach (var function in module.Functions) {
        foreach (var local in function.Parameters.Concat(function.Locals))
          Inside(local.Type);
        Inside(function.ReturnType);
        foreach (var node in IrTree.Nodes(function.Body))
          Inside(node.Type);
      }

      this._sharedCollections = shared;
    }

    /// <summary>Whether values of a type are shared collections.</summary>
    private bool IsSharedCollection(IrType type) => type.IsCollection && this._sharedCollections.Contains(type);

    /// <summary>Whether values of a type are shared collections that may be null: <c>Option&lt;Rc&lt;RefCell&lt;Vec&lt;T&gt;&gt;&gt;&gt;</c>.</summary>
    private bool IsNullableCollection(IrType type) => this._nullableCollections.Contains(type);

    /// <summary>The Rust type of a shared collection: <c>Rc&lt;RefCell&lt;Vec&lt;T&gt;&gt;&gt;</c>, in an <c>Option</c> where it may be null.</summary>
    private string SharedCollectionType(IrType type) {
      this._uses.Add("std::rc::Rc");
      this._uses.Add("std::cell::RefCell");
      var shared = $"Rc<RefCell<{this.VectorType(type)}>>";
      return this.IsNullableCollection(type) ? $"Option<{shared}>" : shared;
    }

    /// <summary>A new shared collection around a vector: <c>Rc::new(RefCell::new(v))</c>, <c>Some</c> of it where the type may be null.</summary>
    private RsExpression SharedCollection(RsExpression vector, IrType type) {
      this.SharedCollectionType(type);
      RsExpression made = new RsCall(new RsPath("Rc::new"), [new RsCall(new RsPath("RefCell::new"), [vector])]) { Type = type };
      return this.IsNullableCollection(type) ? new RsCall(new RsPath("Some"), [made]) { Type = type } : made;
    }

    /// <summary>A test of a collection that may be null: <c>c.is_none()</c>, or <c>c.is_some()</c> negated.</summary>
    private RsExpression CollectionIsNull(IrExpr collection, bool negated)
      => new RsMethodCall(this.Operand(collection is IrLocalRef reference ? new RsPath(this._locals[reference.Local]) { Type = collection.Type } : this.Expression(collection), 15),
        negated ? "is_some" : "is_none", []) { Type = IrType.Bool };

    /// <summary>
    /// An element of a list made of its elements, <c>vec![a, b]</c>, whose type nothing around it says:
    /// an object of a trait converted to the trait object, <c>LinkItemObject::new(..) as Rc&lt;dyn LinkItem&gt;</c>.
    /// </summary>
    private RsExpression Listed(IrExpr element, IrType list) {
      var entry = this.Entry(element, list);
      if (!element.Type.IsObject || !this.IsPolymorphic(list.Element!) || entry is RsCast || element is IrNull)
        return entry;

      var optional = this._nullness.ElementsMayBeNull(list);
      if (optional && entry is RsCall { Callee: RsPath { Name: "Some" }, Arguments: [var some] })
        return new RsCall(new RsPath("Some"), [some is RsCast ? some : this.Converted(some, false, list.Element!)]) { Type = element.Type };

      return this.Converted(entry, optional, list.Element!);
    }

    /// <summary>
    /// The array a list holds at an index, in place (#1422): <c>list.borrow()[ply_list_index(i, len)]</c>,
    /// read where an element of it is, never copied. Written in place only in a list of the function's own:
    /// the index of a shared one would borrow it while the change holds it.
    /// </summary>
    private RsExpression ListElement(IrCollection element, bool mutable) {
      var collection = element.Arguments[0];
      if (mutable && this.IsSharedCollection(collection.Type))
        return this.Refuse("an array a shared list holds written in place");

      return this.ElementArray(collection.Type, this.ListSlot(element, mutable), mutable);
    }

    /// <summary>
    /// The element of a list at an index as it is held, <c>list[ply_list_index(i, len)]</c>; of a shared list a call or an
    /// operation gives, <c>*ply_list_row(&amp;d.r().borrow(), i)</c>, which evaluates the list once and keeps its temporaries for
    /// the statement, so the row may still be lent (#4120).
    /// </summary>
    private RsExpression ListSlot(IrCollection element, bool mutable) {
      var collection = element.Arguments[0];
      // Only read: a row of a shared list is never written in place (ListElement refuses it).
      if (this.IsSharedCollection(collection.Type) && !IsFieldPath(collection) && !this.IsSharedRowPath(collection))
        return new RsUnary("*", this.HelperCall("ply_list_row", element.Type, [new RsReference(false, this.CollectionPlace(collection)), this.Expression(element.Arguments[1])])) { Type = element.Type };
      var at = this.Helper("ply_list_index", IrType.U64, this.Expression(element.Arguments[1]), new RsMethodCall(this.CollectionPlace(collection), "len", []));
      return new RsIndex(this.CollectionPlace(collection, mutable), at) { Type = element.Type };
    }

    /// <summary>A slot as a method's receiver: the row <c>ply_list_row</c> lends, without the deref the call makes itself (#4120).</summary>
    private static RsExpression SlotReceiver(RsExpression slot) => slot is RsUnary { Operator: "*", Operand: RsCall row } ? row : slot;

    /// <summary>The array of an element of a list: the element itself, or of a list that may hold null the array in its <c>Option</c>, which traps with <c>NullReference</c> on <c>None</c>.</summary>
    private RsExpression ElementArray(IrType list, RsExpression element, bool mutable)
      => !this._arrayNulls.ElementsMayBeNull(list) ? element : mutable ? this.NonNullMut(element) : this.NonNull(element);

    /// <summary>
    /// Whether a list is a shared list a list holds at a position a variable or a constant gives,
    /// <c>ek[EK_FK]</c>: read twice it is the same Rc, each read borrowing the outer list only while it reads (#2551).
    /// </summary>
    private bool IsSharedRowPath(IrExpr collection)
      => collection is IrCollection { Op: IrCollectionOp.ListGet, Arguments: [var outer, IrConst or IrLocalRef or IrConstRef] }
        && IsFieldPath(outer) && this.IsSharedCollection(collection.Type);

    /// <summary>Whether a value is a variable or a field reached from one through fields, <c>this.perm.S</c>: read twice, it is the same.</summary>
    private static bool IsFieldPath(IrExpr value) => value is IrLocalRef or IrGlobalRef || value is IrFieldLoad { Target: var target } && IsFieldPath(target);

    /// <summary>
    /// The array a list holds at an index, as the place an element of it is written to:
    /// <c>let at = ply_list_index(i, list.borrow().len());</c> bound first, then <c>list.borrow_mut()[at]</c>,
    /// so that no borrow of the list is held while the change holds it - of a list of the function's own, which
    /// it changes in place, no borrow Rust takes for the index while the place holds the list. <see langword="null"/>
    /// for any other array, and for a list that is no variable, field or global, which would be evaluated twice.
    /// </summary>
    private RsExpression? SharedListTarget(IrExpr array, List<RsStatement> into) {
      if (array is not IrCollection { Op: IrCollectionOp.ListGet, Arguments: [var collection, var position] } || !IsFieldPath(collection) && !this.IsSharedRowPath(collection))
        return null;

      // Each other place that holds a row holds a copy of it, which the write would miss.
      if (!IsFieldPath(collection) && !this.RowsHeldOnce(collection.Type))
        return this.Refuse("a row of a list in a list, written while another place may hold it");

      var name = this.Temporary("at");
      into.Add(new RsLet(name, false, null, this.Helper("ply_list_index", IrType.U64, this.Expression(position), new RsMethodCall(this.CollectionPlace(collection), "len", []))));
      return this.ElementArray(collection.Type, new RsIndex(this.CollectionPlace(collection, true), new RsPath(name)) { Type = array.Type }, true);
    }

    /// <summary>
    /// Whether a global array is a table the module never writes - no element stored, filled or copied
    /// into, no array of its type written anywhere it might be shared to - so that a copy of it cannot be
    /// told apart from the array itself (#1422).
    /// </summary>
    private bool IsUnwrittenTable(IrGlobal global) {
      if (!IsLocked(global) || !global.Type.IsArray)
        return false;

      bool Itself(IrExpr target) => target is IrGlobalRef { Global: var other } && other == global;
      // A global that only ever is read - never given a variable, a field or a function that keeps or writes it -
      // is written where it is named or nowhere; any other may be written through any array of its type that is
      // not made where it is written: a variable, a field, a row of a list, an element of an array of arrays (#2609).
      // The module's start may fill the table it makes, KD = [E[64], E[65]] of block/darkcrypt-dfc.js (#2668), where it names the
      // table only to store into it, to fill it (PAD.fill(0) of block/darkcrypt-ideanxt.js) or to give it its array: nothing can hold
      // the table before its start has run.
      var start = this._module.Functions.FirstOrDefault(function => function.Name == this._module.Initializer);
      // A part of another table copied into it, LOW = STREAM.slice(0, 3) of block/darkcrypt-cobra128576.js, fills it too (#2713).
      bool Fills(IrStmt statement) => statement is IrStore store && Itself(store.Array) || statement is IrGlobalAssign assign && assign.Global == global
        || statement is IrExprStmt { Expression: IrIntrinsic { Op: IrIntrinsicOp.ViewFill, Arguments: [IrIntrinsic { Op: IrIntrinsicOp.ViewOf, Arguments: [var whole] }, var value] } } && Itself(whole) && !IrTree.Nodes(value).Any(Itself)
        || statement is IrExprStmt { Expression: IrIntrinsic { Op: IrIntrinsicOp.ArrayCopy, Arguments: [var from, var at, var into, var to, var count] } }
          && Itself(into) && !new[] { from, at, to, count }.SelectMany(IrTree.Nodes).Any(Itself);
      // No call that may reach the table runs before the last of the fills, which could keep the table half made: a call of a
      // function that names it, itself or through the functions it calls, or of a function value. The functions a fill calls
      // to make its values, OpCodes.RotL32 of hash/echo.js, reach no table (#2668).
      var statements = start is null ? [] : IrClosures.Within(start.Body).ToList();
      var last = statements.FindLastIndex(Fills);
      var reaching = start is null ? [] : this.Reaching(global);
      // The length it is asked for elsewhere, the guard of an index the frontend puts round a store, is the length it is made with.
      bool Measures(IrStmt statement) {
        var nodes = IrTree.Expressions(statement).SelectMany(IrTree.Nodes).ToList();
        return nodes.Count(Itself) == nodes.Count(node => node is IrArrayLength { Array: var measured } && Itself(measured));
      }

      var filled = start is not null && statements.All(statement => Fills(statement) || Measures(statement))
        && !statements.Take(last + 1).SelectMany(IrTree.Expressions).SelectMany(IrTree.Nodes).Any(node => node is IrMethodCall or IrInvoke || node is IrCall call && reaching.Contains(call.Function));
      IReadOnlyList<IrFunction> functions = filled ? [.. this._module.Functions.Where(function => !ReferenceEquals(function, start))] : this._module.Functions;
      var read = this.OnlyRead(Itself, functions, []);
      bool Shares(IrExpr target) => Itself(target) || !read && target.Type == global.Type && target is not (IrNewArray or IrIntrinsic { Op: IrIntrinsicOp.ArrayOf });
      // A writable view only copied into a new array, the slice of the table a function takes, writes nothing.
      var copied = this._module.Functions.SelectMany(function => IrTree.Nodes(function.Body)).OfType<IrIntrinsic>().Where(node => node.Op == IrIntrinsicOp.ViewToArray)
        .Select(node => node.Arguments[0]).ToHashSet(ReferenceEqualityComparer.Instance);
      return !functions.SelectMany(function => IrClosures.Within(function.Body)).Any(statement => statement is IrStore store && Shares(store.Array))
        && !functions.SelectMany(function => IrTree.Nodes(function.Body)).Any(node => node switch {
          IrStep { Target: IrArrayLoad load } => Shares(load.Array),
          IrIntrinsic { Op: IrIntrinsicOp.ArrayCopy } copy => Shares(copy.Arguments[2]),
          IrIntrinsic { Op: IrIntrinsicOp.ArrayFill or IrIntrinsicOp.ArrayClear or IrIntrinsicOp.StoreLittle or IrIntrinsicOp.StoreBig } fill => Shares(fill.Arguments[0]),
          // A writable view of it, which a fill, a copy or a store may write through.
          IrIntrinsic { Op: IrIntrinsicOp.ViewOf, Type.IsWritableSequence: true } view => !copied.Contains(view) && Shares(view.Arguments[0]),
          _ => false
        });
    }

    /// <summary>The functions of the module that name a global, themselves or through a function they call; a call of a function value reaches any.</summary>
    private HashSet<string> Reaching(IrGlobal global) {
      var calls = this._module.Functions.ToDictionary(function => function.Name, function => IrTree.Nodes(function.Body).ToList(), StringComparer.Ordinal);
      var reaching = calls.Where(pair => pair.Value.Any(node => node is IrGlobalRef { Global: var other } && other == global)).Select(pair => pair.Key).ToHashSet(StringComparer.Ordinal);
      for (var changed = true; changed;) {
        changed = false;
        foreach (var (name, nodes) in calls)
          if (!reaching.Contains(name) && nodes.Any(node => node is IrInvoke || node is IrCall call && reaching.Contains(call.Function)))
            changed |= reaching.Add(name);
      }

      return reaching;
    }

    /// <summary>
    /// Whether every use of an array the functions name is a read: an element, its length, a test for null, the source of a copy, a view that cannot write,
    /// the argument of a function of the module that neither writes the parameter nor gives it back and reads it
    /// the same way, the value of a field or of a variable only ever read so - a parameter or a field already being asked about
    /// counts as read.
    /// </summary>
    private bool OnlyRead(Func<IrExpr, bool> names, IEnumerable<IrFunction> functions, HashSet<(string Function, int Index)> asked, HashSet<IrField>? fields = null) {
      fields ??= new HashSet<IrField>(ReferenceEqualityComparer.Instance);
      var copied = functions.SelectMany(function => IrTree.Nodes(function.Body)).OfType<IrIntrinsic>().Where(node => node.Op == IrIntrinsicOp.ViewToArray)
        .Select(node => node.Arguments[0]).ToHashSet(ReferenceEqualityComparer.Instance);
      bool Reads(IrExpr parent, IrExpr operand) => parent switch {
        IrArrayLoad load => ReferenceEquals(load.Array, operand),
        IrArrayLength or IrIsNull => true,
        IrIntrinsic { Op: IrIntrinsicOp.ArrayCopy } copy => ReferenceEquals(copy.Arguments[0], operand),
        // A view that cannot write, or one only copied into a new array, the slice of a table a module's start copies,
        // STREAM.slice(0, 36) of block/darkcrypt-cobra128576.js (#2668).
        IrIntrinsic { Op: IrIntrinsicOp.ViewOf } view => ReferenceEquals(view.Arguments[0], operand) && (!view.Type.IsWritableSequence || copied.Contains(view)),
        IrCall call when this._arrays.TryGetValue(call.Function, out var facts) && this._module.Functions.FirstOrDefault(function => function.Name == call.Function) is { } callee
          => call.Arguments.ToList().FindIndex(argument => ReferenceEquals(argument, operand)) is var index && index >= 0 && index < callee.Parameters.Count
            && !facts.MutableParameters.Contains(index) && !facts.ResultParameters.Contains(index)
            && (!asked.Add((call.Function, index)) || this.OnlyRead(value => value is IrLocalRef reference && reference.Local == callee.Parameters[index], [callee], asked, fields)),
        _ => false
      };

      // The array itself, or a choice between it and a value that does not name it.
      bool Gives(IrExpr value) => names(value) || value is IrConditional choice && !names(choice.Condition) && Expression(choice.Condition)
        && (Gives(choice.WhenTrue) || Gives(choice.WhenFalse)) && new[] { choice.WhenTrue, choice.WhenFalse }.All(branch => Gives(branch) || !IrTree.Nodes(branch).Any(names));
      bool Kept(IrStmt statement) => statement switch {
        IrFieldStore { Target.Type.IsObject: true } store => Gives(store.Value) && !IrTree.Nodes(store.Target).Any(names)
          && (!fields.Add(store.Field) || this.OnlyRead(value => value is IrFieldLoad load && load.Field == store.Field, this._module.Functions, asked, fields)),
        // A list of arrays listed with it, whose rows are only read wherever the variable goes.
        IrDeclare { Initializer: IrCollection { Op: IrCollectionOp.ListOf, Arguments: var rows } } declare
          when rows.Any(names) => rows.All(row => names(row) || !IrTree.Nodes(row).Any(names))
          && this.RowsOnlyRead(declare.Local, functions, asked, fields),
        IrDeclare { Initializer: { } value } declare => Gives(value) && this.OnlyRead(other => other is IrLocalRef reference && reference.Local == declare.Local, functions, asked, fields),
        // A variable given it on one path, iv = IV224 of hash/fugue.js (#2668), every value of which is only read.
        IrAssign { Value: var value } assign => Gives(value) && this.OnlyRead(other => other is IrLocalRef reference && reference.Local == assign.Local, functions, asked, fields),
        _ => false
      };
      // An element stepped is written, though it is the element of an array load (#2609).
      bool Expression(IrExpr expression) => IrTree.Nodes(expression).All(node => node is not IrStep { Target: IrArrayLoad stepped } || !names(stepped.Array))
        && IrTree.Nodes(expression).All(node => IrTree.Operands(node).All(operand => !names(operand) || Reads(node, operand)));
      return functions.SelectMany(function => IrClosures.Within(function.Body))
        .All(statement => Kept(statement) || IrTree.Expressions(statement).All(expression => !names(expression) && Expression(expression)));
    }

    /// <summary>
    /// Whether the rows of a list of arrays a variable holds are only read: the variable is only indexed,
    /// asked for its length or handed to a function of the module whose parameter is the same, and every row
    /// it gives is only read (<see cref="OnlyRead"/>).
    /// </summary>
    private bool RowsOnlyRead(IrLocal holder, IEnumerable<IrFunction> functions, HashSet<(string Function, int Index)> asked, HashSet<IrField> fields) {
      bool Holder(IrExpr value) => value is IrLocalRef reference && reference.Local == holder;
      bool Row(IrExpr value) => value is IrCollection { Op: IrCollectionOp.ListGet, Arguments: [var list, _] } && Holder(list);
      bool Used(IrExpr parent, IrExpr operand) => parent switch {
        IrCollection { Op: IrCollectionOp.ListGet or IrCollectionOp.ListCount } list => ReferenceEquals(list.Arguments[0], operand),
        IrCall call when this._module.Functions.FirstOrDefault(function => function.Name == call.Function) is { } callee
          => call.Arguments.ToList().FindIndex(argument => ReferenceEquals(argument, operand)) is var index
            && (!asked.Add((call.Function, index)) || this.RowsOnlyRead(callee.Parameters[index], [callee], asked, fields)),
        _ => false
      };
      var statements = functions.SelectMany(function => IrClosures.Within(function.Body)).ToList();
      return statements.All(statement => statement is not IrAssign assign || assign.Local != holder)
        && statements.SelectMany(IrTree.Expressions).All(expression => !Holder(expression)
          && IrTree.Nodes(expression).All(node => IrTree.Operands(node).All(operand => !Holder(operand) || Used(node, operand))))
        && this.OnlyRead(Row, functions, asked, fields);
    }

    /// <summary>A copy of a global table that nothing writes: <c>ply_with(&amp;TABLE, |table| table.to_vec())</c>.</summary>
    private RsExpression LockedCopy(IrGlobal global) => this.WithLocked(global, table => new RsMethodCall(table, "to_vec", []) { Type = global.Type });

    /// <summary>The <c>Rc</c> of a shared collection where an operation borrows it: a variable as it is, any other value as it is made.</summary>
    private RsExpression SharedHolder(IrExpr collection) {
      RsExpression holder = collection switch {
        IrLocalRef reference => new RsPath(this._locals[reference.Local]) { Type = collection.Type },
        _ => this.Operand(this.Expression(collection), 15)
      };
      // A collection that may be null is used as one, which traps with NullReference on null.
      return this.IsNullableCollection(collection.Type) ? this.Operand(this.NonNull(holder), 15) : holder;
    }

    /// <summary>The vector of a shared collection for one operation: <c>c.borrow()</c>, or <c>c.borrow_mut()</c> where it changes it.</summary>
    private RsExpression SharedVector(IrExpr collection, bool mutable)
      => new RsMethodCall(this.SharedHolder(collection), mutable ? "borrow_mut" : "borrow", []) { Type = collection.Type };

    /// <summary>A shared collection where a place takes it: a variable's <c>Rc</c> cloned, any other value as it is.</summary>
    private RsExpression SharedCollectionValue(IrExpr value) => value switch {
      IrNull => new RsPath("None") { Type = value.Type },
      IrLocalRef reference when this.IsNullableCollection(value.Type) => new RsMethodCall(new RsPath(this._locals[reference.Local]) { Type = value.Type }, "clone", []) { Type = value.Type },
      IrLocalRef reference => this.Cloned(new RsReference(false, new RsPath(this._locals[reference.Local]) { Type = value.Type })),
      IrConditional choice => this.Choice(choice, this.SharedCollectionValue),
      _ => this.Expression(value)
    };

    /// <summary>
    /// The arguments of a change of a shared collection bound before it borrows the collection: any value
    /// that may read a collection - through a call, a field, another collection - would otherwise meet
    /// the exclusive borrow of the change.
    /// </summary>
    private RsExpression SharedSettled(IrCollection operation, System.Func<IrCollection, RsExpression> write) {
      var statements = new List<RsStatement>();
      var collection = operation.Arguments[0].Type;
      var arguments = new List<IrExpr> { operation.Arguments[0] };
      foreach (var (argument, position) in operation.Arguments.Select((argument, position) => (argument, position)).Skip(1)) {
        if (argument is IrConst or IrStrConst or IrLocalRef or IrNull) {
          arguments.Add(argument);
          continue;
        }

        // The index of a list is a number; every other argument is an element, a key or a value, bound in the form the collection holds it.
        var index = position == 1 && operation.Op is IrCollectionOp.ListInsert or IrCollectionOp.ListSet or IrCollectionOp.ListRemoveAt;
        var bound = new IrLocal("$" + this._labels++ + ":value", argument.Type);
        this._locals[bound] = this.Temporary(index ? "index" : "value");
        statements.Add(new RsLet(this._locals[bound], false, null, index ? this.Expression(argument) : this.Entry(argument, collection)));
        if (!index)
          this._settledEntries.Add(bound);
        arguments.Add(new IrLocalRef(bound));
      }

      var written = write(operation with { Arguments = arguments });
      if (statements.Count == 0)
        return written;

      // A change that binds its own operands first joins them into one block, which a statement writes out flat.
      return written is RsBlockExpression { Block: var own }
        ? new RsBlockExpression(new RsBlock([.. statements, .. own.Statements], own.Tail)) { Type = operation.Type }
        : new RsBlockExpression(new RsBlock(statements, written)) { Type = operation.Type };
    }

  }

}
