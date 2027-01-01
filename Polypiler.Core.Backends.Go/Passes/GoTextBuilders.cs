using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.Go.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go.Passes;

/// <summary>
/// The part of O0455 the Go backend runs (#4247): a string a loop appends to is written to a <c>strings.Builder</c>,
/// <c>sb.WriteString(x)</c> for <c>result += x</c>, which copies the whole text in every pass. From its declaration on,
/// as long as every statement only appends to the string, the builder stands in its place; the first statement that does
/// anything else finds <c>result := sb.String()</c> in front of it.
/// </summary>
/// <remarks>
/// The declaration and its uses stand in one list of statements, so whatever leaves the list early leaves the string as
/// well. Only variables no closure and no address reaches count: no one sees that a part was written before a panic.
/// </remarks>
public static class GoTextBuilders {

  /// <summary>A package with its strings built.</summary>
  /// <param name="tree">The package, helpers and declarations in one file; the helpers stay as they are written.</param>
  /// <returns>The package.</returns>
  public static GoFile Run(GoFile tree) => GoCopiedNames.Bodies(tree, (body, own) => {
    // Go refuses a jump over the declaration of a variable, which the string gets behind its last append.
    if (GoSyntaxRewriter.DescendantsAndSelf(body).Any(node => node is GoBranch { Keyword: "goto" }))
      return body;

    var taken = own.Concat(GoSyntaxRewriter.Names(body)).Concat(GoSyntaxRewriter.Declared(body)).ToHashSet(StringComparer.Ordinal);
    return (GoBlock)GoSyntaxRewriter.Replace(body, expression => expression as GoFuncLit, statements => Built(statements, own, taken));
  });

  private static IReadOnlyList<GoStmt> Built(IReadOnlyList<GoStmt> statements, IReadOnlySet<string> own, HashSet<string> taken) {
    var output = statements.ToList();
    for (var at = 0; at < output.Count; ++at) {
      if (First(output[at]) is not { } first || !own.Contains(first.Name))
        continue;

      var name = first.Name;
      var end = output.FindIndex(at + 1, statement => !OnlyAppends(statement, name));
      if (end < 0)
        end = output.Count;

      // Up to the last append: what stands behind it needs no builder.
      while (end > at + 1 && !Names(output[end - 1], name))
        --end;
      if (!output.GetRange(at + 1, end - at - 1).Any(statement => AppendsInLoop(statement, name)))
        continue;

      var builder = Fresh(taken);
      for (var index = at + 1; index < end; ++index)
        output[index] = Written(output[index], name, builder);

      var text = new GoCall(new GoSelector(new GoIdent(builder), "String"), []) { Type = first.Text.Type };
      if (output.Skip(end).SelectMany(GoSyntaxRewriter.Names).Count(read => read == name) == 1 && output[end] is GoReturn && Names(output[end], name))
        output[end] = (GoStmt)GoSyntaxRewriter.Replace(output[end], expression => expression is GoIdent { Name: var read } && read == name ? text : null);
      else if (output.Skip(end).Any(later => Names(later, name)))
        output.Insert(end, new GoAssign([new GoIdent(name) { Type = first.Text.Type }], ":=", [text]));

      var declaration = new GoVarStmt(new GoValueSpec([builder], new GoSelector(new GoIdent("strings"), "Builder"), [])) { Leading = output[at].Leading };
      output.RemoveAt(at);
      output.InsertRange(at, first.Text is GoString { Value: "" } ? [] : Writes(first.Text, builder));
      output.Insert(at, declaration);
    }

    return output;
  }

  /// <summary>A string a statement declares, and its first text; <see langword="null"/> for any other statement.</summary>
  private static (string Name, GoExpr Text)? First(GoStmt statement) => statement switch {
    GoAssign { Op: ":=", Left: [GoIdent { Name: var name }], Right: [{ Type: { IsString: true, IsOptional: false } } text] } => (name, text),
    GoVarStmt { Spec: { Names: [var name], SpecType: GoIdent { Name: "string" }, Values: var values } } => values switch {
      [] => (name, new GoString("") { Type = IrType.String }),
      [{ Type: { IsString: true, IsOptional: false } } text] => (name, text),
      _ => null
    },
    _ => null
  };

  /// <summary>What a statement appends to a string of a name, <c>s += x</c> or <c>s = s + x</c>; <see langword="null"/> where it does not, or reads the string for it.</summary>
  private static IReadOnlyList<GoExpr>? Appended(GoStmt statement, string name) {
    if (statement is not GoAssign { Left: [GoIdent { Name: var target }], Right: [var value] } assignment || target != name)
      return null;

    var parts = Parts(value);
    if (assignment.Op == "=" && parts is [GoIdent { Name: var first }, _, ..] && first == name)
      parts = [.. parts.Skip(1)];
    else if (assignment.Op != "+=")
      return null;

    return parts.Any(part => GoSyntaxRewriter.Names(part).Contains(name)) ? null : parts;
  }

  /// <summary>The strings a sum of strings joins, from the first to the last.</summary>
  private static IReadOnlyList<GoExpr> Parts(GoExpr value) => value is GoBinary { Op: "+" } sum ? [.. Parts(sum.Left), .. Parts(sum.Right)] : [value];

  /// <summary>Whether a statement names a string, if at all, only to append to it.</summary>
  private static bool OnlyAppends(GoStmt statement, string name) {
    if (!Names(statement, name))
      return true;

    var nodes = GoSyntaxRewriter.DescendantsAndSelf(statement).ToList();
    return !GoSyntaxRewriter.Declared(statement).Contains(name)
      && nodes.OfType<GoIdent>().Count(read => read.Name == name) == nodes.OfType<GoAssign>().Sum(assignment => Appended(assignment, name) is null ? 0 : assignment.Op == "=" ? 2 : 1);
  }

  private static bool AppendsInLoop(GoStmt statement, string name)
    => GoSyntaxRewriter.DescendantsAndSelf(statement).Any(node => node is GoFor or GoRange && GoSyntaxRewriter.DescendantsAndSelf(node).OfType<GoAssign>().Any(assignment => Appended(assignment, name) is not null));

  /// <summary>A statement that writes to a builder what it appended.</summary>
  private static GoStmt Written(GoStmt statement, string name, string builder) {
    if (Appended(statement, name) is { } parts)
      return Writes(parts, builder) is [var only] ? only with { Leading = statement.Leading } : new GoBlockStmt(new GoBlock(Writes(parts, builder))) { Leading = statement.Leading };

    return (GoStmt)GoSyntaxRewriter.Replace(statement, expression => expression as GoFuncLit, inner => [.. inner.SelectMany(part => Appended(part, name) is { } appended
      ? Writes(appended, builder).Select((write, index) => index == 0 ? write with { Leading = part.Leading } : write) : [part])]);
  }

  private static IReadOnlyList<GoStmt> Writes(GoExpr text, string builder) => Writes(Parts(text), builder);

  private static IReadOnlyList<GoStmt> Writes(IReadOnlyList<GoExpr> parts, string builder) => [.. parts.Select(part => part is GoCall { Callee: GoIdent { Name: "string" }, Arguments: [GoCall { Callee: GoIdent { Name: "rune" } } rune] }
    ? new GoCall(new GoSelector(new GoIdent(builder), "WriteRune"), [rune]) : new GoCall(new GoSelector(new GoIdent(builder), "WriteString"), [part])).Select(call => new GoExprStmt(call))];

  private static bool Names(GoStmt statement, string name) => GoSyntaxRewriter.Names(statement).Contains(name) || GoSyntaxRewriter.Declared(statement).Contains(name);

  private static string Fresh(HashSet<string> taken) {
    var name = "sb";
    for (var number = 2; !taken.Add(name); ++number)
      name = $"sb{number}";

    return name;
  }

}
