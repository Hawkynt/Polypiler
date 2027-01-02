using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Polypiler.Core.Backends.Rust.Emit;
using Polypiler.Core.Backends.Rust.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Rust;

public static partial class RustEmitter {

  /// <summary>
  /// What a lazy sequence is refused as: an iterator function suspends at each <c>yield</c> and goes on
  /// when the next element is asked for, which needs a generator or a state machine - Rust has no stable
  /// generators, and the backend writes no state machine of an iterator function yet. A sequence made
  /// all at once would change what the source does: its effects, the order of a trace, an infinite one.
  /// </summary>

  private sealed partial class Writer {

    /// <summary>The functions of the module, by name, whose collection parameters they change (a fixed point over the calls).</summary>
    private Dictionary<string, HashSet<int>> _changedCollections = new(StringComparer.Ordinal);

    /// <summary>The functions of the module, by name, whose collection parameters they take as their own vector and give back (#2536).</summary>
    private Dictionary<string, HashSet<int>> _movedCollections = new(StringComparer.Ordinal);

    /// <summary>Whether a variable of the function being written is a parameter that borrows its collection or array, not one it was given to keep.</summary>
    private bool IsBorrowedParameter(IrLocal local)
      => this._function.Parameters.Contains(local) && this._movedCollections.GetValueOrDefault(this._function.Name)?.Contains(this._function.Parameters.ToList().IndexOf(local)) != true;

    /// <summary>
    /// Finds the collection parameters a function gives back, <c>function eta(s) { s[0] ^= 1; return s; }</c>:
    /// a return gives the parameter, which nothing assigns, every other return gives a value that does not
    /// name it, <c>if (data.length === 0) return data; ... return result;</c>, and the function is no function
    /// value and no method but one only ever called directly. The function takes the vector and gives it back,
    /// or another, as JavaScript hands one list in and out; a caller moves one it holds for the last time, or
    /// makes, into the call.
    /// </summary>
    private void MovedCollections(IrModule module) {
      var classes = module.Types.OfType<IrClassType>().ToList();
      // A method of a slot or of an interface takes what every other method of the slot takes; a constructor or an accessor is no plain call.
      var direct = classes.SelectMany(type => type.Methods).Where(method => !method.IsVirtual && method.Implements.Count == 0 && method.Kind == IrMethodKind.Method)
        .Select(method => method.Function).ToHashSet(StringComparer.Ordinal);
      var members = classes.SelectMany(type => type.Functions).Where(function => !direct.Contains(function)).ToHashSet(StringComparer.Ordinal);
      var values = module.Functions.SelectMany(function => IrTree.Nodes(function.Body)).OfType<IrFunctionRef>().Select(reference => reference.Function).ToHashSet(StringComparer.Ordinal);
      this._movedCollections = module.Functions.ToDictionary(function => function.Name, function => {
        var moved = new HashSet<int>();
        if (members.Contains(function.Name) || values.Contains(function.Name))
          return moved;

        var returns = ArrayOwnership.Statements(function.Body).OfType<IrReturn>().ToList();
        for (var index = 0; index < function.Parameters.Count; ++index) {
          var parameter = function.Parameters[index];
          bool Gives(IrReturn returned) => returned.Value is IrLocalRef { Local: var given } && given == parameter;
          if (parameter.Type.IsCollection && !this.IsSharedCollection(parameter.Type) && returns.Any(Gives)
            && returns.All(returned => Gives(returned) || returned.Value is { } other && !IrTree.Nodes(other).Any(node => node is IrLocalRef { Local: var named } && named == parameter))
            && !ArrayOwnership.Statements(function.Body).Any(statement => statement is IrAssign { Local: var assigned } && assigned == parameter))
            moved.Add(index);
        }

        return moved;
      }, StringComparer.Ordinal);
    }

    /// <summary>
    /// Finds the collection parameters every function changes: by an operation that writes it, or by
    /// passing it on to a function that changes its parameter.
    /// </summary>
    private void CollectionParameters(IrModule module) {
      this.MovedCollections(module);
      this._changedCollections = module.Functions.ToDictionary(function => function.Name, _ => new HashSet<int>(), StringComparer.Ordinal);
      for (var changed = true; changed;) {
        changed = false;
        foreach (var function in module.Functions)
          for (var index = 0; index < function.Parameters.Count; ++index)
            if (function.Parameters[index].Type.IsCollection && !this._changedCollections[function.Name].Contains(index) && this.ChangesCollection(function.Body, function.Parameters[index]))
              changed |= this._changedCollections[function.Name].Add(index);
      }
    }

    /// <summary>Whether statements change a collection variable: an operation that writes it, a call that changes the parameter it is passed as, or one that writes an array it holds.</summary>
    private bool ChangesCollection(IrBlock body, IrLocal local) {
      bool Names(IrExpr expression) => expression is IrLocalRef reference && reference.Local == local;
      // An array the list holds, written in place: an element stored or stepped.
      bool Holds(IrExpr array) => array is IrCollection { Op: IrCollectionOp.ListGet, Arguments: [var list, _] } && Names(list);
      return ArrayOwnership.Statements(body).Any(statement => statement is IrStore store && Holds(store.Array))
        || IrTree.Nodes(body).Any(node => node is IrStep { Target: IrArrayLoad stepped } && Holds(stepped.Array)
        || node is IrCollection operation && !IrCollections.Constructs(operation.Op) && IrCollections.Mutates(operation.Op) && Names(operation.Arguments[0])
        || node is IrCall call && this._changedCollections.TryGetValue(call.Function, out var changed) && changed.Any(position => position < call.Arguments.Count && Names(call.Arguments[position])
          && this._movedCollections.GetValueOrDefault(call.Function)?.Contains(position) != true)
        // An array the list holds, given to a function that writes it (#2785).
        || node is IrCall writer && this._arrays.TryGetValue(writer.Function, out var arrays) && arrays.MutableParameters.Any(position => position < writer.Arguments.Count && Holds(writer.Arguments[position])));
    }

    /// <summary>Whether the function being written changes a collection variable of its own, itself or through a variable that borrows it.</summary>
    private bool IsChangedCollection(IrLocal local) => local.Type.IsCollection && !this.IsSharedCollection(local.Type) && this.ChangedThrough(local);

    /// <summary>Whether a collection variable is changed, by an operation or a call on it or on a variable that borrows it.</summary>
    private bool ChangedThrough(IrLocal local) => this.ChangesCollection(this._function.Body, local)
      || ArrayOwnership.Statements(this._function.Body).Any(statement => statement is IrDeclare { Initializer: IrLocalRef { Local: var owner } } declare
        && owner == local && declare.Local != local && this.IsBorrowedCollection(declare.Local) && this.ChangedThrough(declare.Local));

    /// <summary>
    /// Whether a collection variable borrows the collection of the variable it is declared with, <c>let r = &amp;mut v;</c>
    /// (#1393): the other variable is read again only after the borrow's last use, or is itself such a borrow, handed on.
    /// </summary>
    private bool IsBorrowedCollection(IrLocal local)
      => local.Type.IsCollection && !this.IsSharedCollection(local.Type) && !this.IsBorrowedParameter(local)
        && (ArrayOwnership.BorrowsLocal(this._function, local) || this.BorrowedOwner(local) is { } owner && this.IsBorrowedCollection(owner));

    /// <summary>The variable a local is declared with, <c>let r = v;</c>, where it is no parameter; <see langword="null"/> for any other declaration.</summary>
    private IrLocal? BorrowedOwner(IrLocal local)
      => ArrayOwnership.Statements(this._function.Body).OfType<IrDeclare>().FirstOrDefault(declare => declare.Local == local)?.Initializer is IrLocalRef { Local: var owner }
        && owner != local && !this.IsBorrowedParameter(owner) ? owner : null;

    /// <summary>The Rust type of a collection variable that borrows another's: <c>&amp;mut Vec&lt;T&gt;</c> where it is changed through, else <c>&amp;Vec&lt;T&gt;</c>.</summary>
    private string BorrowedCollectionType(IrLocal local)
      => (this.ChangedThrough(local) ? "&mut " : "&") + this.CollectionType(local.Type);

    /// <summary>The value of a collection variable that borrows another's: <c>&amp;mut v</c> or <c>&amp;v</c>, or the borrow another variable hands on.</summary>
    private RsExpression BorrowedCollection(IrLocal local, IrExpr owner)
      => owner is IrLocalRef { Local: var held } && this.IsBorrowedCollection(held) ? this.CollectionPlace(owner)
        : new RsReference(this.ChangedThrough(local), this.CollectionPlace(owner)) { Type = owner.Type };


    /// <summary>
    /// The Rust type of a collection: a list a <c>Vec&lt;T&gt;</c>; a map or a set in .NET's order of
    /// slots a vector of slots, <c>Vec&lt;Result&lt;(K, V), u32&gt;&gt;</c>, an entry <c>Ok</c> and a slot a
    /// removal freed <c>Err(n)</c>, the n-th freed, which the next new key takes - so that enumeration
    /// meets the keys in the order .NET's <c>Dictionary</c> and <c>HashSet</c> do. A key is compared by
    /// <c>==</c>: an integer, a truth value, an enum or a string; any other key is refused.
    /// </summary>
    private string CollectionType(IrType type) => this.IsSharedCollection(type) ? this.SharedCollectionType(type) : this.VectorType(type);

    /// <summary>
    /// The Rust type of an element of a collection: a value, an optional value (its <c>Option</c>), a string or a <c>bigint</c> as itself, an object as its
    /// <c>Rc</c> (in an <c>Option</c> where the module puts null into such a collection), an array of
    /// values or strings as a vector, a shared collection as its <c>Rc</c>; any other refused.
    /// </summary>
    private string ElementTypeOf(IrType element, IrType collection) {
      if (IsValue(element) || IsOptionalValue(element) || element.IsString || element.IsBigInt)
        return this.Type(element);
      if (element.IsObject && !this.IsPlain(element))
        return this.ObjectType(element, this._nullness.ElementsMayBeNull(collection));
      if (element.IsArray && element.Element is { } item && (IsValue(item) || item.IsBigInt || item.IsString))
        return this._arrayNulls.ElementsMayBeNull(collection) ? $"Option<Vec<{this.Type(item)}>>" : $"Vec<{this.Type(item)}>";
      if (this.IsSharedCollection(element))
        return this.SharedCollectionType(element);

      return ((RsPath)this.Refuse($"a {(collection.IsList ? "list" : "collection")} of {element}")).Name;
    }

    /// <summary>The vector a collection is: <c>Vec&lt;T&gt;</c> of a list, the vector of slots of a map or a set.</summary>
    private string VectorType(IrType type) {
      var element = type.Element!;
      if (type.IsList)
        return $"Vec<{this.ElementTypeOf(element, type)}>";

      var key = type.Key ?? element;
      // A map's value may also be an object of the module's classes, its Rc (asymmetric/rabin.js's key cache, #3188).
      var objects = type.Kind == IrTypeKind.Map && element.IsObject && !this.IsPlain(element);
      if (!(key.IsInteger || key == IrType.Bool || key.IsEnum || key.IsString) || !(IsValue(element) || element.IsString || objects))
        return ((RsPath)this.Refuse($"the collection {type}")).Name;

      var value = objects ? this.ElementTypeOf(element, type) : this.Type(element);
      return type.Kind == IrTypeKind.Map ? $"Vec<Result<({this.Type(key)}, {value}), u32>>" : $"Vec<Result<{this.Type(element)}, u32>>";
    }

    /// <summary>The type of a collection parameter: a slice it only reads, <c>&amp;[T]</c>, or the vector it changes, <c>&amp;mut Vec&lt;T&gt;</c>.</summary>
    private string CollectionParameterType(IrFunction function, int index) {
      if (this.IsSharedCollection(function.Parameters[index].Type))
        return this.SharedCollectionType(function.Parameters[index].Type);

      var vector = this.VectorType(function.Parameters[index].Type);
      if (this._movedCollections.GetValueOrDefault(function.Name)?.Contains(index) == true)
        return vector;

      return this._changedCollections.GetValueOrDefault(function.Name)?.Contains(index) == true ? "&mut " + vector : $"&[{vector[4..^1]}]";
    }

    /// <summary>A collection as the receiver of an operation: the variable or the value.</summary>
    private RsExpression CollectionPlace(IrExpr collection, bool mutable = false) => collection switch {
      _ when this.IsSharedCollection(collection.Type) => this.SharedVector(collection, mutable),
      IrLocalRef reference => new RsPath(this._locals[reference.Local]) { Type = collection.Type },
      _ => this.Operand(this.Expression(collection), 15)
    };

    /// <summary>A collection where a helper takes it: a slice of it or the vector, borrowed as such unless the variable is the borrow itself.</summary>
    private RsExpression CollectionArgument(IrExpr collection, bool mutable) {
      var place = this.CollectionPlace(collection, mutable);
      if (this.IsSharedCollection(collection.Type))
        return new RsReference(mutable, place) { Type = collection.Type };

      return collection is IrLocalRef { Local: var local } && (this.IsBorrowedParameter(local) || this.IsBorrowedCollection(local)) ? place : new RsReference(mutable, place);
    }

    /// <summary>A collection where a function takes it: the borrow its parameter is, of a variable or of the temporary a call or an operation makes.</summary>
    private RsExpression CollectionPassed(IrExpr collection, bool mutable) {
      if (this.IsSharedCollection(collection.Type))
        return this.SharedCollectionValue(collection);
      // A collection the call makes or a call gives is a temporary the callee borrows for the statement.
      if (collection is IrCollection or IrCall or IrMethodCall) {
        var made = this.CollectionValue(collection);
        // A list of its elements only read is borrowed as an array, not as a vector (clippy's useless_vec).
        return new RsReference(mutable, !mutable && made is RsMacro { Bracketed: true } vector ? vector.Arguments[0] : this.Operand(made, 15)) { Type = collection.Type };
      }
      if (collection is not IrLocalRef)
        return this.Refuse("a collection passed on that no variable holds");

      return this.CollectionArgument(collection, mutable);
    }

    /// <summary>A collection as the argument of a call: the vector itself where the callee takes it to give it back, else a borrow of it.</summary>
    private RsExpression CollectionGiven(string function, int index, IrExpr argument)
      => this._movedCollections.GetValueOrDefault(function)?.Contains(index) == true ? this.CollectionValue(argument)
        : this.CollectionPassed(argument, this._changedCollections.GetValueOrDefault(function)?.Contains(index) == true);

    /// <summary>A collection where a variable or a result takes it: a new one, the result of a call of a function or a method, a choice of two new ones, or a variable moved for good.</summary>
    private RsExpression CollectionValue(IrExpr value, IrLocal? into = null) => value switch {
      _ when this.IsSharedCollection(value.Type) => this.SharedCollectionValue(value),
      IrCollection or IrCall or IrMethodCall => this.Expression(value),
      IrConditional conditional when IsNewCollection(conditional) => this.Expression(value),
      IrLocalRef { Local: var local } reference when !this.IsBorrowedParameter(local) && this.IsLastUse(reference) => new RsPath(this._locals[local]) { Type = value.Type },
      IrLocalRef { Local: var local } when into is not null && this.IsReadOnlyCopy(local, into) => new RsMethodCall(this.CollectionPlace(value), "clone", []) { Type = value.Type },
      IrConditional { WhenTrue: IrLocalRef { Local: var first }, WhenFalse: IrLocalRef { Local: var second } } choice when into is not null && this.IsReadOnlyCopy(first, into) && this.IsReadOnlyCopy(second, into)
        => new RsIf(this.Expression(choice.Condition), new RsBlock([], this.CollectionValue(choice.WhenTrue, into)), new RsBlockExpression(new RsBlock([], this.CollectionValue(choice.WhenFalse, into)))) { Type = value.Type },
      _ => this.Refuse("a collection held by two variables")
    };

    /// <summary>
    /// Whether a variable may take a copy of a collection another one holds (<c>let kmaterial = k;</c>, block/kalyna.js, or one of
    /// two, <c>const source = inverse ? a : b;</c>, modes/ffx.js): the function
    /// changes neither of the two, itself or through what it calls, and the elements are values, so the copy and the original stay
    /// alike, as the one list .NET has would (#2669). Where the copy is taken once, at the top of the function's body, only what
    /// follows it counts (#3166, compression/zstd.js filling its list first); and rows of values copy as well where no row of
    /// either list is written, kept elsewhere or handed to anything that might (<see cref="ArrayReads"/>).
    /// </summary>
    private bool IsReadOnlyCopy(IrLocal held, IrLocal into) {
      if (held.Type.Kind != IrTypeKind.List || held.Type != into.Type || held.Type.Element is not { } element)
        return false;
      if (!(IsValue(element) || element.IsBigInt || element.IsString) && !(element.IsArray && element.Element is { } cell && IsValue(cell) && ArrayReads.OnlyRows(this._function, [held, into], this.FunctionsByName())))
        return false;

      var scope = this.Following() ?? this._function.Body;
      return !this.ChangesCollection(scope, held) && !this.ChangesCollection(scope, into) && !this.GivesAway(held) && !this.GivesAway(into);
    }

    /// <summary>The statements after the one being written, where it stands at the top of the function's body and so runs once; otherwise <see langword="null"/>.</summary>
    private IrBlock? Following() {
      var statements = this._function.Body.Statements;
      for (var index = 0; index < statements.Count; ++index)
        if (ReferenceEquals(statements[index], this._statement))
          return new IrBlock([.. statements.Skip(index + 1)]);

      return null;
    }

    /// <summary>Whether the function hands a collection variable to a callee that takes it, which may change it before it gives it back, or captures it in a closure.</summary>
    private bool GivesAway(IrLocal local)
      => IrTree.Nodes(this._function.Body).Any(node => node is IrLambda lambda && lambda.Captures.Contains(local)
        || node is IrCall call && this._movedCollections.TryGetValue(call.Function, out var moved) && moved.Any(position => position < call.Arguments.Count && call.Arguments[position] is IrLocalRef reference && reference.Local == local));

    /// <summary>Whether a collection is one no variable holds yet: made, returned by a call, or chosen among such.</summary>
    private static bool IsNewCollection(IrExpr value)
      => value is IrCollection or IrCall or IrMethodCall || value is IrConditional conditional && IsNewCollection(conditional.WhenTrue) && IsNewCollection(conditional.WhenFalse);

    /// <summary>
    /// Whether a variable is read for the last time here, so that the collection it holds can be moved:
    /// it is what a function returns outside every <c>try</c>, or no reference to it follows and no loop
    /// around the reference that the variable outlives reads it again on its next round.
    /// </summary>
    private bool IsLastUse(IrLocalRef reference) {
      var local = reference.Local;
      bool Refers(IrExpr node) => node is IrLocalRef other && other.Local == local;
      // A frontend may hand one reference node to several reads; where the statement is known, its path decides.
      // There the paths decide alone: a read the variable is given a new value after, before any other read, is its last
      // one, as the rotation swap = src; src = dst; dst = swap has it in a loop (#2625).
      if (this._statement is { } statement && Moves.Holds(this._function.Body, statement))
        return this.IsLastRead(local);

      var statements = ArrayOwnership.Statements(this._function.Body).ToList();
      if (!statements.Any(statement => statement is IrTry) && statements.Any(statement => statement is IrReturn { Value: var returned } && ReferenceEquals(returned, reference)))
        return true;

      if (!ReferenceEquals(IrTree.Nodes(this._function.Body).LastOrDefault(Refers), reference))
        return false;

      return !statements
        .Where(statement => statement is IrWhile or IrDoWhile or IrFor or IrForEachCollection or IrForEachSequence)
        .Where(loop => !ArrayOwnership.Statements(new IrBlock([loop])).Any(statement => statement is IrDeclare declaration && declaration.Local == local))
        .Select(loop => IrTree.Nodes(loop).Where(Refers).ToList())
        .Any(inside => inside.Any(node => ReferenceEquals(node, reference)) && inside.Count > 1);
    }

    /// <summary>The variables an element was bound to before a change of a shared collection, which hold it in the form the collection takes.</summary>
    private readonly HashSet<IrLocal> _settledEntries = [];

    /// <summary>
    /// An element, key or value where a collection takes it: a string as a vector of its own, an object
    /// as an <c>Rc</c> of its own, an array as a vector (<see cref="ListedArray"/>), a shared collection as its
    /// <c>Rc</c>, any other value as it is.
    /// </summary>
    private RsExpression Entry(IrExpr value, IrType? collection = null) => value switch {
      IrLocalRef reference when this._settledEntries.Contains(reference.Local) => new RsPath(this._locals[reference.Local]) { Type = value.Type },
      { Type.IsString: true } => this.StringValue(value),
      { Type.IsObject: true } when !this.IsPlain(value.Type) => this.ObjectValue(value, collection is not null && this._nullness.ElementsMayBeNull(collection), collection?.Element ?? value.Type),
      { Type.IsArray: true } when collection is not null && this._arrayNulls.ElementsMayBeNull(collection) => this.NullableArray(value, false),
      { Type.IsArray: true } => this.ListedArray(value),
      _ when this.IsSharedCollection(value.Type) => this.SharedCollectionValue(value),
      _ => this.Expression(value)
    };

    /// <summary>
    /// Whether an array a list is made of is a copy of one another place keeps: a field's, or a variable's read again.
    /// A global's is copied only where nothing may write it (<see cref="IsUnwrittenTable"/>).
    /// </summary>
    private bool IsListedCopy(IrExpr value) => value switch {
      IrFieldLoad => true,
      IrLocalRef reference => this._function.Parameters.Contains(reference.Local) || !this.IsLastUse(reference),
      IrConditional choice => this.IsListedCopy(choice.WhenTrue) || this.IsListedCopy(choice.WhenFalse),
      _ => false
    };

    /// <summary>
    /// Whether the rows of a list made of copies are only ever read: those of the variable it is declared with, wherever
    /// it goes; for a list no variable of the function holds, those of every list of its type in the module. A variable
    /// whose list goes where its rows cannot be followed - an element of an array, <c>keys[r] = pair</c> of
    /// <c>block/darkcrypt-dfc.js</c> (#3161) - holds a list whose rows are only read where no list of its type in the
    /// module gives a row but by its index, and every row so given is only read.
    /// </summary>
    private bool ListedRowsOnlyRead(IrCollection list) {
      if (IrClosures.Within(this._function.Body).OfType<IrDeclare>().FirstOrDefault(declare => ReferenceEquals(declare.Initializer, list)) is { } declared)
        return this.RowsOnlyRead(declared.Local, [this._function], [], new HashSet<IrField>(ReferenceEqualityComparer.Instance))
          || this.RowsGivenOnlyByIndex(list.Type) && this.RowsOfTypeOnlyRead(list.Type);

      return this.RowsOfTypeOnlyRead(list.Type);
    }

    /// <summary>Whether every row a list of the type gives anywhere in the module, by its index, is only read.</summary>
    private bool RowsOfTypeOnlyRead(IrType type)
      => this.OnlyRead(value => value is IrCollection { Op: IrCollectionOp.ListGet, Arguments: [var other, _] } && other.Type == type, this._module.Functions, [], new HashSet<IrField>(ReferenceEqualityComparer.Instance));

    /// <summary>Whether no list of the type gives a row in the module but by its index: none is taken off its end, copied into an array or walked.</summary>
    private bool RowsGivenOnlyByIndex(IrType type) {
      var statements = this._module.Functions.SelectMany(function => IrClosures.Within(function.Body)).ToList();
      return statements.All(statement => statement is not IrForEachCollection loop || loop.Collection.Type != type)
        && statements.SelectMany(IrTree.Expressions).SelectMany(IrTree.Nodes).All(node => node is not IrCollection { Op: IrCollectionOp.ListRemoveLast or IrCollectionOp.ListCopyToArray, Arguments: [var other, ..] } || other.Type != type);
    }

    /// <summary>
    /// An array where a collection takes it, as a vector the collection owns: the variable's own where it is read for
    /// the last time (#2497), otherwise a copy. A copy of a variable written afterwards is refused: in the source the
    /// collection holds the array the writes reach.
    /// </summary>
    private RsExpression ListedArray(IrExpr value) {
      if (value is not IrLocalRef reference)
        return this.Vector(value, false);
      if (!this._function.Parameters.Contains(reference.Local) && this.IsLastUse(reference))
        return this.Vector(value, true);

      return this.WrittenAfter(reference) ? this.Refuse("an array a collection holds written afterwards through its variable") : this.Vector(value, false);
    }

    /// <summary>
    /// Whether an element of the array a variable names is stored or stepped after a reference to it, before the variable
    /// is given another array or declared again. The variable itself, not an equal one: two blocks may each declare a
    /// variable of one name and type.
    /// </summary>
    private bool WrittenAfter(IrLocalRef reference) {
      var statements = ArrayOwnership.Statements(this._function.Body).ToList();
      var at = statements.FindIndex(statement => IrTree.Expressions(statement).SelectMany(IrTree.Nodes).Any(node => ReferenceEquals(node, reference)));
      bool Names(IrExpr array) => array is IrLocalRef target && ReferenceEquals(target.Local, reference.Local);
      foreach (var statement in statements.Skip(at + 1)) {
        if (statement is IrAssign assign && ReferenceEquals(assign.Local, reference.Local) || statement is IrDeclare declare && ReferenceEquals(declare.Local, reference.Local))
          return false;
        if (statement is IrStore store && Names(store.Array) || IrTree.Expressions(statement).SelectMany(IrTree.Nodes).Any(node => node is IrStep { Target: IrArrayLoad stepped } && Names(stepped.Array)))
          return true;
      }

      return false;
    }

    /// <summary>A key where a helper compares it: borrowed, a string variable the function owns in place.</summary>
    private RsExpression Key(IrExpr key) => key is IrLocalRef { Type.IsString: true } local && !this.IsBorrowedString(local)
      ? new RsReference(false, new RsPath(this._locals[local.Local]) { Type = key.Type }) { Type = key.Type }
      : new RsReference(false, this.Operand(this.Entry(key), 13)) { Type = key.Type };

    /// <summary>
    /// The operands of a change of a collection that read the collection itself, bound before the
    /// change takes it exclusively: <c>{ let value = ply_map_get(&amp;m, &amp;k)…; ply_map_put(&amp;mut m, k, value) }</c>.
    /// </summary>
    private RsExpression Settled(IrCollection operation, Func<IrCollection, RsExpression> write) {
      if (!IrCollections.Constructs(operation.Op) && IrCollections.Mutates(operation.Op) && this.IsSharedCollection(operation.Arguments[0].Type))
        return this.SharedSettled(operation, write);
      if (IrCollections.Constructs(operation.Op) || operation.Arguments[0] is not IrLocalRef { Local: var local } || !IrCollections.Mutates(operation.Op))
        return write(operation);

      var statements = new List<RsStatement>();
      var arguments = new List<IrExpr> { operation.Arguments[0] };
      foreach (var argument in operation.Arguments.Skip(1)) {
        if (!IrTree.Nodes(argument).Any(node => node is IrLocalRef reference && reference.Local == local)) {
          arguments.Add(argument);
          continue;
        }

        var bound = new IrLocal("$" + this._labels++ + ":value", argument.Type);
        this._locals[bound] = this.Temporary("value");
        statements.Add(new RsLet(this._locals[bound], false, null, this.Entry(argument)));
        arguments.Add(new IrLocalRef(bound));
      }

      var written = write(operation with { Arguments = arguments });
      return statements.Count == 0 ? written : new RsBlockExpression(new RsBlock(statements, written)) { Type = operation.Type };
    }

    private RsExpression Helper(string name, IrType type, params IReadOnlyList<RsExpression> arguments)
      => this.HelperCall(name, type, arguments);

    /// <summary>The room a list is made with (O0648), a <c>usize</c>: a number not below zero, each part of which is none either and cannot overflow.</summary>
    private RsExpression Room(IrExpr room) => room switch {
      IrConst constant => new RsLiteral(constant.Value.ToString(CultureInfo.InvariantCulture)),
      IrArrayLength => this.Length(room),
      // What is converted is cut to what an i32 holds, or of a type that holds no more.
      IrConvert { Type.Kind: IrTypeKind.I32, Operand.Type.IsInteger: true } convert => this.Room(convert.Operand),
      IrIntrinsic { Op: IrIntrinsicOp.Min, Arguments: [IrArrayLength measured, IrConst most] } => new RsMethodCall(this.Length(measured), "min", [this.Room(most)]),
      IrBinary { Op: IrBinaryOp.Add or IrBinaryOp.Multiply or IrBinaryOp.Divide } binary
        => new RsBinary(this.Room(binary.Left), binary.Op == IrBinaryOp.Add ? "+" : binary.Op == IrBinaryOp.Multiply ? "*" : "/", this.Room(binary.Right)),
      _ => this.Cast(this.Expression(room), IrType.U64) with { Target = "usize" }
    };

    /// <summary>An operation on a list, a map or a set.</summary>
    private RsExpression Collection(IrCollection operation) {
      var arguments = operation.Arguments;
      var type = operation.Type;
      if (operation.Op is IrCollectionOp.ListNew or IrCollectionOp.MapNew or IrCollectionOp.SetNew) {
        this.CollectionType(type);
        RsExpression empty = operation is { Op: IrCollectionOp.ListNew, Arguments: [var room] } ? new RsCall(new RsPath("Vec::with_capacity"), [this.Room(room)]) { Type = type }
          : new RsCall(new RsPath("Vec::new"), []) { Type = type };
        return this.IsSharedCollection(type) ? this.SharedCollection(empty, type) : empty;
      }

      // A copy of an array written out is the list of its elements where a row may be null: each is then an `Option` (#4920, asymmetric/cross.js).
      if (operation is { Op: IrCollectionOp.ListFromArray, Arguments: [IrIntrinsic { Op: IrIntrinsicOp.ArrayOf } rows] } && this._arrayNulls.ElementsMayBeNull(type))
        operation = operation with { Op = IrCollectionOp.ListOf, Arguments = arguments = rows.Arguments };

      if (operation.Op == IrCollectionOp.ListFromArray) {
        this.CollectionType(type);
        // A method borrows its receiver itself: `array.to_vec()`, never `(&array).to_vec()` (clippy's needless_borrow).
        var borrowed = this.Borrow(arguments[0], false);
        RsExpression copied = new RsMethodCall(this.Receiver(borrowed is RsReference { Mutable: false, Operand: var owner } ? owner : borrowed), "to_vec", []) { Type = type };
        return this.IsSharedCollection(type) ? this.SharedCollection(copied, type) : copied;
      }

      if (operation.Op == IrCollectionOp.ListOf) {
        this.CollectionType(type);
        // The list holds copies of arrays a field, a global or a variable still holds: a write of a row would miss them (#2614).
        if (type.Element is { IsArray: true } && arguments.Any(this.IsListedCopy) && !this.ListedRowsOnlyRead(operation))
          return this.Refuse("a list of arrays other places hold, whose rows are written");
        RsExpression listed = arguments.Count == 0 ? new RsCall(new RsPath("Vec::new"), []) { Type = type }
          : new RsMacro("vec", [new RsArray([.. arguments.Select(argument => this.Listed(argument, type))])]) { Bracketed = true, Type = type };
        return this.IsSharedCollection(type) ? this.SharedCollection(listed, type) : listed;
      }

      // A list bound where it is first read, the temporary of a spread (#2625): assigned once, then read through its variable,
      // which the block's value would otherwise move out of and a position's length evaluate again.
      if (arguments[0] is IrBind bind)
        return this.Bound(bind, _ => this.Collection(operation with { Arguments = [new IrLocalRef(bind.Local), .. arguments.Skip(1)] }));

      // A shared list a call or an operation gives, read twice by a bounds check, is bound once: the call runs once (#4083).
      if (operation.Op is IrCollectionOp.ListGet or IrCollectionOp.ListInsert or IrCollectionOp.ListRemoveAt && this.IsSharedCollection(arguments[0].Type) && !IsFieldPath(arguments[0])) {
        var held = this.HeldList(arguments[0], out var holding);
        var through = this.Collection(operation with { Arguments = [held, .. arguments.Skip(1)] });
        // One block, never one in another: a change made a statement takes the block's statements and its last expression.
        return through is RsBlockExpression { Block: var inner }
          ? new RsBlockExpression(new RsBlock([holding, .. inner.Statements], inner.Tail)) { Type = through.Type }
          : new RsBlockExpression(new RsBlock([holding], through)) { Type = through.Type };
      }

      var collection = arguments[0];
      this.CollectionType(collection.Type);
      var element = collection.Type.Element!;
      var place = this.CollectionPlace(collection, IrCollections.Mutates(operation.Op));
      RsExpression Call(string method, params IReadOnlyList<RsExpression> rest) => new RsMethodCall(place, method, rest) { Type = type };
      RsExpression Count() => new RsMethodCall(place, "len", []);
      RsExpression Index(IrExpr index, string helper) => this.Helper(helper, IrType.U64, this.Expression(index), Count());
      // A shared list is borrowed for a change before the arguments are evaluated: the position, which reads its length, is bound first (#2503).
      RsExpression At(IrExpr index, string helper, Func<RsExpression, RsExpression> change) {
        if (!this.IsSharedCollection(collection.Type))
          return change(Index(index, helper));

        var at = this.Temporary("at");
        var bound = new RsLet(at, false, null, this.Helper(helper, IrType.U64, this.Expression(index), new RsMethodCall(this.CollectionPlace(collection), "len", [])));
        return new RsBlockExpression(new RsBlock([bound], change(new RsPath(at) { Type = IrType.U64 }))) { Type = type };
      }

      switch (operation.Op) {
        case IrCollectionOp.ListCount:
          return this.Cast(Count(), IrType.I32);
        case IrCollectionOp.MapCount or IrCollectionOp.SetCount:
          return this.Cast(new RsMethodCall(new RsMethodCall(new RsMethodCall(place, "iter", []), "flatten", []), "count", []), IrType.I32);
        case IrCollectionOp.ListGet when collection is IrLocalRef or IrFieldLoad or IrGlobalRef || this.IsSharedCollection(collection.Type): {
          RsExpression read = new RsIndex(place, Index(arguments[1], "ply_list_index")) { Type = element };
          return IsValue(element) || IsOptionalValue(element) ? read : new RsMethodCall(read, "clone", []) { Type = element };
        }
        case IrCollectionOp.ListGet: {
          // A list a call gives is made once, before the position: its length and its element are read from it.
          var held = this.Temporary("list");
          var list = new RsPath(held) { Type = collection.Type };
          RsExpression read = new RsIndex(list, this.Helper("ply_list_index", IrType.U64, this.Expression(arguments[1]), new RsMethodCall(list, "len", []))) { Type = element };
          return new RsBlockExpression(new RsBlock([new RsLet(held, false, null, place)], IsValue(element) || IsOptionalValue(element) ? read : new RsMethodCall(read, "clone", []) { Type = element })) { Type = element };
        }
        case IrCollectionOp.ListAdd:
          return Call("push", this.Entry(arguments[1], collection.Type));
        case IrCollectionOp.ListInsert:
          return At(arguments[1], "ply_list_insert_index", at => Call("insert", at, this.Entry(arguments[2], collection.Type)));
        case IrCollectionOp.ListRemoveAt:
          return At(arguments[1], "ply_list_index", at => Call("remove", at));
        case IrCollectionOp.ListRemoveLast:
          return Call("pop");
        case IrCollectionOp.ListClear or IrCollectionOp.MapClear or IrCollectionOp.SetClear:
          return Call("clear");
        case IrCollectionOp.ListIncludesSameValueZero when element.IsObject && (this.IsPlain(element) || element.ClassType is { IsRecord: true }):
          // JavaScript's includes finds an object by its identity, which a value of a struct or a record has none of.
          return this.Refuse("the identity of a value object a list searches for");
        // JavaScript's includes is SameValueZero, the equality .NET's Contains has: a NaN finds a NaN, -0 finds 0, an object itself.
        case IrCollectionOp.ListContains or IrCollectionOp.ListIncludesSameValueZero when element.IsFloat:
          return new RsMethodCall(new RsMethodCall(place, "iter", []), "any", [this.SameValue(element, arguments[1])]) { Type = IrType.Bool };
        case IrCollectionOp.ListContains or IrCollectionOp.ListIncludesSameValueZero when element.IsObject && !this.IsPlain(element):
          return new RsMethodCall(new RsMethodCall(place, "iter", []), "any", [this.SameObjectAs(element, collection.Type, arguments[1])]) { Type = IrType.Bool };
        case IrCollectionOp.ListContains or IrCollectionOp.ListIncludesSameValueZero:
          return Call("contains", this.Key(arguments[1]));
        case IrCollectionOp.ListIndexOfEquals or IrCollectionOp.ListIndexOfStrict: {
          // JavaScript's indexOf compares with ==, Rust's == of a float: a NaN is not found, -0 is 0.
          var found = new RsMethodCall(new RsMethodCall(place, "iter", []), "position", [element.IsFloat && operation.Op == IrCollectionOp.ListIndexOfEquals ? this.SameValue(element, arguments[1])
            : element.IsObject && !this.IsPlain(element) ? this.SameObjectAs(element, collection.Type, arguments[1])
            : this.Searched(each => this.Binary(each, "==", this.Key(arguments[1]), IrType.Bool))]);
          return new RsMethodCall(found, "map_or", [Literal(new IrConst(IrType.I32, -1)), new RsClosure(false, [new RsParameter("at", "")], new RsCast(new RsPath("at"), "i32"))]) { Type = IrType.I32 };
        }
        case IrCollectionOp.ListCopyToArray when this._stringNulls.ElementsMayBeNull(type):
          // The strings of a list are never null; the array they are copied into holds Option ones (#3317).
          return new RsMethodCall(new RsMethodCall(new RsMethodCall(new RsMethodCall(place, "iter", []), "cloned", []), "map", [new RsPath("Some")]), $"collect::<Vec<{NullableString}>>", []) { Type = type };
        case IrCollectionOp.ListCopyToArray:
          return new RsMethodCall(place, "to_vec", []) { Type = type };
        case IrCollectionOp.MapGet:
          return this.Checked(this.Helper("ply_map_get", type, this.CollectionArgument(collection, false), this.Key(arguments[1])), IrTrap.KeyNotFound);
        case IrCollectionOp.MapTryGet when IsOptionalValue(type):
          return this.Helper("ply_map_get", type, this.CollectionArgument(collection, false), this.Key(arguments[1]));
        // An object a map may not hold is absent as null, the Option of its Rc; one of a map that holds null, flattened (#3188).
        case IrCollectionOp.MapTryGet when type.IsObject && !this.IsPlain(type): {
          var found = this.Helper("ply_map_get", type, this.CollectionArgument(collection, false), this.Key(arguments[1]));
          return this._nullness.ElementsMayBeNull(collection.Type) ? new RsMethodCall(found, "flatten", []) { Type = type } : found;
        }
        case IrCollectionOp.MapContainsKey:
          return new RsMethodCall(this.Helper("ply_map_find", IrType.U64, this.CollectionArgument(collection, false), this.Key(arguments[1])), "is_some", []) { Type = IrType.Bool };
        case IrCollectionOp.MapPut:
          return this.Helper("ply_map_put", type, this.CollectionArgument(collection, true), this.Entry(arguments[1]), this.Entry(arguments[2], collection.Type));
        case IrCollectionOp.MapAdd:
          return this.Helper("ply_map_add", type, this.CollectionArgument(collection, true), this.Entry(arguments[1]), this.Entry(arguments[2], collection.Type));
        case IrCollectionOp.MapTryAdd:
          return this.Helper("ply_map_try_add", type, this.CollectionArgument(collection, true), this.Entry(arguments[1]), this.Entry(arguments[2], collection.Type));
        // A map or a set in the order of insertion takes the entry out, so that a key added again comes last (#2788).
        case IrCollectionOp.MapRemove when collection.Type.Order == MapOrder.Insertion:
          return this.Helper("ply_map_delete", type, this.CollectionArgument(collection, true), this.Key(arguments[1]));
        case IrCollectionOp.SetRemove when collection.Type.Order == MapOrder.Insertion:
          return this.Helper("ply_set_delete", type, this.CollectionArgument(collection, true), this.Key(arguments[1]));
        case IrCollectionOp.MapRemove:
          return this.Helper("ply_map_remove", type, this.CollectionArgument(collection, true), this.Key(arguments[1]));
        case IrCollectionOp.SetAdd:
          return this.Helper("ply_set_add", type, this.CollectionArgument(collection, true), this.Entry(arguments[1]));
        case IrCollectionOp.SetRemove:
          return this.Helper("ply_set_remove", type, this.CollectionArgument(collection, true), this.Key(arguments[1]));
        case IrCollectionOp.SetContains:
          return new RsMethodCall(this.Helper("ply_set_find", IrType.U64, this.CollectionArgument(collection, false), this.Key(arguments[1])), "is_some", []) { Type = IrType.Bool };
        default:
          return this.Refuse($"the collection operation {operation.Op}");
      }
    }

    /// <summary>
    /// <c>|element| Rc::ptr_eq(element, &amp;o)</c>: the equality a list of objects searches by, .NET's
    /// <c>Equals</c> of a class - its identity, a record's fields (<c>element == &amp;o</c>). A list that may
    /// hold null compares the addresses its options hold.
    /// </summary>
    private RsClosure SameObjectAs(IrType element, IrType collection, IrExpr value) {
      this._uses.Add("std::rc::Rc");
      var nullable = this._nullness.ElementsMayBeNull(collection);
      var sought = nullable ? new RsReference(false, this.Operand(this.ObjectValue(value, true, element), 15)) { Type = element } : this.ObjectBorrow(value);
      return this.Searched(each => element.ClassType is { IsRecord: true } ? this.Binary(each, "==", sought, IrType.Bool)
        : nullable ? this.Binary(new RsMethodCall(new RsMethodCall(each, "as_ref", []), "map", [new RsPath("Rc::as_ptr")]), "==",
            new RsMethodCall(new RsMethodCall(sought, "as_ref", []), "map", [new RsPath("Rc::as_ptr")]), IrType.Bool)
        : new RsCall(new RsPath("Rc::ptr_eq"), [each, sought]) { Type = IrType.Bool });
    }

    /// <summary>
    /// <c>|element| test</c>, the closure a list's search calls on each element: its parameter a name no variable of the function has, as
    /// the value sought may be one named <c>element</c>, the element of a loop of ecc/online-code.js (#2814).
    /// </summary>
    private RsClosure Searched(System.Func<RsExpression, RsExpression> test) {
      var name = this.Fresh("element");
      return new RsClosure(false, [new RsParameter(name, "")], test(new RsPath(name)));
    }

    /// <summary><c>|element| ply_same_value_f64(*element, v)</c>: the equality of floating-point numbers a list's search has, under which a NaN is found.</summary>
    private RsClosure SameValue(IrType element, IrExpr value)
      => this.Searched(each => new RsCall(new RsPath(this.StringHelper(element.Representation == IrType.F32 ? "ply_same_value_f32" : "ply_same_value_f64")),
        [new RsUnary("*", each), this.Expression(value)]) { Type = IrType.Bool });

    /// <summary>A shared list a call or an operation gives, bound once to a variable: <c>let list = f();</c>, then read through it (#4083).</summary>
    private IrLocalRef HeldList(IrExpr collection, out RsStatement holding) {
      var held = new IrLocal("$" + this._labels++ + ":list", collection.Type);
      this._locals[held] = this.Temporary("list");
      holding = new RsLet(this._locals[held], false, null, this.SharedCollectionValue(collection));
      return new IrLocalRef(held);
    }

    /// <summary>
    /// <c>list[i] = v</c>: the index checked first, as the IR evaluates it, then the value; the element written.
    /// </summary>
    private void ListSet(IrCollection operation, List<RsStatement> into) {
      if (this.IsSharedCollection(operation.Arguments[0].Type) && !IsFieldPath(operation.Arguments[0])) {
        // A shared list a call gives is bound once: the bounds check and the write read it (#4083).
        operation = operation with { Arguments = [this.HeldList(operation.Arguments[0], out var holding), .. operation.Arguments.Skip(1)] };
        into.Add(holding);
      }
      var collection = operation.Arguments[0];
      this.CollectionType(collection.Type);
      var place = this.CollectionPlace(collection);
      var at = this.Temporary("index");
      into.Add(new RsLet(at, false, null, this.Helper("ply_list_index", IrType.U64, this.Expression(operation.Arguments[1]), new RsMethodCall(place, "len", []))));
      var value = this.Entry(operation.Arguments[2], collection.Type);
      if (this.IsSharedCollection(collection.Type)) {
        // The value first, which may read the collection, then the element written under the exclusive borrow.
        if (operation.Arguments[2] is not (IrConst or IrLocalRef)) {
          var bound = this.Temporary("value");
          into.Add(new RsLet(bound, false, null, value));
          value = new RsPath(bound) { Type = operation.Arguments[2].Type };
        }

        place = this.CollectionPlace(collection, true);
      }

      into.Add(new RsExpressionStatement(new RsAssign(new RsIndex(place, new RsPath(at)) { Type = operation.Arguments[2].Type }, "=", value)));
    }

    /// <summary>
    /// A loop over a list, a map or a set: <c>for &amp;x in &amp;list</c>, the entries of a map or a set
    /// through <c>iter().flatten()</c>, which skips the freed slots, each element copied into the loop's
    /// variable. A body that changes the collection is refused: .NET traps at the next step, and Rust
    /// would not borrow the collection for the change.
    /// </summary>
    private void ForEachCollection(IrForEachCollection loop, List<RsStatement> into) {
      var collection = loop.Collection;
      this.CollectionType(collection.Type);
      if (collection is not IrLocalRef { Local: var local }) {
        into.Add(new RsExpressionStatement(this.Refuse("a loop over a collection that no variable holds")));
        return;
      }

      if (this.ChangesCollection(loop.Body, local)) {
        into.Add(new RsExpressionStatement(this.Refuse("a collection changed in a loop over it")));
        return;
      }

      RsExpression place = this.IsSharedCollection(collection.Type) ? this.SharedVector(collection, false) : new RsPath(this._locals[local]) { Type = collection.Type };
      var iterated = (RsExpression)new RsMethodCall(place, "iter", []);
      if (!collection.Type.IsList)
        iterated = new RsMethodCall(iterated, "flatten", []);

      var entry = this.Temporary("entry");
      var statements = new List<RsStatement>();
      RsExpression Copied(RsExpression value, IrType type) => IsValue(type) ? new RsUnary("*", value) { Type = type } : new RsMethodCall(value, "clone", []) { Type = type };
      if (collection.Type.Kind == IrTypeKind.Map) {
        RsExpression Part(string field, IrType type) => type.IsString || type.IsObject && !this.IsPlain(type) ? new RsMethodCall(new RsField(new RsPath(entry), field), "clone", []) { Type = type } : new RsField(new RsPath(entry), field) { Type = type };
        if (loop.Element is { } key)
          statements.Add(new RsLet(this._locals[key], Assigns(loop.Body.Statements, key), null, Part("0", key.Type)));
        if (loop.Value is { } value)
          statements.Add(new RsLet(this._locals[value], Assigns(loop.Body.Statements, value), null, Part("1", value.Type)));
      } else if (loop.Element is { } element) {
        // The loop's variable is a copy of the row: a write of it misses the list, which only a list nobody reads after the loop,
        // and no caller, never sees (modes/xts.js clearing its tweaks, #2863).
        var written = element.Type.IsArray && this._arrayFacts.MutableLocals.Contains(element)
          && IrClosures.Within(loop.Body).Any(statement => this.WritesArray(statement, array => array is IrLocalRef { Local: var named } && named == element));
        // A body that gives the variable another array first never writes the row itself (#2785).
        var replaced = loop.Body.Statements is [IrAssign { Local: var first, Value: var fresh }, ..] && first == element
          && !IrTree.Nodes(fresh).Any(node => node is IrLocalRef reference && reference.Local == element);
        if (written && !replaced && (this._function.Parameters.Contains(local) || !Moves.IsUnreadAfter(this._function.Body, loop, local))) {
          into.Add(new RsExpressionStatement(this.Refuse("a row a loop over its list writes, which the list keeps")));
          return;
        }

        statements.Add(new RsLet(this._locals[element], written || Assigns(loop.Body.Statements, element), null, Copied(new RsPath(entry), element.Type)));
      }

      var label = this.NewLabel("l");
      var breakable = new Breakable(BreakableKind.Loop, label);
      this._breakables.Add(breakable);
      this.Statements(loop.Body.Statements, statements);
      this._breakables.RemoveAt(this._breakables.Count - 1);
      into.Add(new RsExpressionStatement(new RsFor(breakable.Used ? label : null, entry, iterated, new RsBlock(statements, null))));
    }

  }

}
