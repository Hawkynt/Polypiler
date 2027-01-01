using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Polypiler.Core.Backends.Go.Syntax;

namespace Polypiler.Core.Backends.Go.Passes;

/// <summary>
/// Slices made with the capacity their appends need (#3900): <c>l := []T{}</c> is <c>l := make([]T, 0, n)</c> where
/// all appends to the variable stand in the block of its declaration, or in counted loops there. All of the memory is
/// asked for at once, so an end counts only where something of that length exists or it is a small constant: a number
/// the program is given may be far above what a loop appends before it panics. A loop may count down as well (#4437),
/// from a constant, or from the last element of what exists.
/// </summary>
public static class GoListCapacities {

  /// <summary>The greatest number of elements that counts as small.</summary>
  private const int Most = 65536;

  /// <summary>The greatest number of elements for one of a length: a loop may panic in its first pass.</summary>
  private const int MostTimes = 256;

  private static readonly HashSet<string> _integers = new(StringComparer.Ordinal) { "int", "int32", "int64", "uint32", "uint64" };

  /// <summary>A package with its slices made with their capacities.</summary>
  /// <param name="tree">The package, helpers and declarations in one file; the helpers stay as they are written.</param>
  /// <returns>The package.</returns>
  public static GoFile Run(GoFile tree) {
    ArgumentNullException.ThrowIfNull(tree);
    var constants = tree.Declarations.OfType<GoConstDecl>().Where(constant => constant.Spec is { Names.Count: 1, Values: [GoInt] })
      .ToDictionary(constant => constant.Spec.Names[0], constant => ((GoInt)constant.Spec.Values[0]).Value, StringComparer.Ordinal);
    return tree with { Declarations = [.. tree.Declarations.Select(declaration => declaration is GoFuncDecl { IsHelper: false } function ? new Function(function, constants).Rewritten() : declaration)] };
  }

  /// <summary>How many elements are appended: a number and, for each length, how often its elements are.</summary>
  /// <param name="Fixed">The number of elements that depend on nothing.</param>
  /// <param name="Measured">The lengths, each with the number of elements for one of it.</param>
  /// <param name="Appends">How many appends that depend on nothing run.</param>
  private sealed record Total(BigInteger Fixed, IReadOnlyList<(GoExpr Length, BigInteger Times)> Measured, BigInteger Appends) {

    public static Total None { get; } = new(0, [], 0);

    public Total Plus(Total other) => new(this.Fixed + other.Fixed, [.. this.Measured, .. other.Measured], this.Appends + other.Appends);

    public Total Times(BigInteger passes) => new(this.Fixed * passes, [.. this.Measured.Select(measured => (measured.Length, measured.Times * passes))], this.Appends * passes);

  }

  /// <summary>The passes of a loop: a number of them, or a length and the step it is walked in.</summary>
  private readonly record struct Passes(BigInteger Count, GoExpr? Length, BigInteger Step);

  /// <summary>One function whose slices are looked at.</summary>
  private sealed class Function(GoFuncDecl function, IReadOnlyDictionary<string, BigInteger> constants) {

    /// <summary>The first value of each variable declared once with one and never written again.</summary>
    private readonly Dictionary<string, GoExpr> _values = new(StringComparer.Ordinal);

    /// <summary>The parameters that are slices.</summary>
    private readonly HashSet<string> _slices = new(function.Signature.Parameters.Where(parameter => parameter.FieldType is GoArrayType).SelectMany(parameter => parameter.Names), StringComparer.Ordinal);

    public GoFuncDecl Rewritten() {
      var nodes = GoSyntaxRewriter.DescendantsAndSelf(function.Body).ToList();
      foreach (var assignment in nodes.OfType<GoAssign>())
        if (assignment is { Op: ":=", Left: [GoIdent { Name: var name }], Right: [var value] })
          this._values.TryAdd(name, value);

      foreach (var name in nodes.SelectMany(Written).Concat(nodes.SelectMany(Declared).GroupBy(name => name).Where(group => group.Count() > 1).Select(group => group.Key)).ToList())
        this._values.Remove(name);

      return function with { Body = (GoBlock)GoSyntaxRewriter.Replace(function.Body, _ => null, this.Block) };
    }

    private IReadOnlyList<GoStmt> Block(IReadOnlyList<GoStmt> statements) {
      var output = statements.ToList();
      foreach (var declaration in statements) {
        if (declaration is not GoAssign { Op: ":=", Left: [GoIdent { Name: var list }], Right: [GoComposite { Elements.Count: 0, LiteralType: GoArrayType { Length: null } type }] } made)
          continue;

        var at = output.IndexOf(declaration);
        var first = output.FindIndex(at + 1, statement => Names(statement, list));
        if (first < 0 || this.Capacity(list, output.GetRange(first, output.Count - first)) is not { } capacity)
          continue;

        // Behind the length it asks for, which may be declared in between.
        output.RemoveAt(at);
        output.Insert(first - 1, made with { Right = [new GoCall(new GoIdent("make"), [type, new GoInt(0), capacity])] });
      }

      return output;
    }

    /// <summary>The capacity of a slice made in front of the statements, the first of which names it; <see langword="null"/> where it is not known or saves nothing.</summary>
    private GoExpr? Capacity(string list, IReadOnlyList<GoStmt> statements) {
      if (this.Appended(list, statements) is not { } total || total.Fixed > Most || total.Measured.Any(measured => measured.Times > MostTimes) || (total.Measured.Count == 0 && total.Appends < 2))
        return null;

      // What is declared from here on has no name yet, and what may panic is evaluated only where the first statement does so first.
      var later = statements.SelectMany(GoSyntaxRewriter.DescendantsAndSelf).SelectMany(Declared).ToHashSet(StringComparer.Ordinal);
      var ahead = statements[0] switch {
        GoFor { Init: GoAssign { Right: [var start] } } when BelowLength(start) is { } length => Plain(length),
        GoFor { Condition: GoBinary { Right: var end } } => Plain(end),
        GoRange range => Length(range.Over),
        _ => null
      };
      if (total.Measured.Any(measured => GoSyntaxRewriter.Names(measured.Length).Any(later.Contains) || !(IsSafe(measured.Length) || (ahead is not null && GoSyntaxRewriter.Shape(ahead) == GoSyntaxRewriter.Shape(measured.Length)))))
        return null;

      if (total is { Fixed.IsZero: true, Measured: [{ Times.IsOne: true, Length: var only }] })
        return only;

      var terms = total.Measured.GroupBy(measured => GoSyntaxRewriter.Shape(measured.Length)).Select(same => {
        var (length, times) = (Whole(same.First().Length), same.Aggregate(BigInteger.Zero, (sum, measured) => sum + measured.Times));
        return times.IsOne ? length : new GoBinary(new GoInt(times), "*", length);
      });
      return (total.Fixed.IsZero ? terms : terms.Prepend(new GoInt(total.Fixed))).Aggregate((left, right) => new GoBinary(left, "+", right));
    }

    /// <summary>What statements append to a slice; <see langword="null"/> where that is not known.</summary>
    private Total? Appended(string list, IReadOnlyList<GoStmt> statements, bool isLooped = false) {
      var (total, isKept) = (Total.None, false);
      foreach (var statement in statements) {
        if (!Names(statement, list))
          continue;

        if (IsRead(statement, list)) {
          isKept |= Keepers(statement, list).Any();
          continue;
        }

        // Who keeps the list may read it by now, and append to it as well.
        if (isKept)
          return null;

        if (Elements(statement, list) is { } count)
          total = total.Plus(new(count, [], 1));
        else if (this.PassesOf(statement, out var body) is { } passes && this.Appended(list, body.Statements, true) is { } inner && Looped(passes, inner) is { } looped)
          total = total.Plus(looped);
        else
          return null;
      }

      return isLooped && isKept ? null : total;
    }

    private static Total? Looped(Passes passes, Total inner) {
      if (passes.Length is not { } length)
        return inner.Times(passes.Count);

      // The product of two lengths may be any number.
      if (inner.Measured.Count > 0)
        return null;

      if (inner.Fixed == passes.Step)
        return new(0, [(length, 1)], 0);

      return new(0, [(passes.Step.IsOne ? length : new GoBinary(new GoBinary(Whole(length), "+", new GoInt(passes.Step - 1)), "/", new GoInt(passes.Step)), inner.Fixed)], 0);
    }

    /// <summary>How often a loop runs that nothing leaves early.</summary>
    private Passes? PassesOf(GoStmt statement, out GoBlock body) {
      body = statement switch { GoFor loop => loop.Body, GoRange range => range.Body, _ => new([]) };
      if (GoSyntaxRewriter.DescendantsAndSelf(body).Any(node => node is GoBranch or GoReturn))
        return null;

      switch (statement) {
        case GoRange { Over: GoInt { Value: var count } }:
          return new(count, null, 1);
        case GoRange range:
          return Length(range.Over) is { } whole && (range.Over is GoStar { Operand: GoIdent } ? range.Value is not null : this.IsSlice(range.Over)) ? new(0, whole, 1)
            : range is { Value: null, Over: GoIdent } && this.IsBounded(range.Over) ? new(0, range.Over, 1) : null;
        case GoFor { Init: GoAssign { Op: ":=", Left: [GoIdent { Name: var counter }], Right: [var start] }, Condition: GoBinary { Op: "<" or "<=", Left: var compared, Right: var end } condition, Post: { } post }:
          if (Unconverted(start) is not GoInt { Value: var from } || from.Sign < 0 || Unconverted(compared) is not GoIdent { Name: var tested } || tested != counter
            || StepOf(post, counter) is not { Sign: > 0 } step || GoSyntaxRewriter.DescendantsAndSelf(body).SelectMany(Written).Contains(counter))
            return null;

          var beyond = condition.Op == "<=" ? 1 : 0;
          if (this.Constant(end) is { } last)
            return new(BigInteger.Max(0, last + beyond - from + step - 1) / step, null, 1);

          return from.IsZero && beyond == 0 && this.IsBounded(end) && Plain(end) is { } length ? new(0, length, step) : null;
        case GoFor { Init: GoAssign { Op: ":=", Left: [GoIdent { Name: var counter }], Right: [var start] }, Condition: GoBinary { Op: ">" or ">=", Left: var compared, Right: var end } condition, Post: { } post }:
          if (Unconverted(compared) is not GoIdent { Name: var falling } || falling != counter || StepOf(post, counter, isDown: true) is not { Sign: > 0 } down
            || this.Constant(end) is not { } least || GoSyntaxRewriter.DescendantsAndSelf(body).SelectMany(Written).Contains(counter))
            return null;

          // The least value the counter still has a pass with.
          if (condition.Op == ">")
            ++least;

          if (this.Constant(start) is { } most)
            return new(BigInteger.Max(0, most - least + down) / down, null, 1);

          return least.IsZero && BelowLength(start) is { } above && this.IsBounded(above) && Plain(above) is { } elements ? new(0, elements, down) : null;
        default:
          return null;
      }
    }

    private BigInteger? Constant(GoExpr number) => Unconverted(number) switch {
      GoInt literal => literal.Value,
      GoUnary { Op: "-", Operand: GoInt literal } => -literal.Value,
      GoIdent { Name: var name } when constants.TryGetValue(name, out var value) => value,
      _ => null
    };

    private bool IsSlice(GoExpr value) => value is GoIdent { Name: var name }
      && (this._slices.Contains(name) || (this._values.TryGetValue(name, out var made) && made is GoComposite { LiteralType: GoArrayType } or GoCall { Callee: GoIdent { Name: "make" }, Arguments: [GoArrayType, ..] } or GoCall { Callee: GoSelector { Target: GoIdent { Name: "utf16" }, Name: "Encode" } }));

    /// <summary>Whether a number is not below zero and no more than a small constant or the length of what exists.</summary>
    private bool IsBounded(GoExpr number) => Unconverted(number) switch {
      GoInt { Value: var value } => value.Sign >= 0 && value <= Most,
      GoIdent { Name: var name } => constants.TryGetValue(name, out var value) ? value.Sign >= 0 && value <= Most : this._values.TryGetValue(name, out var first) && this.IsBounded(first),
      GoCall { Callee: GoIdent { Name: "len" or "plyUTF16Len" } } => true,
      GoCall { Callee: GoIdent { Name: "min" }, Arguments: var smallest } => smallest.All(this.IsBounded),
      GoBinary { Op: "/", Left: var whole, Right: GoInt { Value.Sign: > 0 } } => this.IsBounded(whole),
      _ => false
    };

    /// <summary>The number of elements a statement appends to a slice; <see langword="null"/> for any other statement.</summary>
    private static int? Elements(GoStmt statement, string list) {
      if (statement is not GoAssign { Op: "=", Left: [GoIdent { Name: var target }], Right: [GoCall { Spread: false, Arguments: [GoIdent { Name: var source }, ..] } call] } || target != list || source != list || call.Arguments.Any(value => HandsOn(value, list)))
        return null;

      return call.Callee switch {
        GoIdent { Name: "append" } => call.Arguments.Count - 1,
        GoSelector { Name: "AppendUint16", Target: GoSelector { Target: GoIdent { Name: "binary" } } } => 2,
        GoSelector { Name: "AppendUint32", Target: GoSelector { Target: GoIdent { Name: "binary" } } } => 4,
        GoSelector { Name: "AppendUint64", Target: GoSelector { Target: GoIdent { Name: "binary" } } } => 8,
        _ => null
      };
    }

    /// <summary>
    /// Whether a statement only reads a slice, writes elements it has, or gives its address to a place that keeps it: a
    /// function or a variable that is given the address may append to it.
    /// </summary>
    private static bool IsRead(GoStmt statement, string list) {
      var nodes = GoSyntaxRewriter.DescendantsAndSelf(statement).ToList();
      return !nodes.SelectMany(Assigned).Contains(list) && !nodes.Any(node => node is GoFuncLit && Names(node, list))
        && Keepers(statement, list).All(keeper => keeper is GoCall { Callee: GoIdent { Name: "append" } } or GoComposite or GoKeyValue || (keeper is GoAssign { Op: "=" } store && !store.Left.OfType<GoIdent>().Any()));
    }

    /// <summary>What holds the address of the slice in a statement, but for a <c>return</c>, behind which nothing grows here.</summary>
    private static IEnumerable<GoNode> Keepers(GoStmt statement, string list)
      => GoSyntaxRewriter.DescendantsAndSelf(statement).Where(node => node is not GoReturn && GoSyntaxRewriter.Children(node).Any(child => IsAddress(child, list)));

    /// <summary>Whether an expression gives the slice to something that may append to it.</summary>
    private static bool HandsOn(GoExpr value, string list) => GoSyntaxRewriter.DescendantsAndSelf(value).Any(node => IsAddress(node, list) || (node is GoFuncLit && Names(node, list)));

    private static bool IsAddress(GoNode node, string name) => node is GoUnary { Op: "&", Operand: GoIdent { Name: var target } } && target == name;

    private static bool Names(GoNode node, string name) => GoSyntaxRewriter.Names(node).Contains(name);

    /// <summary>The variables a node itself writes, or lets others write.</summary>
    private static IEnumerable<string> Written(GoNode node) => node is GoUnary { Op: "&", Operand: GoIdent { Name: var name } } ? [name] : Assigned(node);

    /// <summary>The variables a node itself writes.</summary>
    private static IEnumerable<string> Assigned(GoNode node) => node switch {
      GoAssign { Op: not ":=" } assignment => assignment.Left.OfType<GoIdent>().Select(target => target.Name),
      GoIncDec { Target: GoIdent { Name: var name } } => [name],
      GoRange { Define: false } range => new[] { range.Key, range.Value }.OfType<GoIdent>().Select(target => target.Name),
      _ => []
    };

    /// <summary>The variables a node itself declares.</summary>
    private static IEnumerable<string> Declared(GoNode node) => node switch {
      GoAssign { Op: ":=" } assignment => assignment.Left.OfType<GoIdent>().Select(target => target.Name),
      GoRange { Define: true } range => new[] { range.Key, range.Value }.OfType<GoIdent>().Select(target => target.Name),
      GoValueSpec spec => spec.Names,
      GoField field => field.Names,
      _ => []
    };

    private static BigInteger? StepOf(GoStmt post, string counter, bool isDown = false) => post switch {
      GoIncDec { Target: GoIdent { Name: var stepped } } unit when stepped == counter && unit.Increment != isDown => 1,
      GoAssign { Left: [GoIdent { Name: var stepped }], Right: [GoInt { Value: var step }] } several when stepped == counter && several.Op == (isDown ? "-=" : "+=") => step,
      _ => null
    };

    /// <summary>The number one below which a loop starts; <see langword="null"/> where it starts elsewhere.</summary>
    private static GoExpr? BelowLength(GoExpr start) => Unconverted(start) is GoBinary { Op: "-", Left: var length, Right: GoInt { Value.IsOne: true } } ? length : null;

    private static GoExpr Unconverted(GoExpr number) => number is GoCall { Callee: GoIdent { Name: var name }, Arguments: [var inner] } && _integers.Contains(name) ? Unconverted(inner) : number;

    private static GoExpr? Length(GoExpr sequence) => IsPath(sequence) ? new GoCall(new GoIdent("len"), [sequence]) : null;

    /// <summary>A bounded number as a capacity names it, without what converts a length; <see langword="null"/> where it would be counted again.</summary>
    private static GoExpr? Plain(GoExpr number) => Unconverted(number) switch {
      GoInt or GoIdent => Unconverted(number),
      GoCall { Callee: GoIdent { Name: "len" }, Arguments: [var sequence] } => Length(sequence),
      GoCall { Callee: GoIdent { Name: "min" } } smallest when smallest.Arguments.Select(Plain).ToList() is var plain && plain.All(argument => argument is not null) => smallest with { Arguments = [.. plain.Select(argument => Whole(argument!))] },
      GoBinary { Op: "/" } quotient when Plain(quotient.Left) is { } whole => quotient with { Left = Whole(whole) },
      _ => null
    };

    /// <summary>A length as an <c>int</c>, the type of <c>len</c>.</summary>
    private static GoExpr Whole(GoExpr length) => length is GoIdent ? new GoCall(new GoIdent("int"), [length]) : length;

    private static bool IsPath(GoExpr place) => place switch {
      GoIdent => true,
      GoStar star => IsPath(star.Operand),
      GoSelector field => IsPath(field.Target),
      _ => false
    };

    /// <summary>Whether an expression reads nothing through a pointer, so that it cannot panic.</summary>
    private static bool IsSafe(GoExpr length) => !GoSyntaxRewriter.DescendantsAndSelf(length).Any(node => node is GoStar or GoSelector);

  }

}
