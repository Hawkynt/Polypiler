using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.Go.Syntax;

namespace Polypiler.Core.Backends.Go.Passes;

/// <summary>
/// The types of the elements a store into a slice may change (#4426). Go reads memory as one type alone, so no store into a
/// <c>[]uint32</c> changes a <c>[]uint8</c>, whoever has either. A type is read off the declarations of the package;
/// where none is found, or two that differ, the store may change anything.
/// </summary>
internal sealed class GoStoredTypes {

  /// <summary>What a store changes that may be of any type.</summary>
  public const string Any = "";

  /// <summary>What the numbers of <c>math/big</c> are made of, which nobody else has a slice of.</summary>
  private const string BigWord = "big.Word";

  private static readonly HashSet<string> _scalars = new(StringComparer.Ordinal) { "bool", "string", "int", "uint", "int8", "int16", "int32", "int64", "uint8", "uint16", "uint32", "uint64", "float32", "float64", "uintptr", "complex64", "complex128" };

  /// <summary>The methods of a <c>*big.Int</c> that give their receiver back.</summary>
  private static readonly HashSet<string> _bigResults = new(StringComparer.Ordinal) { "Abs", "Add", "And", "AndNot", "Div", "Exp", "GCD", "Lsh", "Mod", "Mul", "Neg", "Not", "Or", "Quo", "Rem", "Rsh", "Set", "SetBit", "SetBytes", "SetInt64", "SetUint64", "Sub", "Xor" };

  /// <summary>The functions of <c>slices</c> that give a slice of the type of their first argument.</summary>
  private static readonly HashSet<string> _sliceResults = new(StringComparer.Ordinal) { "Clip", "Clone", "Compact", "Concat", "Delete", "Grow", "Insert", "Replace" };

  private static readonly GoExpr _big = new GoStar(new GoSelector(new GoIdent("big"), "Int"));

  /// <summary>The declared types without parameters.</summary>
  private readonly Dictionary<string, GoExpr> _types;

  /// <summary>The types of the fields by their names, of all structs of the package.</summary>
  private readonly Dictionary<string, List<GoExpr?>> _fields = new(StringComparer.Ordinal);

  /// <summary>The types of the only results, by the names of the functions and of the methods.</summary>
  private readonly Dictionary<string, List<GoExpr?>> _functions;

  private readonly Dictionary<string, List<GoExpr?>> _methods;

  private readonly Scope _globals;

  /// <summary>Reads the declarations of a package.</summary>
  /// <param name="tree">The package.</param>
  public GoStoredTypes(GoFile tree) {
    var types = tree.Declarations.OfType<GoTypeDecl>().ToList();
    this._types = types.Where(type => type.TypeParameters.Count == 0).GroupBy(type => type.Name, StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.First().Declared, StringComparer.Ordinal);
    foreach (var (type, isGeneric) in types.SelectMany(type => GoSyntaxRewriter.DescendantsAndSelf(type).OfType<GoStructType>().Select(declared => (declared, type.TypeParameters.Count > 0))))
      foreach (var field in type.Fields)
        foreach (var name in field.Names)
          Add(this._fields, name, isGeneric ? null : field.FieldType);

    var functions = tree.Declarations.OfType<GoFuncDecl>().ToList();
    this._functions = Results(functions.Where(function => function.Receiver is null));
    this._methods = Results(functions.Where(function => function.Receiver is not null));
    this._globals = new(this, null);
    foreach (var variable in tree.Declarations.OfType<GoVarDecl>())
      this._globals.Declare(variable.Spec);
  }

  /// <summary>The variables of a function.</summary>
  /// <param name="function">A function or a method of the package.</param>
  public Scope Of(GoFuncDecl function) {
    var scope = new Scope(this, this._globals) { IsGeneric = IsGeneric(function) };
    if (!scope.IsGeneric)
      foreach (var node in new GoNode[] { function.Signature, function.Body }.Concat(function.Receiver is { } receiver ? [receiver] : []).SelectMany(GoSyntaxRewriter.DescendantsAndSelf))
        scope.Declare(node);

    return scope;
  }

  private static bool IsGeneric(GoFuncDecl function) => function.TypeParameters.Count > 0 || function.Receiver is { FieldType: var type } && GoSyntaxRewriter.DescendantsAndSelf(type).Any(node => node is GoIndex or GoInstance);

  private static Dictionary<string, List<GoExpr?>> Results(IEnumerable<GoFuncDecl> functions) {
    var results = new Dictionary<string, List<GoExpr?>>(StringComparer.Ordinal);
    foreach (var function in functions)
      Add(results, function.Name, function.Signature.Results is [{ Names.Count: < 2, FieldType: var type }] && !IsGeneric(function) ? type : null);

    return results;
  }

  private static void Add<T>(Dictionary<string, List<T>> all, string name, T one) {
    if (!all.TryGetValue(name, out var list))
      all[name] = list = [];

    list.Add(one);
  }

  /// <summary>The type all of a name have; <see langword="null"/> where one is not known or two differ.</summary>
  private GoExpr? Common(IReadOnlyList<GoExpr?>? types)
    => types is [{ } first, ..] && this.Text(first) is { } text && types.All(type => type is not null && this.Text(type) == text) ? first : null;

  /// <summary>What a type is written as; <see langword="null"/> for one nobody asks for.</summary>
  private string? Text(GoExpr type) => type switch {
    GoIdent { Name: "byte" } => "uint8",
    GoIdent { Name: "rune" } => "int32",
    GoIdent { Name: var name } => name,
    GoSelector { Target: GoIdent { Name: var package }, Name: var name } => package + "." + name,
    GoStar { Operand: var held } when this.Text(held) is { } text => "*" + text,
    GoArrayType { Length: null, Element: var element } when this.Text(element) is { } text => "[]" + text,
    GoArrayType { Length: GoInt { Value: var length }, Element: var element } when this.Text(element) is { } text => "[" + length + "]" + text,
    GoMapType { Key: var key, Value: var value } when this.Text(key) is { } from && this.Text(value) is { } to => "map[" + from + "]" + to,
    _ => null
  };

  /// <summary>A type behind the names the package gives it.</summary>
  private GoExpr? Resolved(GoExpr? type) {
    for (var depth = 0; depth < 8 && type is GoIdent { Name: var name } && this._types.TryGetValue(name, out var declared); ++depth)
      type = declared;

    return type;
  }

  /// <summary>What a store into the elements of an array or a slice, or of one a pointer leads to, changes.</summary>
  private string? Stored(GoExpr? type) => this.Resolved(type) switch {
    GoIdent { Name: var name } when _scalars.Contains(name) => null,
    GoStar { Operand: GoSelector { Target: GoIdent { Name: "big" }, Name: "Int" } } => BigWord,
    GoStar { Operand: var held } => this.Resolved(held) is GoArrayType { Element: var element } ? this.Changed(element) : Any,
    GoArrayType { Element: var element } => this.Changed(element),
    _ => Any
  };

  /// <summary>What changes with an element: an array changes with all it has, and nobody follows a struct or a pointer.</summary>
  private string Changed(GoExpr element) => this.Resolved(element) switch {
    GoArrayType { Length: not null, Element: var inner } => this.Changed(inner),
    GoIdent type when _scalars.Contains(this.Text(type)!) => this.Text(type)!,
    _ => Any
  };

  /// <summary>The variables of a function, and the types of what is made of them.</summary>
  /// <param name="package">The package.</param>
  /// <param name="outer">The variables of the package; <see langword="null"/> for those themselves.</param>
  internal sealed class Scope(GoStoredTypes package, Scope? outer) {

    /// <summary>What gives each declaration of a name its type, <see langword="null"/> where nothing is known of it.</summary>
    private readonly Dictionary<string, List<Func<GoExpr?>?>> _declared = new(StringComparer.Ordinal);

    /// <summary>The types found; <see langword="null"/> also for a name that is just looked at.</summary>
    private readonly Dictionary<string, GoExpr?> _known = new(StringComparer.Ordinal);

    /// <summary>Whether a name may stand for a type the function is given: then nothing is known.</summary>
    public bool IsGeneric { get; init; }

    /// <summary>The type of the elements a store into a slice changes.</summary>
    /// <param name="slice">The slice, the array or the pointer to one.</param>
    /// <returns>The name of the type, <see cref="Any"/> where nobody knows, or <see langword="null"/> for a value that has no elements to store into.</returns>
    public string? StoredInto(GoExpr slice) => this.IsGeneric ? Any : package.Stored(this.TypeOf(slice));

    /// <summary>The type of the elements that change with a place that gets another value: those of an array, and what a pointer leads to.</summary>
    /// <param name="place">A variable, a field, or what a pointer leads to.</param>
    /// <returns>The name of the type, <see cref="Any"/> where nobody knows, or <see langword="null"/> where no slice has an element there.</returns>
    public string? StoredAs(GoExpr place) => this.IsGeneric ? Any : package.Resolved(this.TypeOf(place)) switch {
      GoArrayType { Length: null } or GoMapType or GoStar => null,
      GoArrayType { Element: var element } => package.Changed(element),
      GoIdent type when _scalars.Contains(package.Text(type)!) => place is GoStar ? package.Text(type) : null,
      _ => Any
    };

    /// <summary>Whether a variable is no function a loop may call.</summary>
    /// <param name="name">The variable.</param>
    public bool IsData(string name) => package.Resolved(this.TypeOf(new GoIdent(name))) is GoArrayType or GoMapType or GoStar or GoIdent { Name: "string" or "int" or "int32" or "int64" };

    /// <summary>Whether a value is an array of scalars or of such arrays, of types without a name: then no method takes the address of a part of it.</summary>
    /// <param name="value">The value.</param>
    public bool IsArray(GoExpr value) {
      if (this.IsGeneric || this.TypeOf(value) is not GoArrayType { Length: not null, Element: var element })
        return false;

      while (element is GoArrayType { Length: not null, Element: var inner })
        element = inner;

      return element is GoIdent { Name: var name } && !package._types.ContainsKey(name);
    }

    /// <summary>Takes in what a node declares.</summary>
    /// <param name="node">A node of the function.</param>
    public void Declare(GoNode node) {
      switch (node) {
        case GoAssign { Op: ":=", Left: var left, Right: var right }:
          for (var index = 0; index < left.Count; ++index) {
            var value = left.Count == right.Count ? right[index] : null;
            Add(this._declared, ((GoIdent)left[index]).Name, value is null ? null : () => this.TypeOf(value));
          }

          break;
        case GoValueSpec { Names: var names, SpecType: var type, Values: var values }:
          for (var index = 0; index < names.Count; ++index) {
            var value = names.Count == values.Count ? values[index] : null;
            Add(this._declared, names[index], type is not null ? () => type : value is null ? null : () => this.TypeOf(value));
          }

          break;
        case GoRange { Define: true, Key: var key, Value: var element, Over: var over }:
          if (key is GoIdent { Name: var counter })
            Add(this._declared, counter, null);

          if (element is GoIdent { Name: var one })
            Add(this._declared, one, () => this.ElementOf(over));

          break;
        case GoField { Names: var fields, FieldType: var type }:
          foreach (var field in fields)
            Add(this._declared, field, () => type);

          break;
        case GoSwitch { Bound: { } bound }:
          Add(this._declared, bound, null);
          break;
      }
    }

    private bool Declares(string name) => this._declared.ContainsKey(name) || outer?.Declares(name) == true;

    private GoExpr? TypeOf(GoExpr expression) => expression switch {
      GoIdent { Name: "true" or "false" } => new GoIdent("bool"),
      GoIdent { Name: var name } => this.Named(name),
      GoStar { Operand: var pointer } => package.Resolved(this.TypeOf(pointer)) is GoStar { Operand: var held } ? held : null,
      GoUnary { Op: "&", Operand: var place } => this.TypeOf(place) is { } type ? new GoStar(type) : null,
      GoSliceExpr { Target: var whole } => this.Sliced(whole),
      GoIndex { Target: var whole } => this.ElementOf(whole),
      GoSelector { Name: var field } => package.Common(package._fields.GetValueOrDefault(field)),
      GoComposite { LiteralType: var type } => type,
      GoTypeAssert { AssertedType: var type } => type,
      GoCall call => this.ResultOf(call),
      _ => null
    };

    private GoExpr? Named(string name) {
      if (!this._declared.TryGetValue(name, out var declarations))
        return outer?.Named(name);

      if (this._known.TryGetValue(name, out var known))
        return known;

      this._known[name] = null;
      return this._known[name] = package.Common([.. declarations.Select(declaration => declaration?.Invoke())]);
    }

    private GoExpr? Sliced(GoExpr whole) => package.Resolved(this.TypeOf(whole)) switch {
      GoArrayType { Element: var element } => new GoArrayType(null, element),
      GoStar { Operand: var held } when package.Resolved(held) is GoArrayType { Element: var element } => new GoArrayType(null, element),
      _ => null
    };

    private GoExpr? ElementOf(GoExpr whole) => package.Resolved(this.TypeOf(whole)) switch {
      GoArrayType { Element: var element } => element,
      GoMapType { Value: var value } => value,
      GoStar { Operand: var held } when package.Resolved(held) is GoArrayType { Element: var element } => element,
      _ => null
    };

    private GoExpr? ResultOf(GoCall call) => call switch {
      { Callee: GoArrayType type } => type,
      { Callee: GoIdent { Name: var name } } when !this.Declares(name) && package._functions.TryGetValue(name, out var results) => package.Common(results),
      { Callee: GoIdent { Name: "make" }, Arguments: [var type, ..] } when !this.Declares("make") => type,
      { Callee: GoIdent { Name: "append" }, Arguments: [var list, ..] } when !this.Declares("append") => this.TypeOf(list),
      { Callee: GoIdent { Name: "new" }, Arguments: [var made] } when !this.Declares("new") => this.IsType(made) ? new GoStar(made) : this.TypeOf(made) is { } type ? new GoStar(type) : null,
      { Callee: GoIdent { Name: var name } converted } when !this.Declares(name) && this.IsType(converted) => converted,
      { Callee: GoSelector { Target: GoIdent { Name: "slices" }, Name: var name }, Arguments: [var list, ..] } when !this.Declares("slices") && _sliceResults.Contains(name) => this.TypeOf(list),
      { Callee: GoSelector { Target: GoIdent { Name: "big" }, Name: "NewInt" } } when !this.Declares("big") => _big,
      { Callee: GoSelector { Target: var number, Name: var name } } when _bigResults.Contains(name) && this.TypeOf(number) is GoStar { Operand: GoSelector { Target: GoIdent { Name: "big" }, Name: "Int" } } => _big,
      { Callee: GoSelector { Target: var receiver, Name: var name } } when package._methods.TryGetValue(name, out var results) && !package._fields.ContainsKey(name) && (!char.IsUpper(name[0]) || this.IsOwn(receiver)) => package.Common(results),
      _ => null
    };

    /// <summary>Whether the package declares the type of a value, or of what it points to.</summary>
    private bool IsOwn(GoExpr value) => (this.TypeOf(value) is var type && type is GoStar { Operand: var held } ? held : type) is GoIdent { Name: var name } && package._types.ContainsKey(name);

    private bool IsType(GoExpr expression) => expression switch {
      GoIdent { Name: var name } => !this.Declares(name) && (_scalars.Contains(package.Text(expression)!) || package._types.ContainsKey(name)),
      GoSelector { Target: GoIdent { Name: "big" }, Name: "Int" } => !this.Declares("big"),
      GoArrayType or GoMapType or GoFuncType or GoStructType or GoInterfaceType => true,
      GoStar { Operand: var held } => this.IsType(held),
      _ => false
    };

  }

}
