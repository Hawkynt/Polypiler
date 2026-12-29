using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.Go.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go.Passes;

/// <summary>
/// Variables that only hold what another one holds (#3994). <c>t := k</c>, <c>k++</c> and one statement that reads
/// <c>t</c> are that statement with <c>k</c>, and <c>k++</c> behind it; a temporary named once more, <c>key := t</c>, is
/// <c>key</c> from the start; a copy of a variable that keeps its value while the copy is read is that variable.
/// </summary>
public static class GoCopiedNames {

  /// <summary>A package without such variables.</summary>
  /// <param name="tree">The package, helpers and declarations in one file; the helpers stay as they are written.</param>
  /// <returns>The package.</returns>
  public static GoFile Run(GoFile tree) => Bodies(tree, (body, own) => (GoBlock)GoSyntaxRewriter.Replace(body, expression => expression as GoFuncLit, statements => Named(statements, own)));

  /// <summary>A package with other bodies of its functions and closures, each written with the variables only it reaches.</summary>
  /// <param name="tree">The package; the helpers stay as they are written.</param>
  /// <param name="write">The body of a function or a closure, whose own closures are done and stay, with its variables no closure and no address reaches.</param>
  /// <returns>The package.</returns>
  internal static GoFile Bodies(GoFile tree, Func<GoBlock, IReadOnlySet<string>, GoBlock> write) {
    ArgumentNullException.ThrowIfNull(tree);
    var globals = tree.Declarations.OfType<GoVarDecl>().SelectMany(variable => variable.Spec.Names).ToHashSet(StringComparer.Ordinal);
    return tree with {
      Declarations = [.. tree.Declarations.Select(declaration => declaration is GoFuncDecl { IsHelper: false } function
        ? function with { Body = Of(function.Body, function.Signature, function.Receiver, globals, write) }
        : declaration)]
    };
  }

  /// <summary>The body of a function or a closure.</summary>
  /// <param name="body">The body.</param>
  /// <param name="signature">Its parameters and results.</param>
  /// <param name="receiver">The receiver of a method.</param>
  /// <param name="outer">The names from outside of it, which others may write.</param>
  /// <param name="write">What writes a body.</param>
  private static GoBlock Of(GoBlock body, GoFuncType signature, GoField? receiver, IReadOnlySet<string> outer, Func<GoBlock, IReadOnlySet<string>, GoBlock> write) {
    var nodes = GoSyntaxRewriter.DescendantsAndSelf(body).ToList();
    var shared = nodes.SelectMany(node => node switch {
      GoFuncLit literal => GoSyntaxRewriter.Names(literal.Body),
      GoUnary { Op: "&", Operand: var place } when RootOf(place) is { } root => [root],
      // The name of a field of a literal, which is none of a variable.
      GoKeyValue { Key: GoIdent key } => [key.Name],
      _ => []
    }).Concat(outer).Concat(signature.Results.SelectMany(result => result.Names)).ToHashSet(StringComparer.Ordinal);
    var parameters = signature.Parameters.Concat(receiver is null ? [] : [receiver]).SelectMany(field => field.Names);
    var own = Outside(body).SelectMany(node => GoSyntaxRewriter.Declared(node, false)).Concat(parameters).ToHashSet(StringComparer.Ordinal);
    var inside = own.Concat(outer).Concat(signature.Results.SelectMany(result => result.Names)).ToHashSet(StringComparer.Ordinal);
    own.ExceptWith(shared);
    return write((GoBlock)GoSyntaxRewriter.Replace(body, expression => expression is GoFuncLit literal ? literal with { Body = Of(literal.Body, literal.Signature, null, inside, write) } : null), own);
  }

  /// <summary>The variable a place is a part of, which an address of the place reaches; <see langword="null"/> for a part of what a call or a literal gives.</summary>
  private static string? RootOf(GoExpr place) => place switch {
    GoIdent { Name: var name } => name,
    GoSelector { Target: var target } => RootOf(target),
    GoIndex { Target: var target } => RootOf(target),
    GoStar { Operand: var operand } => RootOf(operand),
    _ => null
  };

  /// <summary>The nodes of a body that stand in no closure of it.</summary>
  private static IEnumerable<GoNode> Outside(GoNode node) => node is GoFuncLit ? [] : GoSyntaxRewriter.Children(node).SelectMany(Outside).Prepend(node);

  private static IReadOnlyList<GoStmt> Named(IReadOnlyList<GoStmt> statements, IReadOnlySet<string> own) {
    if (!statements.Any(statement => IsCopy(statement, own, out _, out _)))
      return statements;

    var output = statements.ToList();
    // From the last to the first, and again from the end where one is gone: it may be what kept another.
    for (var at = output.Count - 1; at >= 0; --at)
      if (IsCopy(output[at], own, out var copy, out var source) && (Stepped(output, at, copy, source.Name) || Renamed(output, at, copy, source.Name) || Read(output, at, copy, source)))
        at = output.Count;

    return output;
  }

  private static bool IsCopy(GoStmt statement, IReadOnlySet<string> own, out string copy, out GoIdent source) {
    (copy, source) = ("", null!);
    if (statement is not GoAssign { Op: ":=", Left: [GoIdent { Name: var name }], Right: [GoIdent value], Leading.Comments.Count: 0 } || !own.Contains(name) || !own.Contains(value.Name) || !IsHeldWhole(value.Type))
      return false;

    (copy, source) = (name, value);
    return true;
  }

  /// <summary>Whether a variable of a type holds one value, so that no write to a part of it changes the variable.</summary>
  private static bool IsHeldWhole(IrType? type) => type is { IsOptional: false } && (type == IrType.Bool || type.IsNumeric || type.IsString || type.IsBigInt || type.IsArray || type.IsList || type.IsObject);

  /// <summary><c>t := k</c>, <c>k++</c>, <c>x = a[t]</c> as <c>x = a[k]</c>, <c>k++</c>.</summary>
  private static bool Stepped(List<GoStmt> output, int at, string copy, string source) {
    if (!GoNaming.IsTemporary(copy) || at + 2 >= output.Count || output[at + 1] is not GoIncDec { Target: GoIdent { Name: var stepped }, Leading.Comments.Count: 0 } step || stepped != source
      || output[at + 2] is not (GoAssign or GoExprStmt or GoVarStmt) || output[at + 2] is not { Leading.Comments.Count: 0 } reader || Names(reader, source) || !Names(reader, copy) || Writes(reader, copy)
      // Nothing may stand behind a panic, which can be the end of a function.
      || GoOutdentedElse.Leaves(reader) || output.Skip(at + 3).Any(later => Names(later, copy)))
      return false;

    output[at] = With(reader, copy, source) with { Leading = output[at].Leading };
    output[at + 1] = step;
    output.RemoveAt(at + 2);
    return true;
  }

  /// <summary><c>t := v</c> or <c>var t T</c>, and later <c>key := t</c> as the last to read <c>t</c>: <c>key</c> from the start.</summary>
  private static bool Renamed(List<GoStmt> output, int at, string copy, string source) {
    if (!GoNaming.IsTemporary(copy) && !GoNaming.IsTemporary(source) || output.Skip(at + 1).Any(later => Names(later, source) || GoSyntaxRewriter.Declared(later).Contains(copy)))
      return false;

    var made = output.FindIndex(0, at, statement => statement is GoVarStmt or GoAssign { Op: ":=" } && GoSyntaxRewriter.Declared(statement, false).Contains(source));
    if (made < 0 || output.Skip(made).Take(at - made).Any(between => Names(between, copy)) || output.Skip(made).Take(at - made).SelectMany(between => GoSyntaxRewriter.Declared(between)).Count(name => name == source) > 1)
      return false;

    var (gone, kept) = GoNaming.IsTemporary(copy) ? (copy, source) : (source, copy);
    output.RemoveAt(at);
    for (var index = made; index < output.Count; ++index)
      output[index] = With(output[index], gone, kept);

    return true;
  }

  /// <summary>A copy that is only read, of a variable nothing writes until it was read last.</summary>
  private static bool Read(List<GoStmt> output, int at, string copy, GoIdent source) {
    if (!GoNaming.IsTemporary(copy) && !IsNumbered(copy, source.Name))
      return false;

    var last = output.FindLastIndex(statement => Names(statement, copy));
    for (var index = at + 1; index <= last; ++index)
      if (Writes(output[index], copy) || Writes(output[index], source.Name))
        return false;

    for (var index = at + 1; index <= last; ++index)
      output[index] = With(output[index], copy, source.Name);

    output.RemoveAt(at);
    return true;
  }

  /// <summary>Whether a statement gives a variable another value or declares one of its name.</summary>
  internal static bool Writes(GoStmt statement, string name) => GoSyntaxRewriter.Declared(statement).Contains(name) || GoSyntaxRewriter.DescendantsAndSelf(statement).Any(node => node switch {
    GoAssign assignment => assignment.Left.Any(left => IsNamed(left, name)),
    GoIncDec step => IsNamed(step.Target, name),
    GoRange range => IsNamed(range.Key, name) || IsNamed(range.Value, name),
    _ => false
  });

  private static bool IsNamed(GoExpr? expression, string name) => expression is GoIdent { Name: var other } && other == name;

  /// <summary>Whether a statement reads, writes or declares a variable of a name.</summary>
  private static bool Names(GoStmt statement, string name) => GoSyntaxRewriter.Names(statement).Contains(name) || GoSyntaxRewriter.Declared(statement).Contains(name);

  private static GoStmt With(GoStmt statement, string gone, string kept) => (GoStmt)GoSyntaxRewriter.Replace(statement, expression => expression switch {
    GoIdent identifier when identifier.Name == gone => identifier with { Name = kept },
    _ => null
  }) is var renamed && renamed is GoVarStmt { Spec: var spec } variable && spec.Names.Contains(gone) ? variable with { Spec = spec with { Names = [.. spec.Names.Select(name => name == gone ? kept : name)] } } : renamed;

  /// <summary>Whether a name is that of another with a number behind it, as a parameter has where its function is written in the place of a call.</summary>
  private static bool IsNumbered(string name, string of) => name != of && name.TrimEnd([.. "0123456789"]) == of;

}
