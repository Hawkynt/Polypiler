using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// Automatic properties that implement a property of an interface (#3651): a private field with accessors the
/// interface can call. The class that declares one reads and writes the field, all other code calls the accessors.
/// </summary>
internal sealed partial class Lowering {

  /// <summary>Whether a property implements a property of an interface of the file, for its own class or for one derived from it.</summary>
  private bool IsContracted(IPropertySymbol property) => this._lent.Contains(property.GetMethod!) || this.InterfaceMembers(property.GetMethod).Count > 0 || this.InterfaceMembers(property.SetMethod).Count > 0;

  /// <summary>Declares the field and the accessors of an automatic property that implements one of an interface.</summary>
  private IrProperty ContractedProperty(IPropertySymbol symbol, IrType type, EqualsValueClauseSyntax? initializer, IrVisibility visibility, IrClassType owner, List<IrField> fields, List<IrMethod> methods, MemberNames names) {
    var name = MemberNames.Of(symbol);
    var field = new IrField(this.KeptName(symbol.ContainingType, $"_{char.ToLowerInvariant(name[0])}{name[1..]}", fields.Select(other => other.Name)), type, !this.StartsAbsent(symbol, type, initializer) && symbol.SetMethod is null) {
      Visibility = this._shared.Contains(symbol) ? IrVisibility.Internal : IrVisibility.Private
    };
    this._fields[symbol] = field;
    fields.Add(field);

    IrMethod Accessor(IMethodSymbol accessor, IrMethodKind kind) {
      var method = new IrMethod(name, names.Next((kind == IrMethodKind.Getter ? "get_" : "set_") + name), false) {
        Kind = kind, Visibility = visibility, Dispatch = this.DispatchOf(accessor), Implements = this.InterfaceMembers(accessor)
      };
      methods.Add(method);
      this._methods[accessor] = method;
      this.Body(owner, () => FieldAccessor(method, field, owner));
      return method;
    }

    // C# has a getter in every automatic property. Only its class calls a private setter, and that writes the field.
    var property = new IrProperty(name, type) {
      Getter = Accessor(symbol.GetMethod!, IrMethodKind.Getter),
      Setter = symbol.SetMethod is { DeclaredAccessibility: not Accessibility.Private } or { ExplicitInterfaceImplementations.IsEmpty: false } ? Accessor(symbol.SetMethod, IrMethodKind.Setter) : null,
      Visibility = visibility
    };
    this._properties[symbol] = property;
    return property;
  }

  /// <summary>An accessor of a class that returns or writes a field, its own or one of a base class.</summary>
  private static IrFunction FieldAccessor(IrMethod method, IrField field, IrClassType owner) {
    var receiver = Receiver(owner);
    var self = new IrLocalRef(receiver);
    if (method.Kind == IrMethodKind.Getter)
      return new IrFunction(method.Function, false, field.Type, [receiver], [], new IrBlock([new IrReturn(new IrFieldLoad(self, field))]));

    var value = new IrLocal("value", field.Type);
    return new IrFunction(method.Function, false, IrType.Void, [receiver, value], [], new IrBlock([new IrFieldStore(self, field, new IrLocalRef(value))]));
  }

  /// <summary>The property whose accessors a use of a member calls, or <see langword="null"/> where it is a field there.</summary>
  private IrProperty? AccessedProperty(ISymbol member, SyntaxNode use)
    => member is IPropertySymbol property && this._properties.TryGetValue(property, out var accessed) && !(this._fields.ContainsKey(property) && IsInClassOf(property, use)) ? accessed : null;

  /// <summary>The field a use of a member reads or writes, or <see langword="null"/> where there is none or an accessor is called.</summary>
  private IrField? AccessedField(ISymbol member, SyntaxNode use) => this.AccessedProperty(member, use) is null ? this._fields.GetValueOrDefault(member) : null;

  /// <summary>Whether a use stands in the class that declares a property, in a type nested in it included.</summary>
  private static bool IsInClassOf(IPropertySymbol property, SyntaxNode use)
    => PartsOf(property.ContainingType).Any(part => part.Contains(use));

}
