using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go.Passes;

/// <summary>
/// A module some of whose fields and globals get another type (#3936), and some of whose classes get more methods (#3979). A declaration has its fields once and a type names
/// its declaration, so a class with such a field or method is declared anew, and so is every class that names one of them; the
/// module names the new ones everywhere. The module and the declarations it was given stay as they are. Converted from the
/// classes of the JVM backend (#3588).
/// </summary>
internal sealed class GoRetypedClasses {

  /// <summary>The new classes by the old ones.</summary>
  private readonly Dictionary<IrTypeDeclaration, IrClassType> _classes;

  /// <summary>The new fields of these classes by the old ones.</summary>
  private readonly Dictionary<IrField, IrField> _fields;

  /// <summary>The new globals by their names.</summary>
  private readonly Dictionary<string, IrGlobal> _globals = new(StringComparer.Ordinal);

  private GoRetypedClasses(IrModule module, IReadOnlyDictionary<IrField, IrField> fields, IReadOnlyDictionary<IrMethod, IrMethod> copies) {
    this._fields = new(fields, ReferenceEqualityComparer.Instance);
    var named = Naming(module, fields.ContainsKey, copies.ContainsKey);
    var old = module.Types.OfType<IrClassType>().Where(named.Contains).ToList();
    this._classes = old.ToDictionary(type => (IrTypeDeclaration)type, type => new IrClassType(type.Name) {
      IsSealed = type.IsSealed, IsAbstract = type.IsAbstract, IsRecord = type.IsRecord, IsShape = type.IsShape, Visibility = type.Visibility, Builtin = type.Builtin
    }, (IEqualityComparer<IrTypeDeclaration>)ReferenceEqualityComparer.Instance);
    // The types name the new classes before these have fields, and the globals before they have members.
    foreach (var type in old) {
      var made = this._classes[type];
      foreach (var field in type.Fields.Where(field => !this._fields.ContainsKey(field)))
        this._fields[field] = this.Type(field.Type) is var retyped && retyped == field.Type ? field : field with { Type = retyped };
      made.Define([.. type.Fields.Select(this.Field)]);
      made.Inherit(type.Base is { } parent ? this.Class(parent) : null, type.Interfaces);
      if (type.Nesting is { } nesting)
        made.Nest(nesting with { Outer = nesting.Outer is IrClassType outer ? this.Class(outer) : nesting.Outer });
    }

    foreach (var global in module.Globals)
      this._globals.Add(global.Name, global with { Type = this.Type(global.Type), Initializer = global.Initializer is { } initializer ? this.Value(initializer) : null });

    foreach (var type in old) {
      var made = this._classes[type];
      made.DefineMembers(type.Constructors, [.. type.Methods.SelectMany(method => copies.TryGetValue(method, out var copy) ? new[] { method, copy } : [method])], [.. type.Properties.Select(property => property with { Type = this.Type(property.Type), BackingField = property.BackingField is { } field ? this.Field(field) : null })], [.. type.StaticFields.Select(this.Global)]);
      if (type.Instance is { } instance)
        made.DefineInstance(this.Global(instance));
      if (type.HasValue)
        made.DefineValue(type.Equality, [.. type.EqualityFields.Select(this.Field)], type.Text, type.Hash);
    }
  }

  /// <summary>The module with other fields; it already reads and writes them, and its globals have their new types.</summary>
  /// <param name="module">The module.</param>
  /// <param name="fields">The new fields by the old ones, which <see cref="CanChange"/> agreed to.</param>
  /// <param name="copies">The new methods by the ones they stand behind, which it agreed to as well.</param>
  /// <returns>The module rebuilt.</returns>
  public static IrModule Run(IrModule module, IReadOnlyDictionary<IrField, IrField> fields, IReadOnlyDictionary<IrMethod, IrMethod> copies) => new GoRetypedClasses(module, fields, copies).Module(module);

  /// <summary>
  /// Whether the classes of some fields can be declared anew: not where a struct, an interface or an instantiation of
  /// something generic names one of them, or a type of another kind is nested in one.
  /// </summary>
  /// <param name="module">The module.</param>
  /// <param name="changes">Whether a field gets another type.</param>
  /// <param name="isCopied">Whether a method gets another one beside it.</param>
  /// <returns>Whether they can.</returns>
  public static bool CanChange(IrModule module, Func<IrField, bool> changes, Func<IrMethod, bool> isCopied) {
    var classes = Naming(module, changes, isCopied);
    bool Names(IrType type) => Mentions(type, classes);
    return !module.Types.Any(type => type switch {
      IrClassType { Origin: { } origin } made => classes.Contains(made) || origin.TypeArguments.Any(Names),
      IrClassType => false,
      IrInterfaceType shape => shape.Properties.Any(property => Names(property.Type)) || IsInside(shape, classes),
      _ => type.Fields.Any(field => Names(field.Type)) || IsInside(type, classes)
    }) && !module.Functions.Any(function => function.Origin is { } origin && origin.TypeArguments.Any(Names));
  }

  private static bool IsInside(IrTypeDeclaration type, HashSet<IrTypeDeclaration> classes) => type.Nesting is { Outer: { } outer } && classes.Contains(outer);

  /// <summary>The classes with a field that changes or a method that is copied, and those that name one of them.</summary>
  private static HashSet<IrTypeDeclaration> Naming(IrModule module, Func<IrField, bool> changes, Func<IrMethod, bool> isCopied) {
    var all = module.Types.OfType<IrClassType>().ToList();
    var classes = new HashSet<IrTypeDeclaration>(all.Where(type => type.Fields.Any(changes) || type.Methods.Any(isCopied)), ReferenceEqualityComparer.Instance);
    while (all.Where(type => !classes.Contains(type) && Named(type)).ToList() is { Count: > 0 } more)
      classes.UnionWith(more);
    return classes;

    bool Named(IrClassType type) => type.Base is { } parent && classes.Contains(parent) || IsInside(type, classes)
      || type.Fields.Select(field => field.Type).Concat(type.Properties.Select(property => property.Type)).Concat(type.StaticFields.Select(field => field.Type)).Any(named => Mentions(named, classes));
  }

  private static bool Mentions(IrType type, IReadOnlySet<IrTypeDeclaration> classes) => type.Declaration is { } declaration && classes.Contains(declaration)
    || new[] { type.Element, type.Key, type.Underlying, type.Signature?.Result }.OfType<IrType>().Concat(type.Signature?.Parameters ?? []).Concat(type.UnionType?.Members ?? []).Any(part => Mentions(part, classes));

  private IrModule Module(IrModule module) => module with {
    Types = [.. module.Types.Select(type => this._classes.TryGetValue(type, out var made) ? made : type)],
    Globals = [.. module.Globals.Select(this.Global)],
    Functions = [.. module.Functions.Select(function => function with {
      ReturnType = this.Type(function.ReturnType),
      Parameters = [.. function.Parameters.Select(this.Local)],
      Locals = [.. function.Locals.Select(this.Local)],
      Defaults = [.. function.Defaults.Select(this.Value)],
      Body = this.Block(function.Body)
    })]
  };

  private IrClassType Class(IrClassType type) => this._classes.GetValueOrDefault(type, type);

  private IrField Field(IrField field) => this._fields.GetValueOrDefault(field, field);

  private IrGlobal Global(IrGlobal global) => this._globals[global.Name];

  private IrLocal Local(IrLocal local) => this.Type(local.Type) is var type && type == local.Type ? local : local with { Type = type };

  /// <summary>A type with the new classes in place of the old ones. Views, pointers and streams hold no objects.</summary>
  private IrType Type(IrType type) => type switch {
    _ when this._classes.Count == 0 => type,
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

  /// <summary>A statement with the new names in it. The scopes of resources are lowered before (<see cref="GoResourceScopes"/>).</summary>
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
      IrTry attempt => attempt with { Catches = [.. attempt.Catches.Select(clause => clause with { Class = this.Class(clause.Class), Local = clause.Local is { } caught ? this.Local(caught) : null })] },
      var rebuilt => rebuilt
    };

  private IrExpr Value(IrExpr expression) {
    IrExpr rebuilt = expression switch {
      IrLambda lambda => lambda with { Body = this.Block(lambda.Body), Captures = [.. lambda.Captures.Select(this.Local)], Parameters = [.. lambda.Parameters.Select(this.Local)], Locals = [.. lambda.Locals.Select(this.Local)] },
      IrBlockValue value => new IrBlockValue(this.Block(value.Body), this.Value(value.Value)) { Origins = value.Origins },
      IrFieldLoad load => new IrFieldLoad(this.Value(load.Target), this.Field(load.Field)) { Origins = load.Origins },
      IrLocalRef reference => reference with { Local = this.Local(reference.Local) },
      IrRefLoad load => load with { Reference = this.Local(load.Reference) },
      IrGlobalRef reference => new IrGlobalRef(this.Global(reference.Global)) { Origins = reference.Origins },
      IrBind bind => new IrBind(this.Local(bind.Local), this.Value(bind.Value)) { Origins = bind.Origins },
      IrTypeTest test => test with { Value = this.Value(test.Value), Target = this.Type(test.Target) },
      IrUnionOf made => made with { Value = this.Value(made.Value), Union = this.Type(made.Union) },
      _ when IrTree.Operands(expression) is { Count: > 0 } operands => IrTree.With(expression, [.. operands.Select(this.Value)]),
      _ => expression
    };
    return this.Type(rebuilt.Type) is var type && type == rebuilt.Type ? rebuilt : rebuilt with { Type = type };
  }

}
