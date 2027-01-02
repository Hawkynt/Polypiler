using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Polypiler.Core.Frontends.PowerBasic.Lowering;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.PowerBasic.Parsing;

/// <summary>
/// pb36's compile-time generics (#4220) monomorphized after parsing, as PB-Compiler does it (docs/PB36-LANGUAGE.md,
/// "Generics"): every <c>TYPE Name OF T</c> used as <c>Name OF type</c> becomes the plain <c>TYPE Name@Type</c> with
/// its methods, every <c>SUB</c> or <c>FUNCTION Name OF T</c> called becomes the plain procedure <c>Name@Type</c>, its
/// type arguments given (<c>Max OF LONG (a, b)</c>) or inferred from the types of the arguments. The templates
/// themselves leave the program; each instance stands before the statement that first needs it, the instances it
/// needs before it.
/// </summary>
internal sealed class PbGenerics {

  /// <summary>What a variable's declaration says of its type: the type, or the value pb36's <c>DIM x = value</c> (#4143) takes it from.</summary>
  private readonly record struct Declared(PbTypeRef? Type, PbExpr? Value);

  /// <summary>The kind of a number, with the values it can take where pb36's exact arithmetic (#4166) or a literal tells them.</summary>
  private readonly record struct Number(PbKind Kind, (Int128 Low, Int128 High)? Range);

  private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;

  /// <summary>The types of the integer and floating-point keywords, which <c>AS NUMERIC</c> admits.</summary>
  private static readonly HashSet<string> Numeric = new(Names) { "INTEGER", "LONG", "QUAD", "BYTE", "WORD", "DWORD", "SINGLE", "DOUBLE", "EXT", "FIX", "BCD" };

  private static readonly Dictionary<string, string> Suffixes = new() {
    ["%"] = "INTEGER", ["&"] = "LONG", ["&&"] = "QUAD", ["?"] = "BYTE", ["??"] = "WORD", ["???"] = "DWORD",
    ["!"] = "SINGLE", ["#"] = "DOUBLE", ["##"] = "EXT", ["@"] = "FIX", ["@@"] = "BCD", ["$"] = "STRING"
  };

  private static readonly Dictionary<string, string> DefTypes = new() {
    ["DEFINT"] = "INTEGER", ["DEFLNG"] = "LONG", ["DEFQUD"] = "QUAD", ["DEFBYT"] = "BYTE", ["DEFWRD"] = "WORD", ["DEFDWD"] = "DWORD",
    ["DEFSNG"] = "SINGLE", ["DEFDBL"] = "DOUBLE", ["DEFEXT"] = "EXT", ["DEFFIX"] = "FIX", ["DEFBCD"] = "BCD", ["DEFSTR"] = "STRING", ["DEFFLX"] = "STRING"
  };

  private readonly Dictionary<string, PbTypeDeclaration> _types = new(Names);
  private readonly Dictionary<string, PbProcedure> _templates = new(Names);
  private readonly Dictionary<string, PbTypeDeclaration> _records = new(Names);
  private readonly Dictionary<string, PbProcedure> _functions = new(Names);
  private readonly Dictionary<string, Declared> _main = new(Names);
  private readonly Dictionary<string, PbExpr> _equates = new(Names);
  /// <summary>The type aliases and the names of the <c>ENUM</c>s (#4242), each with the type it names.</summary>
  private readonly Dictionary<string, PbTypeRef> _aliases = new(Names);

  /// <summary>The members of the <c>ENUM</c>s with their type, <see langword="null"/> for one whose name the program also assigns as a variable.</summary>
  private readonly Dictionary<string, PbTypeRef?> _members = new(Names);

  /// <summary>The instances of the generic <c>TYPE</c>s, each with the use it came from: <c>Stack@Long</c> with <c>Stack OF LONG</c>.</summary>
  private readonly Dictionary<string, PbTypeRef> _origins = new(Names);

  private readonly HashSet<string> _instances = new(Names);
  private readonly HashSet<string> _building = new(Names);
  private readonly List<PbStatement> _emitted = [];
  private readonly string[] _defaults = [.. Enumerable.Repeat("SINGLE", 26)];
  private Dictionary<string, PbTypeRef> _substitution = new(Names);
  private Dictionary<string, Declared> _scope;
  private PbVariable? _field;

  private PbGenerics(PbProgram program) {
    this._scope = this._main;
    foreach (var statement in program.Statements)
      switch (statement) {
        case PbTypeDeclaration { TypeParameters.Count: > 0 } template:
          this._types[template.Name] = template;
          break;
        case PbProcedure { TypeParameters.Count: > 0 } template:
          this._templates[template.Name] = template;
          break;
        case PbTypeDeclaration record:
          this._records[record.Name] = record;
          break;
        case PbProcedure { IsFunction: true } function:
          this._functions[function.Name] = function;
          break;
        case PbEquate equate:
          this._equates[equate.Name] = equate.Value;
          break;
        case PbTypeAlias alias:
          this._aliases[alias.Name] = alias.Type;
          break;
        case PbEnum enumeration:
          this._aliases[enumeration.Name] = enumeration.Type ?? Keyword("INTEGER", enumeration.At);
          foreach (var member in enumeration.Members)
            this._members[member.Name] = this._aliases[enumeration.Name];
          break;
        case PbDefType defType:
          foreach (var (from, to) in defType.Ranges)
            for (var letter = char.ToUpperInvariant(from); letter <= char.ToUpperInvariant(to); ++letter)
              this._defaults[letter - 'A'] = DefTypes[defType.Type];
          break;
      }

    foreach (var statement in program.Statements)
      Declare(statement, this._main);
    if (this._members.Count > 0)
      foreach (var statement in program.Statements)
        this.Reassigned(statement);
  }

  /// <summary>Forgets the type of the members whose names a statement assigns: each is a variable of its own from there on.</summary>
  private void Reassigned(object node) {
    if (node is PbAssign { Target: PbName { Suffix: "" } assigned } && this._members.ContainsKey(assigned.Name))
      this._members[assigned.Name] = null;
    foreach (var child in Children(node))
      this.Reassigned(child);
  }

  /// <summary>The program with its generics monomorphized.</summary>
  /// <exception cref="PbSyntaxException">A generic is used with the wrong number of type arguments, with one its constraint rejects, or without type arguments that can be inferred.</exception>
  public static PbProgram Expand(PbProgram program) => new PbGenerics(program).Run(program);

  private PbProgram Run(PbProgram program) {
    var statements = new List<PbStatement>();
    foreach (var statement in program.Statements) {
      if (statement is PbTypeDeclaration { TypeParameters.Count: > 0 } or PbProcedure { TypeParameters.Count: > 0 })
        continue;
      var rewritten = statement is PbProcedure procedure ? this.InScope(procedure) : (PbStatement)this.Rewrite(statement);
      statements.AddRange(this._emitted);
      this._emitted.Clear();
      statements.Add(rewritten);
    }

    return new(statements);
  }

  #region Instances

  /// <summary>The name of the instance of a generic <c>TYPE</c> for its type arguments, built with its methods when it is new.</summary>
  private string TypeInstance(PbTypeRef reference, List<PbTypeRef> arguments) {
    // pbc lets a parameter or a field name type arguments of a TYPE that takes none, and drops them.
    if (!this._types.TryGetValue(reference.Name, out var template))
      return reference.Name;
    var name = this.Checked($"TYPE {template.Name}", template.Name, template.TypeParameters, arguments, reference.At);
    if (this._building.Contains(name)) {
      if (reference.IsPointer)
        return name;
      var field = this._field!;
      throw Error(field.At, $"recursive TYPE {name}: field {field.Name} contains itself by value");
    }

    if (!this._instances.Add(name))
      return name;

    this._origins[name] = reference with { Arguments = arguments };
    var (substitution, scope, outer) = (this._substitution, this._scope, this._field);
    this._substitution = Bound(template.TypeParameters, arguments);
    // The receiver THIS of a method is typed with the template's own name.
    this._substitution[template.Name.ToUpperInvariant()] = new PbTypeRef(name.ToUpperInvariant(), null, template.At);
    this._scope = this._main;
    this._building.Add(name);
    var fields = new List<PbVariable>();
    foreach (var field in template.Fields) {
      this._field = field;
      fields.Add((PbVariable)this.Rewrite(field));
    }

    var accessors = this.Accessors(template);
    this._building.Remove(name);
    this._field = outer;
    var declaration = template with { Name = name, Fields = fields, Methods = accessors, TypeParameters = [] };
    this._records[name] = declaration;
    this._emitted.Add(declaration);
    foreach (var method in template.Methods) {
      var instance = this.InScope(method with { Name = name + method.Name[template.Name.Length..] });
      if (instance.IsFunction)
        this._functions[instance.Name] = instance;
      this._emitted.Add(instance);
    }

    (this._substitution, this._scope) = (substitution, scope);
    return name;
  }

  /// <summary>
  /// The property accessors (#4178) of a <c>TYPE</c> that name <c>FIELD</c>, their types concrete: the record takes
  /// the hidden field from them, so the instance that types it stands before the record as that of a field does.
  /// </summary>
  private List<PbProcedure> Accessors(PbTypeDeclaration declaration) {
    var accessors = new List<PbProcedure>();
    foreach (var accessor in declaration.Methods.Where(method => method.Backing is not null && method.Body.Any(NamesField))) {
      this._field = new(accessor.Member!, "", [], false, BackingType(accessor), false, accessor.At);
      accessors.Add(accessor with {
        Returns = accessor.Returns is { } returns ? this.Concrete(returns) : null,
        Parameters = [.. accessor.Parameters.Select(parameter => parameter.Type is { } type ? parameter with { Type = this.Concrete(type) } : parameter)]
      });
    }

    return accessors;
  }

  private static bool NamesField(object node) => node is PbName { Suffix: "" } name && Names.Equals(name.Name, PbParser.FieldWord) || Children(node).Any(NamesField);

  /// <summary>The type of the hidden field of an accessor: what a <c>GET</c> returns, what a <c>SET</c> is given.</summary>
  private static PbTypeRef? BackingType(PbProcedure accessor) => accessor.Returns ?? accessor.Parameters[^1].Type;

  /// <summary>The name of the instance of a generic procedure a call names, built when it is new.</summary>
  private string ProcedureInstance(string called, PbAt at, IReadOnlyList<PbTypeRef>? given, IReadOnlyList<PbExpr> arguments) {
    var template = this._templates[called];
    var kind = (template.IsFunction ? "FUNCTION " : "SUB ") + template.Name;
    var types = given is null ? this.Inferred(template, kind, arguments, at) : [.. given.Select(this.Concrete)];
    var name = this.Checked(kind, template.Name, template.TypeParameters, types, at);
    if (!this._instances.Add(name))
      return name;

    var (substitution, scope) = (this._substitution, this._scope);
    this._substitution = Bound(template.TypeParameters, types);
    var instance = this.InScope(template with { Name = name, Template = template.Name, TypeParameters = [] });
    (this._substitution, this._scope) = (substitution, scope);
    if (instance.IsFunction)
      this._functions[name] = instance;
    this._emitted.Add(instance);
    return name;
  }

  /// <summary>The instance name of a generic for its type arguments, checked for their number and the constraints.</summary>
  private string Checked(string kind, string template, IReadOnlyList<PbTypeParameter> parameters, List<PbTypeRef> arguments, PbAt at) {
    if (arguments.Count != parameters.Count)
      throw Error(at, $"generic {kind} takes {parameters.Count} type argument(s), got {arguments.Count}");
    for (var index = 0; index < parameters.Count; ++index)
      if (parameters[index].Constraint == "NUMERIC" && !IsNumeric(this.Unaliased(arguments[index])))
        throw Error(at, $"generic {template}: type argument for '{parameters[index].Name}' violates constraint NUMERIC");
    return template + string.Concat(arguments.Select(argument => "@" + this.Spelled(argument)));
  }

  private static bool IsNumeric(PbTypeRef type) => type is { IsNullable: false, IsPointer: false } && Numeric.Contains(type.Name);

  /// <summary>The type arguments of a call of a generic procedure, from the types of the arguments its parameters of a type parameter take.</summary>
  private List<PbTypeRef> Inferred(PbProcedure template, string kind, IReadOnlyList<PbExpr> arguments, PbAt at) {
    var bound = new Dictionary<string, PbTypeRef>(Names);
    for (var index = 0; index < Math.Min(template.Parameters.Count, arguments.Count); ++index) {
      if (template.Parameters[index].Type is not { } pattern || Mentioned(pattern) is not { } mentioned)
        continue;
      // an argument that does not tell its type is no reason to take the other arguments' word for it
      if (this.TypeOf(arguments[index]) is not { } actual)
        throw Uninferred(mentioned);
      if (!Unified(pattern, actual))
        throw Error(at, $"conflicting inference for generic {kind}");
    }

    foreach (var parameter in template.TypeParameters)
      if (!bound.ContainsKey(parameter.Name))
        throw Uninferred(parameter.Name);
    return [.. template.TypeParameters.Select(parameter => bound[parameter.Name])];

    string? Mentioned(PbTypeRef pattern)
      => pattern.Arguments is { } inner ? inner.Select(Mentioned).FirstOrDefault(name => name is not null)
        : template.TypeParameters.FirstOrDefault(parameter => Names.Equals(parameter.Name, pattern.Name))?.Name;

    // Box OF T takes T from a Box OF LONG, T PTR from a pointer, T alone the whole type
    bool Unified(PbTypeRef pattern, PbTypeRef actual) {
      if (Mentioned(pattern) is null)
        return true;
      if (pattern.Arguments is { } inner)
        return this._origins.TryGetValue(actual.Name, out var origin) && Names.Equals(origin.Name, pattern.Name) && actual.IsPointer == pattern.IsPointer
          && inner.Zip(origin.Arguments!).All(pair => Unified(pair.First, pair.Second));
      if (pattern.IsPointer) {
        if (!actual.IsPointer)
          return true;
        actual = actual with { IsPointer = false };
      }

      if (bound.TryAdd(pattern.Name, actual))
        return true;
      return Key(this.Unaliased(bound[pattern.Name])) == Key(this.Unaliased(actual));
    }

    PbSyntaxException Uninferred(string parameter) => Error(at, $"cannot infer type parameter '{parameter}' of generic {kind} from the arguments (give explicit type arguments: {template.Name} OF <type>)");
  }

  private static Dictionary<string, PbTypeRef> Bound(IReadOnlyList<PbTypeParameter> parameters, List<PbTypeRef> arguments) {
    var bound = new Dictionary<string, PbTypeRef>(Names);
    for (var index = 0; index < parameters.Count; ++index)
      bound[parameters[index].Name] = arguments[index];
    return bound;
  }

  /// <summary>How a type argument is spelled in an instance name: <c>Long</c>, <c>String*5</c>, a record by its name.</summary>
  private string Spelled(PbTypeRef type) {
    var name = this._records.TryGetValue(type.Name, out var record) ? record.Name : type.Name[..1] + type.Name[1..].ToLowerInvariant();
    return name + (type.Length is null ? "" : "*" + LengthKey(type.Length)) + (type.IsPointer ? "Ptr" : "") + (type.IsNullable ? "?" : "");
  }

  private static string Key(PbTypeRef type) => type.Name.ToUpperInvariant() + (type.Length is null ? "" : "*" + LengthKey(type.Length)) + (type.IsPointer ? " PTR" : "") + (type.IsNullable ? "?" : "");

  private static string LengthKey(PbExpr length) => length is PbInteger integer ? integer.Value.ToString(System.Globalization.CultureInfo.InvariantCulture) : "?";

  #endregion

  #region Types of arguments

  /// <summary>The type of an argument as far as inference needs it, <see langword="null"/> where it cannot tell.</summary>
  private PbTypeRef? TypeOf(PbExpr expression) => this.Written(expression) is { } type ? this.Unaliased(type) : null;

  /// <summary>A type with its aliases and <c>ENUM</c> names resolved as the lowering resolves them; a chain that comes back to itself, which the lowering refuses, ends somewhere on it.</summary>
  private PbTypeRef Unaliased(PbTypeRef type) {
    for (var step = 0; step < this._aliases.Count && !type.IsPointer && this._aliases.TryGetValue(type.Name, out var target); ++step) {
      // the target stands outside every template, so the type parameters in scope are none of its names
      var substitution = this._substitution;
      this._substitution = new(Names);
      target = this.Concrete(target);
      this._substitution = substitution;
      type = target with { At = type.At, IsNullable = type.IsNullable || target.IsNullable };
    }

    return type;
  }

  /// <summary>The type of an argument as its declaration writes it, which may be an alias.</summary>
  private PbTypeRef? Written(PbExpr expression) => expression switch {
    PbInteger { Suffix.Length: > 0 } integer => Keyword(Suffixes[integer.Suffix], integer.At),
    PbInteger { Radix: true } integer => Keyword(integer.Bits <= 16 ? "INTEGER" : integer.Bits <= 32 ? "LONG" : "QUAD", integer.At),
    PbInteger integer => Keyword(integer.Value is >= short.MinValue and <= short.MaxValue ? "INTEGER" : integer.Value is >= int.MinValue and <= int.MaxValue ? "LONG" : "QUAD", integer.At),
    PbFloat { Suffix.Length: > 0 } number => Keyword(Suffixes[number.Suffix], number.At),
    PbFloat number => Keyword(number.Digits <= 7 && Math.Abs(number.Value) <= float.MaxValue ? "SINGLE" : "DOUBLE", number.At),
    PbString text => Keyword("STRING", text.At),
    PbParenthesized parenthesized => this.TypeOf(parenthesized.Inner),
    PbBinary { Operator: "+" } text when this.Held(text.Left) is { Name: "STRING" } && this.Held(text.Right) is { Name: "STRING" } => Keyword("STRING", text.At),
    PbUnary or PbBinary => this.Counted(expression, false) is { } number ? Keyword(number.Kind, expression.At) : null,
    PbTernary ternary => this.Widest(this.Held(ternary.WhenTrue), this.Held(ternary.WhenFalse)),
    PbCoalesce coalesce => this.Widest(this.Held(coalesce.Nullable), this.Held(coalesce.Default)),
    PbNullMember member => this.FieldOf(new PbMember(member.Nullable, member.Name, member.At, member.Suffix)),
    PbName name when Suffixes.TryGetValue(name.Suffix, out var keyword) => Keyword(keyword, name.At),
    PbName name when this._equates.ContainsKey(name.Name) => this.Equate(name.Name),
    PbName name when this._functions.TryGetValue(name.Name, out var function) && !this._scope.ContainsKey(name.Name) => this.Returned(function, name.At),
    PbName name when this._scope.ContainsKey(name.Name) => this.Variable(name.Name),
    PbName name => this._members.TryGetValue(name.Name, out var member) ? member : this.Default(name.Name, name.At),
    PbCall { Target: PbName name } call when this._functions.TryGetValue(name.Name, out var function) => this.Returned(function, call.At),
    PbCall { Target: PbName name } when Suffixes.TryGetValue(name.Suffix, out var keyword) => Keyword(keyword, name.At),
    PbCall { Target: PbName name } => this.Variable(name.Name),
    PbCall { Target: PbMember member } => this.FieldOf(member),
    PbMember member => this.FieldOf(member),
    _ => null
  };

  /// <summary>The type of an operand, of a nullable (#4208) that of the value it holds.</summary>
  private PbTypeRef? Held(PbExpr operand) => this.TypeOf(operand) is { } type ? type with { IsNullable = false } : null;

  /// <summary>The type of a ternary or of <c>??</c> over two values, as the lowering gives it: <c>STRING</c> of two strings, of two numbers the wider.</summary>
  private PbTypeRef? Widest(PbTypeRef? left, PbTypeRef? right) {
    if (left is { Name: "STRING" } && right is { Name: "STRING" })
      return Keyword("STRING", left.At);
    return left is not null && right is not null && Numeric.Contains(left.Name) && Numeric.Contains(right.Name)
      ? Keyword(PbLowerer.Widest(Kind(left), Kind(right)), left.At)
      : null;
  }

  private static PbKind Kind(PbTypeRef type) => Enum.Parse<PbKind>(type.Name, true);

  /// <summary>
  /// The kind of an operator's result, or of a number that is its operand, as the lowering types it: integer
  /// <c>+ - *</c> and negation exactly, of the narrowest type that holds every result (#4166), the others as the
  /// binder types them, where a <c>FIX</c> or a <c>BCD</c> computes as an <c>EXT</c>.
  /// </summary>
  /// <param name="folded">Whether an equate counts as its value, as it does in the value of another, and not as any of its type.</param>
  private Number? Counted(PbExpr expression, bool folded) {
    switch (expression) {
      case PbParenthesized parenthesized:
        return this.Counted(parenthesized.Inner, folded);
      case PbInteger { Suffix: not ("!" or "#" or "##" or "@" or "@@") } literal:
        var constant = PbLowerer.IntegerLiteral(literal);
        Int128 value = ((IrConst)constant.Expr).Value;
        return new(constant.Type.Kind, (value, value));
      case PbName name when folded && this._equates.TryGetValue(name.Name, out var equate):
        return this.WithoutEquate(name.Name, () => this.Counted(equate, true));
      case PbUnary unary:
        return this.Counted(unary.Operand, folded) is { } operand ? Applied(unary, Binary(operand)) : null;
      case PbBinary binary:
        if (this.Counted(binary.Left, folded) is not { } left || this.Counted(binary.Right, folded) is not { } right)
          return null;
        (left, right) = (Binary(left), Binary(right));
        if (binary.Operator is "=" or "<>" or "<" or ">" or "<=" or ">=")
          return new(PbKind.Integer, null);
        return binary.Operator is "+" or "-" or "*" && PbLowerer.IsExact(left.Kind) && PbLowerer.IsExact(right.Kind)
          ? Exact(PbLowerer.ExactRange(binary.Operator, RangeOf(left), RangeOf(right)))
          : new(PbLowerer.OperationKind(binary, left.Kind, right.Kind), null);
      default:
        return this.Held(expression) is { IsPointer: false } held && Numeric.Contains(held.Name) ? new(Kind(held), null) : null;
    }

    static Number Binary(Number number) => number.Kind is PbKind.Fix or PbKind.Bcd ? new(PbKind.Ext, null) : number;
  }

  private static Number Applied(PbUnary unary, Number operand) {
    if (unary.Operator == "NOT")
      return new(PbLowerer.IntegralOf(operand.Kind), null);
    if (!PbLowerer.IsExact(operand.Kind))
      return operand with { Range = null };
    var (low, high) = RangeOf(operand);
    // a suffixed literal keeps its suffix's type while the negated value fits it
    return unary.Operand is PbInteger { Suffix: not "" } && PbLowerer.FullRange(operand.Kind) is var full && -high >= full.Low && -high <= full.High
      ? new(operand.Kind, (-high, -high))
      : Exact((-high, -low));
  }

  private static Number Exact((Int128 Low, Int128 High) range) => new(PbLowerer.Holding(range.Low, range.High), range);

  private static (Int128 Low, Int128 High) RangeOf(Number number) => number.Range ?? PbLowerer.FullRange(number.Kind);

  /// <summary>
  /// The type of an equate: that of its value, which an operation gives by what it folds to; <see langword="null"/>
  /// for one this cannot fold.
  /// </summary>
  private PbTypeRef? Equate(string name) {
    var value = this._equates[name];
    while (value is PbParenthesized parenthesized)
      value = parenthesized.Inner;
    return this.WithoutEquate(name, () => this.TypeOf(value) is not { } type || value is not (PbUnary or PbBinary) || type.Name == "STRING" ? this.TypeOf(value)
      : this.Counted(value, true) is { Range: var (low, high) } number && low == high ? Keyword(number.Kind, type.At)
      : null);
  }

  /// <summary>What a question about an equate's value gives without the equate itself, which a value that reads its own equate would ask for again.</summary>
  private T WithoutEquate<T>(string name, Func<T> question) {
    var value = this._equates[name];
    this._equates.Remove(name);
    var answer = question();
    this._equates[name] = value;
    return answer;
  }

  /// <summary>The type of a declared variable, <see langword="null"/> for one that is not declared and for one whose value does not tell.</summary>
  private PbTypeRef? Variable(string name) {
    if (!this._scope.TryGetValue(name, out var declared))
      return null;
    if (declared.Type is { } type)
      return this.Concrete(type);
    // without the name itself, which a value that reads its own variable would ask for again
    this._scope.Remove(name);
    var started = this.Started(declared.Value!);
    this._scope[name] = declared;
    return started;
  }

  /// <summary>The type <c>DIM x = value</c> gives <c>x</c>, of a constructor call <c>Type(args)</c> (#4180) the <c>TYPE</c>.</summary>
  private PbTypeRef? Started(PbExpr value)
    => value is PbCall { Target: PbName { Suffix: "" } called } && !this._scope.ContainsKey(called.Name) && !this._functions.ContainsKey(called.Name)
      && this._records.TryGetValue(called.Name, out var record) && record.Methods.Any(method => Names.Equals(method.Name, record.Name + "." + record.Name))
      ? Keyword(record.Name.ToUpperInvariant(), value.At)
      : this.TypeOf(value);

  private PbTypeRef? Returned(PbProcedure function, PbAt at)
    => function.Returns is { } returns ? this.Concrete(returns) : Suffixes.TryGetValue(function.Suffix, out var keyword) ? Keyword(keyword, at) : this.Default(function.Name, at);

  /// <summary>The type a name without a suffix or a declaration has by its first letter; an equate no statement defines is an <c>INTEGER</c>, which the lowering then refuses.</summary>
  private PbTypeRef Default(string name, PbAt at) => Keyword(char.IsAsciiLetter(name[0]) ? this._defaults[char.ToUpperInvariant(name[0]) - 'A'] : "INTEGER", at);

  /// <summary>The type of a field of a record, or of what its <c>FUNCTION</c> member or its <c>PROPERTY GET</c> (#4178) returns.</summary>
  private PbTypeRef? FieldOf(PbMember member) {
    if (this.TypeOf(member.Target) is not { } type)
      return null;
    if (type.IsNullable && Names.Equals(member.Name, PbLowerer.HasValue))
      return Keyword("INTEGER", member.At);
    if (type.IsNullable && Names.Equals(member.Name, PbLowerer.NullableField))
      return type with { IsNullable = false };
    if (!this._records.TryGetValue(type.Name, out var record))
      return null;
    if (record.Fields.FirstOrDefault(field => Names.Equals(field.Name, member.Name)) is { } found)
      return found.Type ?? (Suffixes.TryGetValue(found.Suffix, out var keyword) ? Keyword(keyword, found.At) : null);
    return this._functions.TryGetValue(record.Name + "." + member.Name, out var method)
      || this._functions.TryGetValue(record.Name + ".get_" + member.Name, out method) && method.Accessor is not null
      ? this.Returned(method, member.At)
      : null;
  }

  private static PbTypeRef Keyword(string keyword, PbAt at) => new(keyword, null, at);

  private static PbTypeRef Keyword(PbKind kind, PbAt at) => Keyword(kind.ToString().ToUpperInvariant(), at);

  /// <summary>Notes the types of the variables a statement declares, outside procedures and <c>TYPE</c>s.</summary>
  private static void Declare(object node, Dictionary<string, Declared> scope) {
    switch (node) {
      case PbProcedure or PbTypeDeclaration:
        return;
      case PbDim dim:
        foreach (var variable in dim.Variables)
          if (variable.Inferred)
            scope[variable.Name] = new(null, variable.Initializer);
          else if ((variable.Type ?? (Suffixes.TryGetValue(variable.Suffix, out var keyword) ? Keyword(keyword, variable.At) : null)) is { } type)
            scope[variable.Name] = new(type, null);
        return;
    }

    foreach (var child in Children(node))
      Declare(child, scope);
  }

  #endregion

  #region Rewriting

  /// <summary>A procedure with its types substituted and its generic calls instantiated, the types of its own variables in scope.</summary>
  private PbProcedure InScope(PbProcedure procedure) {
    var scope = this._scope;
    this._scope = new(this._main, Names);
    foreach (var parameter in procedure.Parameters)
      if ((parameter.Type ?? (Suffixes.TryGetValue(parameter.Suffix, out var keyword) ? Keyword(keyword, parameter.At) : null)) is { } type)
        this._scope[parameter.Name] = new(type, null);
    if (procedure.Backing is not null && BackingType(procedure) is { } backing)
      this._scope[PbParser.FieldWord] = new(backing, null);
    foreach (var statement in procedure.Body)
      Declare(statement, this._scope);
    var rewritten = (PbProcedure)this.Rebuilt(procedure);
    this._scope = scope;
    return rewritten;
  }

  /// <summary>A type with the type parameters in scope substituted and a generic one instantiated.</summary>
  private PbTypeRef Concrete(PbTypeRef type) {
    if (type.Arguments is null) {
      if (!this._substitution.TryGetValue(type.Name, out var substituted))
        return (PbTypeRef)this.Rebuilt(type);
      // pbc drops the mark of T? when it substitutes T, and then refuses what the program does with the nullable
      return type.IsNullable
        ? throw Error(type.At, $"a nullable of the type parameter {type.Name} is not supported (give the nullable as the type argument, OF LONG?)")
        : substituted with { At = type.At, IsPointer = type.IsPointer || substituted.IsPointer };
    }

    var name = this.TypeInstance(type, [.. type.Arguments.Select(this.Concrete)]);
    return new(name.ToUpperInvariant(), null, type.At) { IsPointer = type.IsPointer, IsNullable = type.IsNullable };
  }

  private object Rewrite(object node) {
    switch (node) {
      case PbTypeRef type:
        return this.Concrete(type);
      case PbVariable { Type: { Arguments: null } type } variable when this._types.ContainsKey(type.Name) && !this._substitution.ContainsKey(type.Name):
        throw Error(variable.At, $"unknown type for variable {variable.Name}");
      case PbTypeDeclaration declaration:
        return declaration with { Fields = [.. declaration.Fields.Select(field => (PbVariable)this.Rewrite(field))], Methods = this.Accessors(declaration) };
      case PbName { TypeArguments: not null } name when !this._templates.ContainsKey(name.Name):
        return name with { TypeArguments = null };
      case PbCallStatement { TypeArguments: not null } call when !this._templates.ContainsKey(call.Name):
        return this.Rebuilt(call with { TypeArguments = null });
      case PbVariable { Type: { Arguments: not null } type } variable when !this._types.ContainsKey(type.Name):
        throw Error(variable.At, $"unknown type for variable {variable.Name}");
      case PbName { TypeArguments: { } given } name:
        return name with { Name = this.ProcedureInstance(name.Name, name.At, given, []), TypeArguments = null };
      case PbCall { Target: PbName name } call when this._templates.ContainsKey(name.Name): {
        var arguments = call.Arguments.Select(argument => (PbExpr)this.Rewrite(argument)).ToList();
        return new PbCall(name with { Name = this.ProcedureInstance(name.Name, name.At, name.TypeArguments, arguments), TypeArguments = null }, arguments, call.At);
      }
      case PbCallStatement call when this._templates.ContainsKey(call.Name): {
        var arguments = call.Arguments.Select(argument => (PbExpr)this.Rewrite(argument)).ToList();
        return call with { Name = this.ProcedureInstance(call.Name, call.At, call.TypeArguments, arguments), Arguments = arguments, TypeArguments = null };
      }
      default:
        return this.Rebuilt(node);
    }
  }

  /// <summary>A node with its children rewritten, the node itself where none changed.</summary>
  private object Rebuilt(object node) {
    object? copy = null;
    foreach (var property in Properties(node.GetType())) {
      var value = property.GetValue(node);
      var rewritten = this.Child(value, property.PropertyType);
      if (ReferenceEquals(value, rewritten))
        continue;
      copy ??= node.GetType().GetMethod("<Clone>$")!.Invoke(node, null);
      property.SetValue(copy, rewritten);
    }

    return copy ?? node;
  }

  private object? Child(object? value, Type declared) {
    switch (value) {
      case null or string:
        return value;
      case IList list when Element(declared) is { } element: {
        var items = list.Cast<object?>().Select(item => item is null || !IsSyntax(item.GetType()) ? item : this.Rewrite(item)).ToList();
        if (items.Select((item, index) => ReferenceEquals(item, list[index])).All(same => same))
          return value;
        var rebuilt = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(element))!;
        foreach (var item in items)
          rebuilt.Add(item);
        return rebuilt;
      }
      default:
        return IsSyntax(value.GetType()) ? this.Rewrite(value) : value;
    }
  }

  /// <summary>The element type of a list of syntax a property holds, <see langword="null"/> for any other property.</summary>
  private static Type? Element(Type declared)
    => declared.IsGenericType && declared.GetGenericTypeDefinition() == typeof(IReadOnlyList<>) && declared.GetGenericArguments()[0] is { IsValueType: false } element && element != typeof(string) ? element : null;

  private static IEnumerable<object> Children(object node) {
    foreach (var property in Properties(node.GetType()))
      switch (property.GetValue(node)) {
        case null or string:
          break;
        case IList list:
          foreach (var item in list)
            if (item is not null && IsSyntax(item.GetType()))
              yield return item;
          break;
        case var value when IsSyntax(value.GetType()):
          yield return value;
          break;
      }
  }

  private static readonly ConcurrentDictionary<Type, PropertyInfo[]> _properties = new();

  /// <summary>The settable properties of a syntax record, none for anything else.</summary>
  private static PropertyInfo[] Properties(Type type)
    => _properties.GetOrAdd(type, static type => IsSyntax(type) ? [.. type.GetProperties(BindingFlags.Instance | BindingFlags.Public).Where(property => property.CanWrite && property.GetIndexParameters().Length == 0)] : []);

  /// <summary>Whether a type is a record of the syntax, which the rewriting copies with its <c>with</c> clone.</summary>
  private static bool IsSyntax(Type type) => type.Namespace == typeof(PbNode).Namespace && type.GetMethod("<Clone>$") is not null;

  #endregion

  private static PbSyntaxException Error(PbAt at, string message) => new(at.File, at.Line, message);

}
