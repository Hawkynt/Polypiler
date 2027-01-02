using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.Go.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go;

public static partial class GoEmitter {

  // Maps and sets (#3088). A map no loop of the module walks shows no order and is Go's own; one that is
  // walked, whose keys may be a NaN, or that is compared by identity, which only a pointer has (#4392), is a plyOrderedMap,
  // or a plySlotMap where .NET's order of slots shows (#4441), or a plyHashMap in the order of the JVM (#4578); one
  // keyed by the value of a class is a plyValueMap or a plyValueHashMap (#4665). The type decides, for every map of it alike.
  private sealed partial class Writer {

    /// <summary>The types of the maps and sets the module walks, or compares by identity.</summary>
    private readonly HashSet<IrType> _walked = [];

    /// <summary>The types of the maps and sets a live loop of the module walks.</summary>
    private readonly HashSet<IrType> _walkedLive = [];

    /// <summary>The types of the maps and sets the module removes a key from, or clears.</summary>
    private readonly HashSet<(IrType Type, bool Clears)> _emptied = [];

    /// <summary>The type of a value of a set: nothing.</summary>
    private static readonly GoStructType _nothing = new([]);

    private static bool IsMap(IrType type) => type.IsCollection && !type.IsList;

    /// <summary>Whether a map is written as one that keeps its order.</summary>
    private bool IsOrdered(IrType map) => this._walked.Contains(map) || KeyOf(map).IsFloat || this.IsValueKeyed(map);

    /// <summary>
    /// Whether a walk of a map shows the order of .NET's slots: where nothing is removed it is that of insertion.
    /// A map that is cleared starts anew, which only a live loop that goes on tells from it.
    /// </summary>
    private bool IsSlotted(IrType map) => map.Order == MapOrder.SlotReuse && this._walked.Contains(map)
      && (this._emptied.Contains((map, false)) || (this._walkedLive.Contains(map) && this._emptied.Contains((map, true))));

    /// <summary>Whether a map is written as the table of the JVM's <c>HashMap</c>, whose order is that of its buckets.</summary>
    private bool IsHashed(IrType map) => map.Order == MapOrder.JavaHash && this._walked.Contains(map);

    /// <summary>The type of the keys of a map, or of the elements of a set; of an optional object, which is <c>nil</c> where it is absent, the object.</summary>
    private static IrType KeyOf(IrType map) => (map.Key ?? map.Element!) is { IsOptional: true, Underlying: { IsObject: true } held } ? held : map.Key ?? map.Element!;

    /// <summary>The value an optional key of a map holds through a pointer (#4894), which Go's <c>map</c> would compare by identity; <see langword="null"/> for any other key.</summary>
    private static IrType? HeldKey(IrType map) => KeyOf(map) is { IsOptional: true, Underlying: { } held } && IsHeldByPointer(held) ? held : null;

    /// <summary>The Go type of the keys of a map: a <c>plyOptionalKey[T]</c>, whose absent keys are equal, for one that would be a pointer.</summary>
    private GoExpr KeyTypeOf(IrType map) => HeldKey(map) is { } held ? new GoInstance(this.Helper(GoHelpers.OptionalKey), [this.TypeOf(held)]) : this.TypeOf(KeyOf(map));

    /// <summary>A key as the map takes it: <c>null</c> as the empty one, a value known to be present with that told, any other optional by what its pointer holds.</summary>
    private GoExpr KeyOperand(GoExpr written, IrExpr key, IrType map) => HeldKey(map) is null ? written : key switch {
      IrNone => new GoComposite(this.KeyTypeOf(map), []),
      IrSome => new GoComposite(this.KeyTypeOf(map), [new GoKeyValue(Name("held"), written), new GoKeyValue(Name("present"), Name("true"))]),
      _ => Call(this.Helper(GoHelpers.OptionalKeyOf), written)
    };

    /// <summary>The function that gives the Java hash of a key of a map, 0 for an absent one.</summary>
    private GoExpr KeyHash(IrType map) => HeldKey(map) is { } held
      ? Call(this.Helper(GoHelpers.HashOptional), this.Helper(GoHelpers.HashOf(held)))
      : this.Helper(GoHelpers.HashOf(KeyOf(map)));

    /// <summary>Finds the maps the module walks, and those it takes keys from.</summary>
    private void FindMaps(IrModule module) {
      this._valued.AddRange(module.Types.OfType<IrClassType>().Where(type => type.Equality is not null));
      // The equality of the keys tests for the same object first.
      this._comparesObjects |= this._valued.Count > 0 && IrCollections.ValueKeyed(module).Count + IrCollections.OptionalKeyed(module).Count > 0;
      foreach (var function in module.Functions) {
        var bodies = IrTree.Nodes(function.Body).OfType<IrLambda>().Select(lambda => lambda.Body).Prepend(function.Body);
        var loops = bodies.SelectMany(IrTreeStatements).OfType<IrForEachCollection>().Where(loop => IsMap(loop.Collection.Type)).ToList();
        this._walked.UnionWith(loops.Select(loop => loop.Collection.Type));
        this._walkedLive.UnionWith(loops.Where(loop => loop.Mode == EnumerationMode.Live).Select(loop => loop.Collection.Type));
        this._walked.UnionWith(IrTree.Nodes(function.Body).OfType<IrReferenceEquals>().Select(identity => identity.Left.Type).Where(IsMap));
        foreach (var operation in IrTree.Nodes(function.Body).OfType<IrCollection>())
          if (operation is { Op: IrCollectionOp.MapNew or IrCollectionOp.SetNew, Type.Order: MapOrder.JavaHash }) {
            // A capacity that may be negative traps, which Go's map does not ask for.
            if (operation.Arguments[0] is not IrConst { Value: >= 0 })
              this._walked.Add(operation.Type);
          } else if (operation.Op is IrCollectionOp.MapRemove or IrCollectionOp.SetRemove or IrCollectionOp.MapClear or IrCollectionOp.SetClear)
            this._emptied.Add((operation.Arguments[0].Type, operation.Op is IrCollectionOp.MapClear or IrCollectionOp.SetClear));
      }

      if (this._walked.Any(this.IsHashed))
        this._unraised.ExceptWith([GoHelpers.CollectionModified, GoHelpers.UnsupportedOperation]);
    }

    /// <summary>The Go type of a map or a set: <c>map[K]V</c>, whose values are <c>struct{}</c> for a set, <c>*plyOrderedMap[K, V]</c>, <c>*plySlotMap[K, V]</c>, <c>*plyHashMap[K, V]</c>, or one keyed by value.</summary>
    private GoExpr MapTypeOf(IrType map) {
      var (key, value) = (this.KeyTypeOf(map), map.Key is null ? _nothing : this.TypeOf(map.Element!));
      if (!this.IsOrdered(map))
        return new GoMapType(key, value);

      if (this.IsValueKeyed(map))
        return new GoStar(this.ValueMapTypeOf(map, key, value));

      var (entry, name) = this.IsHashed(map) ? (GoHelpers.HashEntry, GoHelpers.HashMap) : this.IsSlotted(map) ? (GoHelpers.Slot, GoHelpers.SlotMap) : (GoHelpers.OrderedEntry, GoHelpers.OrderedMap);
      this.Helper(entry);
      return new GoStar(new GoInstance(this.Helper(name), [key, value]));
    }

    /// <summary>The operations of maps and sets that are values.</summary>
    private GoExpr MapValue(IrCollection operation) {
      if (IrCollections.Constructs(operation.Op) && this.IsValueKeyed(operation.Type))
        return this.NewValueMap(operation);

      if (IrCollections.Constructs(operation.Op) && this.IsHashed(operation.Type) && this.MapTypeOf(operation.Type) is GoStar { Operand: GoInstance { Arguments: var types } })
        return Call(new GoInstance(this.Helper(GoHelpers.NewHashMap), types), [.. this.Operands(operation.Arguments), this.KeyHash(operation.Type)]);

      if (IrCollections.Constructs(operation.Op))
        return this.MapTypeOf(operation.Type) is GoStar { Operand: var ordered } ? new GoUnary("&", new GoComposite(ordered, [])) : new GoComposite(this.MapTypeOf(operation.Type), []);

      var type = operation.Arguments[0].Type;
      var isOrdered = this.IsOrdered(type);
      var operands = this.MapOperands(operation);
      GoExpr Of(string method, string helper) => isOrdered
        ? Call(new GoSelector(operands[0], method), operands[1..])
        : Call(this.Helper(helper), Inferring());
      // Go infers the type of the values from every operand: one made in place has that of its payload.
      GoExpr[] Inferring() => operation is { Op: IrCollectionOp.MapTryAdd, Arguments: [_, _, var value] } ? [operands[0], operands[1], this.AsValue(operands[2], value, type.Element!)] : operands;
      return operation.Op switch {
        IrCollectionOp.MapCount or IrCollectionOp.SetCount => this.Conversion(IrType.I32, isOrdered ? new GoSelector(operands[0], "count") : Call(Name("len"), operands[0])),
        IrCollectionOp.MapGet => Of("get", GoHelpers.MapGet),
        IrCollectionOp.MapTryGet when operation.Type.Underlying is { } held && IsHeldByPointer(held) => Of("lookup", GoHelpers.MapFind),
        // A missing object or number of any size is the zero value of its type, nil.
        IrCollectionOp.MapTryGet => isOrdered ? Call(new GoSelector(operands[0], "value"), operands[1]) : new GoIndex(operands[0], operands[1]),
        IrCollectionOp.MapContainsKey or IrCollectionOp.SetContains => Of("has", GoHelpers.MapHas),
        IrCollectionOp.MapTryAdd or IrCollectionOp.SetAdd => Of("tryAdd", GoHelpers.MapTryAdd),
        _ => Of("remove", GoHelpers.MapRemove)
      };
    }

    /// <summary>The operands of an operation, the map first, the empty value behind an element added to a set.</summary>
    private GoExpr[] MapOperands(IrCollection operation) {
      var type = operation.Arguments[0].Type;
      var isHeld = HeldKey(type) is not null;
      var operands = this.Operands([operation.Arguments[0], .. operation.Arguments.Skip(1).Select((operand, index) => index > 0 ? this.As(operand, type.Element!) : isHeld && operand is IrSome { Value: var some } ? some : this.As(operand, KeyOf(type)))]);
      if (isHeld && operands.Length > 1)
        operands[1] = this.KeyOperand(operands[1], operation.Arguments[1], type);

      return operation.Op == IrCollectionOp.SetAdd ? [.. operands, new GoComposite(_nothing, [])] : operands;
    }

    /// <summary>A value of the dynamic type for a generic function, which would take the type of its payload for that of the values of the map.</summary>
    private GoExpr AsValue(GoExpr written, IrExpr value, IrType element) => element.IsVariant ? this.AsElement(written, value, element) : written;

    /// <summary>The statements of an operation that changes a map or a set and whose value nothing reads; <see langword="null"/> for any other.</summary>
    private IReadOnlyList<GoStmt>? MapChange(IrCollection operation) {
      if (IrCollections.Kind(operation.Op) == IrTypeKind.List || !IrCollections.Mutates(operation.Op))
        return null;

      var type = operation.Arguments[0].Type;
      var isOrdered = this.IsOrdered(type);
      var operands = this.MapOperands(operation);
      GoStmt Of(string method) => new GoExprStmt(Call(new GoSelector(operands[0], method), operands[1..]));
      switch (operation.Op) {
        case IrCollectionOp.MapAdd when this._missing.Contains(operation):
        case IrCollectionOp.MapPut:
          return [isOrdered ? Of("put") : new GoAssign([new GoIndex(operands[0], operands[1])], "=", [operands[2]])];
        case IrCollectionOp.MapAdd:
          return [isOrdered ? Of("add") : new GoExprStmt(Call(this.Helper(GoHelpers.MapAdd), operands[0], operands[1], this.AsValue(operands[2], operation.Arguments[2], type.Element!)))];
        case IrCollectionOp.MapTryAdd:
          return [isOrdered ? Of("tryAdd") : new GoExprStmt(Call(this.Helper(GoHelpers.MapTryAdd), operands[0], operands[1], this.AsValue(operands[2], operation.Arguments[2], type.Element!)))];
        case IrCollectionOp.SetAdd:
          return [isOrdered ? Of("tryAdd") : new GoAssign([new GoIndex(operands[0], operands[1])], "=", [operands[2]])];
        case IrCollectionOp.MapRemove or IrCollectionOp.SetRemove:
          return [isOrdered ? Of("remove") : new GoExprStmt(Call(Name("delete"), operands))];
        case var _ when isOrdered:
          return [Of("clear")];
        case var _ when this.Has(GoCapabilities.Clear):
          return [new GoExprStmt(Call(Name("clear"), operands[0]))];
        default: {
          var map = this.Named(operands[0], type);
          var key = Name(this.Fresh("k"));
          return [new GoRange(key, null, true, map, new GoBlock([new GoExprStmt(Call(Name("delete"), map, key))]))];
        }
      }
    }

    /// <summary>
    /// A loop over a map or a set, from entry to entry in the order of insertion: it visits what its body
    /// adds and passes over what it removes, as JavaScript's iterators do. .NET's slots have that order as
    /// long as nothing is removed, and are gone through one by one otherwise; its checked loop counts the
    /// insertions, which neither the entries nor the slots do. The table of the JVM counts every change of its
    /// keys, so its loop asks for the count where a step may come behind one.
    /// </summary>
    private IReadOnlyList<GoStmt> ForEachMap(IrForEachCollection loop) {
      var type = loop.Collection.Type;
      var isChecked = loop.Mode == EnumerationMode.Checked;
      var isHashed = this.IsHashed(type);
      if (isHashed && !isChecked)
        this.Refuse(ControlUnsupportedDescriptor, $"control-flow construct 'a live loop over a {type}' cannot be emitted as Go in profile '{profile.Name}'");

      var isCounted = isHashed && this.MayChangeBeforeAStep(loop, true);
      if (isChecked && !isHashed && this.MayChangeBeforeAStep(loop, false))
        this.Refuse(ControlUnsupportedDescriptor, $"control-flow construct 'a checked loop over a {type} whose body may insert into such a one' cannot be emitted as Go in profile '{profile.Name}'");

      var isSlotted = this.IsSlotted(type);
      var map = this.Expression(loop.Collection);
      if (!(isSlotted && isChecked) && (loop.Collection is not IrLocalRef { Local: var local } || MayAssign(loop.Body, local)))
        map = this.Hoist(map, type);

      var entry = Name(this.Temporary());
      IrLocal[] variables = [.. new[] { loop.Element, loop.Value }.OfType<IrLocal>()];
      this._scopes.Add([.. variables]);
      var body = this.Statements(loop.Body.Statements);
      this._scopes.RemoveAt(this._scopes.Count - 1);
      var read = variables.Where(this._read.Contains).ToList();
      if (read.Count > 0)
        body.Insert(0, new GoAssign([.. read.Select(variable => Name(this.LocalName(variable)))], ":=", [.. read.Select(variable => ReferenceEquals(variable, loop.Element) ? KeyOfEntry() : new GoSelector(entry, "value"))]));

      GoExpr KeyOfEntry() => HeldKey(type) is null ? new GoSelector(entry, "key") : Call(new GoSelector(new GoSelector(entry, "key"), "pointer"));
      if (isSlotted) {
        body.Insert(0, new GoIf(null, new GoSelector(entry, "freed"), new GoBlock([new GoBranch("continue")]), null));
        var slots = new GoSelector(map, "slots");
        if (isChecked)
          return [new GoRange(Name("_"), entry, true, slots, new GoBlock(body))];

        var index = Name(this.Temporary());
        body.Insert(0, new GoAssign([entry], ":=", [new GoIndex(slots, index)]));
        return [new GoFor(new GoAssign([index], ":=", [new GoInt(0)]), new GoBinary(index, "<", Call(Name("len"), slots)), new GoIncDec(index, true), new GoBlock(body))];
      }

      if (isHashed) {
        var first = Call(new GoSelector(map, "first"));
        if (!isCounted)
          return [new GoFor(new GoAssign([entry], ":=", [first]), new GoBinary(entry, "!=", Name("nil")), new GoAssign([entry], "=", [Call(new GoSelector(map, "after"), entry)]), new GoBlock(body))];

        var changes = Name(this.Temporary());
        return [new GoFor(new GoAssign([entry, changes], ":=", [first, new GoSelector(map, "changes")]), new GoBinary(entry, "!=", Name("nil")), new GoAssign([entry], "=", [Call(new GoSelector(map, "next"), entry, changes)]), new GoBlock(body))];
      }

      return [new GoFor(new GoAssign([entry], ":=", [new GoSelector(map, "first")]), new GoBinary(entry, "!=", Name("nil")), new GoAssign([entry], "=", [Call(new GoSelector(map, "after"), entry)]), new GoBlock(body))];
    }

  }

}
