using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.Go.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go;

public static partial class GoEmitter {

  // Maps and sets (#3088). A map no loop of the module walks shows no order and is Go's own; one that is
  // walked, whose keys may be a NaN, or that is compared by identity, which only a pointer has (#4392), is a plyOrderedMap. The type decides, for every map of it alike.
  private sealed partial class Writer {

    /// <summary>The types of the maps and sets the module walks, or compares by identity.</summary>
    private readonly HashSet<IrType> _walked = [];

    /// <summary>The types of the maps and sets the module removes a key from, or clears.</summary>
    private readonly HashSet<(IrType Type, bool Clears)> _emptied = [];

    /// <summary>The type of a value of a set: nothing.</summary>
    private static readonly GoStructType _nothing = new([]);

    private static bool IsMap(IrType type) => type.IsCollection && !type.IsList;

    /// <summary>Whether a map is written as one that keeps its order.</summary>
    private bool IsOrdered(IrType map) => this._walked.Contains(map) || KeyOf(map).IsFloat;

    private static IrType KeyOf(IrType map) => map.Key ?? map.Element!;

    /// <summary>Finds the maps the module walks, and those it takes keys from.</summary>
    private void FindMaps(IrModule module) {
      foreach (var function in module.Functions) {
        var bodies = IrTree.Nodes(function.Body).OfType<IrLambda>().Select(lambda => lambda.Body).Prepend(function.Body);
        this._walked.UnionWith(bodies.SelectMany(IrTreeStatements).OfType<IrForEachCollection>().Select(loop => loop.Collection.Type).Where(IsMap));
        this._walked.UnionWith(IrTree.Nodes(function.Body).OfType<IrReferenceEquals>().Select(identity => identity.Left.Type).Where(IsMap));
        foreach (var operation in IrTree.Nodes(function.Body).OfType<IrCollection>())
          if (operation.Op is IrCollectionOp.MapRemove or IrCollectionOp.SetRemove or IrCollectionOp.MapClear or IrCollectionOp.SetClear)
            this._emptied.Add((operation.Arguments[0].Type, operation.Op is IrCollectionOp.MapClear or IrCollectionOp.SetClear));
      }
    }

    /// <summary>The Go type of a map or a set: <c>map[K]V</c>, whose values are <c>struct{}</c> for a set, or <c>*plyOrderedMap[K, V]</c>.</summary>
    private GoExpr MapTypeOf(IrType map) {
      var (key, value) = (this.TypeOf(KeyOf(map)), map.Key is null ? _nothing : this.TypeOf(map.Element!));
      if (!this.IsOrdered(map))
        return new GoMapType(key, value);

      this.Helper(GoHelpers.OrderedEntry);
      return new GoStar(new GoInstance(this.Helper(GoHelpers.OrderedMap), [key, value]));
    }

    /// <summary>The operations of maps and sets that are values.</summary>
    private GoExpr MapValue(IrCollection operation) {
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
      var operands = this.Operands([operation.Arguments[0], .. operation.Arguments.Skip(1).Select((operand, index) => this.As(operand, index == 0 ? KeyOf(type) : type.Element!))]);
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
    /// long as nothing is removed; its checked loop counts the insertions, which the entries do not.
    /// </summary>
    private IReadOnlyList<GoStmt> ForEachMap(IrForEachCollection loop) {
      var type = loop.Collection.Type;
      var isChecked = loop.Mode == EnumerationMode.Checked;
      if (type.Order == MapOrder.SlotReuse && (this._emptied.Contains((type, false)) || (!isChecked && this._emptied.Contains((type, true)))))
        this.Refuse(ControlUnsupportedDescriptor, $"control-flow construct 'a loop in the order of .NET's slots over a {type} the module removes from' cannot be emitted as Go in profile '{profile.Name}'");

      if (isChecked && this.MayChange(loop.Body, type, false))
        this.Refuse(ControlUnsupportedDescriptor, $"control-flow construct 'a checked loop over a {type} whose body may insert into such a one' cannot be emitted as Go in profile '{profile.Name}'");

      var map = this.Expression(loop.Collection);
      if (loop.Collection is not IrLocalRef { Local: var local } || MayAssign(loop.Body, local))
        map = this.Hoist(map, type);

      var entry = Name(this.Temporary());
      IrLocal[] variables = [.. new[] { loop.Element, loop.Value }.OfType<IrLocal>()];
      this._scopes.Add([.. variables]);
      var body = this.Statements(loop.Body.Statements);
      this._scopes.RemoveAt(this._scopes.Count - 1);
      var read = variables.Where(this._read.Contains).ToList();
      if (read.Count > 0)
        body.Insert(0, new GoAssign([.. read.Select(variable => Name(this.LocalName(variable)))], ":=", [.. read.Select(variable => new GoSelector(entry, ReferenceEquals(variable, loop.Element) ? "key" : "value"))]));

      return [new GoFor(new GoAssign([entry], ":=", [new GoSelector(map, "first")]), new GoBinary(entry, "!=", Name("nil")), new GoAssign([entry], "=", [Call(new GoSelector(map, "after"), entry)]), new GoBlock(body))];
    }

  }

}
