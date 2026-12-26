using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.VisualBasic.Net;

internal sealed partial class VbNetWriter {

  /// <summary>
  /// The type of a map or a set (#3343): <c>Dictionary(Of K, V)</c>, <c>HashSet(Of T)</c>. Their own
  /// equality is the IR's: strings by code unit, objects by identity, as no class written here has an
  /// <c>Equals</c> of its own, and floating-point numbers as .NET Core 3.0 hashes them.
  /// <see langword="null"/> where the framework has no such class or hashes them otherwise.
  /// </summary>
  private string? KeyedName(IrType type) {
    var key = type.Key ?? type.Element!;
    if (type.Kind == IrTypeKind.Set && !this.Has(VbNetCapabilities.HashSet) || key.IsFloat && !this.Has(VbNetCapabilities.CoreDictionary))
      return null;
    return type.Kind == IrTypeKind.Map ? VbNetHelpers.DictionaryOf(this.TypeName(key), this.TypeName(type.Element!)) : $"System.Collections.Generic.HashSet(Of {this.TypeName(key)})";
  }

  /// <summary>An operation on a map or a set as the member of its class; a value put into a map is a statement.</summary>
  private VnExpression Keyed(IrCollection operation) {
    var arguments = operation.Arguments.Select(this.Stored).ToList();
    switch (operation.Op) {
      case IrCollectionOp.MapNew or IrCollectionOp.SetNew:
        return new VnNew(this.TypeName(operation.Type), []);
      case IrCollectionOp.MapCount or IrCollectionOp.SetCount:
        return new VnMember(arguments[0], "Count");
      case IrCollectionOp.MapGet:
        return new VnInvoke(arguments[0], [arguments[1]]);
      case IrCollectionOp.MapTryGet:
        // The type arguments are written out, as Visual Basic infers none from a constant of another type.
        var type = operation.Arguments[0].Type;
        var helper = this.HelperName(type.Element!.IsOptionalValue ? VbNetHelpers.FindValue : VbNetHelpers.Find);
        return new VnInvoke(new VnName($"{helper}(Of {this.TypeName(type.Key!)}, {this.TypeName(type.Element!)})"), arguments);
      case IrCollectionOp.MapTryAdd when !this.Has(VbNetCapabilities.CoreDictionary):
        return new VnInvoke(this.Helper(VbNetHelpers.TryAdd), arguments);
      default:
        return Method(arguments[0], operation.Op switch {
          IrCollectionOp.MapAdd or IrCollectionOp.SetAdd => "Add",
          IrCollectionOp.MapTryAdd => "TryAdd",
          IrCollectionOp.MapContainsKey => "ContainsKey",
          IrCollectionOp.SetContains => "Contains",
          IrCollectionOp.MapRemove or IrCollectionOp.SetRemove => "Remove",
          _ => "Clear"
        }, [.. arguments.Skip(1)]);
    }
  }

  /// <summary>
  /// A loop over a map or a set as <c>For Each</c> over its entries, its keys, its values or itself. The
  /// framework enumerates in the order of its slots, which is the order of insertion while nothing was
  /// removed, and its enumerator throws after the insertion of a key, as the IR's checked loop traps. A
  /// loop that needs another order, or may change what it walks where the enumerator refuses it, is refused.
  /// </summary>
  private VnForEach ForEachKeyed(IrForEachCollection loop) {
    var type = loop.Collection.Type;
    if (type.Order == MapOrder.Insertion && this._module.Functions.Any(function => Changes(type, function.Body, IsRemoval)))
      this.Inexpressible($"loop over {type}, which loses entries");
    else if ((loop.Mode == EnumerationMode.Live || !this.Has(VbNetCapabilities.CoreDictionary)) && this.MayChange(type, loop.Body))
      this.Inexpressible($"loop over {type} that may change it");

    var collection = this.Expression(loop.Collection);
    if (loop.Element is not { } key)
      return this.ForEach(loop.Value!, new VnMember(collection, "Values"), loop.Body);
    if (loop.Value is not { } value)
      return this.ForEach(key, type.Kind == IrTypeKind.Set ? collection : new VnMember(collection, "Keys"), loop.Body);

    var entry = this.Fresh("entry");
    return new VnForEach(entry, $"System.Collections.Generic.KeyValuePair(Of {this.TypeName(type.Key!)}, {this.TypeName(type.Element!)})", collection, this.Block(inside => {
      inside.Add(new VnDim(this.Declare(key), this.TypeName(key.Type), new VnMember(new VnName(entry), "Key")));
      inside.Add(new VnDim(this.Declare(value), this.TypeName(value.Type), new VnMember(new VnName(entry), "Value")));
      this.Framed(new Frame("For", false), loop.Body, inside);
    }));
  }

  private static bool IsRemoval(IrCollectionOp op) => op is IrCollectionOp.MapRemove or IrCollectionOp.SetRemove;

  private static bool Changes(IrType type, IrBlock body, Func<IrCollectionOp, bool> isChange)
    => IrTree.Nodes(body).OfType<IrCollection>().Any(operation => isChange(operation.Op) && operation.Arguments[0].Type == type);

  /// <summary>
  /// Whether a body may change a map or a set of a type, itself or in a function it calls. A method, a
  /// constructor and a function value may be any function of the module.
  /// </summary>
  private bool MayChange(IrType type, IrBlock body) {
    var functions = this._module.Functions;
    var seen = new HashSet<string>(StringComparer.Ordinal);
    var pending = new Stack<IrBlock>([body]);
    while (pending.TryPop(out var block)) {
      if (Changes(type, block, op => IrCollections.Mutates(op)))
        return true;

      foreach (var node in IrTree.Nodes(block)) {
        if (node is IrMethodCall or IrNew or IrInvoke)
          return functions.Any(function => Changes(type, function.Body, op => IrCollections.Mutates(op)));
        if (node is IrCall call && seen.Add(call.Function))
          foreach (var called in functions.Where(function => function.Name == call.Function))
            pending.Push(called.Body);
      }
    }

    return false;
  }

}
