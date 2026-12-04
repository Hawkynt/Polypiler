using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.VBScript;

public static partial class VBScriptEmitter {

  private sealed partial class Writer {

    /// <summary>The copies of an array in the function being written that no run can tell from sharing it.</summary>
    private readonly HashSet<IrStmt> _unobservableCopies = new(ReferenceEqualityComparer.Instance);

    /// <summary>The locals of the function being written that a return may hand over as they are.</summary>
    private readonly HashSet<IrLocal> _ownedLocals = new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// Finds the copies of an array that VBScript may make although the IR shares the array (#1772),
    /// because no run can tell the two apart. The source is a local of the function that no lambda
    /// captures and no caller holds (no parameter), and the copy is one of:
    /// <list type="bullet">
    /// <item>a move: the block writes the source before the copy and reads it nowhere but between that
    /// write and the copy, so nothing reaches the array through the source after the copy, and each
    /// run of the copy takes an array the block has just written;</item>
    /// <item>a reading copy into a local no lambda captures: the target is read only by the later
    /// statements of the block, and only indexed or measured there, and those statements only index or
    /// measure the source until the block gives the source another array, so the array changes through
    /// neither while the copy is read.</item>
    /// </list>
    /// Every other copy of an array another holder holds is refused.
    /// </summary>
    private void AnalyzeArrayCopies(IrFunction function) {
      this._unobservableCopies.Clear();
      this._ownedLocals.Clear();
      var captured = IrClosures.Captured(function.Body);
      foreach (var local in function.Locals)
        if (!captured.Contains(local))
          this._ownedLocals.Add(local);

      var total = Uses(function.Body);
      foreach (var block in Blocks(function.Body)) {
        var uses = block.Statements.Select(Uses).ToList();
        for (var index = 0; index < block.Statements.Count; ++index) {
          var statement = block.Statements[index];
          if (CopiedFrom(statement) is not IrLocalRef { Local: var source } || !this._ownedLocals.Contains(source))
            continue;

          var written = Enumerable.Range(0, index).LastOrDefault(earlier => ReferenceEquals(Written(block.Statements[earlier]), source), -1);
          var moved = written >= 0
            && Enumerable.Range(written + 1, index - written).Sum(at => uses[at].GetValueOrDefault(source).All) == total.GetValueOrDefault(source).All;
          var later = Enumerable.Range(index + 1, block.Statements.Count - index - 1).ToList();
          var rebound = later.FirstOrDefault(at => ReferenceEquals(Written(block.Statements[at]), source), block.Statements.Count - 1);
          var read = Written(statement) is { } target
            && this._ownedLocals.Contains(target)
            && later.Sum(at => uses[at].GetValueOrDefault(target).Reads) == total.GetValueOrDefault(target).All
            && later.TakeWhile(at => at <= rebound).All(at => uses[at].GetValueOrDefault(source) is var held && held.All == held.Reads);
          if (moved || read)
            this._unobservableCopies.Add(statement);
        }
      }
    }

    /// <summary>How often a statement names each local, and how often only to index or measure the array it holds.</summary>
    private static Dictionary<IrLocal, (int All, int Reads)> Uses(IrStmt statement) {
      var uses = new Dictionary<IrLocal, (int All, int Reads)>(ReferenceEqualityComparer.Instance);
      void Count(IrLocal local, int all, int reads) {
        var (counted, read) = uses.GetValueOrDefault(local);
        uses[local] = (counted + all, read + reads);
      }

      foreach (var node in IrTree.Nodes(statement))
        if (node is IrLocalRef reference)
          Count(reference.Local, 1, 0);
        else if (node is IrArrayLoad { Array: IrLocalRef indexed })
          Count(indexed.Local, 0, 1);
        else if (node is IrArrayLength { Array: IrLocalRef measured })
          Count(measured.Local, 0, 1);

      return uses;
    }

    /// <summary>The blocks of a body, those of its lambdas included, each once.</summary>
    private static IEnumerable<IrBlock> Blocks(IrBlock body) {
      var seen = new HashSet<IrBlock>(ReferenceEqualityComparer.Instance);
      var pending = new Stack<IrBlock>();
      pending.Push(body);
      while (pending.Count > 0) {
        var block = pending.Pop();
        if (!seen.Add(block))
          continue;
        yield return block;
        foreach (var statement in block.Statements) {
          foreach (var nested in IrTree.Blocks(statement))
            pending.Push(nested);
          foreach (var lambda in IrTree.Expressions(statement).SelectMany(IrTree.Nodes).OfType<IrLambda>())
            pending.Push(lambda.Body);
        }
      }
    }

    /// <summary>The local a statement gives a value, or <see langword="null"/>.</summary>
    private static IrLocal? Written(IrStmt statement) => statement switch {
      IrDeclare { Initializer: not null } declare => declare.Local,
      IrAssign assign => assign.Local,
      _ => null
    };

    /// <summary>The value a statement stores, or <see langword="null"/>.</summary>
    private static IrExpr? CopiedFrom(IrStmt statement) => statement switch {
      IrDeclare declare => declare.Initializer,
      IrAssign assign => assign.Value,
      IrFieldStore store => store.Value,
      _ => null
    };

    /// <summary>
    /// Refuses a second holder of an array another one holds (#1772). An array is a reference in the
    /// IR: two variables assigned one array are the same array. VBScript copies an array on
    /// assignment, so a change through the second holder would not reach the first. An array an
    /// expression makes has one owner and is assigned as it is, as is a copy no run can tell from
    /// sharing (<see cref="AnalyzeArrayCopies"/>).
    /// </summary>
    private void RefuseArrayCopy(IrStmt? statement, IrExpr value, string target) {
      if (!value.Type.IsArray || (statement is not null && this._unobservableCopies.Contains(statement)))
        return;
      if (value is IrConditional conditional) {
        this.RefuseArrayCopy(null, conditional.WhenTrue, target);
        this.RefuseArrayCopy(null, conditional.WhenFalse, target);
        return;
      }

      var source = value switch {
        IrLocalRef local => local.Local.Name,
        IrGlobalRef global => global.Global.Name,
        IrFieldLoad field => $"the field {field.Field.Name}",
        _ => null
      };
      if (source is not null)
        this.ReportConstruct($"the array {source} assigned to {target}, which VBScript would copy where the IR shares it");
    }

    /// <summary>
    /// Refuses the return of an array another holder keeps: VBScript returns a copy. A local of the
    /// function no lambda captures is handed over, for nothing reaches it after the return.
    /// </summary>
    private void RefuseArrayReturn(IrExpr value) {
      if (value is IrConditional conditional) {
        this.RefuseArrayReturn(conditional.WhenTrue);
        this.RefuseArrayReturn(conditional.WhenFalse);
        return;
      }

      if (value is IrLocalRef { Local: var local } && this._ownedLocals.Contains(local))
        return;
      this.RefuseArrayCopy(null, value, "the result");
    }

  }

}
