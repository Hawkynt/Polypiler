using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.Kotlin.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Kotlin.Lowering;

internal sealed partial class KotlinLowerer {

  #region Extensions

  /// <summary>The extension functions of the file and its objects, by name: functions of the module whose first parameter is the receiver.</summary>
  private readonly Dictionary<string, List<Signature>> _extensions = new(StringComparer.Ordinal);

  /// <summary>The extension properties of the file and its objects, by name: each the getter, a function of the module whose one parameter is the receiver.</summary>
  private readonly Dictionary<string, List<Signature>> _extensionProperties = new(StringComparer.Ordinal);

  /// <summary>The class, interface or enum whose members the body of an extension of it sees without a receiver; <see langword="null"/> elsewhere.</summary>
  private Container? _extended;

  /// <summary>Whether the body being lowered is an extension's, whose receiver is <c>this</c>.</summary>
  private bool _extending;

  /// <summary>The instance of the class an extension of a class is declared in, its dispatch receiver (#4301); <see langword="null"/> elsewhere.</summary>
  private IrLocal? _dispatch;

  /// <summary>The dispatch receiver of an extension of a class where a call of it is made: the instance of the class the call's body sees.</summary>
  private IrExpr DispatchOf(Signature signature, KNode at)
    => this.ThisOf(signature.Dispatch!) ?? throw Refuse(KotlinFrontend.Function, at, $"the extension '{signature.Name}' of the class '{signature.Dispatch!.SimpleName}' called where no instance of it is the implicit receiver is outside the imported subset");

  /// <summary>
  /// An extension function, or the getter of an extension property, of the file or an object: a
  /// function of the module that takes the receiver first. It is resolved by the declared type of the
  /// receiver, never dispatched, and a member of the same name wins over it.
  /// </summary>
  private void DeclareExtension(KFunction function, Container container, Dictionary<string, List<Signature>> table, IReadOnlyList<IrType> parameters, IrType? result, Container? dispatch = null) {
    var receiver = this.TypeOf(function.Receiver!);
    if (!table.TryGetValue(function.Name, out var overloads))
      table[function.Name] = overloads = [];

    if (overloads.Any(other => other.Receiver == receiver && other.Parameters.SequenceEqual(parameters)))
      throw Refuse(KotlinFrontend.Function, function, $"the extension '{function.Receiver!.Name}.{function.Name}' is declared twice with the same parameters");

    var owner = container.Type?.Name ?? (ReferenceEquals(container, this._file) ? null : container.Name);
    var stem = $"{(owner is null ? "" : owner + ".")}{function.Receiver!.Name}.{function.Name}";
    var irName = this.TakeName(overloads.Count == 0 ? stem : stem + "_" + string.Join("_", parameters.Select(type => type.ToString())));
    overloads.Add(new Signature(function.Name, irName, parameters, [.. function.Parameters.Select(parameter => parameter.Default)], result ?? IrType.Void, !function.Modifiers.Contains("private"), function) {
      Owner = container, Kind = Callable.Extension, Receiver = receiver, Dispatch = dispatch, Infer = result is null ? this.Inferred : null
    });
  }

  /// <summary>An extension property, <c>val T.p: R get() = …</c>: the extension function of its getter.</summary>
  private void DeclareExtensionProperty(KProperty property, Container container) {
    if (property.Mutable || property.Setter is not null)
      throw Refuse(KotlinFrontend.Function, property, $"the extension property '{property.Receiver!.Name}.{property.Name}' with a setter is outside the imported subset");

    if (property.Getter is not { } getter || getter.Body is null && getter.Expression is null)
      throw Refuse(KotlinFrontend.Function, property, $"the extension property '{property.Receiver!.Name}.{property.Name}' has no getter");

    if (property.Type is null && getter.Expression is null)
      throw Refuse(KotlinFrontend.Function, property, $"the extension property '{property.Receiver!.Name}.{property.Name}' has a block getter without a declared type");

    var function = new KFunction(property.Name, [], property.Type, getter.Body, getter.Expression) {
      At = property.At, Receiver = property.Receiver, Modifiers = property.Modifiers, Annotations = property.Annotations
    };
    this._container = container;
    try {
      this.DeclareExtension(function, container, this._extensionProperties, [], this.ResultOf(function));
    } finally {
      this._container = this._file;
    }
  }

  /// <summary>The extensions of a name that take a receiver of a type: its own type, a nullable form of it, or a class or interface it derives from.</summary>
  private List<Signature>? ExtensionsOf(Dictionary<string, List<Signature>> table, IrType type, string name) {
    if (!table.TryGetValue(name, out var overloads))
      return null;

    var own = this.ContainerOf(type);
    var fitting = overloads.Where(signature => signature.Receiver is { } receiver
      && (receiver == type || receiver.IsOptional && receiver.Underlying == type
        || own is not null && this.ContainerOf(receiver.IsOptional ? receiver.Underlying! : receiver) is { } extended && own.Supers.Contains(extended))).ToList();
    return fitting.Count > 0 ? fitting : null;
  }

  /// <summary><c>receiver.f(…)</c> as a call of an extension function; <see langword="null"/> where none of the name fits the receiver.</summary>
  private IrExpr? ExtensionCall(IrExpr receiver, KMember member, KCall call)
    => this.ExtensionsOf(this._extensions, receiver.Type, member.Name) is { } extensions ? this.UserCall(member.Name, extensions, call, receiver) : null;

  /// <summary><c>receiver.p</c> as a read of an extension property; <see langword="null"/> where none of the name fits the receiver.</summary>
  private IrExpr? ExtensionRead(IrExpr receiver, KMember member)
    => this.ExtensionsOf(this._extensionProperties, receiver.Type, member.Name) is [var getter]
      ? this.Invoke(getter, receiver, [], member)
      : null;

  /// <summary>
  /// A name the body of an extension sees through its receiver where nothing else declares it:
  /// <c>length</c> in <c>fun String.f() = length</c>, another extension of the receiver's type;
  /// <see langword="null"/> outside such a body.
  /// </summary>
  private KMember? Implicit(string name, KNode at)
    => this._extending ? new KMember(new KName("this") { At = at.At }, name, false) { At = at.At } : null;

  /// <summary>
  /// The result type of a function: the declared one; for an expression body without one, where the
  /// expression says it without being lowered, a call of a class's constructor, a string, a truth
  /// value; <see langword="null"/> where the expression is to be lowered to find it out
  /// (<see cref="Inferred"/>).
  /// </summary>
  private IrType? ResultOf(KFunction function) {
    if (function.Result is { } declared)
      return this.TypeOf(declared);

    return function.Expression switch {
      null => IrType.Void,
      KString or KTemplate => IrType.String,
      KBoolean => IrType.Bool,
      KCall { Callee: KName { Name: var name } } when this.TypeNamed(name) is { Type: { } type, Class: not null, Interface: null, IsAbstract: false } => IrType.Object(type),
      _ => null
    };
  }

  #endregion

}
