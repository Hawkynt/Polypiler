using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>What a module does with the container or the string of a place.</summary>
[Flags]
internal enum CppUse {

  /// <summary>Nothing that needs another form than the value itself.</summary>
  None = 0,

  /// <summary>It may be <c>null</c>.</summary>
  Null = 1,

  /// <summary>Its identity is observed: two references are compared, or an optional holds it.</summary>
  Identity = 2,

  /// <summary>A second name of it exists while the first one is still used.</summary>
  Copied = 4,

  /// <summary>It is written in place, or a view of its storage is taken.</summary>
  Written = 8,

  /// <summary>A field, a global, an element or a variable a closure captures is passed to a function by reference.</summary>
  Lent = 16,

  /// <summary>A field, a global, an element or a variable a closure captures is given another container after it was made.</summary>
  Replaced = 32,

  /// <summary>The argument of the call that passes it is written in place, by whomever (#4585).</summary>
  Changed = 64

}

/// <summary>
/// The C++ form of the values of one type in the places they flow between (#3206): a container - an
/// array, a list, a map or a set - is a value where it has one name at a time, and a
/// <c>std::shared_ptr</c> where the difference could be seen; a string is a <c>std::optional</c> where it
/// may be <c>null</c>. A form has a part for each type its type is made of, so an array of arrays has
/// the form of its rows. Forms of containers that flow into each other are united and are one from then on.
/// </summary>
internal sealed class CppForm {

  private readonly CppForm?[] _parts;
  private readonly List<CppForm> _flows = [];
  private readonly bool _isContainer;
  private readonly bool _isString;
  private CppForm? _united;
  private CppUse _uses;
  private int? _length;

  private CppForm(IrType type) {
    this.Type = type;
    this._isContainer = IsContainer(type);
    this._isString = IsText(type);
    this._parts = [.. Parts(type).Select(Of)];
    // An optional of a container is the shared pointer of the container itself.
    if (type.IsOptional && this._parts[0] is { _isContainer: true } held)
      held.Mark(CppUse.Identity);
  }

  /// <summary>The type the form was made for.</summary>
  public IrType Type { get; }

  /// <summary>Whether values of a type are containers, which C++ holds by value and the IR by reference.</summary>
  public static bool IsContainer(IrType type) => type.Kind is IrTypeKind.Array or IrTypeKind.List or IrTypeKind.Map or IrTypeKind.Set;

  /// <summary>Whether a type is the string of the IR, whatever it stands for in the source.</summary>
  public static bool IsText(IrType type) => type.Representation == IrType.String;

  /// <summary>A form of its own for values of a type; <see langword="null"/> where the type holds no container and no string.</summary>
  public static CppForm? Of(IrType type) => IsTracked(type) ? new(type) : null;

  private static bool IsTracked(IrType type) => IsContainer(type) || IsText(type) || Parts(type).Any(IsTracked);

  private static IReadOnlyList<IrType> Parts(IrType type) => type.Kind switch {
    IrTypeKind.Map => [type.Element!, type.Key!],
    IrTypeKind.Array or IrTypeKind.List or IrTypeKind.Set or IrTypeKind.Sequence or IrTypeKind.Async => [type.Element!],
    IrTypeKind.Optional => [type.Underlying!],
    IrTypeKind.Function => [type.Signature!.Result, .. type.Signature.Parameters],
    IrTypeKind.Union => type.UnionType!.Members,
    _ => []
  };

  private CppForm Root {
    get {
      var root = this;
      while (root._united is { } next)
        root = next;
      if (!ReferenceEquals(root, this))
        this._united = root;
      return root;
    }
  }

  /// <summary>The form that stands for all forms united with this one.</summary>
  public CppForm Whole => this.Root;

  /// <summary>
  /// The number of elements of a container that is a <c>std::array</c> in the frame of a function (<see cref="CppFrameArrays"/>);
  /// <see langword="null"/> for any other one.
  /// </summary>
  public int? Length => this.Root._length;

  /// <summary>Makes a container a <c>std::array</c>.</summary>
  /// <param name="length">The number of its elements.</param>
  public void Fix(int length) => this.Root._length = length;

  /// <summary>The form of the elements, of what an optional holds, or of the result of a function value.</summary>
  public CppForm? Element => this.Part(0);

  /// <summary>The form of the keys of a map.</summary>
  public CppForm? Key => this.Part(1);

  /// <summary>The form of a part by its number: a member of a union, or a parameter of a function value counted from 1.</summary>
  public CppForm? Part(int index) => this.Root._parts.ElementAtOrDefault(index);

  /// <summary>Whether the value may be <c>null</c>.</summary>
  public bool MayBeNull => this.Has(CppUse.Null);

  /// <summary>Whether a container is held by a <c>std::shared_ptr</c>.</summary>
  public bool IsShared => this.Root is { _isContainer: true } form && AreShared([form]);

  /// <summary>Whether containers would be held by a <c>std::shared_ptr</c> if they had one form.</summary>
  /// <param name="forms">The forms of the containers.</param>
  public static bool AreShared(IEnumerable<CppForm> forms) {
    var uses = forms.Aggregate(CppUse.None, (all, form) => all | form.Root._uses);
    return (uses & (CppUse.Null | CppUse.Identity)) != 0 || uses.HasFlag(CppUse.Copied | CppUse.Written) || uses.HasFlag(CppUse.Lent | CppUse.Replaced);
  }

  /// <summary>Whether a string is held by a <c>std::optional</c>.</summary>
  public bool IsOptionalText => this.Root._isString && this.MayBeNull;

  /// <summary>Whether a container is written in place, or a view of its storage is taken.</summary>
  public bool IsWritten => this.Has(CppUse.Written);

  /// <summary>Whether the container a parameter names is written in place somewhere else.</summary>
  public bool IsChanged => this.Has(CppUse.Changed);

  /// <summary>Whether a second name of a container exists while the first one is still used.</summary>
  public bool IsCopied => this.Has(CppUse.Copied);

  private bool Has(CppUse use) => (this.Root._uses & use) != 0;

  /// <summary>Records what is done with the value.</summary>
  /// <returns>Whether that was not known.</returns>
  public bool Mark(CppUse use) {
    var root = this.Root;
    var known = root._uses;
    root._uses |= use;
    return root._uses != known;
  }

  /// <summary>Records a use of the container the value is, or of those it holds where it is none.</summary>
  /// <returns>Whether that was not known.</returns>
  public bool MarkContainers(CppUse use) {
    if (this.Root._isContainer)
      return this.Mark(use);

    var changed = false;
    foreach (var part in this.Root._parts)
      changed |= part is not null && part.MarkContainers(use);
    return changed;
  }

  /// <summary>
  /// The value flows into a place: a string takes its <c>null</c> along, a container is the same one in
  /// both places from then on.
  /// </summary>
  public void FlowInto(CppForm place) {
    if (this.Root._isString)
      this.Root._flows.Add(place);
    else
      this.Unite(place);
  }

  /// <summary>Makes two forms one.</summary>
  public void Unite(CppForm other) {
    var (left, right) = (this.Root, other.Root);
    if (ReferenceEquals(left, right))
      return;

    right._united = left;
    left._uses |= right._uses;
    left._flows.AddRange(right._flows);
    UniteParts(left, right);
  }

  /// <summary>Makes the parts of two forms one, and leaves the forms themselves apart.</summary>
  public void UniteParts(CppForm other) => UniteParts(this.Root, other.Root);

  private static void UniteParts(CppForm left, CppForm right) {
    for (var index = 0; index < left._parts.Length && index < right._parts.Length; ++index)
      if (left._parts[index] is { } part && right._parts[index] is { } same)
        part.Unite(same);
  }

  /// <summary>Carries what is known of the value on: a string its <c>null</c> to where it flows, a container copied by value its second name to its elements.</summary>
  /// <returns>Whether anything was not known.</returns>
  public bool Settle() {
    var changed = false;
    if (this.IsOptionalText)
      foreach (var place in this.Root._flows)
        changed |= place.Mark(CppUse.Null);

    if (this.Has(CppUse.Copied) && this.Root._isContainer && !this.IsShared)
      foreach (var part in this.Root._parts)
        changed |= part is not null && part.MarkContainers(CppUse.Copied);

    return changed;
  }

  /// <summary>The forms a string flows into.</summary>
  public IEnumerable<CppForm> Targets => this.Root._flows.Select(place => place.Root);

  /// <summary>The form and those of its parts.</summary>
  public IEnumerable<CppForm> All => this.Root._parts.OfType<CppForm>().SelectMany(part => part.All).Prepend(this.Root);

}
