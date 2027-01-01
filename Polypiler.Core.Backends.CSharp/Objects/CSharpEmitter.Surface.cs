using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.CSharp.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.CSharp;

/// <summary>
/// What a translation shows a caller in C# (#2601): a type nested in the source stays nested, under its
/// own name (<see cref="IrTypeDeclaration.Nesting"/>); a member private in the source stays private where
/// nothing outside the type it belongs to reaches it; defaults are optional parameters, or overloads where
/// the language has none (<see cref="IrFunction.Defaults"/>); a global that nothing writes is a constant or
/// read-only (<see cref="IrGlobal.Mutability"/>).
/// </summary>
public static partial class CSharpEmitter {

  private sealed partial class Writer {

    /// <summary>The declarations written inside another one, by the name each has there (#2601).</summary>
    private readonly Dictionary<IrTypeDeclaration, string> _nestedNames = new(ReferenceEqualityComparer.Instance);

    /// <summary>Whether a declaration can stand inside another in C#: a class, an interface or an enum of the module's own, not a generic one.</summary>
    private static bool Nestable(IrTypeDeclaration type) => type switch {
      IrClassType declared => !declared.IsLibrary && declared.Origin is null && declared.Builtin is null,
      IrInterfaceType contract => !contract.IsDisposable,
      IrEnumType => true,
      _ => false
    };

    /// <summary>
    /// Names the declarations that stand inside another one: each the name it has in the source, made
    /// unique among the types beside it and kept from the names of the type around it, of its members and
    /// of every type of the module that it would hide; the name every other part of the class writes is
    /// the full one, <c>Outer.Inner</c>. A type in an interface stands beside the others where the
    /// language has no type in an interface (C# 8).
    /// </summary>
    private void NestTypes() {
      bool Nests(IrTypeDeclaration type) => type.Nesting is { } nesting && Nestable(type) && this._typeNames.ContainsKey(type.Name)
        && (nesting.Outer is null || nesting.Outer is IrClassType { Origin: null, IsLibrary: false } || nesting.Outer is IrInterfaceType { IsDisposable: false } && this.Has(CSharpFeature.NestedTypeInInterface));
      var nested = this._module.Types.Where(Nests).ToList();
      if (nested.Count == 0)
        return;

      var flat = this._module.Types.Where(type => !nested.Contains(type)).Select(type => this._typeNames.GetValueOrDefault(type.Name)).OfType<string>().Select(name => name.TrimStart('@'));
      foreach (var group in nested.GroupBy(type => type.Nesting!.Outer, ReferenceEqualityComparer.Instance)) {
        var outer = (IrTypeDeclaration?)group.Key;
        var taken = new List<string>(flat) { this.ClassName };
        if (outer is null)
          taken.AddRange(this._members.Values.Select(member => member.TrimStart('@')));
        else
          taken.AddRange(OwnNames(outer));

        for (var step = outer; step is not null; step = step.Nesting?.Outer)
          taken.Add(step.Nesting?.Name ?? step.Name);

        var names = Names(group.Select(type => type.Nesting!.Name), taken);
        foreach (var type in group)
          this._nestedNames[type] = names[type.Nesting!.Name];
      }

      // The full names, from the outermost in: a type inside one that stands beside the others is inside that one.
      string Full(IrTypeDeclaration type) => this._nestedNames.TryGetValue(type, out var simple)
        ? (type.Nesting!.Outer is { } outer ? Full(outer) : this._outer) + "." + simple
        : this._typeNames[type.Name];
      foreach (var type in nested.Select(type => (type, Full(type))).ToList())
        this._typeNames[type.type.Name] = type.Item2;
    }

    /// <summary>The names of the members of a class or an interface as the source has them, which a type inside it may not take.</summary>
    private static IEnumerable<string> OwnNames(IrTypeDeclaration type) => type switch {
      IrClassType declared => declared.Fields.Select(field => field.Name).Concat(declared.Methods.Select(method => method.Name)).Concat(declared.Properties.Select(property => property.Name))
        .Concat(declared.StaticFields.Select(global => global.Name[(declared.Name.Length + 1)..])).Append("Instance"),
      IrInterfaceType contract => contract.Methods.Select(method => method.Name).Concat(contract.Properties.Select(property => property.Name)),
      _ => []
    };

    /// <summary>The name a declaration is declared under: the one it has inside the type around it, or the one beside the others.</summary>
    private string DeclaredName(IrTypeDeclaration type) => this._nestedNames.GetValueOrDefault(type) ?? this._typeNames[type.Name];

    /// <summary>Whether a declaration stands inside the static class of the module, directly or inside another that does.</summary>
    private bool InModuleClass(IrTypeDeclaration type) {
      for (var step = type; this._nestedNames.ContainsKey(step); step = step.Nesting!.Outer!)
        if (step.Nesting!.Outer is null)
          return true;

      return false;
    }

    /// <summary>Whether a declaration is a type in whose body the code of a class or of the static class stands, <see langword="null"/> for the static class.</summary>
    private bool Within(IrTypeDeclaration? home, IrTypeDeclaration scope) {
      for (var step = home; step is not null; step = this._nestedNames.ContainsKey(step) ? step.Nesting!.Outer : null)
        if (ReferenceEquals(step, scope))
          return true;

      return false;
    }

    /// <summary>
    /// The declarations put in their places: each nested one, under the name it has there, as a member of
    /// the type around it, after its own members, or of the static class of the module; the rest as they were.
    /// </summary>
    private List<CsMember> Placed(List<CsMember> types, List<CsMember> module) {
      if (this._nestedNames.Count == 0)
        return types;

      var declarations = new Dictionary<IrTypeDeclaration, CsMember>(ReferenceEqualityComparer.Instance);
      foreach (var type in this._module.Types)
        if (types.FirstOrDefault(member => member is CsTypeDeclaration declared && declared.Name == this._typeNames.GetValueOrDefault(type.Name)
            || member is CsEnumDeclaration enumeration && enumeration.Name == this._typeNames.GetValueOrDefault(type.Name)) is { } found)
          declarations[type] = found;

      var inner = this._nestedNames.Keys.Where(declarations.ContainsKey).ToList();
      CsMember Built(IrTypeDeclaration type) {
        var member = declarations[type];
        var children = inner.Where(other => ReferenceEquals(other.Nesting!.Outer, type)).Select(Built).ToList();
        if (!this._nestedNames.TryGetValue(type, out var simple))
          return member is CsTypeDeclaration { Members: var members } declared && children.Count > 0 ? declared with { Members = [.. members ?? [], .. children] } : member;

        var full = this._typeNames[type.Name];
        var modifiers = this.NestedModifiers(type, member is CsTypeDeclaration declaredType ? declaredType.Modifiers : ((CsEnumDeclaration)member).Modifiers);
        return member switch {
          CsTypeDeclaration declared => declared with {
            Name = simple,
            Modifiers = modifiers,
            Leading = CsTrivia.Blank,
            Members = declared.Members is null && children.Count == 0 ? null : [.. (declared.Members ?? []).Select(part => part is CsConstructor constructor && constructor.Name == full ? constructor with { Name = simple } : part), .. children]
          },
          _ => ((CsEnumDeclaration)member) with { Name = simple, Modifiers = modifiers, Leading = CsTrivia.Blank }
        };
      }

      module.AddRange(inner.Where(type => type.Nesting!.Outer is null).Select(Built));
      return [.. types.Where(member => !inner.Any(type => ReferenceEquals(declarations[type], member)))
        .Select(member => declarations.FirstOrDefault(pair => ReferenceEquals(pair.Value, member)).Key is { } type ? Built(type) : member)];
    }

    /// <summary>
    /// The modifiers of a nested declaration: <c>private</c> for one the source keeps to the type around it,
    /// where nothing outside that type names it; public or internal in an interface, as C# 8 has them.
    /// </summary>
    private IReadOnlyList<string> NestedModifiers(IrTypeDeclaration type, IReadOnlyList<string> modifiers) {
      var outer = type.Nesting!.Outer;
      var hidden = type is IrClassType { Visibility: IrVisibility.Private } or IrInterfaceType { Visibility: IrVisibility.Private };
      if (!hidden || outer is IrInterfaceType || this.NamedOutside(type, outer))
        return modifiers;

      return [.. modifiers.Select(modifier => modifier == "internal" ? "private" : modifier)];
    }

    /// <summary>Whether code, a field or a type outside a scope names a declaration: the static class for <see langword="null"/>.</summary>
    private bool NamedOutside(IrTypeDeclaration type, IrTypeDeclaration? scope) {
      bool Outside(IrTypeDeclaration? home) => scope is null ? home is not null && !this.InModuleClass(home) : !this.Within(home, scope);
      bool Names(IrType? named) => Mentions(named, type);
      foreach (var function in this._module.Functions.Where(function => Outside(this.Owners.GetValueOrDefault(function.Name))))
        if (Names(function.ReturnType) || function.Parameters.Concat(function.Locals).Any(local => Names(local.Type)) || IrTree.Nodes(function.Body).Any(node => Names(node.Type)))
          return true;

      foreach (var other in this._module.Types.Where(other => Outside(other)))
        if (other is IrClassType declared && (declared.IsDefined && declared.Fields.Any(field => Names(field.Type)) || declared.Base == type || declared.Interfaces.Contains(type))
            || other is IrInterfaceType contract && contract.BaseInterfaces.Contains(type))
          return true;

      return this._module.Globals.Any(global => Names(global.Type)) || this._module.Constants.Any(constant => Names(constant.Type));
    }

    /// <summary>Whether a type is a declaration or is made of it: an optional, an array, a collection, a function or a union of it.</summary>
    private static bool Mentions(IrType? type, IrTypeDeclaration declaration) => type is not null && (ReferenceEquals(type.Declaration, declaration)
      || Mentions(type.Element, declaration) || Mentions(type.Underlying, declaration) || Mentions(type.Key, declaration)
      || type.Signature is { } signature && (Mentions(signature.Result, declaration) || signature.Parameters.Any(parameter => Mentions(parameter, declaration)))
      || type.UnionType is { } union && union.Members.Any(member => Mentions(member, declaration)));

    #region What code outside the static class reaches

    private HashSet<string>? _reached;

    /// <summary>
    /// The functions, constants and globals of the module that the code of a class outside the static class
    /// reaches - its members, the initializers of its static fields, its value's equality and text - which
    /// are therefore internal; every other one keeps its visibility.
    /// </summary>
    private HashSet<string> Reached {
      get {
        if (this._reached is not null)
          return this._reached;

        var outside = this._module.Types.OfType<IrClassType>().Where(type => !this.InModuleClass(type)).ToHashSet();
        var reached = new HashSet<string>(System.StringComparer.Ordinal);
        foreach (var type in outside) {
          if (type.Equality is { } equality)
            reached.Add(equality);

          if (type.Text is { } text)
            reached.Add(text);

          if (type.Hash is { } hash)
            reached.Add(hash);
        }

        var bodies = this._module.Functions.Where(function => this.Owners.GetValueOrDefault(function.Name) is { } owner && outside.Contains(owner)).ToList();
        var initializers = outside.Where(type => type.HasMembers).SelectMany(type => type.StaticFields).Where(global => global.Initializer is not null).SelectMany(global => IrTree.Nodes(global.Initializer!));
        // What a function of the static class that they reach reaches in turn, which a target pass may copy into their bodies.
        var functions = this._module.Functions.Where(function => !this.Owners.ContainsKey(function.Name)).ToDictionary(function => function.Name);
        var pending = new Queue<IrFunction>(bodies);
        void Reach(string name) {
          if (reached.Add(name) && functions.TryGetValue(name, out var function))
            pending.Enqueue(function);
        }

        foreach (var node in initializers)
          ReachNode(node);

        while (pending.TryDequeue(out var function)) {
          foreach (var node in IrTree.Nodes(function.Body))
            ReachNode(node);

          foreach (var assignment in AllStatements(function.Body).OfType<IrGlobalAssign>())
            reached.Add(assignment.Global.Name);
        }

        return this._reached = reached;

        void ReachNode(IrExpr node) {
          switch (node) {
            case IrCall call:
              Reach(call.Function);
              break;
            case IrFunctionRef reference:
              Reach(reference.Function);
              break;
            case IrConstRef constant:
              reached.Add(constant.Constant.Name);
              break;
            case IrGlobalRef global:
              reached.Add(global.Global.Name);
              break;
          }
        }
      }
    }

    /// <summary>Every statement of a block and of the blocks inside it.</summary>
    private static IEnumerable<IrStmt> AllStatements(IrBlock block) {
      foreach (var statement in block.Statements) {
        yield return statement;
        foreach (var inner in IrTree.Blocks(statement).SelectMany(AllStatements))
          yield return inner;
      }
    }

    /// <summary>Whether a class of the module stands outside the static class, whose code reaches its members through it.</summary>
    private bool HasOutsideClasses => this._module.Types.Any(type => type is IrClassType && !this.InModuleClass(type));

    /// <summary>A member of the static class as the classes outside it need it: internal where it was private and one of them reaches it, or where it is no function, constant or global of the module.</summary>
    private CsMember ExposedWhereReached(CsMember member) {
      var name = member switch { CsField field => field.Name, CsMethod method => method.Name, _ => null };
      if (name is null || !this.SpelledAs.TryGetValue(name, out var sources))
        return Exposed(member);

      return sources.Any(this.Reached.Contains) ? Exposed(member) : member;
    }

    private Dictionary<string, List<string>>? _spelledAs;

    /// <summary>The functions, constants and globals of the module by the C# name they have.</summary>
    private Dictionary<string, List<string>> SpelledAs {
      get {
        if (this._spelledAs is not null)
          return this._spelledAs;

        var named = this._module.Functions.Select(function => function.Name).Concat(this._module.Constants.Select(constant => constant.Name)).Concat(this._module.Globals.Select(global => global.Name));
        return this._spelledAs = named.Where(this._members.ContainsKey).GroupBy(name => this._members[name]).ToDictionary(group => group.Key, group => group.ToList());
      }
    }

    /// <summary>
    /// The visibility of a static field of a class: as the global says, private only where no code
    /// outside the class reaches it, internal otherwise.
    /// </summary>
    private string StaticFieldVisibility(IrClassType type, IrGlobal global) {
      if (global.Visibility != IrVisibility.Private)
        return Visibility(global.Visibility);

      var reached = this._module.Functions.Where(function => !this.Within(this.Owners.GetValueOrDefault(function.Name), type))
        .Any(function => IrTree.Nodes(function.Body).Any(node => node is IrGlobalRef reference && reference.Global == global)
          || AllStatements(function.Body).Any(statement => statement is IrGlobalAssign assignment && assignment.Global == global))
        || this._module.Globals.Where(other => other.Initializer is not null && !this.Within(this.OwnerOf(other), type))
          .Any(other => IrTree.Nodes(other.Initializer!).Any(node => node is IrGlobalRef reference && reference.Global == global));
      return reached || this.Unread(global) ? "internal" : "private";
    }

    /// <summary>
    /// Whether nothing reads a mutable global, as when the statements that read it are never run: C#
    /// warns of a private field that is assigned and never read (CS0414), not of an internal one.
    /// </summary>
    private bool Unread(IrGlobal global) => global.Mutability == IrGlobalMutability.Mutable
      && !this._module.Functions.Any(function => IrTree.Nodes(function.Body).Any(node => node is IrGlobalRef reference && reference.Global == global))
      && !this._module.Globals.Any(other => other.Initializer is not null && IrTree.Nodes(other.Initializer).Any(node => node is IrGlobalRef reference && reference.Global == global));

    #endregion

    #region Constants and read-only globals

    /// <summary>
    /// The modifiers of a global after its visibility: a constant <c>const</c>, a read-only one or an
    /// array no statement replaces <c>static readonly</c>, a volatile one <c>static volatile</c> where C#
    /// takes the modifier (#2362), any other <c>static</c>.
    /// </summary>
    private IReadOnlyList<string> Storage(IrGlobal global) => global.Mutability switch {
      IrGlobalMutability.Constant => ["const"],
      IrGlobalMutability.ReadOnly => ["static", "readonly"],
      _ when global.IsVolatile => WithVolatile(["static"], true, global.Type),
      // An array global holds one array unless a statement replaces it (#3938): that one is a field like any written global.
      _ => global.Type.IsArray && !this.IsReplaced(global) ? ["static", "readonly"] : ["static"]
    };

    /// <summary>The array globals of the module a statement replaces (#3938), once asked for.</summary>
    private IReadOnlySet<string>? _replaced;

    /// <summary>Whether a statement gives an array global another array (#3938).</summary>
    private bool IsReplaced(IrGlobal global) => (this._replaced ??= IrReplacedGlobals.Of(this._module)).Contains(global.Name);

    #endregion

    #region Defaults

    /// <summary>The parameters with the values a caller may leave out, as optional parameters, where the language has them (C# 4).</summary>
    private List<CsParameter> WithDefaults(IrFunction function, List<CsParameter> parameters) {
      if (function.Defaults.Count == 0 || !this.Has(CSharpFeature.OptionalParameter))
        return parameters;

      var first = parameters.Count - function.Defaults.Count;
      return [.. parameters.Select((parameter, index) => index < first ? parameter : parameter with { Default = this.DefaultValue(function.Defaults[index - first]) })];
    }

    /// <summary>A default as C# writes it, a constant expression: <c>null</c> for none, the literal of a constant.</summary>
    private CsExpression DefaultValue(IrExpr value) => value is IrNone or IrNull ? new CsNullLiteral() : this.Stored(value);

    /// <summary>
    /// The overloads that stand for the defaults where the language has no optional parameters: per
    /// default from the last one back, one without the parameters from there on, which passes their values.
    /// </summary>
    private IEnumerable<CsMethod> DefaultOverloads(IrFunction function, CsMethod method, bool instance) {
      if (function.Defaults.Count == 0 || this.Has(CSharpFeature.OptionalParameter) || method.TypeParameters.Count > 0 || method.Body is null && method.ExpressionBody is null)
        yield break;

      var first = method.Parameters.Count - function.Defaults.Count;
      for (var kept = method.Parameters.Count - 1; kept >= first; --kept) {
        IReadOnlyList<CsExpression> arguments = [.. method.Parameters.Take(kept).Select(parameter => (CsExpression)new CsName(parameter.Name)),
          .. function.Defaults.Skip(kept - first).Select(this.DefaultValue)];
        CsExpression call = new CsInvocation(instance ? new CsMemberAccess(new CsName("this"), method.Name) : new CsName(method.Name), arguments);
        CsStatement statement = function.ReturnType == IrType.Void ? new CsExpressionStatement(call) : new CsReturn(call);
        yield return method with {
          Modifiers = [.. method.Modifiers.Where(modifier => modifier is "public" or "internal" or "protected" or "private" or "static" or "unsafe")],
          Parameters = [.. method.Parameters.Take(kept)],
          Body = new CsBlock([statement]),
          ExpressionBody = null,
          IsHelper = false
        };
      }
    }

    /// <summary>Whether a method of the name taking parameters of those types stands among members already, which an overload would repeat.</summary>
    private static bool SameSignature(IEnumerable<CsMember> members, CsMethod overload)
      => members.OfType<CsMethod>().Any(other => other.Name == overload.Name && other.Parameters.Select(parameter => parameter.ParameterType.Name).SequenceEqual(overload.Parameters.Select(parameter => parameter.ParameterType.Name)));

    /// <summary>The constructors that stand for the defaults where the language has no optional parameters, each <c>: this(…)</c> with the values.</summary>
    private IEnumerable<CsConstructor> DefaultConstructors(IrFunction function, CsConstructor constructor) {
      if (function.Defaults.Count == 0 || this.Has(CSharpFeature.OptionalParameter))
        yield break;

      var first = constructor.Parameters.Count - function.Defaults.Count;
      for (var kept = constructor.Parameters.Count - 1; kept >= first; --kept)
        yield return new CsConstructor(constructor.Modifiers, constructor.Name, [.. constructor.Parameters.Take(kept)], new CsBlock([])) {
          Chained = [.. constructor.Parameters.Take(kept).Select(parameter => (CsExpression)new CsName(parameter.Name)), .. function.Defaults.Skip(kept - first).Select(this.DefaultValue)]
        };
    }

    #endregion

  }

}
