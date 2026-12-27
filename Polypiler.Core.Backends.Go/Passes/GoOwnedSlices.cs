using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.Go.Syntax;

namespace Polypiler.Core.Backends.Go.Passes;

/// <summary>
/// Which slices the functions of a package make for their caller, and which of their parameters they keep, write or give
/// back (#3906). A slice, or the pointer to one, is kept where another variable, a field, an element, a closure, a method
/// or a function nobody knows may still have it. Variables count by name, all of one name in a function together.
/// </summary>
internal sealed class GoOwnedSlices {

  /// <summary>What becomes of the value of an expression.</summary>
  private enum Use { Read, Kept, Returned }

  /// <summary>What a call does with its arguments, by their places.</summary>
  /// <param name="Kept">The parameters somebody may have behind the call.</param>
  /// <param name="Written">The parameters whose elements it writes.</param>
  /// <param name="Returned">The parameters its result may be.</param>
  /// <param name="Makes">Whether its result is a slice it has made, or one of <paramref name="Returned"/>.</param>
  /// <param name="IsQuiet">Whether it writes nothing else and calls nothing that does.</param>
  internal sealed record Effect(IReadOnlySet<int> Kept, IReadOnlySet<int> Written, IReadOnlySet<int> Returned, bool Makes, bool IsQuiet) {

    public static Effect None { get; } = new(new HashSet<int>(), new HashSet<int>(), new HashSet<int>(), true, true);

    public bool Is(Effect other) => this.Makes == other.Makes && this.IsQuiet == other.IsQuiet && this.Kept.SetEquals(other.Kept) && this.Written.SetEquals(other.Written) && this.Returned.SetEquals(other.Returned);

  }

  private static readonly HashSet<string> _conversions = new(StringComparer.Ordinal) { "int", "uint", "int8", "int16", "int32", "int64", "uint8", "uint16", "uint32", "uint64", "float32", "float64", "bool", "string", "len", "cap", "min", "max", "make" };

  /// <summary>The packages whose functions write nothing and keep no slice, but for those whose name starts with <c>Append</c>.</summary>
  private static readonly HashSet<string> _packages = new(StringComparer.Ordinal) { "math", "bits", "strconv", "strings", "utf8", "utf16", "unicode" };

  private static readonly HashSet<string> _readers = new(StringComparer.Ordinal) { "Clone", "Equal", "Index", "Contains" };

  private readonly Dictionary<string, Effect> _effects = new(StringComparer.Ordinal);

  private readonly HashSet<string> _globals;

  /// <summary>Looks at the functions of a package until nothing more is found of them.</summary>
  /// <param name="tree">The package.</param>
  public GoOwnedSlices(GoFile tree) {
    this._globals = tree.Declarations.OfType<GoVarDecl>().SelectMany(variable => variable.Spec.Names).ToHashSet(StringComparer.Ordinal);
    var functions = tree.Declarations.OfType<GoFuncDecl>().Where(function => function.Receiver is null).GroupBy(function => function.Name).Where(group => group.Count() == 1).Select(group => group.Single()).ToList();
    foreach (var function in functions)
      this._effects[function.Name] = Effect.None;

    for (var isNew = true; isNew;) {
      isNew = false;
      foreach (var function in functions) {
        var effect = this.Of(function).Effect();
        isNew |= !effect.Is(this._effects[function.Name]);
        this._effects[function.Name] = effect;
      }
    }
  }

  /// <summary>What one function does with its variables.</summary>
  /// <param name="function">A function or a method of the package, also one rewritten since.</param>
  public Function Of(GoFuncDecl function) => new(this, function);

  /// <summary>Whether an expression makes a copy of a slice, of all it has: <c>slices.Clone(x)</c>, <c>append([]T{}, x...)</c>.</summary>
  /// <param name="expression">The expression.</param>
  /// <param name="source">What is copied.</param>
  public static bool IsCopy(GoExpr expression, out GoExpr source) {
    source = expression switch {
      GoCall { Callee: GoSelector { Name: "Clone", Target: GoIdent { Name: "slices" } }, Arguments: [var cloned] } => cloned,
      GoCall { Callee: GoIdent { Name: "append" }, Spread: true, Arguments: [GoComposite { Elements.Count: 0 }, var appended] } => appended,
      _ => expression
    };
    return !ReferenceEquals(source, expression);
  }

  /// <summary>Whether a function reads the slice it is given at a place and nothing more: it is written nowhere, kept by nobody and not given back.</summary>
  /// <param name="call">The call.</param>
  /// <param name="argument">The place of the argument.</param>
  /// <param name="function">The function the call stands in.</param>
  public bool OnlyReads(GoCall call, int argument, Function function)
    => this.Known(call, function) is { IsQuiet: true } effect && !effect.Kept.Contains(argument) && !effect.Written.Contains(argument) && !effect.Returned.Contains(argument);

  private Effect? Known(GoCall call, Function function) {
    var callee = call.Callee switch { GoInstance instance => instance.Target, GoIndex { Target: var generic } => generic, _ => call.Callee };
    return callee is GoIdent { Name: var name } && !function.Declares(name) ? this._effects.GetValueOrDefault(name) : null;
  }

  /// <summary>A function and what its statements do with the slices its variables hold.</summary>
  internal sealed class Function {

    private readonly GoOwnedSlices _package;

    private readonly IReadOnlyList<string> _parameters;

    /// <summary>The declared names, and what each is given; <see langword="null"/> for a value nothing is known of.</summary>
    private readonly Dictionary<string, List<GoExpr?>> _values = new(StringComparer.Ordinal);

    private readonly HashSet<string> _kept = new(StringComparer.Ordinal);

    private readonly HashSet<string> _written = new(StringComparer.Ordinal);

    private readonly HashSet<string> _returned = new(StringComparer.Ordinal);

    /// <summary>The parameters whose type is no function's.</summary>
    private readonly HashSet<string> _data = new(StringComparer.Ordinal);

    /// <summary>The variables a loop walks, which may be functions.</summary>
    private readonly HashSet<string> _walked = new(StringComparer.Ordinal);

    private readonly List<GoExpr> _results = [];

    private bool _isQuiet = true;

    private bool _makes = true;

    public Function(GoOwnedSlices package, GoFuncDecl function) {
      this._package = package;
      this._parameters = [.. function.Signature.Parameters.SelectMany(parameter => parameter.Names)];
      foreach (var parameter in this._parameters)
        this._values[parameter] = [];

      this._data.UnionWith(function.Signature.Parameters.Where(parameter => parameter.FieldType is GoArrayType or GoStar or GoMapType or GoIdent { Name: "string" or "int" or "int32" or "int64" }).SelectMany(parameter => parameter.Names));
      foreach (var name in function.Receiver?.Names ?? [])
        this.Give(name, null);

      this._makes = function.Signature.Results is [{ Names.Count: 0 }];
      foreach (var name in GoSyntaxRewriter.DescendantsAndSelf(function.Body).SelectMany(Declared))
        this._values.TryAdd(name, []);

      this.Block(function.Body.Statements);
    }

    public bool Declares(string name) => this._values.ContainsKey(name);

    /// <summary>How often a name is declared.</summary>
    public static int Declarations(GoNode node, string name) => GoSyntaxRewriter.DescendantsAndSelf(node).SelectMany(Declared).Count(declared => declared == name);

    /// <summary>What a call of the function does with its arguments.</summary>
    public Effect Effect() {
      var written = new HashSet<int>();
      var isQuiet = this._isQuiet && this._walked.All(name => this.IsData(name));
      foreach (var name in this._written)
        if (this.PlaceOf(name) is >= 0 and var place)
          written.Add(place);
        else
          isQuiet &= this.Owners(new GoIdent(name)) is not null;

      // A list that is given the slice of another holder has that one as well.
      var kept = this.Places([.. this._kept, .. this._parameters.Where(name => this._values[name].Count > 0 && this.Owners(new GoIdent(name)) is null)]);
      return new(kept, written, this.Places(this._returned), this._makes && this._results.All(result => this.Owners(result) is not null), isQuiet);
    }

    /// <summary>
    /// The variables of the function a slice belongs to that somebody has made for it alone, none for one no variable
    /// holds; <see langword="null"/> where somebody else may have it.
    /// </summary>
    /// <param name="slice">The slice, or the pointer to one.</param>
    public IReadOnlySet<string>? Owners(GoExpr slice) {
      var owners = new HashSet<string>(StringComparer.Ordinal);
      return this.Owns(slice, owners) ? owners : null;
    }

    /// <summary>Whether expressions write nothing, keep nothing and call nothing that does.</summary>
    /// <param name="expressions">Expressions of the function.</param>
    public bool IsQuiet(IEnumerable<GoExpr> expressions) {
      var part = new Function(this);
      foreach (var expression in expressions)
        part.Value(expression, Use.Read);

      return part is { _isQuiet: true, _written.Count: 0 };
    }

    private Function(Function whole) => (this._package, this._parameters, this._values) = (whole._package, whole._parameters, whole._values);

    private HashSet<int> Places(IEnumerable<string> names) => [.. names.Select(name => this.PlaceOf(name)).Where(place => place >= 0)];

    private int PlaceOf(string name) => this._parameters.TakeWhile(parameter => parameter != name).Count() is var place && place < this._parameters.Count ? place : -1;

    private bool IsLocal(string name) => this._values.ContainsKey(name) && !this._package._globals.Contains(name);

    private bool Owns(GoExpr slice, HashSet<string> owners) {
      switch (slice) {
        case GoComposite { LiteralType: GoArrayType { Length: null } } or GoCall { Callee: GoIdent { Name: "make" }, Arguments: [GoArrayType, ..] }:
          return true;
        case GoCall when IsCopy(slice, out _):
          return true;
        case GoCall call when Appended(call) is { } first:
          return this.Owns(first, owners);
        case GoStar { Operand: var pointer }:
          return this.Owns(pointer, owners);
        case GoUnary { Op: "&", Operand: GoIdent or GoComposite } address:
          return this.Owns(address.Operand, owners);
        case GoSliceExpr { Target: var whole }:
          return this.Owns(whole, owners);
        case GoIdent { Name: var name }:
          // A variable that is looked at already is made of itself: r = append(r, x).
          return this.IsLocal(name) && !this._kept.Contains(name) && (!owners.Add(name) || this._values[name] is var values && (values.Count > 0 || this._parameters.Contains(name)) && values.All(value => value is not null && this.Owns(value, owners)));
        case GoCall call:
          return this._package.Known(call, this) is { Makes: true } effect && effect.Returned.All(place => place < call.Arguments.Count && this.Owns(call.Arguments[place], owners));
        default:
          return false;
      }
    }

    /// <summary>Whether a variable a loop walks is no function, which might do anything.</summary>
    private bool IsData(string name) => this._data.Contains(name) || (this.IsLocal(name) && !this._parameters.Contains(name) && (this.Owners(new GoIdent(name)) is not null || (this._values[name].Count > 0 && this._values[name].All(value => value is GoInt or GoCall { Callee: GoIdent { Name: "len" or "int32" or "int64" or "int" } }))));

    #region Statements

    private void Block(IEnumerable<GoStmt> statements) {
      foreach (var statement in statements)
        this.Statement(statement);
    }

    private void Statement(GoStmt? statement) {
      switch (statement) {
        case null or GoBranch:
          break;
        case GoExprStmt { Expression: var expression }:
          this.Value(expression, Use.Read);
          break;
        case GoAssign { Op: "=" or ":=" } assignment:
          var isPaired = assignment.Left.Count == assignment.Right.Count;
          for (var index = 0; index < assignment.Left.Count; ++index)
            this.Assign(assignment.Left[index], isPaired ? assignment.Right[index] : null);

          if (!isPaired)
            this.Values(assignment.Right, Use.Kept);

          break;
        case GoAssign assignment:
          this.Change(assignment.Left[0]);
          this.Values(assignment.Right, Use.Read);
          break;
        case GoIncDec step:
          this.Change(step.Target);
          break;
        case GoVarStmt { Spec: var spec }:
          for (var index = 0; index < spec.Names.Count; ++index)
            if (spec.Values.Count == spec.Names.Count)
              this.Assign(new GoIdent(spec.Names[index]), spec.Values[index]);
            else if (spec.SpecType is not GoStar || spec.Values.Count > 0)
              this.Give(spec.Names[index], null);

          if (spec.Values.Count != spec.Names.Count)
            this.Values(spec.Values, Use.Kept);

          break;
        case GoReturn { Results: [var only] }:
          this.Value(only, Use.Returned);
          this._results.Add(only);
          break;
        case GoReturn { Results: var results }:
          this.Values(results, Use.Kept);
          break;
        case GoBlockStmt { Body: var body }:
          this.Block(body.Statements);
          break;
        case GoIf conditional:
          this.Statement(conditional.Init);
          this.Value(conditional.Condition, Use.Read);
          this.Block(conditional.Then.Statements);
          this.Statement(conditional.Else);
          break;
        case GoFor loop:
          this.Statement(loop.Init);
          if (loop.Condition is { } condition)
            this.Value(condition, Use.Read);

          this.Statement(loop.Post);
          this.Block(loop.Body.Statements);
          break;
        case GoRange range:
          this.Range(range);
          break;
        case GoSwitch choice:
          this.Statement(choice.Init);
          if (choice.Tag is { } tag)
            this.Value(tag, choice.Bound is null ? Use.Read : Use.Kept);

          foreach (var clause in choice.Clauses) {
            this.Values(clause.Values ?? [], Use.Read);
            this.Block(clause.Body);
          }

          break;
        case GoLabeled labeled:
          this.Statement(labeled.Statement);
          break;
        default:
          // What defer runs, it runs with what it has kept.
          this.Unknown(statement);
          break;
      }
    }

    private void Range(GoRange range) {
      foreach (var target in new[] { range.Key, range.Value })
        if (target is not null)
          this.Assign(target, null);

      this.Value(range.Over, Use.Read);
      if (range.Over is GoIdent { Name: var walked })
        this._walked.Add(walked);
      else
        this._isQuiet &= range.Over is not (GoSelector or GoIndex or GoFuncLit);

      this.Block(range.Body.Statements);
    }

    /// <summary>A place that gets a value; <see langword="null"/> for one nothing is known of.</summary>
    private void Assign(GoExpr place, GoExpr? value) {
      switch (place) {
        case GoIdent { Name: "_" }:
          if (value is not null)
            this.Value(value, Use.Read);

          return;
        case GoIdent { Name: var name } when this.IsLocal(name):
          this.Give(name, value);
          break;
        case GoStar { Operand: GoIdent { Name: var pointer } } when this.IsLocal(pointer):
          this.Give(pointer, value);
          this._written.Add(pointer);
          break;
        default:
          this.Change(place);
          break;
      }

      if (value is not null)
        this.Value(value, Use.Kept, place is GoStar { Operand: var held } ? held : place);
    }

    private void Give(string name, GoExpr? value) {
      if (!this._values.TryGetValue(name, out var values))
        this._values[name] = values = [];

      values.Add(value);
    }

    /// <summary>A place whose value changes, and no slice with it that a variable holds.</summary>
    private void Change(GoExpr place) {
      switch (place) {
        case GoIdent { Name: var name }:
          this._isQuiet &= this.IsLocal(name);
          break;
        case GoIndex element:
          this.Value(element, Use.Read);
          this.Write(element.Target);
          break;
        default:
          this.Value(place, Use.Read);
          this._isQuiet = false;
          break;
      }
    }

    #endregion

    #region Expressions

    private void Values(IEnumerable<GoExpr> expressions, Use use) {
      foreach (var expression in expressions)
        this.Value(expression, use);
    }

    /// <summary>Follows a value to the variables it is made of.</summary>
    /// <param name="expression">The value.</param>
    /// <param name="use">What becomes of it.</param>
    /// <param name="self">The variable that gets the value, which is no second holder.</param>
    private void Value(GoExpr expression, Use use, GoExpr? self = null) {
      switch (expression) {
        case GoIdent { Name: var name }:
          if (use == Use.Kept && !(self is GoIdent { Name: var own } && own == name))
            this._kept.Add(name);
          else if (use == Use.Returned)
            this._returned.Add(name);

          break;
        case GoStar { Operand: var pointer }:
          this.Value(pointer, use, self);
          break;
        case GoUnary { Op: "&", Operand: var place }:
          this.Place(place, use, self);
          break;
        case GoUnary { Operand: var operand }:
          this.Value(operand, Use.Read);
          break;
        case GoBinary binary:
          this.Values([binary.Left, binary.Right], Use.Read);
          break;
        case GoSliceExpr slice:
          this.Place(slice.Target, use, self);
          this.Values(new[] { slice.Low, slice.High, slice.Max }.OfType<GoExpr>(), Use.Read);
          break;
        case GoIndex element:
          this.Values([element.Target, element.Index], Use.Read);
          break;
        case GoSelector { Target: var target }:
          this.Value(target, Use.Read);
          break;
        case GoTypeAssert { Target: var target }:
          this.Value(target, use);
          break;
        case GoComposite { Elements: var elements }:
          this.Values(elements, Use.Kept);
          break;
        case GoKeyValue { Value: var value }:
          this.Value(value, Use.Kept);
          break;
        case GoCall call:
          this.Call(call, use, self);
          break;
        case GoFuncLit:
          this.Unknown(expression);
          break;
      }
    }

    /// <summary>A place that is sliced or whose address is taken: the element of an array in a slice is memory of the slice.</summary>
    private void Place(GoExpr place, Use use, GoExpr? self) {
      switch (place) {
        case GoIndex element:
          this.Place(element.Target, use, self);
          this.Value(element.Index, Use.Read);
          break;
        case GoSelector { Target: var target }:
          this.Place(target, use, self);
          break;
        default:
          this.Value(place, use, self);
          break;
      }
    }

    private void Call(GoCall call, Use use, GoExpr? self) {
      if (Appended(call) is { } first) {
        this.Value(first, use, self);
        this.Write(first);
        this.Values(call.Arguments.Skip(1), call.Spread || call.Callee is not GoIdent ? Use.Read : Use.Kept);
        return;
      }

      if (this._package.Known(call, this) is { } effect) {
        this._isQuiet &= effect.IsQuiet;
        for (var place = 0; place < call.Arguments.Count; ++place) {
          var argument = call.Arguments[place];
          if (effect.Written.Contains(place))
            this.Write(argument);

          if (effect.Kept.Contains(place))
            this.Value(argument, Use.Kept);
          else if (effect.Returned.Contains(place))
            this.Value(argument, use, self);
          else
            this.Value(argument, Use.Read);
        }

        return;
      }

      switch (call.Callee) {
        case GoIdent { Name: "copy" or "clear" or "delete" } builtin when !this.Declares(builtin.Name):
          this.Write(call.Arguments[0]);
          this.Values(call.Arguments, Use.Read);
          break;
        case GoIdent { Name: "panic" }:
          this.Values(call.Arguments, Use.Kept);
          break;
        case GoIdent { Name: var name } when _conversions.Contains(name) && !this.Declares(name):
        case GoSelector { Target: GoIdent { Name: var package } } when _packages.Contains(package) && !this.Declares(package):
        case GoSelector { Name: var reader, Target: GoIdent { Name: "slices" } } when _readers.Contains(reader):
          this.Values(call.Arguments, Use.Read);
          break;
        case GoSelector { Name: var word, Target: GoSelector { Target: GoIdent { Name: "binary" } } }:
          if (word.StartsWith("Put", StringComparison.Ordinal))
            this.Write(call.Arguments[0]);

          this.Values(call.Arguments, Use.Read);
          break;
        default:
          this.Value(call.Callee, Use.Kept);
          this.Values(call.Arguments, Use.Kept);
          this._isQuiet = false;
          break;
      }
    }

    /// <summary>The slice a call appends to, whose memory the result may be; <see langword="null"/> for any other call.</summary>
    private static GoExpr? Appended(GoCall call) => call.Callee switch {
      GoIdent { Name: "append" } => call.Arguments[0],
      GoSelector { Name: var name, Target: GoIdent { Name: "strconv" or "utf8" or "utf16" } or GoSelector { Target: GoIdent { Name: "binary" } } } when name.StartsWith("Append", StringComparison.Ordinal) => call.Arguments[0],
      _ => null
    };

    /// <summary>Elements of a slice are written.</summary>
    private void Write(GoExpr slice) {
      switch (slice) {
        case GoIdent { Name: var name }:
          this._written.Add(name);
          break;
        case GoStar { Operand: var pointer }:
          this.Write(pointer);
          break;
        case GoSliceExpr { Target: var whole }:
          this.Write(whole);
          break;
        case GoUnary { Op: "&", Operand: GoIdent variable }:
          this.Write(variable);
          break;
        case GoCall call when Appended(call) is { } first:
          this.Write(first);
          break;
        case GoCall call when this._package.Known(call, this) is { Makes: true } effect:
          foreach (var place in effect.Returned.Where(place => place < call.Arguments.Count))
            this.Write(call.Arguments[place]);

          break;
        default:
          this._isQuiet &= this.Owners(slice) is not null;
          break;
      }
    }

    /// <summary>Code that runs at another time, or nobody knows: it keeps all it names.</summary>
    private void Unknown(GoNode code) {
      this._kept.UnionWith(GoSyntaxRewriter.Names(code));
      this._isQuiet = false;
    }

    #endregion

    /// <summary>The variables a node itself declares.</summary>
    private static IEnumerable<string> Declared(GoNode node) => node switch {
      GoAssign { Op: ":=" } assignment => assignment.Left.OfType<GoIdent>().Select(target => target.Name),
      GoRange { Define: true } range => new[] { range.Key, range.Value }.OfType<GoIdent>().Select(target => target.Name),
      GoValueSpec spec => spec.Names,
      GoField field => field.Names,
      GoSwitch { Bound: { } bound } => [bound],
      _ => []
    };

  }

}
