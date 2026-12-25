using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Rust.Emit;

/// <summary>
/// A loop over a list of arrays whose body writes through the loop's variable walks the list by index (#2785):
/// <c>for (const r of rows) clear(r);</c> becomes <c>for (let i = 0; i &lt; rows.length; i++) clear(rows[i]);</c>.
/// Rust's loop over a list gives each element as a copy of its own, and a write through the copy would not reach the
/// list, where JavaScript writes the list's own array. Only a loop whose variable is an array the body reads, indexes,
/// measures or passes to a function, never assigns or hands on any other way, and whose body only measures and reads the list.
/// </summary>
internal static class ElementWrites {

  /// <summary>The module with each such loop walking its list by index.</summary>
  public static IrModule Run(IrModule module) {
    ArgumentNullException.ThrowIfNull(module);
    var loops = module.Functions.Any(function => ArrayOwnership.Statements(function.Body).Any(statement => statement is IrForEachCollection { Value: null, Element.Type.IsArray: true, Collection: IrLocalRef { Type.IsList: true } }));
    if (!loops)
      return module;

    var arrays = ArrayOwnership.Of(module);
    return module with { Functions = [.. module.Functions.Select(function => Indexed(function, arrays))] };
  }

  private static IrFunction Indexed(IrFunction function, IReadOnlyDictionary<string, FunctionArrays> arrays) {
    var added = new List<IrLocal>();
    var taken = function.Locals.Concat(function.Parameters).Select(local => local.Name).ToHashSet(StringComparer.Ordinal);
    IrLocal Fresh(string name) {
      for (var index = 0; ; ++index) {
        var candidate = index == 0 ? name : name + index.ToString(CultureInfo.InvariantCulture);
        if (taken.Add(candidate)) {
          var fresh = new IrLocal(candidate, IrType.I32);
          added.Add(fresh);
          return fresh;
        }
      }
    }

    IrBlock Block(IrBlock block) {
      var statements = new List<IrStmt>();
      foreach (var statement in block.Statements) {
        if (statement is IrForEachCollection { Value: null, Element: { Type.IsArray: true } element, Collection: IrLocalRef { Type.IsList: true } list } loop
            && IsWalkable(loop.Body, element, list.Local, arrays)) {
          var at = Fresh(element.Name + "At");
          var get = new IrCollection(IrCollectionOp.ListGet, element.Type, [list, new IrLocalRef(at)]);
          var count = new IrCollection(IrCollectionOp.ListCount, IrType.I32, [list]);
          var step = new IrBlock([new IrAssign(at, new IrBinary(IrBinaryOp.Add, new IrLocalRef(at), new IrConst(IrType.I32, 1)))]);
          statements.Add(new IrBlock([
            new IrDeclare(at, new IrConst(IrType.I32, 0)),
            new IrFor(new IrBinary(IrBinaryOp.Less, new IrLocalRef(at), count), Block(Substituted(loop.Body, element, get)), step)]));
          continue;
        }

        var blocks = statement is IrBlock nested ? [nested] : IrTree.Blocks(statement);
        statements.Add(blocks.Count == 0 ? statement
          : statement is IrBlock inner ? Block(inner)
          : IrTree.With(statement, IrTree.Expressions(statement), [.. blocks.Select(Block)]));
      }

      return statements.SequenceEqual(block.Statements, ReferenceEqualityComparer.Instance) ? block : new IrBlock(statements);
    }

    var rewritten = Block(function.Body);
    return added.Count == 0 ? function : function with { Body = rewritten, Locals = [.. function.Locals, .. added] };
  }

  /// <summary>
  /// Whether the body writes through the variable, and uses it only where the list's element can stand for it: as
  /// the array of a load, a store or a length, or as an argument; it does not assign the variable, and only measures and reads the list.
  /// </summary>
  private static bool IsWalkable(IrBlock body, IrLocal element, IrLocal list, IReadOnlyDictionary<string, FunctionArrays> arrays) {
    bool Names(IrExpr value, IrLocal local) => value is IrLocalRef reference && reference.Local == local;
    var statements = ArrayOwnership.Statements(body).ToList();
    var nodes = statements.SelectMany(IrTree.Expressions).SelectMany(IrTree.Nodes).ToList();
    if (statements.Any(statement => statement is IrAssign assign && assign.Local == element))
      return false;

    // Every use is one the element stands in for, and the list is only measured or read: the uses the walk below
    // meets are all there are. A lambda's body and a block value's statements are not walked, so a use there is one more.
    var allowed = 0;
    var reads = 0;
    void Walk(IrExpr value) {
      if (value is IrArrayLoad { Array: var loaded } && Names(loaded, element) || value is IrArrayLength { Array: var measured } && Names(measured, element))
        ++allowed;
      if (value is IrCall call)
        allowed += call.Arguments.Count(argument => Names(argument, element));
      if (value is IrCollection { Op: IrCollectionOp.ListCount or IrCollectionOp.ListGet, Arguments: [var read, ..] } && Names(read, list))
        ++reads;
      foreach (var operand in IrTree.Operands(value))
        Walk(operand);
    }

    foreach (var statement in statements) {
      if (statement is IrStore { Array: var stored } && Names(stored, element))
        ++allowed;
      foreach (var expression in IrTree.Expressions(statement))
        Walk(expression);
    }

    if (allowed != nodes.Count(node => Names(node, element)) || reads != nodes.Count(node => Names(node, list)))
      return false;

    return statements.Any(statement => statement is IrStore { Array: var stored } && Names(stored, element))
      || nodes.Any(node => node is IrStep { Target: IrArrayLoad { Array: var stepped } } && Names(stepped, element)
        || node is IrCall call && arrays.TryGetValue(call.Function, out var callee)
          && callee.MutableParameters.Any(position => position < call.Arguments.Count && Names(call.Arguments[position], element)));
  }

  /// <summary>The body with each use of the variable the list's element.</summary>
  private static IrBlock Substituted(IrBlock block, IrLocal element, IrExpr get) {
    IrExpr Expression(IrExpr value) => value is IrLocalRef reference && reference.Local == element ? get : IrTree.With(value, [.. IrTree.Operands(value).Select(Expression)]);
    IrStmt Statement(IrStmt statement) => statement is IrBlock inner
      ? Substituted(inner, element, get)
      : IrTree.With(statement, [.. IrTree.Expressions(statement).Select(Expression)], [.. IrTree.Blocks(statement).Select(nested => Substituted(nested, element, get))]);
    return new IrBlock([.. block.Statements.Select(Statement)]);
  }

}
