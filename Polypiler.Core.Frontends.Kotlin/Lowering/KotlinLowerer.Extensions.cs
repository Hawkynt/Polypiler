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

  /// <summary>
  /// Whether the body being lowered may call an extension: one of the file always, one of a class where the body has an
  /// instance of the class as an implicit receiver and the extension is not private to another class (#4301), one of an
  /// object or a companion inside it, in what is nested in it or derives from the companion's class, and where an import
  /// names it (#4519).
  /// </summary>
  private bool Reaches(Signature signature)
    => signature.Dispatch is { } dispatch ? this.Dispatching(dispatch) is not null && (signature.IsPublic || this._container.Within(signature.Owner))
      : ReferenceEquals(signature.Owner, this._file) || this.Containers.Any(container => container.Supers.Contains(signature.Owner)) || this.ImportsExtension(signature);

  /// <summary>
  /// The instance of a class an extension declared in it is called with: the innermost receiver of <c>run</c>, <c>apply</c>,
  /// <c>with</c> or a lambda with a receiver that is one, else the instance around (#4518); <see langword="null"/> where there is none.
  /// </summary>
  private IrExpr? Dispatching(Container container)
    => this.Receivers.LastOrDefault(builder => builder.IsAny && this.ContainerOf(builder.Collection!.Type)?.Supers.Contains(container) == true) is { } receiver
      ? new IrLocalRef(this.LocalOf(receiver)!) : this.ThisOf(container);

  /// <summary>Whether the source being lowered imports an extension of an object by its name.</summary>
  private bool ImportsExtension(Signature signature)
    => this._source >= 0 && this._source < this._extensionImports.Count && this._extensionImports[this._source].Contains((signature.Owner, signature.Name));

  /// <summary>The functions and properties of objects each source imports, by the object and the name.</summary>
  private IReadOnlyList<HashSet<(Container Owner, string Name)>> _extensionImports = [];

  /// <summary>
  /// Whether an unqualified call in the body of an extension is of its receiver, though a class, an object or the file
  /// around it declares a function of the name: what the receiver has - a member, an extension, a function of the
  /// library - wins where it takes the arguments, as kotlinc resolves an implicit receiver (#4301). Where nothing else
  /// has the name, the call reaches the receiver in its turn; one the library has and the subset lacks is refused.
  /// </summary>
  private bool ReceiverTakes(string name, KCall call, IrType? expected) {
    if (this.Implicit(name, call) is not { } through || this._extended is { } extended && this.MethodsOf(extended, name) is not null
      || !this.Containers.Any(container => this.MethodsOf(container, name) is not null || container.Functions.ContainsKey(name) || container.Generics.ContainsKey(name)))
      return false;

    // Asked again of a call inside another's arguments, whose own question lowered them: answered once, the cost stays linear.
    if (!this._receiverTakes.TryGetValue(call, out var takes))
      this._receiverTakes[call] = takes = this.Lowers(() => this.Method(through, call with { Callee = through }, expected));

    return takes || !this.LibraryHas(name, call) ? takes
      : throw Refuse(KotlinFrontend.Function, call, $"the function '{name}' of {this.An(new IrLocalRef(this._this!))}, which wins over the one declared around the extension, is outside the imported subset");
  }

  /// <summary>Whether the library has a function of a name for the receiver of an extension that takes as many arguments as a call gives.</summary>
  private bool LibraryHas(string name, KCall call) {
    var count = call.Arguments.Count + (call.Trailing is null ? 0 : 1);
    return new[] { _anyFunctions, this.LibraryNames(this._this!)?.Functions }.Any(table => table is not null && table.TryGetValue(name, out var takes) && count >= takes.Least && count <= takes.Most);
  }

  /// <summary>The answers of <see cref="ReceiverTakes"/> in the function being lowered, by the call.</summary>
  private readonly Dictionary<KCall, bool> _receiverTakes = new(ReferenceEqualityComparer.Instance);

  /// <summary>A name in the body of an extension that its receiver has, though a class, an object or the file around it has a property of the name (#4301); <see langword="null"/> for any other.</summary>
  private KMember? ReceiverHas(KName name) {
    if (this.Implicit(name.Name, name) is not { } through || this._extended is { } extended && MemberOf(extended, name.Name) is not null || !this.IsValueName(name.Name))
      return null;

    // One the library has and the subset lacks is refused where it is read.
    return this.LibraryNames(this._this!)?.Properties.Contains(name.Name) == true || this.Lowers(() => this.Member(through)) ? through : null;
  }

  /// <summary>Whether an expression lowers, tried and forgotten.</summary>
  private bool Lowers(Func<IrExpr> expression) {
    try {
      this.Probe(expression);
      return true;
    } catch (KotlinRefusal) {
      return false;
    }
  }

  /// <summary>
  /// An extension function, or the getter of an extension property, of the file or an object: a
  /// function of the module that takes the receiver first. It is resolved by the declared type of the
  /// receiver, never dispatched, and a member of the same name wins over it.
  /// </summary>
  private void DeclareExtension(KFunction function, Container container, Dictionary<string, List<Signature>> table, IReadOnlyList<IrType> parameters, IrType? result, Container? dispatch = null) {
    var receiver = this.TypeOf(function.Receiver!);
    if (!table.TryGetValue(function.Name, out var overloads))
      table[function.Name] = overloads = [];

    // Those of a class or an object are its own: another or the file may declare the same (#4301, #4519).
    if (overloads.Any(other => other.Receiver == receiver && other.Parameters.SequenceEqual(parameters) && ReferenceEquals(other.Owner, container)))
      throw Refuse(KotlinFrontend.Function, function, $"the extension '{function.Receiver!.Name}.{function.Name}' is declared twice with the same parameters");

    // An instantiation of a generic class is named as the class, not by its type Box<i32>, which no target takes as a name.
    var owner = container.GenericName ?? container.Type?.Name ?? (ReferenceEquals(container, this._file) ? null : container.Name);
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

  /// <summary>
  /// The extensions of a name that take a receiver of a type - its own type, a nullable form of it, or a class or
  /// interface it derives from - and that the body being lowered reaches: those of the innermost class, object or file
  /// around it first, one an import names before those of the file, and of one of them the one of the nearest type.
  /// </summary>
  private List<Signature>? ExtensionsOf(Dictionary<string, List<Signature>> table, IrType type, string name) {
    if (!table.TryGetValue(name, out var overloads))
      return null;

    var lineage = this.ContainerOf(type)?.Supers.ToList() ?? [];
    int Distance(IrType receiver) {
      var step = receiver.IsOptional ? 1 : 0;
      var held = receiver.IsOptional ? receiver.Underlying! : receiver;
      return receiver == type || held == type ? step : this.ContainerOf(held) is { } extended && lineage.IndexOf(extended) is >= 0 and var at ? 2 * at + step : -1;
    }

    var around = this.Containers.ToList();
    int Level(Signature signature) => signature.Dispatch is { } dispatch && this.Receivers.Any(builder => builder.IsAny && this.ContainerOf(builder.Collection!.Type)?.Supers.Contains(dispatch) == true) ? -1 : around.FindIndex(container => container.Supers.Contains(signature.Owner)) is >= 0 and var at ? ReferenceEquals(around[at], this._file) ? at + 1 : at : around.Count - 1;

    var fitting = overloads.Where(signature => Distance(signature.Receiver!) >= 0 && this.Reaches(signature)).OrderBy(Level).ThenBy(signature => Distance(signature.Receiver!)).ToList();
    return fitting.Count > 0 ? fitting : null;
  }

  /// <summary><c>receiver.f(…)</c> as a call of an extension function; <see langword="null"/> where none of the name fits the receiver or a member or a function of the library takes the call.</summary>
  private IrExpr? ExtensionCall(IrExpr receiver, KMember member, KCall call)
    => this.DeclaredExtension(receiver.Type, member.Name, call) is { } extensions ? this.UserCall(member.Name, extensions, call, receiver) : null;

  /// <summary><c>receiver.p</c> as a read of an extension property; <see langword="null"/> where none of the name fits the receiver.</summary>
  private IrExpr? ExtensionRead(IrExpr receiver, KMember member)
    => !IsLibraryMember(receiver.Type, member.Name) && this.ExtensionsOf(this._extensionProperties, receiver.Type, member.Name) is [var getter, ..]
      ? this.Invoke(getter, receiver, [], member)
      : null;

  /// <summary>
  /// A name the body of an extension sees through its receiver where nothing else declares it:
  /// <c>length</c> in <c>fun String.f() = length</c>, another extension of the receiver's type;
  /// <see langword="null"/> outside such a body.
  /// </summary>
  private KMember? Implicit(string name, KNode at)
    // Inside buildString or a scope function this is their receiver; the extension's is then meant by a name of its own.
    => this._extending && this._this is not null ? new KMember(new KName(this._builders.Count == 0 ? "this" : ExtensionReceiver) { At = at.At }, name, false) { At = at.At } : null;

  /// <summary>The name of the receiver of an extension where <c>this</c> is another's.</summary>
  private const string ExtensionReceiver = "#this";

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
