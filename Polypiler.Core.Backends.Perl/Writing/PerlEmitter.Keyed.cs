using System.Collections.Generic;
using System.Linq;
using System.Text;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Perl;

public static partial class PerlEmitter {

  // Maps and sets (#4430). Both are plain hashes, read by perl's own subscript. perl keeps no order of a hash, so one
  // whose order the module reads - it walks the type somewhere - has a record of it beside the hash: the keys as they
  // were inserted, by slot. Only an insertion, a removal and a clear of such a type go through a helper. Keys that are
  // objects have the record as well: it holds them, where the text of an address alone would outlive its object.
  private sealed partial class Writer {

    /// <summary>The types of the maps and sets the module walks.</summary>
    private readonly HashSet<IrType> _walkedTypes = [];

    /// <summary>The types of the maps and sets the module inserts new keys into, removes keys from and clears.</summary>
    private readonly HashSet<IrType> _insertedTypes = [], _removedTypes = [], _clearedTypes = [];

    /// <summary>The types a live loop walks whose body may change what it walks: a clear keeps their slots, so that the loop goes on behind them.</summary>
    private readonly HashSet<IrType> _changedLiveTypes = [];

    /// <summary>Finds how the module uses its maps and sets, before any of it is written.</summary>
    private void FindKeyedUses(IrModule module) {
      var walks = new List<IrForEachCollection>();
      foreach (var body in module.Functions.Select(function => function.Body)) {
        walks.AddRange(AllStatements(body).OfType<IrForEachCollection>().Where(walk => !walk.Collection.Type.IsList));
        foreach (var node in IrTree.Nodes(body)) {
          if (node is IrLambda lambda)
            walks.AddRange(AllStatements(lambda.Body).OfType<IrForEachCollection>().Where(walk => !walk.Collection.Type.IsList));
          if (node is not IrCollection { Arguments: [{ Type: { Kind: IrTypeKind.Map or IrTypeKind.Set } type }, ..] } operation)
            continue;

          if (operation.Op is IrCollectionOp.MapPut or IrCollectionOp.MapAdd or IrCollectionOp.MapTryAdd or IrCollectionOp.SetAdd)
            this._insertedTypes.Add(type);
          else if (operation.Op is IrCollectionOp.MapRemove or IrCollectionOp.SetRemove)
            this._removedTypes.Add(type);
          else if (operation.Op is IrCollectionOp.MapClear or IrCollectionOp.SetClear)
            this._clearedTypes.Add(type);
        }
      }

      this._walkedTypes.UnionWith(walks.Select(walk => walk.Collection.Type));
      this._changedLiveTypes.UnionWith(walks.Where(walk => walk.Mode == EnumerationMode.Live && this.MayChangeWalked(walk)).Select(walk => walk.Collection.Type));
    }

    /// <summary>Whether a map or a set has a record of its order.</summary>
    private bool IsOrdered(IrType type) => this._walkedTypes.Contains(type) || KeyOf(type).IsObject;

    private static IrType KeyOf(IrType type) => type.Key ?? type.Element!;

    /// <summary>Whether the keys of a type are exceptions: one of the library is a text (docs/reference/exceptions.md), which does not tell it from another.</summary>
    private static bool HasExceptionKeys(IrType type) => KeyOf(type).ClassType is { } cls && IrExceptionClass.IsException(cls);

    /// <summary>Whether a slot of a map or a set of the type may be empty.</summary>
    private bool HasHoles(IrType type) => this._removedTypes.Contains(type) || (this._clearedTypes.Contains(type) && this._changedLiveTypes.Contains(type));

    /// <summary>Whether the body of a loop may change the map or the set it walks, itself, through what it calls or while it is suspended.</summary>
    private bool MayChangeWalked(IrForEachCollection walk) {
      var type = walk.Collection.Type;
      if (!this._insertedTypes.Contains(type) && !this._removedTypes.Contains(type) && !this._clearedTypes.Contains(type))
        return false;

      return IrSequences.Suspends(walk.Body) || AllStatements(walk.Body).Any(statement => statement is IrForEachSequence or IrUsing)
        || IrTree.Nodes(walk.Body).Any(node => node is IrCall or IrMethodCall or IrNew or IrInvoke or IrAwait
          || (node is IrCollection { Arguments: [{ Type: var changed }, ..] } operation && changed == type && IrCollections.Mutates(operation.Op)));
    }

    /// <summary>A new empty map or set.</summary>
    private string NewKeyed(IrType type) => this.IsOrdered(type) ? $"{this.HelperCall(PerlHelpers.Keyed)}({{}})" : "{}";

    /// <summary>
    /// The text a key has in the hash: a floating-point number in as many digits as tell it from every other, every NaN one key
    /// and both zeros one, a truth value as 1 or 0, an object by its address; any other key is its own text.
    /// </summary>
    private string KeyText(IrType type, string key) {
      var held = KeyOf(type);
      return held.IsFloat ? $"{this.HelperCall(PerlHelpers.FloatKey)}({key})"
        : held.IsObject ? $"{this.HelperCall(PerlHelpers.ObjectKey)}({key})"
        : held.Representation == IrType.Bool && key is not ("0" or "1") ? $"({key} ? 1 : 0)"
        : key;
    }

    /// <summary>An operation on a map or a set.</summary>
    private string EmitKeyed(IrCollection collection, string[] args) {
      if (collection.Arguments.Count == 0)
        return this.NewKeyed(collection.Type);

      var type = collection.Arguments[0].Type;
      if (HasExceptionKeys(type))
        return this.UnsupportedOp($"{collection.Op} with a key of {KeyOf(type)}");

      var map = args[0];
      if (collection.Op is IrCollectionOp.MapCount or IrCollectionOp.SetCount)
        return $"scalar(keys %{{{Deref(map)}}})";
      if (collection.Op is IrCollectionOp.MapClear or IrCollectionOp.SetClear)
        return this.IsOrdered(type) ? $"{this.HelperCall(PerlHelpers.KeyedClear)}({map}, {(this._changedLiveTypes.Contains(type) ? 1 : 0)})" : $"%{{{Deref(map)}}} = ()";

      var isOrdered = this.IsOrdered(type);
      var key = this.KeyText(type, args[1]);
      if (isOrdered && (collection.Op is IrCollectionOp.MapRemove or IrCollectionOp.SetRemove))
        return $"{this.HelperCall(PerlHelpers.KeyedRemove)}({map}, {key}, {(type.Order == MapOrder.SlotReuse ? 1 : 0)})";

      // A new key of an ordered type goes through the helper, with its text where that is not the key itself; the value of one that is there is written in place.
      var text = this.KeyText(type, "$_k");
      var isOwnText = !isOrdered || text == "$_k";
      string Taken(string value) => isOwnText
        ? $"my ($_m, $_k, $_v) = ({map}, {(isOrdered ? args[1] : key)}, {value});"
        : $"my ($_m, $_k, $_v) = ({map}, {args[1]}, {value}); my $_x = {text};";
      var at = isOwnText ? "$_m->{$_k}" : "$_m->{$_x}";
      var insertion = !isOrdered ? "do { $_m->{$_k} = $_v; 1 }" : $"{this.HelperCall(PerlHelpers.KeyedAdd)}($_m, $_k, $_v, {(isOwnText ? "$_k" : "$_x")})";
      return collection.Op switch {
        IrCollectionOp.MapGet => $"do {{ my ($_m, $_k) = ({map}, {key}); die \"KeyNotFound: missing key\\n\" unless exists $_m->{{$_k}}; $_m->{{$_k}} }}",
        IrCollectionOp.MapTryGet => $"do {{ my ($_m, $_k) = ({map}, {key}); exists $_m->{{$_k}} ? $_m->{{$_k}} : undef }}",
        IrCollectionOp.MapContainsKey or IrCollectionOp.SetContains => $"(exists(({map})->{{{key}}}) ? 1 : 0)",
        // perl runs the value of an assignment before its place (#3021).
        IrCollectionOp.MapPut when !isOrdered && collection.Arguments.Any(argument => this._writes.MayWrite(argument)) => $"do {{ {Taken(args[2])} $_m->{{$_k}} = $_v; }}",
        IrCollectionOp.MapPut when !isOrdered => $"(({map})->{{{key}}} = {args[2]})",
        IrCollectionOp.MapPut => $"do {{ {Taken(args[2])} if (exists {at}) {{ {at} = $_v; }} else {{ {insertion}; }} }}",
        IrCollectionOp.MapAdd => $"do {{ {Taken(args[2])} die \"ContractViolation: duplicate key\\n\" if exists {at}; {(isOrdered ? insertion : "$_m->{$_k} = $_v")}; }}",
        IrCollectionOp.MapTryAdd => $"do {{ {Taken(args[2])} exists {at} ? 0 : {insertion} }}",
        IrCollectionOp.MapRemove or IrCollectionOp.SetRemove => $"do {{ my ($_m, $_k) = ({map}, {key}); exists $_m->{{$_k}} ? do {{ delete $_m->{{$_k}}; 1 }} : 0 }}",
        _ => $"do {{ {Taken("1")} exists {at} ? 0 : {insertion} }}"
      };
    }

    /// <summary>A loop over a map or a set in the order of its record.</summary>
    private void EmitForEachKeyed(IrForEachCollection each, StringBuilder text, int indent) {
      var type = each.Collection.Type;
      if (HasExceptionKeys(type))
        this.UnsupportedOp($"a loop over keys of {KeyOf(type)}");

      var pad = Indent(indent);
      var inner = Indent(indent + 1);
      var map = this.Temp("_col");
      var order = this.Temp("_order");
      var key = each.Element is not null ? this.LocalName(each.Element) : this.Temp("_k");
      var label = this.NextLabel();
      text.Append(pad).Append("my ").Append(map).Append(" = ").Append(this.EmitExpr(each.Collection)).Append(";\n");
      text.Append(pad).Append("my ").Append(order).Append(" = ").Append(this.HelperCall(PerlHelpers.KeyedOrder)).Append('(').Append(map).Append(");\n");
      text.Append(pad).Append(label).Append(": ");
      var holes = this.HasHoles(type);
      if (this.MayChangeWalked(each)) {
        // The slots grow and are emptied while the loop runs; a checked loop looks for an insertion before every step.
        var slot = this.Temp("_i");
        var version = this.Temp("_version");
        var isChecked = each.Mode == EnumerationMode.Checked && this._insertedTypes.Contains(type);
        text.Append("for (my ").Append(isChecked ? $"({slot}, {version}) = (0, {order}->[3])" : $"{slot} = 0").Append("; ");
        if (isChecked)
          text.Append('(').Append(order).Append("->[3] == ").Append(version).Append(" or die \"InvalidOperation: collection modified\\n\") && ");
        text.Append(slot).Append(" < @{").Append(order).Append("->[0]}; ++").Append(slot).Append(") {\n");
        text.Append(inner).Append("my ").Append(key).Append(" = ").Append(order).Append("->[0][").Append(slot).Append("];\n");
      } else if (holes || (each.Element is not null && (IsLocalModified(each.Body, each.Element) || IrTree.Nodes(each.Body).Any(node => node is IrLambda)))) {
        // perl's loop variable is the slot itself: a key that is assigned, or whose slot may be emptied later, is a copy.
        var held = this.Temp("_slot");
        text.Append("for my ").Append(held).Append(" (@{").Append(order).Append("->[0]}) {\n");
        text.Append(inner).Append("my ").Append(key).Append(" = ").Append(held).Append(";\n");
      } else {
        text.Append("for my ").Append(key).Append(" (@{").Append(order).Append("->[0]}) {\n");
      }

      if (holes)
        text.Append(inner).Append("next if ref(").Append(key).Append(") eq 'SCALAR';\n");
      if (each.Value is not null)
        text.Append(inner).Append("my ").Append(this.LocalName(each.Value)).Append(" = ").Append(map).Append("->{").Append(this.KeyText(type, key)).Append("};\n");
      this._loops.Push(new(label, null, this._tryFrames.Count));
      this.EmitBlockStatements(each.Body, text, indent + 1);
      this._loops.Pop();
      text.Append(pad).Append("}\n");
    }

  }

}
