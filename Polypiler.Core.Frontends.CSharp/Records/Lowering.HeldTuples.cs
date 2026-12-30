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

  /// <summary>Refuses what .NET gives a tuple or a struct nobody has made, whose texts and collections are <c>null</c>.</summary>
  private void RefuseDefault(IrType type, SyntaxNode node) {
    if (this.IsHeldValue(type))
      throw this.NoDefault(type, node);
  }

  private UnsupportedException NoDefault(IrType type, SyntaxNode node) => new(node, $"the default value of the {this.HeldKind(type)} {type}, whose text or collection is null");

  /// <summary>
  /// Refuses a comparison .NET makes otherwise than field by field: tuples by the elements, which would go by identity
  /// here, and a time (#4206), whose kind .NET leaves out. A hash code of one is no other thing.
  /// </summary>
  private void RefuseComparison(IrType type, SyntaxNode node, string what) {
    if (this.IsHeldTuple(type))
      throw new UnsupportedException(node, $"{what} the tuple {type}, which .NET compares by its elements");
    if (this.IsHeldStruct(type) && type.ClassType is { IsRecord: false } && !this.HasOwnEquality(type))
      throw new UnsupportedException(node, $"{what} the struct {type}, which .NET compares by its fields");
    if (this.HasOwnEquality(type))
      throw new UnsupportedException(node, $"{what} {type}, which compares by a function of its own");
    if (this.HoldsTime(type))
      throw new UnsupportedException(node, $"{what} {type}, which .NET compares without the kind of its DateTime");
  }

  /// <summary>Whether a value compared field by field is a time of the module or has one in a field.</summary>
  private bool HoldsTime(IrType type) => (type.Underlying ?? type).Declaration switch {
    // The struct made for a tuple has no type of the source.
    IrStructType declared => this._structs.FirstOrDefault(entry => entry.Value == declared).Key is { } symbol ? HoldsTime(symbol, []) : declared.Fields.Any(field => this.HoldsTime(field.Type)),
    IrClassType { IsRecord: true } declared => HoldsTime(this._classes.First(entry => entry.Value == declared).Key, []),
    _ => false
  };

  /// <summary>The same of a type of the source, whose fields the IR may not know yet: a class further up names it as a key (#4484).</summary>
  private static bool HoldsTime(ITypeSymbol type, HashSet<ITypeSymbol> seen) => type switch {
    INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } optional => HoldsTime(optional.TypeArguments[0], seen),
    INamedTypeSymbol named when TimeSource.IsTime(named) => true,
    INamedTypeSymbol { IsRecord: true } or INamedTypeSymbol { TypeKind: TypeKind.Struct, SpecialType: SpecialType.None }
      => seen.Add(type) && type.GetMembers().OfType<IFieldSymbol>().Any(field => !field.IsStatic && HoldsTime(field.Type, seen)),
    _ => false
  };

}
