using System;
using System.Collections.Generic;
using System.Linq;

namespace Polypiler.Core.IR;

/// <summary>
/// The static fields of the classes of a module whose globals a pass replaced (#4713). A class names its
/// static fields (<see cref="IrClassType.StaticFields"/>) and its instance (<see cref="IrClassType.Instance"/>)
/// by reference and has its members once, and a type names its declaration. So where one of them is another
/// global now, the classes that have globals are declared anew, and so is every declaration that names such a
/// class; the module names the new ones everywhere. The module and the declarations it was given stay as they are.
/// </summary>
public static class IrStaticFields {

  /// <summary>The module with the static fields of its classes the globals it has under their names.</summary>
  /// <param name="module">The module, some of whose globals may stand in the place of others of the same name.</param>
  /// <returns>The module rebuilt; itself where every static field and instance is a global of it.</returns>
  public static IrModule Rebound(IrModule module) {
    ArgumentNullException.ThrowIfNull(module);
    var globals = module.Globals.ToDictionary(global => global.Name, StringComparer.Ordinal);
    bool IsReplaced(IrGlobal global) => globals.TryGetValue(global.Name, out var current) && !ReferenceEquals(current, global);
    // Every global is rebuilt with the types it names, so every class that has one is declared anew once one is.
    var owners = module.Types.OfType<IrClassType>().Where(type => type.StaticFields.Count > 0 || type.Instance is not null).ToList();
    return owners.Any(type => type.StaticFields.Any(IsReplaced) || type.Instance is { } instance && IsReplaced(instance)) ? new Rebinding(module, owners).Module() : module;
  }

  private sealed class Rebinding {

    private readonly IrModule _module;

    /// <summary>The new declarations by the old ones.</summary>
    private readonly Dictionary<IrTypeDeclaration, IrTypeDeclaration> _declarations = new(ReferenceEqualityComparer.Instance);

    /// <summary>The new fields by the old ones.</summary>
    private readonly Dictionary<IrField, IrField> _fields = new(ReferenceEqualityComparer.Instance);

    /// <summary>The new variables by the old ones; a target tells variables apart by reference.</summary>
    private readonly Dictionary<IrLocal, IrLocal> _locals = new(ReferenceEqualityComparer.Instance);

    /// <summary>The new globals by their names.</summary>
    private readonly Dictionary<string, IrGlobal> _globals = new(StringComparer.Ordinal);

    public Rebinding(IrModule module, IEnumerable<IrTypeDeclaration> owners) {
      this._module = module;
      var named = new HashSet<IrTypeDeclaration>(owners, ReferenceEqualityComparer.Instance);
      while (module.Types.Where(type => !named.Contains(type) && Names(type, named)).ToList() is { Count: > 0 } more)
        named.UnionWith(more);

      // The types name the new declarations before these have fields, and the globals before they have members.
      var old = module.Types.Where(named.Contains).ToList();
      // The type arguments of an instantiation are declared before it: its name holds theirs, so it is the longer one.
      foreach (var type in old.OrderBy(type => type is IrClassType { Origin: not null } ? type.Name.Length : 0))
        this._declarations[type] = this.Declared(type);
      foreach (var type in old)
        this.Define(type, this._declarations[type]);
      foreach (var global in module.Globals)
        this._globals[global.Name] = global with { Type = this.Type(global.Type), Initializer = global.Initializer is { } initializer ? this.Value(initializer) : null };
      foreach (var type in old)
        this.DefineMembers(type, this._declarations[type]);
    }

    public IrModule Module() => this._module with {
      Types = [.. this._module.Types.Select(this.Declaration)],
      Globals = [.. this._module.Globals.Select(this.Global)],
      Functions = [.. this._module.Functions.Select(this.Function)],
      FrozenBoundary = this._module.FrozenBoundary with {
        Fields = [.. this._module.FrozenBoundary.Fields.Select(this.Field)],
        Globals = [.. this._module.FrozenBoundary.Globals.Select(this.Global)]
      }
    };

    /// <summary>
    /// Whether a declaration names one of some others: as its base, around it, or in the type of a member. The
    /// bodies of a generic definition may name one too, so an instantiation counts as if it did.
    /// </summary>
    private static bool Names(IrTypeDeclaration type, HashSet<IrTypeDeclaration> named)
      => type.Nesting?.Outer is { } outer && named.Contains(outer)
        || type.Fields.Any(field => Mentions(field.Type, named))
        || type switch {
          IrClassType declared => declared.Base is { } parent && named.Contains(parent) || declared.Interfaces.Any(named.Contains)
            || declared.Properties.Any(property => Mentions(property.Type, named)) || declared.StaticFields.Any(field => Mentions(field.Type, named))
            || declared.Origin is not null,
          IrInterfaceType shape => shape.BaseInterfaces.Any(named.Contains) || shape.Properties.Any(property => Mentions(property.Type, named)),
          _ => false
        };

    private static bool Mentions(IrType type, HashSet<IrTypeDeclaration> named) => type.Declaration is { } declaration && named.Contains(declaration)
      || new[] { type.Element, type.Key, type.Underlying, type.Signature?.Result }.OfType<IrType>().Concat(type.Signature?.Parameters ?? []).Concat(type.UnionType?.Members ?? [])
        .Any(part => Mentions(part, named));

    /// <summary>A declaration like another one, without its members.</summary>
    private IrTypeDeclaration Declared(IrTypeDeclaration type) => type switch {
      IrClassType old => new IrClassType(old.Name) {
        IsSealed = old.IsSealed, IsAbstract = old.IsAbstract, IsRecord = old.IsRecord, IsLibrary = old.IsLibrary, IsShape = old.IsShape, Visibility = old.Visibility, Builtin = old.Builtin, Origin = this.Origin(old.Origin)
      },
      IrInterfaceType old => new IrInterfaceType(old.Name) { Visibility = old.Visibility, IsDisposable = old.IsDisposable },
      // A structure that holds an object has no layout in memory.
      _ => new IrStructType(type.Name) { IsEquatable = ((IrStructType)type).IsEquatable }
    };

    private void Define(IrTypeDeclaration old, IrTypeDeclaration made) {
      if (old is not IrInterfaceType) {
        foreach (var field in old.Fields)
          this._fields[field] = this.Type(field.Type) is var retyped && retyped == field.Type ? field : field with { Type = retyped };
        made.Define([.. old.Fields.Select(this.Field)]);
      }

      if (old.Nesting is { } nesting)
        made.Nest(nesting with { Outer = nesting.Outer is { } outer ? this.Declaration(outer) : null });
      if (old is IrClassType { HasHierarchy: true } type)
        ((IrClassType)made).Inherit(type.Base is { } parent ? this.Class(parent) : null, [.. type.Interfaces.Select(shape => (IrInterfaceType)this.Declaration(shape))]);
    }

    private void DefineMembers(IrTypeDeclaration old, IrTypeDeclaration made) {
      if (old is IrInterfaceType { HasMembers: true } shape)
        ((IrInterfaceType)made).DefineMembers(shape.Methods, [.. shape.Properties.Select(this.Property)], [.. shape.BaseInterfaces.Select(inherited => (IrInterfaceType)this.Declaration(inherited))]);

      if (old is not IrClassType { HasMembers: true } type)
        return;

      var declared = (IrClassType)made;
      declared.DefineMembers(type.Constructors, type.Methods, [.. type.Properties.Select(this.Property)], [.. type.StaticFields.Select(this.Global)]);
      if (type.Instance is { } instance)
        declared.DefineInstance(this.Global(instance));
      if (type.HasValue)
        declared.DefineValue(type.Equality, [.. type.EqualityFields.Select(this.Field)], type.Text, type.Hash);
    }

    private IrTypeDeclaration Declaration(IrTypeDeclaration type) => this._declarations.GetValueOrDefault(type, type);

    private IrClassType Class(IrClassType type) => (IrClassType)this.Declaration(type);

    private IrField Field(IrField field) => this._fields.GetValueOrDefault(field, field);

    private IrProperty Property(IrProperty property) => property with { Type = this.Type(property.Type), BackingField = property.BackingField is { } field ? this.Field(field) : null };

    /// <summary>The global of the module under the name of one; the interpreter and the verifier tell globals apart by reference.</summary>
    private IrGlobal Global(IrGlobal global) => this._globals.GetValueOrDefault(global.Name, global);

    private IrLocal Local(IrLocal local) {
      if (!this._locals.TryGetValue(local, out var made))
        this._locals[local] = made = this.Type(local.Type) is var type && type == local.Type ? local : local with { Type = type };
      return made;
    }

    private List<IrLocal> Locals(IEnumerable<IrLocal> locals) => [.. locals.Select(this.Local)];

    /// <summary>A type with the new declarations in place of the old ones. Pointers and streams hold no objects.</summary>
    private IrType Type(IrType type) => type switch {
      { Declaration: { } named } => this.Declaration(named) switch {
        var made when ReferenceEquals(made, named) => type,
        IrClassType made => IrType.Object(made),
        IrInterfaceType made => IrType.Object(made),
        var made => IrType.Struct((IrStructType)made)
      },
      { Signature: { } signature } => IrType.Function(new IrFunctionType([.. signature.Parameters.Select(this.Type)], this.Type(signature.Result))),
      { UnionType: { } union } => IrType.Union([.. union.Members.Select(this.Type)]),
      { Underlying: { } underlying } => IrType.Optional(this.Type(underlying), type.Missing),
      { Element: { } element } => type.Kind switch {
        IrTypeKind.Array => IrType.Array(this.Type(element)),
        IrTypeKind.Span => IrType.Span(this.Type(element)),
        IrTypeKind.ReadOnlySpan => IrType.ReadOnlySpan(this.Type(element)),
        IrTypeKind.Memory => IrType.Memory(this.Type(element)),
        IrTypeKind.ReadOnlyMemory => IrType.ReadOnlyMemory(this.Type(element)),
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

    /// <summary>A function with the new names in it.</summary>
    private IrFunction Function(IrFunction function) => function with {
      ReturnType = this.Type(function.ReturnType),
      Parameters = this.Locals(function.Parameters),
      Locals = this.Locals(function.Locals),
      Defaults = [.. function.Defaults.Select(this.Value)],
      Origin = this.Origin(function.Origin),
      Body = this.Block(function.Body)
    };

    /// <summary>The origin of an instantiation without its definition, which names the old declarations: a target writes the instantiations.</summary>
    private IrGenericOrigin? Origin(IrGenericOrigin? origin) => origin is null ? null : origin with {
      TypeArguments = [.. origin.TypeArguments.Select(this.Type)],
      Constraints = [.. origin.Constraints.Select(constraint => constraint.Interface is { } shape ? constraint with { Interface = this.Type(shape) } : constraint)],
      Template = null,
      ClassTemplate = null
    };

    private IrBlock Block(IrBlock block) => block with { Statements = [.. block.Statements.Select(this.Statement)] };

    private IrStmt Statement(IrStmt statement) => statement is IrBlock block ? this.Block(block)
      : IrTree.With(statement, [.. IrTree.Expressions(statement).Select(this.Value)], [.. IrTree.Blocks(statement).Select(this.Block)]) switch {
        IrDeclare declare => declare with { Local = this.Local(declare.Local) },
        IrAssign assign => assign with { Local = this.Local(assign.Local) },
        IrGlobalAssign assign => assign with { Global = this.Global(assign.Global) },
        IrFieldStore store => store with { Field = this.Field(store.Field) },
        IrRefStore store => store with { Reference = this.Local(store.Reference) },
        IrFor loop => loop with { PerIteration = this.Locals(loop.PerIteration) },
        IrForEachCollection loop => loop with { Element = loop.Element is { } element ? this.Local(element) : null, Value = loop.Value is { } value ? this.Local(value) : null },
        IrForEachSequence loop => loop with { Element = this.Local(loop.Element) },
        IrUsing scope => scope with { Resource = this.Local(scope.Resource) },
        IrTry attempt => attempt with { Catches = [.. attempt.Catches.Select(clause => clause with { Class = this.Class(clause.Class), Local = clause.Local is { } caught ? this.Local(caught) : null })] },
        var rebuilt => rebuilt
      };

    private IrExpr Value(IrExpr expression) {
      IrExpr rebuilt = expression switch {
        IrLambda lambda => lambda with { Body = this.Block(lambda.Body), Captures = this.Locals(lambda.Captures), Parameters = this.Locals(lambda.Parameters), Locals = this.Locals(lambda.Locals) },
        IrBlockValue value => value with { Body = this.Block(value.Body), Value = this.Value(value.Value) },
        IrFieldLoad load => load with { Target = this.Value(load.Target), Field = this.Field(load.Field) },
        IrLocalRef reference => reference with { Local = this.Local(reference.Local) },
        IrRefLoad load => load with { Reference = this.Local(load.Reference) },
        IrGlobalRef reference => reference with { Global = this.Global(reference.Global) },
        IrBind bind => bind with { Local = this.Local(bind.Local), Value = this.Value(bind.Value) },
        IrTypeTest test => test with { Value = this.Value(test.Value), Target = this.Type(test.Target) },
        IrUnionOf made => made with { Value = this.Value(made.Value), Union = this.Type(made.Union) },
        _ when IrTree.Operands(expression) is { Count: > 0 } operands => IrTree.With(expression, [.. operands.Select(this.Value)]),
        _ => expression
      };
      return this.Type(rebuilt.Type) is var type && type == rebuilt.Type ? rebuilt : rebuilt with { Type = type };
    }

  }

}
