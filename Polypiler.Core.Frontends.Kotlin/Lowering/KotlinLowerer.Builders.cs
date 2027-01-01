using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.Kotlin.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Kotlin.Lowering;

/// <summary>
/// <c>buildList { … }</c>, <c>buildSet { … }</c> and <c>buildMap { … }</c> (#2835): a new list, set or map in the
/// order of insertion, which the lambda fills through its implicit receiver, inlined where the call stands. In the
/// lambda an unqualified member of the receiver - <c>add</c>, <c>addAll</c>, <c>put</c>, <c>putAll</c>, <c>remove</c>,
/// <c>size</c>, <c>isEmpty()</c> … - and <c>this.</c> and <c>this@buildList.</c> name the builder before any outer
/// function or property of that name; a variable of the lambda or its function still hides it. The element type
/// is the call's type arguments, else the expected type's, else that of the first <c>add</c>, <c>addAll</c> or
/// <c>put</c>. The result is the builder itself: Kotlin's is a read-only view of it, which no translation writes
/// through since kotlinc refuses a write to a <c>List</c>. The builder as a value of its own, which could escape the
/// lambda and write the result later, is refused.
/// </summary>
internal sealed partial class KotlinLowerer {

  #region Builders

  /// <summary>
  /// An implicit receiver of a builder's lambda: the label of its <c>this</c>, the kind of collection, its local and
  /// the hidden name a local function of the lambda captures it by; while the lambda is lowered to find out its
  /// element types, no local and the types the first value gave.
  /// </summary>
  private sealed class Builder(string label, IrTypeKind kind, IrLocal? collection, string hidden = "") {
    public string Label { get; } = label;
    public IrTypeKind Kind { get; } = kind;
    public IrLocal? Collection { get; } = collection;
    public string Hidden { get; } = hidden;
    public (IrType? Key, IrType? Value) Found { get; set; }

    /// <summary>The kind of a receiver of a type without tables of its own (#3145), whose members its type tells.</summary>
    public const IrTypeKind Any = IrTypeKind.Void;

    /// <summary>Whether it is a receiver of such a type.</summary>
    public bool IsAny => this.Kind == Any;
  }

  /// <summary>The first value a builder's lambda adds or puts, found while its element types are not known: the lowering stops there.</summary>
  private sealed class BuilderFound : Exception;

  /// <summary>The builders whose lambdas are being lowered, the innermost last.</summary>
  private readonly List<Builder> _builders = [];

  /// <summary>The members of a builder's receiver a name in its lambda may call without <c>this.</c>.</summary>
  private static readonly HashSet<string> _builderMembers = new(System.StringComparer.Ordinal) {
    "add", "addAll", "put", "putIfAbsent", "putAll", "remove", "removeAt", "contains", "containsKey", "get", "set", "isEmpty", "isNotEmpty", "clear", "indexOf",
    "first", "last", "firstOrNull", "lastOrNull", "getOrNull", "getOrDefault", "getValue"
  };

  /// <summary>The kind of collection a builder function makes; <see langword="null"/> for any other name.</summary>
  private static IrTypeKind? BuilderKind(string name) => name switch {
    "buildList" => IrTypeKind.List,
    "buildSet" => IrTypeKind.Set,
    "buildMap" => IrTypeKind.Map,
    _ => null
  };

  /// <summary>
  /// <c>buildList { … }</c>, <c>buildList(capacity) { … }</c> and the same of sets and maps: the collection the
  /// lambda filled; <see langword="null"/> where the call is none of them.
  /// </summary>
  private IrExpr? Built(string name, KCall call, IrType? expected) {
    if (BuilderKind(name) is not { } kind || LambdaOf(call) is not { } lambda)
      return null;

    var others = call.Trailing is null ? call.Arguments.Take(call.Arguments.Count - 1).ToList() : call.Arguments.ToList();
    if (others.Count > 1 || others.Any(argument => argument is KNamedArgument or KSpread or KLambda) || lambda.Parameters.Count > 0)
      throw Refuse(KotlinFrontend.Function, call, $"{name} with these arguments is outside the imported subset: it takes a capacity and a lambda without parameters");

    var label = lambda.Label ?? name;
    this.RefuseEscapedBuilder(name, lambda);

    var type = this.Checked(this.BuilderType(name, kind, call, lambda, expected), call);
    var capacity = others.Count == 1 ? this.Coerce(this.Value(this.Expression(others[0], IrType.I32)), IrType.I32, others[0]) : null;
    var builder = this.NewLocal("builder", type);
    var statements = new List<IrStmt>();
    var saved = this._pending.ToList();
    this._pending.Clear();
    if (capacity is not null) {
      // The builders of the standard library refuse a negative capacity before the lambda runs.
      var size = this.Once(capacity, "capacity");
      statements.AddRange(this._pending);
      this._pending.Clear();
      statements.Add(new IrIf(new IrBinary(IrBinaryOp.Less, size, Integer(0)), new IrBlock([
        new IrThrow(this.NewException(IrExceptionClass.ArgumentException, "capacity must be non-negative."))
      ]), null));
    }

    statements.Add(new IrDeclare(builder, new IrCollection(kind switch { IrTypeKind.List => IrCollectionOp.ListNew, IrTypeKind.Set => IrCollectionOp.SetNew, _ => IrCollectionOp.MapNew }, type, [])));
    var hidden = $"{HiddenMark}builder{++this._hiddenNames}";
    this.Scope.Add(hidden, new Variable(builder, false));
    this._builders.Add(new Builder(label, kind, builder, hidden));
    try {
      this.Inline(lambda, name, [], IrType.Void, statements);
    } finally {
      this._builders.RemoveAt(this._builders.Count - 1);
    }

    this.Restore(saved, statements);
    return new IrLocalRef(builder);
  }

  /// <summary>The receiver of a builder's lambda as a value of its own, which could write the built collection or text later: refused.</summary>
  private void RefuseEscapedBuilder(string name, KLambda lambda) {
    var label = lambda.Label ?? name;
    var escaped = KotlinAstWalker.Descendants(lambda).FirstOrDefault(pair => pair.Node is KName { Name: var self } && (self == "this" || self == "this@" + label)
      && !(pair.Parent is KMember member && ReferenceEquals(member.Receiver, pair.Node)) && !(pair.Parent is KIndex index && ReferenceEquals(index.Receiver, pair.Node))
      && !InNestedBuilder(lambda, pair.Node, self));
    if (escaped.Node is not null)
      throw Refuse(KotlinFrontend.Function, escaped.Node, $"the receiver of {name} as a value, which could write the built collection later, is outside the imported subset");
  }

  /// <summary>Whether a node of a builder's lambda lies in the lambda of a builder nested in it that <paramref name="self"/> - <c>this</c> or <c>this@label</c> - names instead.</summary>
  private static bool InNestedBuilder(KLambda lambda, KNode node, string self)
    => KotlinAstWalker.Descendants(lambda).Any(pair => pair.Node is KCall { Callee: KName { Name: var inner } } nested && (BuilderKind(inner) is not null || inner == "buildString")
      && LambdaOf(nested) is { } nestedLambda && (self == "this" || self == "this@" + (nestedLambda.Label ?? inner))
      && KotlinAstWalker.Descendants(nestedLambda).Any(descendant => ReferenceEquals(descendant.Node, node)));

  /// <summary>The type of the collection a builder makes: of its type arguments, of the expected type, else of the first value the lambda adds or puts.</summary>
  private IrType BuilderType(string name, IrTypeKind kind, KCall call, KLambda lambda, IrType? expected) {
    var element = this.ElementWanted(call, expected, kind);
    var value = kind == IrTypeKind.Map ? this.ElementWanted(call, expected, kind, 1) : null;
    if (element is null || kind == IrTypeKind.Map && value is null) {
      var (key, item) = this.FirstAdded(name, kind, lambda);
      element ??= key;
      value ??= item;
    }

    if (element is null || kind == IrTypeKind.Map && value is null)
      throw Refuse(KotlinFrontend.Type, call, $"the type of the elements of {name} is not known here: give the call its type arguments or the variable its type");

    return kind switch {
      IrTypeKind.List => IrType.List(element),
      IrTypeKind.Set => IrType.Set(element, MapOrder.Insertion),
      _ => IrType.Map(element, value!, MapOrder.Insertion)
    };
  }

  /// <summary>
  /// The types of the first value a builder's lambda adds - <c>add(x)</c>, <c>addAll(xs)</c> - or puts - <c>put(k, v)</c>,
  /// <c>putAll(m)</c>: the lambda lowered to find out, up to that call, its other members on the builder of no elements.
  /// </summary>
  private (IrType? Key, IrType? Value) FirstAdded(string name, IrTypeKind kind, KLambda lambda) {
    var discovering = new Builder(lambda.Label ?? name, kind, null);
    var (builders, lambdas, loops) = (this._builders.Count, this._lambdas.Count, this._loops.Count);
    this._builders.Add(discovering);
    try {
      // A local function of the lambda that adds, add(x) inside fun add(a, b), is lowered first, its parameters unknown values.
      foreach (var function in KotlinAstWalker.Descendants(lambda).Select(pair => pair.Node).OfType<KLocalFunction>().Select(local => local.Function)) {
        try {
          this.Probe(() => {
            IReadOnlyList<KStatement> body = function.Body is { } block ? block.Statements : [new KExpressionStatement(function.Expression!) { At = function.Expression!.At }];
            this.Inline(new KLambda(function.Parameters, body) { At = function.At }, function.Name,
              [.. function.Parameters.Select(parameter => (IrExpr)new IrLocalRef(this.NewLocal(parameter.Name, this.ParameterType(parameter))))], IrType.Void, []);
            return 0;
          });
        } catch (KotlinRefusal) {
        }
      }

      this.Probe(() => {
        this.Inline(lambda, name, [], IrType.Void, []);
        return 0;
      });
    } catch (BuilderFound) {
    } catch (KotlinRefusal) {
    } finally {
      // The lowering stopped anywhere: the builders, lambdas and loops it entered end with it.
      this._builders.RemoveRange(builders, this._builders.Count - builders);
      this._lambdas.RemoveRange(lambdas, this._lambdas.Count - lambdas);
      this._loops.RemoveRange(loops, this._loops.Count - loops);
    }

    return discovering.Found;
  }

  /// <summary>A member of the builder while its element types are found out: the types of the first value added or put, else a stand-in of the member's type.</summary>
  private IrExpr Discovered(Builder builder, string name, KCall call) {
    IrType Probed(KExpression argument) => this.Value(this.Expression(argument, null)).Type;
    var map = builder.Kind == IrTypeKind.Map;
    switch (name, call.Arguments.Count) {
      case ("add", 1) when !map:
        builder.Found = (Probed(call.Arguments[0]), null);
        throw new BuilderFound();
      case ("addAll", 1) when !map && Probed(call.Arguments[0]) is { IsCollection: true, Element: { } element } source && !source.IsMap():
        builder.Found = (element, null);
        throw new BuilderFound();
      case ("put" or "putIfAbsent", 2) when map:
        builder.Found = (Probed(call.Arguments[0]), Probed(call.Arguments[1]));
        throw new BuilderFound();
      case ("putAll", 1) when map && Probed(call.Arguments[0]) is { Key: { } key, Element: { } value } source && source.IsMap():
        builder.Found = (key, value);
        throw new BuilderFound();
      case ("isEmpty" or "isNotEmpty" or "contains" or "containsKey" or "remove", _):
        return new IrConst(IrType.Bool, 0);
      default:
        throw Refuse(KotlinFrontend.Type, call, $"the member '{name}' of a builder whose elements are not known");
    }
  }

  /// <summary>Whether <c>x()</c> may call a variable of a type: a function or an object, which may have an <c>invoke</c>. Beside a number, a text or an array of the name the call is the receiver's (#4409).</summary>
  private static bool MayBeCalled(IrType type) => (type.IsOptional ? type.Underlying! : type) is { IsFunction: true } or { IsObject: true };

  /// <summary>An unqualified call in a builder's lambda of a member of its receiver: the member on the innermost builder; <see langword="null"/> where it is none or a variable hides it.</summary>
  private IrExpr? BuilderCall(string name, KCall call) {
    if (this.CallOfReceiver(name, call) is { } through)
      return this.Call(through, null);

    var receivers = this.Receivers;
    if (receivers.Count == 0 || !(AnyReceiverMember(name) || receivers.Any(builder => this.LacksFunction(builder, name, call))) || this.Scope.Find(name) is { Local.Type: var type } && MayBeCalled(type))
      return null;

    // The innermost builder that has the member: append in a buildList inside a buildString is the text's (#3395);
    // toString() and hashCode(), which every receiver has, the innermost's alone (#3760). A member the subset lacks is
    // refused, since a receiver further out or a declaration of the file would be another function.
    var builder = OfEveryObject(name)
      ? receivers[^1] is { Kind: IrTypeKind.Object or IrTypeKind.String } innermost ? innermost : null
      : receivers.LastOrDefault(builder => this.MembersOf(builder).Contains(name) || this.LacksFunction(builder, name, call));
    if (builder is null)
      return null;

    if (!OfEveryObject(name) && !this.MembersOf(builder).Contains(name))
      throw this.IsPropertiesReceiver(builder) ? JavaPropertiesMemberRefused(call, name)
        : this.IsBufferReceiver(builder) ? JavaNioMemberRefused(call, "ByteBuffer", name)
        : builder.Kind == IrTypeKind.Object ? JavaFileMemberRefused(call, name)
        : StringBuilderMemberRefused(call, name);

    if (this.IsPropertiesReceiver(builder))
      return this.JavaPropertiesCall(new IrLocalRef(this.LocalOf(builder)!), new KMember(new KName("this") { At = call.At }, name, false) { At = call.At }, call)
        ?? throw JavaPropertiesMemberRefused(call, name);

    if (this.IsBufferReceiver(builder))
      return this.ByteBufferCall(new IrLocalRef(this.LocalOf(builder)!), new KMember(new KName("this") { At = call.At }, name, false) { At = call.At }, call)
        ?? throw JavaNioMemberRefused(call, "ByteBuffer", name);

    if (builder.Kind == IrTypeKind.Object)
      return this.JavaFileCall(new IrLocalRef(this.LocalOf(builder)!), new KMember(new KName("this") { At = call.At }, name, false) { At = call.At }, call)
        ?? throw JavaFileMemberRefused(call, name);

    if (builder.Kind == IrTypeKind.String)
      return this.StringBuilderCall(new IrLocalRef(this.LocalOf(builder)!), new KMember(new KName("this") { At = call.At }, name, false) { At = call.At }, call)
        ?? throw StringBuilderMemberRefused(call, name);

    return this.LocalOf(builder) is { } collection
      ? this.CollectionMethod(name, new IrLocalRef(collection), [.. call.Arguments, .. call.Trailing is { } trailing ? [trailing] : (KExpression[])[]], call)
      : this.Discovered(builder, name, call);
  }

  /// <summary>A name in a builder's lambda: <c>size</c> of the innermost builder, <c>this</c> or <c>this@label</c> of the builder so named; <see langword="null"/> for any other.</summary>
  private IrExpr? BuilderName(KName name) {
    var receivers = this.Receivers;
    if (receivers.Count == 0)
      return null;

    if (this.PropertyOfReceiver(name, name.Name) is { } through)
      return this.Member(through);

    if (name.Name == "length" && receivers.LastOrDefault(builder => builder.Kind == IrTypeKind.String) is { } text)
      return new IrIntrinsic(IrIntrinsicOp.StrLength, IrType.I32, [this.TextOf(new IrLocalRef(this.LocalOf(text)!))]);

    if (this.FileReceiverProperty(name) is { } property)
      return property;

    if (this.BufferReceiverProperty(name) is { } value)
      return value;

    if (_lackingFileProperties.Contains(name.Name) && receivers.Any(this.IsFileReceiver))
      throw JavaFileMemberRefused(name, name.Name);

    if (_lackingPropertiesProperties.Contains(name.Name) && receivers.Any(this.IsPropertiesReceiver))
      throw JavaPropertiesMemberRefused(name, name.Name);

    if (_lackingTextProperties.Contains(name.Name) && receivers.Any(builder => builder.Kind == IrTypeKind.String))
      throw StringBuilderMemberRefused(name, name.Name);

    // size of the innermost collection or properties (#4032); a file and a text have none.
    var builder = name.Name == "size" ? receivers.LastOrDefault(builder => builder.Kind is not (IrTypeKind.String or IrTypeKind.Object or Builder.Any) || this.IsPropertiesReceiver(builder)) : this.ThisBuilder(name);
    return builder switch {
      null => null,
      _ when name.Name == "size" && this.IsPropertiesReceiver(builder) => this.JavaPropertiesProperty(new IrLocalRef(this.LocalOf(builder)!), new KMember(new KName("this") { At = name.At }, "size", false) { At = name.At }),
      { Collection: not null } => name.Name == "size" ? Count(new IrLocalRef(this.LocalOf(builder)!)) : new IrLocalRef(this.LocalOf(builder)!),
      _ when name.Name == "size" => new IrConst(IrType.I32, 0),
      _ => throw Refuse(KotlinFrontend.Type, name, "the receiver of a builder whose elements are not known")
    };
  }

  /// <summary>The local of a builder: its own, or in a local function of its lambda the parameter it is captured as; <see langword="null"/> while its element types are found out.</summary>
  private IrLocal? LocalOf(Builder builder) => builder.Collection is null ? null : this.Scope.Find(builder.Hidden)?.Local ?? builder.Collection;

  /// <summary>Whether a local function of a builder's lambda uses the builder: a member of it without a receiver, <c>this</c> or <c>size</c>.</summary>
  private bool UsesBuilder(KFunction function) => this._builders.Count > 0 && (this._builders.Any(builder => builder.IsAny) || KotlinAstWalker.Descendants(function).Any(pair => pair.Node switch {
    KCall { Callee: KName { Name: var called } } => AnyReceiverMember(called),
    KName { Name: var used } => used is "this" or "size" or "length" || _fileReceiverProperties.Contains(used) || _bufferReceiverProperties.Contains(used) || used.StartsWith("this@", StringComparison.Ordinal),
    _ => false
  }));

  /// <summary>Whether a call of a local function's name, in a builder's lambda, is the builder's member of that name instead: the local function takes another number of arguments.</summary>
  private bool BuilderOverload(string name, LocalFunction local, KCall call)
    => this._builders.Count > 0 && (AnyReceiverMember(name) || this.CallOfReceiver(name, call) is not null)
      && local.Signature.Parameters.Count - local.Captures.Count != call.Arguments.Count + (call.Trailing is null ? 0 : 1);

  /// <summary>The builder <c>this</c> or <c>this@label</c> names in a builder's lambda: the innermost, or the innermost of the label; <see langword="null"/> where it names none.</summary>
  private Builder? ThisBuilder(KName name) => this.Receivers is not { Count: > 0 } receivers ? null
    : name.Name == "this" ? receivers[^1]
    : receivers.LastOrDefault(builder => name.Name == "this@" + builder.Label);

  /// <summary><c>this.add(x)</c> and the other members of a builder through <c>this</c> while its element types are found out.</summary>
  private IrExpr? DiscoveredThrough(KMember member, KCall call)
    => member is { Safe: false, Receiver: KName self } && this.Scope.Find(self.Name) is null && this.ThisBuilder(self) is { Collection: null } builder
      ? this.Discovered(builder, member.Name, call)
      : null;

  #endregion

}
