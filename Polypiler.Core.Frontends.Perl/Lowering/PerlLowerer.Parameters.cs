using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.Perl.Ast;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Perl.Lowering;

/// <summary>
/// Parameters whose kind their sub's body proves (#1595, ADR 0300: static or shape first, a variant
/// last): a scalar parameter without a contract that the body dereferences as an array -
/// <c>$p-&gt;[i]</c>, <c>@$p</c>, <c>$#$p</c>, <c>$$p[i]</c> - is an array reference, a list, rather
/// than a scalar of any kind, which cannot hold one; one it dereferences as a hash - <c>$p-&gt;{k}</c>,
/// <c>%$p</c> - is a hash reference, a map from strings. Its element type is what the file's callers
/// pass (<see cref="PerlArgumentTypes"/>), and a scalar of any kind where nothing says more.
/// </summary>
internal sealed partial class PerlLowerer {

  /// <summary>The types the callers pass, which the first lowering found; <see langword="null"/> during the first lowering.</summary>
  private PerlArgumentTypes? _callers;

  /// <summary>The arrays that hold scalars of any kind from their declaration on, as an earlier run of the lowering found (#1977).</summary>
  private HashSet<PerlLexical> _widened = [];

  /// <summary>The array- and hash-reference parameters of subs the file calls, whose callers decide their element type: the kind each takes.</summary>
  private readonly Dictionary<(string Key, int Index), IrTypeKind> _pending = [];

  /// <summary>
  /// The types the calls pass to <see cref="_pending"/> parameters, as the lowering meets them: a list or
  /// a hash where the call passes the parameter's kind, a scalar of any kind for anything else.
  /// </summary>
  private readonly Dictionary<(string Key, int Index), List<IrType>> _passed = [];

  /// <summary>The parameter each copy of a sub is made for, by the copy's package and name.</summary>
  private readonly Dictionary<(string Package, string Name), (int Index, IrType Type)> _copyParameters = [];

  /// <summary>The sub each copy is made of, by the copy's package and name.</summary>
  private readonly Dictionary<(string Package, string Name), string> _copyOf = [];

  /// <summary>The name of the sub a copy is made of, whose contracts it has; the name itself for any other sub.</summary>
  private string Original(string package, string name) => this._copyOf.GetValueOrDefault((package, name), name);

  /// <summary>The copies of each sub, by its key: the parameter, its type and the copy's key.</summary>
  private readonly Dictionary<string, List<(int Index, IrType Type, string Key)>> _copies = new(StringComparer.Ordinal);

  /// <summary>Registers the copies <see cref="_callers"/> asks of a sub, each under its own name.</summary>
  private void RegisterCopies(string key, string package, string name, PerlSub sub) {
    if (this._callers is null || !this._callers.Copies.TryGetValue(key, out var copies))
      return;
    // A sub only the file calls whose receiver its copies take is called through them alone (#1888).
    if (!this._subs[key].IsPublic && copies.Any(copy => copy.Type.IsObject))
      this._replaced.Add(key);
    foreach (var (index, passed, suffix) in copies) {
      var type = this.Current(passed);
      var copyName = $"{name}__{suffix}";
      var copyKey = package == "main" ? copyName : $"{package}::{copyName}";
      this._subs[copyKey] = (package, copyName, sub, false);
      this._copyParameters[(package, copyName)] = (index, type);
      this._copyOf[(package, copyName)] = name;
      (this._copies.TryGetValue(key, out var list) ? list : this._copies[key] = []).Add((index, type, copyKey));
    }
  }

  /// <summary>
  /// The method receivers (#1888) whose class the first lowering leaves to the callers: their method calls
  /// lower to a placeholder there, and the file is lowered a second time, which types or refuses them.
  /// </summary>
  private readonly HashSet<PerlLexical> _deferredReceivers = new(ReferenceEqualityComparer.Instance);

  /// <summary>Whether the first lowering left a method call to the callers, so that a second lowering must follow.</summary>
  private bool _deferredCalls;

  /// <summary>
  /// The type of a scalar parameter: <paramref name="resolved"/>, unless that is a scalar of any kind and
  /// the body uses the parameter as an array reference. Then it is a list, nested as deep as the body
  /// indexes it, of the element type its callers pass; of scalars of any kind where no caller says more.
  /// A parameter the body calls methods on takes the class (or role) its callers pass (#1888).
  /// </summary>
  private IrType ProvenParameter(PerlSub sub, string package, string name, int index, PerlLexical? lexical, IrType resolved) {
    if (this._copyParameters.TryGetValue((package, name), out var copy) && copy.Index == index)
      return copy.Type;
    if (!resolved.IsVariant || lexical is null)
      return resolved;
    var depth = ArrayReferenceDepth(sub, lexical);
    var type = resolved;
    for (var level = depth; level > 0; --level)
      type = IrType.List(type);
    if (depth == 0)
      if (UsedAsHashReference(sub, lexical))
        type = IrType.Map(IrType.String, resolved, MapOrder.Insertion);
      else if (UsedAsReceiver(sub, lexical) && this.IsCalled(name))
        return this.ReceiverParameter(package, name, index, lexical, resolved);
      else
        return resolved;
    if (!this.IsCalled(name))
      return type;

    var key = package == "main" ? name : $"{package}::{name}";
    if (this._callers is not null && this._callers.Kept.Contains((key, index)))
      return resolved;
    if (this._callers is not null && this._callers.Direct.TryGetValue((key, index), out var passed))
      return passed;
    this._pending[(key, index)] = type.Kind;
    return type;
  }

  /// <summary>
  /// A parameter the body calls methods on (#1888): the class its callers pass, where they agree; a scalar
  /// of any kind where some caller passes anything else. The first lowering records the parameter as
  /// pending, of the kind of objects, and defers its method calls to the second.
  /// </summary>
  private IrType ReceiverParameter(string package, string name, int index, PerlLexical lexical, IrType resolved) {
    var key = package == "main" ? name : $"{package}::{name}";
    if (this._callers is not null && this._callers.Direct.TryGetValue((key, index), out var passed))
      return this.Current(passed);
    if (this._callers is null) {
      this._pending[(key, index)] = IrTypeKind.Object;
      this._deferredReceivers.Add(lexical);
    }
    return resolved;
  }

  /// <summary>
  /// Whether the first lowering passes an object to a receiver parameter whose class the callers decide: the
  /// call is only recorded there, and the second lowering passes the object to the parameter of its class.
  /// </summary>
  private bool DeferredReceiver(string key, int index, IrExpr argument)
    => this._callers is null && argument.Type.IsObject && this._pending.TryGetValue((key, index), out var kind) && kind == IrTypeKind.Object;

  /// <summary>The subs only the file calls whose copies take every call, which are not lowered themselves (#1888).</summary>
  private readonly HashSet<string> _replaced = new(StringComparer.Ordinal);

  /// <summary>
  /// A type the first lowering found, in this lowering's declarations: the class or role of the same name,
  /// which each lowering declares anew; any other type as it is.
  /// </summary>
  private IrType Current(IrType type) {
    if (type.ClassType is { } found && this._classesByPkg.Values.FirstOrDefault(info => info.IrClass.Name == found.Name) is { } info)
      return IrType.Object(info.IrClass);
    if (type.InterfaceType is { } role && this._interfacesByPkg.Values.FirstOrDefault(candidate => candidate.Name == role.Name) is { } current)
      return IrType.Object(current);
    return type;
  }

  /// <summary>Whether a sub's body calls a method on a lexical: <c>$p-&gt;m(...)</c>.</summary>
  private static bool UsedAsReceiver(PerlSub sub, PerlLexical lexical)
    => PerlWalk.Descendants(sub.Body!, intoSubs: false).Any(node => node is PerlMethodCall { Invocant: PerlVariable { Sigil: '$' } variable }
      && ReferenceEquals(variable.Lexical, lexical));

  /// <summary>
  /// The sub a call goes to: the copy made for the list type the call passes, else the sub itself. A list
  /// passed to an array-reference parameter whose element type the callers decide is recorded.
  /// </summary>
  private string CallTarget(string key, IReadOnlyList<IrExpr> arguments) {
    for (var index = 0; index < arguments.Count; ++index)
      if (this._pending.TryGetValue((key, index), out var kind))
        (this._passed.TryGetValue((key, index), out var types) ? types : this._passed[(key, index)] = [])
          .Add(Fits(arguments[index].Type, kind) ? arguments[index].Type : IrType.Variant);
    if (this._copies.TryGetValue(key, out var copies))
      foreach (var (index, type, copyKey) in copies)
        if (index < arguments.Count && arguments[index].Type == type)
          return copyKey;
    return key;
  }

  /// <summary>The index under which the callers' types of a sub's <c>@_</c> list are recorded, apart from those of its parameters.</summary>
  private const int ArgumentListIndex = -1;

  /// <summary>
  /// The type of the <c>@_</c> list of a sub that reads it as a list (#1765), static first: a list of the
  /// one type every caller passes in it, else of scalars of any kind. A copy has the list it is made for.
  /// </summary>
  private IrType ArgumentListType(string package, string name) {
    if (this._copyParameters.TryGetValue((package, name), out var copy) && copy.Index == ArgumentListIndex)
      return copy.Type;
    var mixed = IrType.List(IrType.Variant);
    var key = package == "main" ? name : $"{package}::{name}";
    if (this._callers is not null && this._callers.Kept.Contains((key, ArgumentListIndex)))
      return mixed;
    if (this._callers is not null && this._callers.Direct.TryGetValue((key, ArgumentListIndex), out var passed))
      return passed;
    this._pending[(key, ArgumentListIndex)] = IrTypeKind.List;
    return mixed;
  }

  /// <summary>
  /// The sub a call to one that reads <c>@_</c> as a list goes to: the copy made for the list of the one
  /// type the call passes, else the sub itself. The first lowering records that list, or a scalar of any
  /// kind where the call's arguments are mixed; a call without arguments says nothing.
  /// </summary>
  private string ListCallTarget(string key, IReadOnlyList<IrExpr> arguments) {
    var types = arguments.Select(argument => argument.Type).Distinct().ToArray();
    var passed = types is [var one] && !one.IsVariant ? IrType.List(one) : IrType.Variant;
    if (types.Length > 0 && this._pending.ContainsKey((key, ArgumentListIndex)))
      (this._passed.TryGetValue((key, ArgumentListIndex), out var list) ? list : this._passed[(key, ArgumentListIndex)] = []).Add(passed);
    if (this._copies.TryGetValue(key, out var copies))
      foreach (var (_, type, copyKey) in copies)
        if (type == passed)
          return copyKey;
    return key;
  }

  /// <summary>Whether a parameter of a kind takes what a call passes: a list a list, a hash a hash or a record a hash with fixed keys became.</summary>
  private static bool Fits(IrType passed, IrTypeKind kind) => passed.Kind == kind || kind == IrTypeKind.Map && passed.ClassType is not null;

  /// <summary>
  /// How deep a sub's body dereferences a lexical as nested arrays: 1 for <c>$p-&gt;[i]</c> or
  /// <c>@$p</c>, 2 for <c>$p-&gt;[i]-&gt;[j]</c>, and so on; 0 where it never does.
  /// </summary>
  private static int ArrayReferenceDepth(PerlSub sub, PerlLexical lexical) {
    // The array an aggregate names: the reference it dereferences.
    static PerlExpr Array(PerlExpr aggregate) => aggregate is PerlDeref { Sigil: '@' } deref ? deref.Reference : aggregate;

    // How many array levels below the parameter a reference stands: 1 for the parameter, 2 for $p->[i].
    int Level(PerlExpr expression) => expression switch {
      PerlVariable { Sigil: '$' } variable when ReferenceEquals(variable.Lexical, lexical) => 1,
      PerlElement { Hash: false } element when Level(Array(element.Aggregate)) is > 0 and var level => level + 1,
      _ => 0
    };

    // The depth a use asks of the parameter: indexing or flattening the reference at that level.
    int Depth(PerlExpr expression) => expression switch {
      PerlDeref { Sigil: '@' } deref => Level(deref.Reference),
      PerlElement { Hash: false } element => Level(Array(element.Aggregate)),
      _ => 0
    };

    return PerlWalk.Descendants(sub.Body!, intoSubs: false).OfType<PerlExpr>().Select(Depth).DefaultIfEmpty(0).Max();
  }

  /// <summary>Whether a sub's body dereferences a lexical as a hash: <c>$p-&gt;{k}</c>, <c>%$p</c>, <c>$$p{k}</c>.</summary>
  private static bool UsedAsHashReference(PerlSub sub, PerlLexical lexical) {
    bool Is(PerlExpr expression) => expression is PerlVariable { Sigil: '$' } variable && ReferenceEquals(variable.Lexical, lexical)
      || expression is PerlDeref { Sigil: '%' } deref && Is(deref.Reference);
    return PerlWalk.Descendants(sub.Body!, intoSubs: false).Any(node => node is PerlElement { Hash: true } element && Is(element.Aggregate)
      || node is PerlDeref { Sigil: '%', Reference: var reference } && Is(reference));
  }

  /// <summary>Whether the file calls a sub of this name, so that its callers' arguments, not its body alone, give its parameters' element types.</summary>
  private bool IsCalled(string name)
    => PerlWalk.Descendants(this._document).Any(node => node is PerlCall { Builtin: false } call
      && (call.Name == name || call.Name.EndsWith("::" + name, StringComparison.Ordinal)));

}
