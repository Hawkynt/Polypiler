using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Jvm;

internal static partial class JvmWords {

  /// <summary>
  /// The classes of a module some of whose fields get another type (#3588), or are two in place of one (#3630). A
  /// declaration has its fields once and a type names its declaration, so such a class is declared anew, and so is every class that names one of them; the module
  /// names the new ones everywhere. The module and the declarations it was given stay as they are.
  /// </summary>
  internal sealed class Classes : Mapper {

    /// <summary>The new classes by the old ones.</summary>
    private readonly Dictionary<IrTypeDeclaration, IrClassType> _classes;

    /// <summary>The new fields of these classes by the old ones.</summary>
    private readonly Dictionary<IrField, IrField> _fields;

    /// <summary>The new globals by their names.</summary>
    private readonly Dictionary<string, IrGlobal> _globals = new(StringComparer.Ordinal);

    /// <summary>The new variables; the emitter tells variables apart by reference.</summary>
    private readonly Dictionary<IrLocal, IrLocal> _locals = new(ReferenceEqualityComparer.Instance);

    private Classes(IrModule module, IReadOnlyDictionary<IrField, IrField> fields, IReadOnlyDictionary<IrField, (IrField Low, IrField High)> pairs) {
      this._fields = new(fields, ReferenceEqualityComparer.Instance);
      var old = Naming(module, field => fields.ContainsKey(field) || pairs.ContainsKey(field)).Cast<IrClassType>().ToList();
      this._classes = old.ToDictionary(type => (IrTypeDeclaration)type, type => new IrClassType(type.Name) {
        IsSealed = type.IsSealed, IsAbstract = type.IsAbstract, IsRecord = type.IsRecord, IsLibrary = type.IsLibrary, IsShape = type.IsShape, Visibility = type.Visibility, Builtin = type.Builtin, Origin = type.Origin
      }, (IEqualityComparer<IrTypeDeclaration>)ReferenceEqualityComparer.Instance);
      // The types name the new classes before these have fields, and the globals before they have members.
      foreach (var type in old) {
        var made = this._classes[type];
        foreach (var field in type.Fields.Where(field => !this._fields.ContainsKey(field)))
          this._fields[field] = this.Type(field.Type) is var retyped && retyped == field.Type ? field : field with { Type = retyped };
        made.Define([.. type.Fields.SelectMany(field => pairs.TryGetValue(field, out var pair) ? new[] { pair.Low, pair.High } : [this.Field(field)])]);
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
          made.DefineValue(type.Equality, [.. type.EqualityFields.Select(this.Field)], type.Text);
      }
    }

    /// <summary>The module with other fields; it already reads and writes them.</summary>
    /// <param name="module">The module.</param>
    /// <param name="fields">The new fields by the old ones, which <see cref="CanChange"/> agreed to.</param>
    /// <param name="pairs">The two new fields in place of an old one, to which it agreed too.</param>
    public static IrModule Run(IrModule module, IReadOnlyDictionary<IrField, IrField> fields, IReadOnlyDictionary<IrField, (IrField Low, IrField High)>? pairs = null)
      => fields.Count + (pairs?.Count ?? 0) == 0 ? module : new Classes(module, fields, pairs ?? new Dictionary<IrField, (IrField Low, IrField High)>()).Module(module);

    /// <summary>
    /// Whether the classes of some fields can be declared anew: not where a struct, an interface or an instantiation of
    /// something generic names one of them, or a type of another kind is nested in one.
    /// </summary>
    public static bool CanChange(IrModule module, Func<IrField, bool> changes) {
      var classes = Naming(module, changes);
      bool Names(IrType type) => Mentions(type, classes);
      return !module.Types.Any(type => type switch {
        IrClassType { Origin: { } origin } made => classes.Contains(made) || origin.TypeArguments.Any(Names),
        IrClassType => false,
        IrInterfaceType shape => shape.Properties.Any(property => Names(property.Type)) || IsInside(shape, classes),
        _ => type.Fields.Any(field => Names(field.Type)) || IsInside(type, classes)
      }) && !module.Functions.Any(function => function.Origin is { } origin && origin.TypeArguments.Any(Names));
    }

    private static bool IsInside(IrTypeDeclaration type, HashSet<IrTypeDeclaration> classes) => type.Nesting is { Outer: { } outer } && classes.Contains(outer);

    /// <summary>The classes with a field that changes, and those that name one of them.</summary>
    private static HashSet<IrTypeDeclaration> Naming(IrModule module, Func<IrField, bool> changes) {
      var all = module.Types.OfType<IrClassType>().ToList();
      var classes = new HashSet<IrTypeDeclaration>(all.Where(type => type.Fields.Any(changes)), ReferenceEqualityComparer.Instance);
      while (all.Where(type => !classes.Contains(type) && (type.Base is { } parent && classes.Contains(parent) || IsInside(type, classes) || type.Fields.Select(field => field.Type).Concat(type.Properties.Select(property => property.Type)).Any(named => Mentions(named, classes)))).ToList() is { Count: > 0 } more)
        classes.UnionWith(more);
      return classes;
    }

    private static bool Mentions(IrType type, HashSet<IrTypeDeclaration> classes) => type.Declaration is { } declaration && classes.Contains(declaration)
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

    private IrGlobal Global(IrGlobal global) {
      if (!this._globals.TryGetValue(global.Name, out var made))
        this._globals[global.Name] = made = global with { Type = this.Type(global.Type), Initializer = global.Initializer is { } initializer ? this.Value(initializer) : null };
      return made;
    }

    private IrLocal Local(IrLocal local) {
      if (!this._locals.TryGetValue(local, out var made))
        this._locals[local] = made = this.Type(local.Type) is var type && type == local.Type ? local : local with { Type = type };
      return made;
    }

    /// <summary>A type with the new classes in place of the old ones. Views, pointers and streams hold no objects.</summary>
    private IrType Type(IrType type) => type switch {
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

    protected override IrStmt Statement(IrStmt statement) => base.Statement(statement) switch {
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

    protected override IrExpr Value(IrExpr expression) {
      IrExpr rebuilt = this.Inside(expression) switch {
        IrLocalRef reference => reference with { Local = this.Local(reference.Local) },
        IrRefLoad load => load with { Reference = this.Local(load.Reference) },
        IrBind bind => bind with { Local = this.Local(bind.Local) },
        IrGlobalRef reference => reference with { Global = this.Global(reference.Global) },
        IrFieldLoad load => new IrFieldLoad(load.Target, this.Field(load.Field)) { Origins = load.Origins },
        IrTypeTest test => test with { Target = this.Type(test.Target) },
        IrUnionOf made => made with { Union = this.Type(made.Union) },
        IrLambda lambda => lambda with { Captures = [.. lambda.Captures.Select(this.Local)], Parameters = [.. lambda.Parameters.Select(this.Local)], Locals = [.. lambda.Locals.Select(this.Local)] },
        var other => other
      };
      return this.Type(rebuilt.Type) is var type && type == rebuilt.Type ? rebuilt : rebuilt with { Type = type };
    }

  }

}
