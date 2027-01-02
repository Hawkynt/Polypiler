using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Rust.Emit;

/// <summary>
/// A module with its memories written as arrays (#4920), which <see cref="KeptMemories"/> has shown to be the same: the type
/// <c>memory&lt;T&gt;</c> is <c>T[]</c> everywhere, a memory made of a part of an array a copy of the part, a view of a memory the
/// view of the array. A declaration has its fields once and a type names its declaration, so a class with a memory in a field is
/// declared anew, and so is every class that names one of them. The module given and its declarations stay as they are.
/// </summary>
internal sealed class RetypedMemories {

  private readonly Func<IrExpr, bool> _owned;
  private readonly Dictionary<IrTypeDeclaration, IrClassType> _classes;
  private readonly Dictionary<IrField, IrField> _fields = new(ReferenceEqualityComparer.Instance);
  private readonly Dictionary<IrLocal, IrLocal> _locals = new(ReferenceEqualityComparer.Instance);
  private readonly Dictionary<IrGlobal, IrGlobal> _globals = new(ReferenceEqualityComparer.Instance);

  /// <summary>The reads of the view variables of the function being rewritten.</summary>
  private ILookup<IrLocal, IrLocalRef> _reads = Array.Empty<IrLocalRef>().ToLookup(reference => reference.Local);

  /// <summary>The temporaries of that function whose view stands where they were read.</summary>
  private readonly HashSet<IrLocal> _unbound = new(ReferenceEqualityComparer.Instance);

  private RetypedMemories(IrModule module, Func<IrExpr, bool> owned) {
    this._owned = owned;
    var old = Renewed(module).Cast<IrClassType>().ToList();
    this._classes = old.ToDictionary(type => (IrTypeDeclaration)type, type => new IrClassType(type.Name) {
      IsSealed = type.IsSealed, IsAbstract = type.IsAbstract, IsRecord = type.IsRecord, IsLibrary = type.IsLibrary, IsShape = type.IsShape, Visibility = type.Visibility, Builtin = type.Builtin
    }, (IEqualityComparer<IrTypeDeclaration>)ReferenceEqualityComparer.Instance);
    // The types name the new classes before these have fields, and the globals before they have members.
    foreach (var type in old) {
      var made = this._classes[type];
      foreach (var field in type.Fields)
        this._fields[field] = field with { Type = this.Type(field.Type) };
      made.Define([.. type.Fields.Select(this.Field)]);
      if (type.HasHierarchy)
        made.Inherit(type.Base is { } parent ? this.Class(parent) : null, type.Interfaces);
      if (type.Nesting is { } nesting)
        made.Nest(nesting with { Outer = nesting.Outer is IrClassType outer ? this.Class(outer) : nesting.Outer });
    }

    foreach (var type in old.Where(type => type.HasMembers)) {
      var made = this._classes[type];
      made.DefineMembers(type.Constructors, type.Methods, [.. type.Properties.Select(property => property with { Type = this.Type(property.Type), BackingField = property.BackingField is { } field ? this.Field(field) : null })], [.. type.StaticFields.Select(this.Global)]);
      if (type.Instance is { } instance)
        made.DefineInstance(this.Global(instance));
      if (type.HasValue)
        made.DefineValue(type.Equality, [.. type.EqualityFields.Select(this.Field)], type.Text, type.Hash);
    }
  }

  /// <summary>The module without memories.</summary>
  /// <param name="module">The module, every memory of which an array may stand for.</param>
  /// <param name="owned">Whether a memory of all of an array may take the array itself.</param>
  public static IrModule Run(IrModule module, Func<IrExpr, bool> owned) => new RetypedMemories(module, owned).Module(module);

  /// <summary>Whether a module has a memory anywhere.</summary>
  public static bool Mentioned(IrModule module) => module.Types.Where(type => type.IsDefined).SelectMany(type => type.Fields).Any(field => Mentions(field.Type, null))
    || module.Functions.Any(function => function.Parameters.Concat(function.Locals).Select(local => local.Type).Append(function.ReturnType)
      .Concat(IrTree.Nodes(function.Body).Select(node => node.Type)).Any(type => Mentions(type, null)));

  /// <summary>
  /// Whether its classes can be declared anew: not where an interface, a struct, a global or an instantiation of something generic
  /// names a memory or a class with one, or a type of another kind is nested in such a class.
  /// </summary>
  public static bool CanChange(IrModule module) {
    var classes = Renewed(module);
    bool Names(IrType type) => Mentions(type, classes);
    bool IsInside(IrTypeDeclaration type) => type.Nesting is { Outer: { } outer } && classes.Contains(outer);
    return !module.Globals.Any(global => Mentions(global.Type, null)) && !module.Types.Any(type => type switch {
      IrClassType { Origin: { } origin } made => classes.Contains(made) || origin.TypeArguments.Any(Names),
      IrClassType => false,
      IrInterfaceType shape => shape.Properties.Any(property => Names(property.Type)) || IsInside(shape),
      _ => type.Fields.Any(field => Names(field.Type)) || IsInside(type)
    });
  }

  /// <summary>The classes with a memory in a field, and those that name one of them.</summary>
  private static HashSet<IrTypeDeclaration> Renewed(IrModule module) {
    var all = module.Types.OfType<IrClassType>().ToList();
    var classes = new HashSet<IrTypeDeclaration>(ReferenceEqualityComparer.Instance);
    while (all.Where(type => !classes.Contains(type) && (type.Base is { } parent && classes.Contains(parent) || type.Nesting is { Outer: { } outer } && classes.Contains(outer)
        || type.Fields.Select(field => field.Type).Concat(type.Properties.Select(property => property.Type)).Concat(type.StaticFields.Select(field => field.Type)).Any(named => Mentions(named, classes)))).ToList() is { Count: > 0 } more)
      classes.UnionWith(more);
    return classes;
  }

  /// <summary>Whether a type is or holds a memory, or one of some classes.</summary>
  private static bool Mentions(IrType type, HashSet<IrTypeDeclaration>? classes) => type.IsMemory || classes is not null && type.Declaration is { } declaration && classes.Contains(declaration)
    || new[] { type.Element, type.Key, type.Underlying, type.Signature?.Result }.OfType<IrType>().Concat(type.Signature?.Parameters ?? []).Concat(type.UnionType?.Members ?? []).Any(part => Mentions(part, classes));

  private IrModule Module(IrModule module) => module with {
    Types = [.. module.Types.Select(type => this._classes.TryGetValue(type, out var made) ? made : type)],
    Globals = [.. module.Globals.Select(this.Global)],
    Functions = [.. module.Functions.Select(this.Function)]
  };

  private IrFunction Function(IrFunction function) {
    this._reads = IrTree.Nodes(function.Body).OfType<IrLocalRef>().Where(reference => reference.Type.IsView).ToLookup(reference => reference.Local, (IEqualityComparer<IrLocal>)ReferenceEqualityComparer.Instance);
    this._unbound.Clear();
    var body = this.Block(function.Body);
    return function with {
      ReturnType = this.Type(function.ReturnType),
      Parameters = [.. function.Parameters.Select(this.Local)],
      Locals = [.. function.Locals.Where(local => !this._unbound.Contains(local)).Select(this.Local)],
      Defaults = [.. function.Defaults.Select(this.Value)],
      Origin = function.Origin is { } origin ? origin with { TypeArguments = [.. origin.TypeArguments.Select(this.Type)] } : null,
      Body = this._unbound.Count == 0 ? body : this.Undeclared(body)
    };
  }

  /// <summary>A block without the declarations of the temporaries nothing names any more.</summary>
  private IrBlock Undeclared(IrBlock block) => block with {
    Statements = [.. block.Statements.Where(statement => statement is not IrDeclare { Local: var local } || !this._unbound.Contains(local))
      .Select(statement => statement is IrBlock inner ? this.Undeclared(inner) : IrTree.Blocks(statement) is { Count: > 0 } blocks ? IrTree.With(statement, IrTree.Expressions(statement), [.. blocks.Select(this.Undeclared)]) : statement)]
  };

  private IrClassType Class(IrClassType type) => this._classes.GetValueOrDefault(type, type);

  private IrField Field(IrField field) => this._fields.GetValueOrDefault(field, field);

  private IrGlobal Global(IrGlobal global) {
    if (!this._globals.TryGetValue(global, out var made))
      this._globals[global] = made = global with { Type = this.Type(global.Type), Initializer = global.Initializer is { } initializer ? this.Value(initializer) : null };
    return made;
  }

  private IrLocal Local(IrLocal local) {
    if (!this._locals.TryGetValue(local, out var made))
      this._locals[local] = made = this.Type(local.Type) is var type && type == local.Type ? local : local with { Type = type };
    return made;
  }

  /// <summary>A type with an array in place of a memory, and the new classes in place of the old ones.</summary>
  private IrType Type(IrType type) => type switch {
    { IsMemory: true } => IrType.Array(type.Element!),
    { ClassType: { } named } => this._classes.TryGetValue(named, out var made) ? IrType.Object(made) : type,
    { Signature: { } signature } => IrType.Function(new IrFunctionType([.. signature.Parameters.Select(this.Type)], this.Type(signature.Result))),
    { UnionType: { } union } => IrType.Union([.. union.Members.Select(this.Type)]),
    { Underlying: { } underlying } => IrType.Optional(this.Type(underlying), type.Missing),
    { Element: { } element } => type.Kind switch {
      IrTypeKind.Array => IrType.Array(this.Type(element)),
      IrTypeKind.List => IrType.List(this.Type(element)),
      IrTypeKind.Map => IrType.Map(this.Type(type.Key!), this.Type(element), type.Order),
      IrTypeKind.Set => IrType.Set(this.Type(element), type.Order),
      IrTypeKind.Sequence => IrType.Sequence(this.Type(element), type.Restartable),
      IrTypeKind.Cursor => IrType.Cursor(this.Type(element)),
      IrTypeKind.Async => IrType.Async(this.Type(element), type.IsValueTask),
      _ => type
    },
    _ => type
  };

  private IrBlock Block(IrBlock block) => new([.. block.Statements.Select(this.Statement)]) { Origins = block.Origins };

  private IrStmt Statement(IrStmt statement) => statement is IrBlock block ? this.Block(block)
    : IrTree.With(statement, [.. IrTree.Expressions(statement).Select(this.Value)], [.. IrTree.Blocks(statement).Select(this.Block)]) switch {
      IrDeclare declare => declare with { Local = this.Local(declare.Local) },
      IrAssign assign => assign with { Local = this.Local(assign.Local) },
      IrGlobalAssign assign => assign with { Global = this.Global(assign.Global) },
      IrFieldStore store => store with { Field = this.Field(store.Field) },
      IrRefStore store => store with { Reference = this.Local(store.Reference) },
      IrFor loop => loop with { PerIteration = [.. loop.PerIteration.Select(this.Local)] },
      IrForEachCollection loop => loop with { Element = loop.Element is { } element ? this.Local(element) : null, Value = loop.Value is { } value ? this.Local(value) : null },
      IrForEachSequence loop => loop with { Element = this.Local(loop.Element) },
      IrUsing scope => scope with { Resource = this.Local(scope.Resource) },
      IrTry attempt => attempt with { Catches = [.. attempt.Catches.Select(clause => clause with { Class = this.Class(clause.Class), Local = clause.Local is { } caught ? this.Local(caught) : null })] },
      var rebuilt => rebuilt
    };

  private IrExpr Value(IrExpr expression) {
    if (expression is IrConditional guarded && this.Unbound(guarded) is { } read)
      expression = read;

    IrExpr rebuilt = expression switch {
      IrIntrinsic { Op: IrIntrinsicOp.ViewOf or IrIntrinsicOp.Slice, Type.IsMemory: true } view => this.Copied(view),
      IrIntrinsic { Op: IrIntrinsicOp.ViewLength, Arguments: [var view] } when Whole(view) is { } memory => new IrArrayLength(this.Value(memory)),
      IrArrayLoad { Array: var view } load when Whole(view) is { } memory => new IrArrayLoad(this.Value(memory), this.Value(load.Index)),
      IrIntrinsic { Op: IrIntrinsicOp.ViewToArray, Arguments: [{ Type.IsMemory: true } memory] } copy => Copy(copy.Type, [this.Value(memory)]),
      IrLambda lambda => lambda with { Body = this.Block(lambda.Body), Captures = [.. lambda.Captures.Select(this.Local)], Parameters = [.. lambda.Parameters.Select(this.Local)], Locals = [.. lambda.Locals.Select(this.Local)] },
      IrBlockValue value => new IrBlockValue(this.Block(value.Body), this.Value(value.Value)),
      IrFieldLoad load => new IrFieldLoad(this.Value(load.Target), this.Field(load.Field)),
      IrLocalRef reference => new IrLocalRef(this.Local(reference.Local)),
      IrRefLoad load => load with { Reference = this.Local(load.Reference) },
      IrGlobalRef reference => new IrGlobalRef(this.Global(reference.Global)),
      IrBind bind => new IrBind(this.Local(bind.Local), this.Value(bind.Value)),
      IrTypeTest test => test with { Value = this.Value(test.Value), Target = this.Type(test.Target) },
      IrUnionOf made => made with { Value = this.Value(made.Value), Union = this.Type(made.Union) },
      _ when IrTree.Operands(expression) is { Count: > 0 } operands => IrTree.With(expression, [.. operands.Select(this.Value)]),
      _ => expression
    };
    if (this.Type(rebuilt.Type) is var type && type != rebuilt.Type)
      rebuilt = rebuilt with { Type = type };
    return ReferenceEquals(rebuilt.Origins, expression.Origins) ? rebuilt : rebuilt with { Origins = expression.Origins };
  }

  /// <summary>The array of its own a memory is: the array it is made of where nothing else holds that, a memory the array it is already, else a copy of the part.</summary>
  private IrExpr Copied(IrIntrinsic view) {
    var source = view.Arguments[0];
    return view.Arguments.Count == 1 && (source.Type.IsMemory || this._owned(source)) ? this.Value(source)
      : Copy(IrType.Array(view.Type.Element!), [.. view.Arguments.Select(this.Value)]);
  }

  /// <summary>The memory a view or a memory is all of; <see langword="null"/> for any other value.</summary>
  private static IrExpr? Whole(IrExpr view) => view.Type.IsMemory ? view
    : view is IrIntrinsic { Op: IrIntrinsicOp.ViewOf, Arguments: [{ Type.IsMemory: true } memory] } ? memory : null;

  /// <summary>A new array of the elements of a view.</summary>
  private static IrIntrinsic Copy(IrType type, IReadOnlyList<IrExpr> view)
    => new(IrIntrinsicOp.ViewToArray, type, [new IrIntrinsic(IrIntrinsicOp.ViewOf, IrType.ReadOnlySpan(type.Element!), view)]);

  /// <summary>
  /// The guarded read of an element, <c>(t = view(this.v)).length &gt; i ? t[i] : none</c> as the JavaScript frontend writes
  /// <c>this.v[i]</c>, with the view itself wherever the temporary stands. Only where the view is of a field's or a variable's
  /// memory, nothing else reads the temporary, and the choice calls nothing and assigns nothing else: the place then stays the one the
  /// temporary names.
  /// </summary>
  private IrConditional? Unbound(IrConditional choice) {
    var nodes = IrTree.Nodes(choice).ToList();
    if (nodes.OfType<IrBind>().ToList() is not [{ Local.Type.IsView: true, Value: IrIntrinsic { Op: IrIntrinsicOp.ViewOf, Arguments: [{ Type.IsMemory: true } place] } view } bound]
        || !IsPlace(place) || !IrTree.Nodes(choice.Condition).Contains(bound, ReferenceEqualityComparer.Instance)
        || nodes.OfType<IrLocalRef>().Count(reference => ReferenceEquals(reference.Local, bound.Local)) != this._reads[bound.Local].Count()
        || nodes.Any(node => node is IrCall or IrMethodCall or IrNew or IrInvoke or IrStep or IrLambda or IrBlockValue))
      return null;

    IrExpr Replaced(IrExpr node) => node is IrBind || node is IrLocalRef { Local: var local } && ReferenceEquals(local, bound.Local) ? view
      : IrTree.Operands(node) is { Count: > 0 } operands ? IrTree.With(node, [.. operands.Select(Replaced)]) : node;
    this._unbound.Add(bound.Local);
    return (IrConditional)Replaced(choice);
  }

  private static bool IsPlace(IrExpr value) => value switch {
    IrLocalRef => true,
    IrFieldLoad load => IsPlace(load.Target),
    IrUnwrap unwrap => IsPlace(unwrap.Value),
    _ => false
  };

}
