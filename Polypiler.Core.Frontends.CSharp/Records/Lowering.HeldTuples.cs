using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// Value tuples with an element no struct of the IR holds (#4108), <c>(string Name, byte[] Data, int Size)</c>: a text,
/// an object, a collection, an array of anything but numbers. No source that is imported writes an element of
/// one, so a copy and the original are never told apart, and the tuple is an object of a sealed class with
/// read-only fields. What would tell it from a value is refused by name: its default value, which is no
/// <c>null</c>, a comparison, which is not by identity, and a tuple that may be absent.
/// </summary>
internal sealed partial class Lowering {

  /// <summary>The constructors of the classes made for tuple types.</summary>
  private readonly List<IrFunction> _tupleMakers = [];

  /// <summary>Whether a type is the class made for a tuple type.</summary>
  private bool IsHeldTuple(IrType type) => type.IsObject && this.IsTuple(type);

  /// <summary>The class of a tuple type: a field per element, given by the only constructor.</summary>
  private IrType HeldTuple(IReadOnlyList<IrType> elements, IReadOnlyList<string> names, SyntaxNode node) {
    if (elements.FirstOrDefault(element => element.IsView || element.IsOptional || !element.IsStorable || this.IsStandIn(element) || element.Element is { } item && this.IsStandIn(item)) is { } other)
      throw new UnsupportedException(node, $"a tuple with an element of the type {other}");

    if (this._writesTuples)
      throw new UnsupportedException(node, $"a tuple with an element of the type {elements.First(element => !IsElement(element))} beside a tuple an element of which is written");

    var declared = new IrClassType(this.TupleName(elements)) { IsSealed = true };
    var self = IrType.Object(declared);
    IrField[] fields = [.. elements.Select((element, index) => new IrField(names[index], element, true))];
    declared.Define(fields);
    var maker = new IrConstructor($"{declared.Name}.ctor");
    declared.DefineMembers([maker], [], [], []);
    var receiver = Receiver(declared);
    var parameters = fields.Select(field => new IrLocal(field.Name, field.Type)).ToList();
    this._tupleMakers.Add(new(maker.Function, false, IrType.Void, [receiver, .. parameters], [], new IrBlock([
      .. fields.Zip(parameters, (field, parameter) => (IrStmt)new IrFieldStore(new IrLocalRef(receiver), field, new IrLocalRef(parameter)))
    ])));
    this._types.Add(declared);
    return self;
  }

  /// <summary>Refuses what .NET gives a tuple nobody has made, whose texts and collections are <c>null</c>.</summary>
  private void RefuseDefault(IrType type, SyntaxNode node) {
    if (this.IsHeldTuple(type))
      throw NoDefault(type, node);
  }

  private static UnsupportedException NoDefault(IrType type, SyntaxNode node) => new(node, $"the default value of the tuple {type}, whose text or collection is null");

  /// <summary>Refuses a comparison of tuples by the elements, or a hash code of one, in an operation that would go by identity.</summary>
  private void RefuseComparison(IrType type, SyntaxNode node, string what) {
    if (this.IsHeldTuple(type))
      throw new UnsupportedException(node, $"{what} the tuple {type}, which .NET compares by its elements");
  }

}
