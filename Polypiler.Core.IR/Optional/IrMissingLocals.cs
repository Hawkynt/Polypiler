using System;
using System.Collections.Generic;
using System.Linq;

namespace Polypiler.Core.IR;

/// <summary>
/// Variant locals stored as optionals of their one value type and their missing values (#2029): a
/// frontend that proved a <c>Variant</c> only ever holds, say, an <c>Integer</c>, <c>Empty</c> or <c>Null</c>
/// keeps lowering it as a variant and has it stored precisely here. Every assignment makes the
/// missing value or the value by the tag of the variant assigned; every read boxes the variant again,
/// so the code around the local is the same. A local that is bound, stepped, captured, given a fresh
/// copy per iteration or a parameter is left as it is: only plain reads and stores are rewritten.
/// </summary>
public static class IrMissingLocals {

  /// <summary>What a variant local is stored as: its optional type and the tag of the variant its value is.</summary>
  /// <param name="Type">The optional type, of the value's type and the missing values.</param>
  /// <param name="Tag">The tag of the variant that holds a value.</param>
  public sealed record Storage(IrType Type, IrVariantTag Tag);

  /// <summary>The function with the locals named stored as optionals, as far as each is only read and stored.</summary>
  /// <param name="function">The function.</param>
  /// <param name="locals">The locals, by name, and what each is stored as.</param>
  /// <returns>The function; the function itself when none of them can be stored so.</returns>
  public static IrFunction Store(IrFunction function, IReadOnlyDictionary<string, Storage> locals) {
    ArgumentNullException.ThrowIfNull(function);
    ArgumentNullException.ThrowIfNull(locals);
    var excluded = Excluded(function);
    var stored = new Dictionary<IrLocal, IrLocal>(ReferenceEqualityComparer.Instance);
    var storage = new Dictionary<IrLocal, Storage>(ReferenceEqualityComparer.Instance);
    foreach (var local in function.Locals) {
      if (!local.Type.IsVariant || excluded.Contains(local) || !locals.TryGetValue(local.Name, out var held) || !Valid(held))
        continue;

      stored[local] = local with { Type = held.Type };
      storage[stored[local]] = held;
    }

    if (stored.Count == 0)
      return function;

    var temporaries = new List<IrLocal>();
    var boxes = new Dictionary<IrExpr, IrLocalRef>(ReferenceEqualityComparer.Instance);
    var names = function.Parameters.Concat(function.Locals).Select(local => local.Name).ToHashSet(StringComparer.Ordinal);

    IrExpr Read(IrLocal local, IrLocalRef reference) {
      var read = new IrLocalRef(local) { Origins = reference.Origins };
      var held = storage[local];
      IrExpr boxed = new IrVariantOf(held.Tag, new IrUnwrap(read) { IsTested = true });
      foreach (var missing in Each(held.Type.Missing).Reverse())
        boxed = new IrConditional(new IrIsNone(read) { Missing = missing }, new IrVariantOf(TagOf(missing), null), boxed);
      boxes[boxed] = read;
      return boxed;
    }

    IrExpr Stored(IrLocal local, IrExpr value) {
      var held = storage[local];
      if (boxes.TryGetValue(value, out var read) && read.Local.Type == local.Type)
        return read;
      switch (value) {
        case IrVariantOf { Value: null } absent when Each(held.Type.Missing).Any(missing => TagOf(missing) == absent.Tag):
          return new IrNone(local.Type) { Missing = Each(held.Type.Missing).First(missing => TagOf(missing) == absent.Tag) };
        case IrVariantOf { Value: { } payload } present when present.Tag == held.Tag:
          return new IrSome(payload, held.Type.Missing);
        case IrVariantOf { Value: null or IrConst or IrStrConst }:
          // A constant of another kind, the Empty a declaration starts with among them: a store the
          // frontend proved no read sees, so the local starts as it would without one.
          return Start(local);
      }

      var (first, again) = Once(value);
      var missings = Each(held.Type.Missing).ToList();
      // Untested: a value of another tag, which the frontend proved no assignment holds, traps rather than being taken.
      IrExpr made = new IrSome(new IrVariantValue(again, held.Tag), held.Type.Missing);
      for (var index = missings.Count - 1; index >= 0; --index)
        made = new IrConditional(new IrBinary(IrBinaryOp.Equal, new IrVariantTagOf(index == 0 ? first : again), new IrConst(IrType.I32, (long)TagOf(missings[index]))),
          new IrNone(local.Type) { Missing = missings[index] }, made);
      return made;
    }

    (IrExpr First, IrExpr Again) Once(IrExpr value) {
      if (value is IrLocalRef or IrGlobalRef)
        return (value, value);

      var name = "held1";
      for (var number = 2; !names.Add(name); ++number)
        name = "held" + number;
      var temporary = new IrLocal(name, value.Type);
      temporaries.Add(temporary);
      return (new IrBind(temporary, value), new IrLocalRef(temporary));
    }

    IrExpr Expression(IrExpr expression) {
      var operands = IrTree.Operands(expression);
      var rebuilt = operands.Count == 0 ? expression : IrTree.With(expression, [.. operands.Select(Expression)]);
      return rebuilt switch {
        IrLocalRef reference when stored.TryGetValue(reference.Local, out var local) => Read(local, reference),
        // The value of a box whose tag was proven: the value the local holds.
        IrVariantValue { IsTested: true } payload when boxes.TryGetValue(payload.Value, out var read) && storage[read.Local].Tag == payload.Tag => new IrUnwrap(read) { IsTested = true },
        _ => rebuilt
      };
    }

    IrStmt Statement(IrStmt statement) {
      switch (statement) {
        case IrBlock block:
          return block with { Statements = [.. block.Statements.Select(Statement)] };
        case IrDeclare declare when stored.TryGetValue(declare.Local, out var local):
          return declare with { Local = local, Initializer = declare.Initializer is { } value ? Stored(local, Expression(value)) : Start(local) };
        case IrAssign assign when stored.TryGetValue(assign.Local, out var local):
          return assign with { Local = local, Value = Stored(local, Expression(assign.Value)) };
      }

      return IrTree.With(statement, [.. IrTree.Expressions(statement).Select(Expression)], [.. IrTree.Blocks(statement).Select(block => (IrBlock)Statement(block))]);
    }

    IrExpr Start(IrLocal local) => new IrNone(local.Type) { Missing = (local.Type.Missing & IrMissing.Empty) != 0 ? IrMissing.Empty : IrMissings.First(local.Type.Missing) };

    var body = (IrBlock)Statement(function.Body);
    if (temporaries.Count > 0)
      body = body with { Statements = [.. temporaries.Select(temporary => (IrStmt)new IrDeclare(temporary, null)), .. body.Statements] };
    return function with { Locals = [.. function.Locals.Select(local => stored.GetValueOrDefault(local, local)), .. temporaries], Body = body };
  }

  /// <summary>Whether a storage is one: an optional of a value with the tag given, the missing values ones a variant has tags for.</summary>
  private static bool Valid(Storage storage) => storage.Type.IsOptional && storage.Type.Underlying is { } value && IrVariants.IsPayload(storage.Tag, value);

  /// <summary>The locals a function uses other than by plain reads and stores: bound, stepped, captured, fresh per iteration, or its parameters.</summary>
  private static HashSet<IrLocal> Excluded(IrFunction function) {
    var excluded = new HashSet<IrLocal>(function.Parameters, ReferenceEqualityComparer.Instance);
    foreach (var node in IrTree.Nodes(function.Body)) {
      if (node is IrBind bind)
        excluded.Add(bind.Local);
      else if (node is IrStep { Target: IrLocalRef target })
        excluded.Add(target.Local);
      else if (node is IrLambda lambda)
        excluded.UnionWith(lambda.Captures.Concat(IrTree.Nodes(lambda.Body).OfType<IrLocalRef>().Select(reference => reference.Local)));
    }

    void Visit(IrStmt statement) {
      if (statement is IrFor { PerIteration.Count: > 0 } loop)
        excluded.UnionWith(loop.PerIteration);
      foreach (var block in IrTree.Blocks(statement))
        foreach (var inner in block.Statements)
          Visit(inner);
    }

    Visit(function.Body);
    return excluded;
  }

  /// <summary>The missing values of a set one by one, in their order.</summary>
  private static IEnumerable<IrMissing> Each(IrMissing set) => new[] { IrMissing.Null, IrMissing.Undefined, IrMissing.Empty }.Where(missing => (set & missing) != 0);

  /// <summary>The tag of a variant that holds one missing value.</summary>
  private static IrVariantTag TagOf(IrMissing missing) => missing switch {
    IrMissing.Null => IrVariantTag.Null,
    IrMissing.Undefined => IrVariantTag.Undefined,
    _ => IrVariantTag.Empty
  };

}
