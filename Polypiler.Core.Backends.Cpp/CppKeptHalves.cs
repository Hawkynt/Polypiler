using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// The halves a round keeps (#4674), a part of O0010: <c>temp = [...right]; right = xor(left, f(right)); left = temp</c>
/// copies a half that nothing reads behind the round. Made behind the new one, <c>temp = xor(left, f(right));
/// left = [...right]; right = temp</c>, the copy is the last use of what the variable held (<see cref="CppLastUses"/>), a move.
/// </summary>
internal static class CppKeptHalves {

  /// <summary>The three statements of a round and what stands between the first two.</summary>
  /// <param name="Copy">The declaration of the copy.</param>
  /// <param name="Between">The statements between the copy and the new half.</param>
  /// <param name="Next">The statement that gives the source its new half.</param>
  /// <param name="Taking">The statement that takes the copy.</param>
  private sealed record Round(IrDeclare Copy, List<IrStmt> Between, IrAssign Next, IrAssign Taking);

  /// <summary>The module with the copies of such rounds behind the new halves.</summary>
  /// <param name="module">The module as it is written.</param>
  /// <returns>The module rebuilt, or itself where it has none.</returns>
  public static IrModule Run(IrModule module) {
    var writes = new Lazy<CppReadSlices>(() => CppReadSlices.Writes(module));
    var functions = module.Functions.Select(function => function.IsAsync || IrSequences.IsIterator(function) ? function : new Rewriter(function, writes).Run()).ToList();
    return functions.SequenceEqual(module.Functions, ReferenceEqualityComparer.Instance) ? module : module with { Functions = functions };
  }

  private sealed class Rewriter(IrFunction function, Lazy<CppReadSlices> writes) : CppMapper {

    private readonly Lazy<HashSet<IrLocal>> _captured = new(() => CppInPlace.Captured(function.Body));

    /// <summary>How often the function names each variable, the values it is given aside.</summary>
    private readonly Lazy<Dictionary<IrLocal, int>> _reads = new(() => IrTree.Nodes(function.Body).OfType<IrLocalRef>().CountBy(read => read.Local).ToDictionary());

    private bool _found;

    public IrFunction Run() => this.Block(function.Body) is var body && this._found ? function with { Body = body } : function;

    protected override IrExpr Value(IrExpr expression) => this.Inside(expression);

    protected override IrBlock Block(IrBlock block) {
      var (statements, written) = (block.Statements, new List<IrStmt>());
      for (var index = 0; index < statements.Count; ++index) {
        if (this.Find(statements, index) is not { } round) {
          written.Add(this.Statement(statements[index]));
          continue;
        }

        this._found = true;
        written.AddRange(round.Between.Select(this.Statement));
        written.Add(new IrDeclare(round.Copy.Local, this.Value(round.Next.Value)) { Origins = round.Next.Origins });
        written.Add(new IrAssign(round.Taking.Local, round.Copy.Initializer!) { Origins = round.Copy.Origins });
        written.Add(new IrAssign(round.Next.Local, round.Taking.Value) { Origins = round.Taking.Origins });
        index += round.Between.Count + 2;
      }

      return new(written) { Origins = block.Origins };
    }

    private Round? Find(IReadOnlyList<IrStmt> statements, int index) {
      if (statements[index] is not IrDeclare { Local: { IsReference: false } kept, Initializer: { } first } copy || CppElementCopies.Origin(first) is not IrLocalRef { Local: { IsReference: false } source } origin
          || ReferenceEquals(origin, first) || kept.Type != source.Type || !(source.Type.Element!.IsNumeric || source.Type.Element.Representation == IrType.Bool) || function.Parameters.Contains(source))
        return null;

      var next = Enumerable.Range(index + 1, statements.Count - index - 1).FirstOrDefault(at => statements[at] is IrAssign { Local: var given } && given == source, statements.Count);
      if (next + 1 >= statements.Count || statements[next] is not IrAssign renewal || statements[next + 1] is not IrAssign { Local: { IsReference: false } taker, Value: IrLocalRef { Local: var taken } } taking
          || taken != kept || taker == source || taker.Type != kept.Type || renewal.Value.Type != kept.Type || this._reads.Value[kept] != 1
          || this._captured.Value.Contains(kept) || this._captured.Value.Contains(source) || CppLookingParameters.Given(function.Body).Count(local => local == kept) != 1)
        return null;

      var between = statements.Skip(index + 1).Take(next - index - 1).ToList();
      return writes.Value.IsKept(function, source, [.. between, new IrExprStmt(renewal.Value)]) ? new(copy, between, renewal, taking) : null;
    }

  }

}
