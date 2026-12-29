using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.Go.Syntax;

namespace Polypiler.Core.Backends.Go.Passes;

/// <summary>
/// Values without a name of the source that only the statement behind them reads, once (#4416): <c>temp := slices.Clone(right)</c>
/// for <c>t := slices.Clone(right)</c> and <c>temp := t</c>, and the same for an argument, a condition, a result and what
/// a <c>range</c> runs over. <see cref="GoStoredValues"/> does it for places; this one runs behind the passes that make such names.
/// </summary>
/// <remarks>
/// The Go specification fixes the order of calls in a statement, not that of calls and the variables beside them. A value
/// goes only beside a part that cannot tell whether it is computed before or behind it.
/// </remarks>
public static class GoReadOnce {

  /// <summary>What Go itself names: values that never change, and functions that do nothing but their work.</summary>
  private static readonly HashSet<string> _builtin = new(StringComparer.Ordinal) {
    "nil", "true", "false", "bool", "string", "byte", "rune", "error", "any", "int", "uint", "int8", "int16", "int32", "int64", "uint8", "uint16", "uint32", "uint64", "float32", "float64", "append", "cap", "len", "make", "max", "min", "new"
  };

  /// <summary>The types of Go whose values share nothing with what they are converted from, and the functions of two such values.</summary>
  private static readonly HashSet<string> _numeric = new(StringComparer.Ordinal) {
    "bool", "int", "uint", "int8", "int16", "int32", "int64", "uint8", "uint16", "uint32", "uint64", "float32", "float64", "min", "max"
  };

  /// <summary>A package without such names.</summary>
  /// <param name="tree">The package, helpers and declarations in one file; the helpers stay as they are written.</param>
  /// <param name="isOrdered">Whether the program can tell two traps of one statement apart; then only one of two parts may trap.</param>
  /// <param name="hasNew">Whether the profile has <c>new(x)</c>, which stands for <c>&amp;t</c>.</param>
  /// <returns>The package.</returns>
  public static GoFile Run(GoFile tree, bool isOrdered, bool hasNew) {
    ArgumentNullException.ThrowIfNull(tree);
    var package = new Package(tree, isOrdered, hasNew);
    return GoCopiedNames.Bodies(tree, (body, own) => (GoBlock)GoSyntaxRewriter.Replace(body, expression => expression as GoFuncLit, new Joining(package, package.Settled(own)).Joined));
  }

  /// <summary>What the names of a package mean.</summary>
  private sealed class Package {

    /// <summary>The functions, types and constants no variable of any function hides, and the variables nothing writes behind their declaration.</summary>
    private readonly HashSet<string> _fixed;

    /// <summary>The variables a call may write through an address no <c>&amp;</c> shows.</summary>
    private readonly HashSet<string> _reached;

    /// <summary>Every name the package declares, at its top or in a function.</summary>
    private readonly HashSet<string> _declared;

    /// <summary>The types the package declares.</summary>
    private readonly HashSet<string> _types;

    /// <summary>The slices, arrays and strings, whose length nothing changes but a store to the variable; that of a map does.</summary>
    private readonly HashSet<string> _measured;

    /// <summary>The variables that are pointers for certain, whose methods are called even where they are <c>nil</c>.</summary>
    private readonly HashSet<string> _pointers;

    /// <summary>The constants without a type, which take one from where they stand.</summary>
    private readonly HashSet<string> _open;

    public Package(GoFile tree, bool isOrdered, bool hasNew) {
      var local = tree.Declarations.OfType<GoFuncDecl>().Where(function => !function.IsHelper).SelectMany(function => GoSyntaxRewriter.Declared(function)).ToHashSet(StringComparer.Ordinal);
      var top = tree.Declarations.SelectMany(declaration => declaration switch {
        GoFuncDecl { Receiver: null } function => [function.Name],
        GoTypeDecl type => [type.Name],
        GoConstDecl constant => constant.Spec.Names,
        _ => (IReadOnlyList<string>)[]
      }).ToHashSet(StringComparer.Ordinal);
      var pointers = Known(tree, type => type is GoStar, value => value is GoUnary { Op: "&" });
      var slices = Known(tree, type => type is GoArrayType { Length: null }, value => value is GoComposite { LiteralType: GoArrayType { Length: null } } or GoCall { Callee: GoIdent { Name: "append" or "make" } or GoSelector { Target: GoIdent { Name: "slices" } } });
      this._types = tree.Declarations.OfType<GoTypeDecl>().Select(type => type.Name).ToHashSet(StringComparer.Ordinal);
      this._measured = Known(tree, type => type is GoArrayType or GoIdent { Name: "string" }, value => value is GoString or GoComposite { LiteralType: GoArrayType } or GoCall { Callee: GoIdent { Name: "make" }, Arguments: [GoArrayType, ..] } or GoCall { Callee: GoIdent { Name: "append" } });
      this._pointers = pointers;
      this._declared = [.. local, .. top, .. tree.Declarations.OfType<GoVarDecl>().SelectMany(variable => variable.Spec.Names)];
      this._reached = [.. tree.Declarations.SelectMany(GoSyntaxRewriter.DescendantsAndSelf).Select(node => node switch {
        // An array that is sliced, and a value whose method may take a pointer, have their address taken without a sign of it.
        GoSliceExpr { Target: var place } when RootOf(place) is GoIdent root && !slices.Contains(root.Name) && !pointers.Contains(root.Name) => root.Name,
        GoCall { Callee: GoSelector { Target: var place } } when RootOf(place) is GoIdent root && !pointers.Contains(root.Name) => root.Name,
        _ => null
      }).OfType<string>().Where(this._declared.Contains)];
      this._open = tree.Declarations.OfType<GoConstDecl>().Where(constant => constant.Spec.SpecType is null).SelectMany(constant => constant.Spec.Names).ToHashSet(StringComparer.Ordinal);
      var variables = tree.Declarations.OfType<GoVarDecl>().SelectMany(variable => variable.Spec.Names);
      this.Quiet = GoJoinedLists.Quiet(tree.Declarations.OfType<GoFuncDecl>().Where(function => function.Receiver is null && !local.Contains(function.Name))
        // Go calls every function init of a package, and no program does.
        .DistinctBy(function => function.Name).ToDictionary(function => function.Name, StringComparer.Ordinal));
      this._fixed = [.. top.Concat(_builtin.Where(name => !this._declared.Contains(name))).Where(name => !local.Contains(name)), .. local.Except(top).Except(variables).Except(tree.Declarations.SelectMany(declaration => Written(declaration, pointers)))];
      (this.IsOrdered, this.HasNew) = (isOrdered, hasNew && !this._declared.Contains("new"));
    }

    public bool IsOrdered { get; }

    /// <summary>The functions that write nothing.</summary>
    public IReadOnlySet<string> Quiet { get; }

    public bool HasNew { get; }

    /// <summary>The variables something in a declaration gives another value, or has the address of.</summary>
    private static IEnumerable<string> Written(GoDecl declaration, IReadOnlySet<string> pointers) => GoSyntaxRewriter.DescendantsAndSelf(declaration).SelectMany(node => (IEnumerable<GoExpr?>)(node switch {
      GoAssign { Op: not ":=", Left: var places } => places,
      // One of several may be there already.
      GoAssign { Left: { Count: > 1 } several } => several,
      GoFuncType { Results: var results } => results.SelectMany(result => result.Names).Select(name => new GoIdent(name)),
      GoIncDec { Target: var stepped } => [stepped],
      GoRange { Define: false } range => [range.Key, range.Value],
      GoUnary { Op: "&", Operand: GoIdent variable } => [variable],
      // The address of a field is one in the variable, unless that is a pointer.
      GoUnary { Op: "&", Operand: var place } when RootOf(place) is GoIdent root && !pointers.Contains(root.Name) => [root],
      _ => []
    })).OfType<GoIdent>().Select(name => name.Name);

    /// <summary>The names all of whose declarations give a type for certain.</summary>
    /// <param name="tree">The package.</param>
    /// <param name="isType">Whether a type is one.</param>
    /// <param name="isValue">Whether a value a variable is declared with has one.</param>
    private static HashSet<string> Known(GoFile tree, Func<GoExpr, bool> isType, Func<GoExpr, bool> isValue) {
      var results = tree.Declarations.OfType<GoFuncDecl>().ToLookup(function => function.Name, function => function.Signature.Results is [var result] && isType(result.FieldType), StringComparer.Ordinal);
      bool Is(GoExpr value) => isValue(value) || value is GoCall { Callee: GoIdent { Name: var called } } && results.Contains(called) && results[called].All(isOne => isOne);
      var kinds = tree.Declarations.SelectMany(GoSyntaxRewriter.DescendantsAndSelf).SelectMany(node => node switch {
        GoField field => field.Names.Select(name => (Name: name, IsOne: isType(field.FieldType))),
        GoAssign { Op: ":=", Left: [GoIdent { Name: var name }], Right: [var value] } => [(name, Is(value))],
        GoValueSpec { SpecType: { } type } spec => spec.Names.Select(name => (Name: name, IsOne: isType(type))),
        // The specification stands below the statement, and says it.
        GoVarStmt => [],
        _ => GoSyntaxRewriter.Declared(node, false).Select(name => (Name: name, IsOne: false))
      }).ToLookup(pair => pair.Name, pair => pair.IsOne, StringComparer.Ordinal);
      return kinds.Where(kind => kind.All(isOne => isOne)).Select(kind => kind.Key).ToHashSet(StringComparer.Ordinal);
    }

    private static GoExpr RootOf(GoExpr place) => place switch {
      GoSelector { Target: var target } => RootOf(target),
      GoIndex { Target: var target } => RootOf(target),
      _ => place
    };

    /// <summary>The names that mean the same wherever they stand: functions, types, constants, variables nothing writes, and those only the function has.</summary>
    /// <param name="own">The variables of a function no closure and no address reaches.</param>
    public IReadOnlySet<string> Settled(IReadOnlySet<string> own) => this._fixed.Union(own).Except(this._reached).ToHashSet(StringComparer.Ordinal);

    /// <summary>Whether an expression is a package of Go's library.</summary>
    public bool IsImport(GoExpr expression) => expression is GoIdent { Name: var name } && !this._declared.Contains(name) && !_builtin.Contains(name);

    /// <summary>Whether a call is one of a function: not a conversion, and nothing Go builds in.</summary>
    public bool IsFunction(GoExpr callee) => callee switch {
      GoIdent { Name: var name } => this._declared.Contains(name) ? !this._types.Contains(name) : !_builtin.Contains(name),
      GoSelector or GoInstance => true,
      _ => false
    };

    /// <summary>Whether a method can be called on a value whatever it holds; one of an interface that is <c>nil</c> panics, perhaps in front of the arguments.</summary>
    public bool IsPointer(GoExpr receiver) => receiver is GoIdent { Name: var name } && this._pointers.Contains(name);

    /// <summary>Whether a conversion copies its operand, so that nothing written later shows in the result.</summary>
    public bool IsCopying(GoExpr callee) => callee is GoIdent { Name: var name } && (this._declared.Contains(name) ? this._types.Contains(name) : _numeric.Contains(name));

    /// <summary>Whether the length of a value is fixed as long as its variable is.</summary>
    public bool IsMeasured(GoExpr value) => value is GoIdent { Name: var name } && this._measured.Contains(name);

    /// <summary>Whether a value calls a function of the package, which may never end or panic with what it likes.</summary>
    public bool HasFunction(GoExpr value) => GoSyntaxRewriter.DescendantsAndSelf(value).Any(node => node is GoCall { Callee: GoIdent callee } && this.IsFunction(callee));

    /// <summary>Whether a value takes its type from where it stands.</summary>
    public bool IsOpen(GoExpr value) => value switch {
      GoInt or GoFloat or GoString => true,
      GoIdent { Name: var name } => name == "nil" || this._open.Contains(name),
      GoUnary { Op: not "&", Operand: var operand } => this.IsOpen(operand),
      GoBinary { Op: "<<" or ">>", Left: var shifted } => this.IsOpen(shifted),
      GoBinary { Left: var left, Right: var right } => this.IsOpen(left) && this.IsOpen(right),
      GoSelector { Target: GoIdent { Name: "math" } } => true,
      // A constant with a type is computed with when the package is built, which refuses one that is too large.
      GoCall { Callee: GoIdent { Name: var name }, Arguments: var arguments } => _builtin.Contains(name) && arguments.All(this.IsOpen),
      _ => false
    };

  }

  /// <summary>The statements of one function.</summary>
  /// <param name="package">What the names of the package mean.</param>
  /// <param name="settled">The names that mean the same whatever a call does.</param>
  private sealed class Joining(Package package, IReadOnlySet<string> settled) {

    public IReadOnlyList<GoStmt> Joined(IReadOnlyList<GoStmt> statements) {
      var output = statements.ToList();
      // From the end, so the statement may hold a value already that stood between the two.
      for (var at = output.Count - 2; at >= 0; --at) {
        if (output[at] is not GoAssign { Op: ":=", Left: [GoIdent { Name: var name }], Right: [var value] } held || !GoNaming.IsTemporary(name) || value is GoFuncLit
          || output.Skip(at + 1).Sum(later => GoSyntaxRewriter.Names(later).Count(used => used == name)) != 1 || GoSyntaxRewriter.Declared(output[at + 1]).Contains(name))
          continue;

        var reader = output[at + 1];
        if (!this.MayStand(value, name, reader))
          continue;

        output[at] = (GoStmt)GoSyntaxRewriter.Replace(reader, expression => expression switch {
          GoUnary { Op: "&", Operand: GoIdent { Name: var addressed } } when addressed == name => value is GoComposite ? new GoUnary("&", value) : new GoCall(new GoIdent("new"), [value]),
          GoIdent { Name: var other } when other == name => value,
          _ => null
        }) with {
          Leading = new(Math.Max(held.Leading.BlankLines, reader.Leading.BlankLines), [.. held.Leading.Comments, .. reader.Leading.Comments])
        };
        output.RemoveAt(at + 1);
      }

      return output;
    }

    /// <summary>Whether a statement can compute the value it reads.</summary>
    private bool MayStand(GoExpr value, string name, GoStmt reader) {
      if (reader is GoAssign { Op: ":=", Left: [GoIdent], Right: [GoIdent { Name: var taken }] })
        return taken == name;

      var isHead = reader is GoIf or GoRange or GoSwitch;
      // In the head of a statement the brace of a literal would open the body.
      return !package.IsOpen(value) && !GoStoredValues.HasOpenShift(value) && !(isHead && HasBrace(value)) && reader switch {
        GoAssign { Left: var places, Right: var values } assignment => !places.Any(place => GoSyntaxRewriter.Shape(place) == GoSyntaxRewriter.Shape(value))
          && !(IsProduct(value) && assignment.Op is "+=" or "-=" && IsNamed(values[0], name))
          && this.IsAmong([.. assignment.Op is "=" or ":=" ? places.Where(place => !GoStoredValues.IsSettledPlace(place, settled) && place is not GoIdent) : places, .. values], value, name),
        GoVarStmt { Spec.Values: var values } => this.IsAmong(values, value, name),
        GoExprStmt { Expression: var expression } => this.IsAmong([expression], value, name),
        GoReturn { Results: var results } => this.IsAmong(results, value, name),
        GoIf { Init: null, Condition: var condition } => this.IsAmong([condition], value, name),
        GoRange { Over: var over } => this.IsAmong([over], value, name),
        GoSwitch { Init: null, Bound: null, Tag: { } tag } => this.IsAmong([tag], value, name),
        _ => false
      };
    }

    /// <summary>Whether a literal of a struct stands in no parentheses.</summary>
    private static bool HasBrace(GoExpr value) => value switch {
      GoComposite { LiteralType: var type } => type is not GoArrayType,
      GoCall { Callee: var callee } => HasBrace(callee),
      GoIndex { Target: var target } => HasBrace(target),
      _ => GoSyntaxRewriter.Children(value).OfType<GoExpr>().Any(HasBrace)
    };

    /// <summary>Whether one of the parts of an expression or a statement can compute the value, beside the others.</summary>
    private bool IsAmong(IReadOnlyList<GoExpr> parts, GoExpr value, string name) {
      var at = parts.ToList().FindIndex(part => GoSyntaxRewriter.Names(part).Contains(name));
      return at >= 0 && this.IsIn(parts[at], value, name) && !parts.Where((part, index) => index != at && !this.Commutes(value, part, index > at)).Any();
    }

    /// <summary>Whether an expression that reads the name can compute the value there.</summary>
    private bool IsIn(GoExpr expression, GoExpr value, string name) => expression switch {
      GoIdent => true,
      GoUnary { Op: "&", Operand: GoIdent } => package.HasNew || value is GoComposite,
      GoUnary { Op: "&", Operand: not GoComposite } => false,
      GoUnary { Operand: var operand } => !(IsProduct(value) && IsNamed(operand, name)) && this.IsIn(operand, value, name),
      GoStar { Operand: var operand } => !(IsNamed(operand, name) && value is GoUnary) && this.IsIn(operand, value, name),
      // What stands behind && or || is not always computed.
      GoBinary { Op: "&&" or "||", Left: var left, Right: var right } => GoSyntaxRewriter.Names(left).Contains(name)
        ? this.IsIn(left, value, name)
        : GoStoredValues.IsPure(value) && !GoStoredValues.MayTrap(value) && this.IsAmong([left, right], value, name),
      // Go may round a product and a sum once where they are one expression.
      GoBinary { Op: "+" or "-", Left: var left, Right: var right } when IsProduct(value) && (IsNamed(left, name) || IsNamed(right, name)) => false,
      GoBinary { Left: var left, Right: var right } => this.IsAmong([left, right], value, name),
      GoIndex { Target: var target, Index: var index } => this.IsAmong([target, index], value, name),
      GoSelector { Target: var target } => this.IsIn(target, value, name),
      GoTypeAssert { Target: var target } => this.IsIn(target, value, name),
      // An array has no slice unless a variable holds it.
      GoSliceExpr { Target: var target } slice => !GoSyntaxRewriter.Names(target).Contains(name) && this.IsAmong([.. new[] { target, slice.Low, slice.High, slice.Max }.OfType<GoExpr>()], value, name),
      GoComposite composite => this.IsAmong(Parts(composite), value, name),
      GoCall { Callee: GoSelector { Target: var target }, Arguments: var arguments } => !GoSyntaxRewriter.Names(target).Contains(name)
        && (package.IsImport(target) ? this.IsAmong(arguments, value, name) : (package.IsPointer(target) || GoStoredValues.IsPure(value, package.Quiet) && !GoStoredValues.MayTrap(value)) && this.IsAmong([target, .. arguments], value, name)),
      GoCall { Callee: GoIdent or GoArrayType or GoInstance, Arguments: var arguments } => this.IsAmong(arguments, value, name),
      _ => false
    };

    /// <summary>What a literal computes: its elements, and their keys where those are no fields.</summary>
    private static IReadOnlyList<GoExpr> Parts(GoComposite literal) => [.. literal.Elements.SelectMany(element => element switch {
      GoKeyValue { Key: GoIdent, Value: var held } => [held],
      GoKeyValue { Key: var key, Value: var held } => [key, held],
      _ => (IReadOnlyList<GoExpr>)[element]
    })];

    /// <summary>Whether a value and another part of its statement give the same in whatever order Go computes the two.</summary>
    /// <param name="value">The value, computed first until now.</param>
    /// <param name="part">The other part.</param>
    /// <param name="isBehind">Whether the part stands behind the value.</param>
    private bool Commutes(GoExpr value, GoExpr part, bool isBehind) {
      if (this.IsSettled(part) || this.IsSettled(value))
        return true;

      return GoStoredValues.IsPure(value, package.Quiet) && GoStoredValues.IsPure(part, package.Quiet) && this.MayTrapInAnyOrder(value, part)
        || isBehind && this.IsCall(value) && this.IsOfCalls(part);
    }

    /// <summary>Whether nobody can tell which of two parts panics: only one does, or both as an index does that is outside.</summary>
    private bool MayTrapInAnyOrder(GoExpr value, GoExpr part)
      => !GoStoredValues.MayTrap(value) || !GoStoredValues.MayTrap(part) || !package.IsOrdered && !package.HasFunction(value) && !package.HasFunction(part);

    /// <summary>Whether a part reads nothing anybody else can write, and cannot panic.</summary>
    private bool IsSettled(GoExpr part) => part switch {
      GoIdent { Name: var name } => settled.Contains(name),
      GoInt or GoFloat or GoString or GoArrayType => true,
      // Where a variable is never changes, whoever writes it.
      GoUnary { Op: "&", Operand: GoIdent } => true,
      GoUnary { Operand: var operand } => this.IsSettled(operand),
      GoBinary { Op: "/" or "%" or "<<" or ">>" } => false,
      GoBinary { Left: var left, Right: var right } => this.IsSettled(left) && this.IsSettled(right),
      GoCall { Callee: GoIdent { Name: "len" }, Arguments: [var measured] } => package.IsMeasured(measured) && this.IsSettled(measured),
      GoCall { Callee: var callee, Arguments: var arguments } => package.IsCopying(callee) && arguments.All(this.IsSettled),
      GoComposite composite => Parts(composite).All(this.IsSettled),
      _ => false
    };

    /// <summary>Whether a value is what the call of a function gives, so that nothing of it is read behind a later call.</summary>
    /// <remarks>The go compiler reads <c>h.U</c> behind the call in <c>float64(h.U) + h.next()</c>.</remarks>
    private bool IsCall(GoExpr value) => value switch {
      GoCall { Callee: var callee, Arguments: var arguments } => package.IsFunction(callee) ? callee is not GoIdent { Name: var name } || package.IsImport(callee) || settled.Contains(name)
        : package.IsCopying(callee) && arguments.All(this.IsCall),
      GoUnary { Op: "&", Operand: GoSelector { Target: var target } } => IsCall(target),
      _ => false
    };

    /// <summary>Whether a part is calls and what nobody can write: Go computes the calls of a statement from left to right.</summary>
    private bool IsOfCalls(GoExpr part) => part switch {
      GoCall { Callee: var callee, Arguments: var arguments } => arguments.All(this.IsOfCalls) && callee switch {
        GoSelector { Target: var target } => package.IsImport(target) || this.IsOfCalls(target),
        // What Go builds in reads memory, unless a call has just made it.
        GoIdent { Name: "len" or "string" } => this.IsSettled(part) || arguments.All(this.IsCall),
        GoIdent when !package.IsFunction(callee) => package.IsCopying(callee),
        _ => this.IsSettled(callee)
      },
      GoUnary { Operand: var operand } => this.IsOfCalls(operand),
      GoSelector { Target: GoCall call } => this.IsOfCalls(call),
      GoComposite composite => Parts(composite).All(this.IsOfCalls),
      _ => this.IsSettled(part)
    };

    private static bool IsProduct(GoExpr value) => value switch {
      GoBinary { Op: "*" } => true,
      GoUnary { Op: "-", Operand: var operand } => IsProduct(operand),
      _ => false
    };

    private static bool IsNamed(GoExpr expression, string name) => expression is GoIdent { Name: var other } && other == name;

  }

}
