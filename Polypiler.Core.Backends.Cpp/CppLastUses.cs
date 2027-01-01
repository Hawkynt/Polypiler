using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// The statements that give the container of a variable away for the last time (#4588): <c>left = next</c>, or a plain copy
/// of it, where no statement that may run later reads the variable before it is declared anew or given another value (#4673).
/// What the variable holds then cannot be seen, so C++ may move it. Whether it is a value at all is for <see cref="CppForms"/> to say.
/// </summary>
internal sealed class CppLastUses {

  /// <summary>The variables that may be moved from: declared by a statement, and nothing but their name reaches what they hold.</summary>
  private readonly HashSet<IrLocal> _own;

  /// <summary>The nodes that stand in more than one place of the function, which are no one use.</summary>
  private readonly HashSet<IrExpr> _repeated = new(ReferenceEqualityComparer.Instance);

  private readonly Dictionary<IrExpr, IrLocalRef> _found = new(ReferenceEqualityComparer.Instance);

  private CppLastUses(HashSet<IrLocal> own) => this._own = own;

  /// <summary>Finds the last uses of a function.</summary>
  /// <param name="function">The function.</param>
  /// <param name="captured">The variables its closures capture.</param>
  /// <param name="isReference">Whether a variable is a reference to a row, or a table.</param>
  /// <returns>The value of each such statement, with the variable it reads: the value itself, or what it copies.</returns>
  public static IReadOnlyDictionary<IrExpr, IrLocalRef> Of(IrFunction function, IReadOnlySet<IrLocal> captured, Func<IrLocal, bool> isReference) {
    // The body of either runs in parts, with the variables kept somewhere else.
    var declared = function.IsAsync || IrSequences.IsIterator(function) ? [] : IrBodies.Statements(function.Body).OfType<IrDeclare>().ToList();
    var own = declared.Select(declare => declare.Local).Where(local => CppForm.IsContainer(local.Type) && !local.IsReference && !captured.Contains(local) && !isReference(local)).ToHashSet();
    var uses = new CppLastUses(own);
    if (own.Count == 0)
      return uses._found;

    // What is made of a container and kept somewhere reads it wherever that one is read.
    own.ExceptWith(IrBodies.Statements(function.Body).Select(statement => statement is IrDeclare { Initializer: { } first } declare && (first is IrRef || isReference(declare.Local)) ? first
      : Given(statement) is { } value && IsWindow(value.Type) ? value : null).OfType<IrExpr>().SelectMany(Named));
    var seen = new HashSet<IrExpr>(ReferenceEqualityComparer.Instance);
    foreach (var node in IrTree.Nodes(function.Body)) {
      if (node is IrBind or IrNew or IrStructNew)
        own.ExceptWith(IrTree.Operands(node).Where(part => IsWindow(part.Type)).SelectMany(Named));
      if (!seen.Add(node))
        uses._repeated.Add(node);
    }

    uses.Walk(function.Body, [], [], []);
    return uses._found;
  }

  /// <summary>Whether a value of a type reads elements it does not own.</summary>
  private static bool IsWindow(IrType type) => type.IsView || type.IsMemory || type.IsPointer || type.Kind == IrTypeKind.Sequence;

  private static IEnumerable<IrLocal> Named(IrExpr value) => IrTree.Nodes(value).OfType<IrLocalRef>().Select(reference => reference.Local);

  /// <summary>Walks a block from its end.</summary>
  /// <param name="block">The block.</param>
  /// <param name="behind">The variables that what may run behind the block names.</param>
  /// <param name="jumps">Those that what a <c>break</c> or a <c>continue</c> of the block goes to names.</param>
  /// <param name="kept">Those whose container something may still show after they are given another one: what an exception goes to names them.</param>
  private void Walk(IrBlock block, IEnumerable<IrLocal> behind, HashSet<IrLocal> jumps, HashSet<IrLocal> kept) {
    var later = behind.ToHashSet();
    foreach (var statement in block.Statements.Reverse()) {
      var named = this.CountsOf(new([statement]));
      if (IrBodies.Statements(new([statement])).Any(inner => inner is IrBreak or IrContinue))
        later.UnionWith(jumps);
      if (Given(statement) is { } value && Taken(statement, value) is { Local: var local } taken && named.GetValueOrDefault(local) == 1 && !later.Contains(local)
          && !this._repeated.Contains(value) && !this._repeated.Contains(taken))
        this._found[value] = taken;

      foreach (var inner in IrTree.Blocks(statement)) {
        // One branch of a condition runs; the parts of any other statement may run behind each other, and once more, where only a variable the part declares is another one.
        HashSet<IrLocal> after = statement is IrBlock or IrIf ? later : [.. later, .. named.Except(this.DeclaredIn(inner)).Select(count => count.Key)];
        this.Walk(inner, after, statement is IrBlock or IrIf ? jumps : [.. jumps, .. after],
          statement is IrBlock or IrIf or IrWhile or IrDoWhile or IrFor or IrSwitch or IrForEachCollection or IrForEachSequence ? kept : [.. kept, .. after]);
      }

      later.UnionWith(named.Keys);
      // The value that names the variable reads what it held.
      if (statement is IrAssign { Local: var replaced } && named.GetValueOrDefault(replaced) == 1 && !kept.Contains(replaced))
        later.Remove(replaced);
    }
  }

  /// <summary>The variables a block declares, with how often it names each.</summary>
  private IEnumerable<KeyValuePair<IrLocal, int>> DeclaredIn(IrBlock block) {
    var declared = IrBodies.Statements(block).OfType<IrDeclare>().Select(declare => declare.Local).ToHashSet();
    return this.CountsOf(block).Where(count => declared.Contains(count.Key));
  }

  /// <summary>How often a block names each variable that may be moved from, those it gives a value too.</summary>
  private Dictionary<IrLocal, int> CountsOf(IrBlock block) {
    var counts = new Dictionary<IrLocal, int>();
    foreach (var local in IrTree.Nodes(block).OfType<IrLocalRef>().Select(reference => reference.Local).Concat(CppLookingParameters.Given(block)).Where(this._own.Contains))
      ++CollectionsMarshal.GetValueRefOrAddDefault(counts, local, out _);
    return counts;
  }

  /// <summary>The value a statement gives away.</summary>
  private static IrExpr? Given(IrStmt statement) => statement switch {
    IrDeclare declare => declare.Initializer,
    IrAssign assign => assign.Value,
    IrGlobalAssign assign => assign.Value,
    IrFieldStore store => store.Value,
    IrStore store => store.Value,
    IrReturn result => result.Value,
    IrExprStmt { Expression: IrCollection { Op: IrCollectionOp.ListAdd, Arguments: [_, var value] } } => value,
    IrExprStmt { Expression: IrCollection { Op: IrCollectionOp.ListSet or IrCollectionOp.ListInsert or IrCollectionOp.MapPut, Arguments: [_, _, var value] } } => value,
    _ => null
  };

  /// <summary>The variable a value is, or a plain copy of all its elements; a variable that is returned C++ moves itself.</summary>
  private static IrLocalRef? Taken(IrStmt statement, IrExpr value) {
    var origin = CppElementCopies.Origin(value);
    if (ReferenceEquals(origin, value))
      return statement is IrReturn ? null : value as IrLocalRef;

    return origin is IrLocalRef { Type.Element: { } element } source && value.Type.Element == element && (element.IsNumeric || element.Representation == IrType.Bool) ? source : null;
  }

}
