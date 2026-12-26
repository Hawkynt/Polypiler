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

    /// <summary>The arguments of new structures that hand over an array nothing else reaches afterwards (#3441).</summary>
    private readonly HashSet<IrExpr> _movedIntoStructures = new(ReferenceEqualityComparer.Instance);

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
        if (!captured.Contains(local) && !(this._viewsEscape && this._keptViews.Contains(local)))
          this._ownedLocals.Add(local);

      var total = Uses(function.Body);
      foreach (var block in Blocks(function.Body)) {
        var uses = block.Statements.Select(Uses).ToList();
        for (var index = 0; index < block.Statements.Count; ++index) {
          var statement = block.Statements[index];
          // A move: the block wrote the source, and reads it only between that write and this statement.
          bool IsMoved(IrLocal moving) {
            var write = Enumerable.Range(0, index).LastOrDefault(earlier => ReferenceEquals(Written(block.Statements[earlier]), moving), -1);
            return write >= 0 && !this._keptViews.Contains(moving)
              && Enumerable.Range(write + 1, index - write).Sum(at => uses[at].GetValueOrDefault(moving).All) == total.GetValueOrDefault(moving).All;
          }

          foreach (var argument in IrTree.Expressions(statement).SelectMany(DirectExprNodes).OfType<IrStructNew>().SelectMany(made => made.Arguments))
            if (ArrayOf(argument) is IrLocalRef { Local: var given } && this._ownedLocals.Contains(given) && uses[index].GetValueOrDefault(given).All == 1 && (statement is IrReturn || IsMoved(given)))
              this._movedIntoStructures.Add(argument);

          if (CopiedFrom(statement) is not IrLocalRef { Local: var source } || !this._ownedLocals.Contains(source))
            continue;

          var moved = IsMoved(source);
          var later = Enumerable.Range(index + 1, block.Statements.Count - index - 1).ToList();
          var rebound = later.FirstOrDefault(at => ReferenceEquals(Written(block.Statements[at]), source), block.Statements.Count - 1);
          var read = !this._keptViews.Contains(source) && Written(statement) is { } target
            && this._ownedLocals.Contains(target)
            && later.Sum(at => uses[at].GetValueOrDefault(target).Reads) == total.GetValueOrDefault(target).All
            && later.TakeWhile(at => at <= rebound).All(at => uses[at].GetValueOrDefault(source) is var held && held.All == held.Reads);
          if (moved || read)
            this._unobservableCopies.Add(statement);
        }
      }
    }

    /// <summary>How often a statement names each local, and how often only to index or measure the array it holds, to copy a part of it out, or to test it for none.</summary>
    private static Dictionary<IrLocal, (int All, int Reads)> Uses(IrStmt statement) {
      var uses = new Dictionary<IrLocal, (int All, int Reads)>(ReferenceEqualityComparer.Instance);
      void Count(IrLocal local, int all, int reads) {
        var (counted, read) = uses.GetValueOrDefault(local);
        uses[local] = (counted + all, read + reads);
      }

      foreach (var node in IrTree.Nodes(statement))
        if (node is IrLocalRef reference)
          Count(reference.Local, 1, 0);
        else if (node is IrArrayLoad { Array: var indexed } && ArrayOf(indexed) is IrLocalRef indexedLocal)
          Count(indexedLocal.Local, 0, 1);
        else if (node is IrArrayLength { Array: var measured } && ArrayOf(measured) is IrLocalRef measuredLocal)
          Count(measuredLocal.Local, 0, 1);
        else if (CopiedOnTheSpot(node) is { } copied && ArrayOf(copied.Arguments[0]) is IrLocalRef copiedLocal)
          Count(copiedLocal.Local, 0, 1);
        else if (node is IrIsNone { Value: IrLocalRef { Local: var tested } })
          Count(tested, 0, 1);

      return uses;
    }

    /// <summary>The blocks of a body, those of its lambdas and block values included, each once.</summary>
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
          foreach (var node in IrTree.Expressions(statement).SelectMany(IrTree.Nodes))
            if (node is IrLambda lambda)
              pending.Push(lambda.Body);
            else if (node is IrBlockValue value)
              pending.Push(value.Body);
        }
      }
    }

    /// <summary>The local a statement gives a value, or <see langword="null"/>.</summary>
    private static IrLocal? Written(IrStmt statement) => statement switch {
      IrDeclare { Initializer: not null } declare => declare.Local,
      IrAssign assign => assign.Local,
      _ => null
    };

    /// <summary>The value a statement stores, or <see langword="null"/>: a collection's element is one (#1784).</summary>
    private static IrExpr? CopiedFrom(IrStmt statement) => statement switch {
      IrDeclare { Initializer: { } value } => ArrayOf(value),
      IrAssign assign => ArrayOf(assign.Value),
      IrFieldStore store => ArrayOf(store.Value),
      IrGlobalAssign assign => ArrayOf(assign.Value),
      IrYield yielded => ArrayOf(yielded.Value),
      IrExprStmt { Expression: IrCollection collection } when Stored(collection) is [var value] => ArrayOf(value),
      _ => null
    };

    /// <summary>
    /// The array an optional holds, or the value itself (#1798). An optional of an array is the array
    /// in VBScript, or <c>Null</c> for none, so wrapping it or unwrapping it hands over the same array,
    /// and the copy rules check it as they check the array.
    /// </summary>
    private static IrExpr ArrayOf(IrExpr value) => value switch {
      IrSome some => ArrayOf(some.Value),
      IrUnwrap unwrap => ArrayOf(unwrap.Value),
      IrBlockValue block => ArrayOf(block.Value),
      _ => value
    };

    /// <summary>Whether a value of a type is an array, or an optional that holds one.</summary>
    private static bool HoldsArray(IrType type) => type.IsArray || IsOptionalArray(type);

    /// <summary>Whether a type is an optional of an array: its places hold a VBScript array of their own or <c>Null</c>, or a holder of either where it is shared (#3434).</summary>
    private static bool IsOptionalArray(IrType type) => type.IsOptional && type.Underlying!.IsArray;

    /// <summary>The values a collection operation stores into its collection.</summary>
    private static IReadOnlyList<IrExpr> Stored(IrCollection collection) => collection.Op switch {
      IrCollectionOp.ListAdd or IrCollectionOp.SetAdd => [collection.Arguments[1]],
      IrCollectionOp.ListSet or IrCollectionOp.ListInsert or IrCollectionOp.MapPut or IrCollectionOp.MapAdd or IrCollectionOp.MapTryAdd => [collection.Arguments[2]],
      IrCollectionOp.ListOf => collection.Arguments,
      _ => []
    };

    /// <summary>
    /// Whether a collection operation gives back an array the collection holds. The IR has no absent
    /// array, so of the operations that give an element back only these two give an array.
    /// </summary>
    private static bool LendsArray(IrCollection collection)
      => collection.Op is IrCollectionOp.ListGet or IrCollectionOp.MapGet && collection.Type.IsArray;

    /// <summary>
    /// What an expression's value is used for, as far as a copy of an array tells: only indexed or
    /// measured, changed, given to a local, passed to a parameter, or held somewhere else.
    /// </summary>
    private abstract record ArrayUse {

      /// <summary>Only indexed, measured or discarded.</summary>
      public sealed record Read : ArrayUse;

      /// <summary>An element of it is stored.</summary>
      public sealed record Changed : ArrayUse;

      /// <summary>Given to a local.</summary>
      public sealed record Local(IrLocal Target) : ArrayUse;

      /// <summary>Passed to a parameter, whether the callee only indexes and measures it, and the parameter where the callee is of the module.</summary>
      public sealed record Parameter(string Description, bool OnlyRead, IrLocal? Slot = null) : ArrayUse;

      /// <summary>Kept by another holder.</summary>
      public sealed record Held(string Target, object? Slot = null) : ArrayUse;

    }

    /// <summary>
    /// Refuses the copies of an array that VBScript makes where a collection or a call is involved
    /// (#1784). A list or a map stores a copy of an array and gives back another copy, and an array
    /// parameter given a field receives a temporary. An array a collection gives back may still be
    /// indexed and measured, given to a local of the function that is only indexed and measured, or
    /// passed to a parameter the callee only indexes and measures; a field may be passed to such a
    /// parameter. Any change of it, or any other holder, is refused, as is an array another holder
    /// keeps put into a collection unless it is moved (<see cref="AnalyzeArrayCopies"/>). The arrays
    /// in collections are thereby never changed in place, so a copy of one is the same array to every
    /// run.
    /// </summary>
    private void RefuseCollectionArrayCopies(IrFunction function) {
      var total = Uses(function.Body);
      var lambdas = IrTree.Nodes(function.Body).OfType<IrLambda>().SelectMany(lambda => Blocks(lambda.Body)).ToHashSet(ReferenceEqualityComparer.Instance);
      foreach (var block in Blocks(function.Body))
        foreach (var statement in block.Statements)
          foreach (var (expression, use) in this.StatementUses(statement, total, lambdas.Contains(block) ? null : function))
            this.Visit(expression, use, statement, total);
    }

    /// <summary>The expressions of a statement, each with what the statement uses its value for.</summary>
    private IEnumerable<(IrExpr Expression, ArrayUse Use)> StatementUses(IrStmt statement, Dictionary<IrLocal, (int All, int Reads)> total, IrFunction? result) {
      switch (statement) {
        case IrDeclare { Initializer: { } value } declare:
          return [(value, new ArrayUse.Local(declare.Local))];
        case IrAssign assign:
          return [(assign.Value, new ArrayUse.Local(assign.Local))];
        case IrStore store:
          // An element is never an array: the IR has no array of arrays.
          return [(store.Array, new ArrayUse.Changed()), (store.Index, new ArrayUse.Read()), (store.Value, new ArrayUse.Read())];
        case IrFieldStore store:
          return [(store.Target, new ArrayUse.Read()), (store.Value, new ArrayUse.Held($"the field {store.Field.Name}", store.Field))];
        case IrReturn { Value: { } value }:
          return [(value, new ArrayUse.Held("the result", result))];
        case IrForEachCollection loop:
          foreach (var element in new[] { loop.Element, loop.Value }.OfType<IrLocal>().Where(element => element.Type.IsArray))
            if (!this.JoinsSlots(element, this.ElementSlot(loop.Collection.Type)) || !ReferenceEquals(element, LoopElement(loop)))
              this.Refuse(new ArrayUse.Local(element), total, "an array of a collection");
          break;
      }

      return IrTree.Expressions(statement).Select(expression => (expression, (ArrayUse)new ArrayUse.Read()));
    }

    /// <summary>Checks an expression used as a use says, and the expressions within it.</summary>
    private void Visit(IrExpr expression, ArrayUse use, IrStmt statement, Dictionary<IrLocal, (int All, int Reads)> total) {
      switch (expression) {
        case IrLambda:
          return;
        case IrSome or IrUnwrap or IrCoalesce or IrConditional or IrBlockValue or IrFieldLoad or { Type.IsOptional: true } and (IrLocalRef or IrGlobalRef) when use is ArrayUse.Parameter { OnlyRead: false } parameter && HoldsArray(expression.Type):
          // What is no variable, or goes to an optional parameter, reaches the callee as a copy (#1798), unless the two places share the array (#3434).
          foreach (var source in Sources(expression))
            if (IsHolder(source) && !this.JoinsSlots(this.Slot(source), parameter.Slot))
              this.ReportConstruct($"the {(this.IsSharedArray(source) ? "shared " : "")}array {SourceName(source)} passed to {parameter.Description}, which VBScript would copy where the IR shares it");
          foreach (var operand in IrTree.Operands(expression))
            this.Visit(operand, new ArrayUse.Read(), statement, total);
          return;
        case IrSome or IrUnwrap or IrBlockValue:
          this.Visit(IrTree.Operands(expression)[0], use, statement, total);
          return;
        case IrCoalesce coalesce:
          this.Visit(coalesce.Value, use, statement, total);
          this.Visit(coalesce.Fallback, use, statement, total);
          return;
        case IrConditional conditional:
          this.Visit(conditional.Condition, new ArrayUse.Read(), statement, total);
          this.Visit(conditional.WhenTrue, use, statement, total);
          this.Visit(conditional.WhenFalse, use, statement, total);
          return;
        case IrCollection collection when LendsArray(collection):
          // A place of the class of the collection's elements shares the array where a run could tell (#1799).
          var lent = this.Slot(collection);
          if (!this.JoinsSlots(lent, use switch { ArrayUse.Local local => local.Target, ArrayUse.Held held => held.Slot, ArrayUse.Parameter parameter => parameter.Slot, _ => lent }))
            this.Refuse(use, total, "an array of a collection");
          break;
        case { Type.IsArray: true } when use is ArrayUse.Parameter { OnlyRead: false } parameter && this.IsSharedArray(expression) && !this.IsShared(parameter.Slot):
          this.ReportConstruct($"the shared array {SourceName(expression)} passed to {parameter.Description}, which VBScript would copy where the IR shares it");
          break;
        case IrArraySequence sequence when !IsHandedOn(statement, sequence):
          foreach (var source in Sources(sequence.Array).Where(source => !this.IsSharedArray(source) && this.Slot(source) is { } slot && this.IsChanged(slot) && IsHolder(source)))
            this.ReportConstruct($"the array {SourceName(source)} read as a sequence, which VBScript would copy where the IR shares it");
          break;
        case IrCollection collection:
          var direct = statement is IrExprStmt { Expression: var whole } && ReferenceEquals(whole, collection) ? statement : null;
          foreach (var value in Stored(collection))
            this.RefuseArrayCopy(direct, value, "a collection", this.ElementSlot(CollectionOf(collection)));
          break;
      }

      if (CopiedOnTheSpot(expression) is { } part) {
        foreach (var operand in part.Arguments)
          this.Visit(operand, new ArrayUse.Read(), statement, total);
        return;
      }

      var operands = IrTree.Operands(expression);
      for (var index = 0; index < operands.Count; ++index)
        this.Visit(operands[index], this.UseOf(expression, index, operands[index]), statement, total);
    }

    /// <summary>What an operand of an expression is used for.</summary>
    private ArrayUse UseOf(IrExpr parent, int index, IrExpr operand) => parent switch {
      IrArrayLoad load when ReferenceEquals(load.Array, operand) => new ArrayUse.Read(),
      IrArrayLength or IrArraySequence => new ArrayUse.Read(),
      // The view of an array that changes is one of its holder (#3386).
      _ when ReferenceEquals(ViewedArray(parent), operand) => new ArrayUse.Read(),
      IrCall call => this.Parameter(call.Function, index, call.Function),
      IrMethodCall method when !ReferenceEquals(method.Target, operand) => this.MethodParameter(method, method.Target is null ? index : index - 1),
      IrNew created => this.Parameter(created.Constructor.Function, index + 1, created.Constructor.Function),
      IrInvoke invoke when !ReferenceEquals(invoke.Callee, operand) => new ArrayUse.Parameter("a function value", false),
      IrCollection collection when Stored(collection).Any(value => ReferenceEquals(value, operand)) => new ArrayUse.Read(),
      _ => new ArrayUse.Held("another holder")
    };

    /// <summary>
    /// A parameter of a function of the module, by position, and whether its function only indexes and
    /// measures it. A function the module does not hold, such as the constructor of a library class,
    /// may do anything with it.
    /// </summary>
    private ArrayUse.Parameter Parameter(string function, int index, string shown) {
      if (this._module.Functions.FirstOrDefault(candidate => candidate.Name == function) is not { } callee)
        return new($"a parameter of {shown}", false);

      var parameter = callee.Parameters[index];
      return new($"the parameter {parameter.Name} of {shown}", OnlyRead(callee, parameter), parameter);
    }

    /// <summary>
    /// A parameter of a method. A call chosen at run time, always of an instance method, may run every
    /// method of a class that overrides the same root method or implements the interface method called.
    /// </summary>
    private ArrayUse.Parameter MethodParameter(IrMethodCall call, int index) {
      var offset = call.Method.IsStatic ? 0 : 1;
      if (call.Kind == IrMethodCallKind.Direct)
        return this.Parameter(call.Method.Function, index + offset, call.Method.Name);

      var uses = this._module.Types.OfType<IrClassType>().SelectMany(type => type.Methods)
        .Where(method => method.Root == call.Method.Root || method.Implements.Contains(call.Method))
        .Select(method => this.Parameter(method.Function, index + 1, method.Name)).ToList();
      var changing = uses.Where(use => !use.OnlyRead).ToList();
      return changing.Count > 0 ? changing[0] : uses[0];
    }

    /// <summary>Refuses a copy of an array used as a use says, unless no run can tell it from the array.</summary>
    private void Refuse(ArrayUse use, Dictionary<IrLocal, (int All, int Reads)> total, string array) {
      var copy = use switch {
        ArrayUse.Changed => $"{array} changed",
        ArrayUse.Local { Target: var local } when this._ownedLocals.Contains(local) && total.GetValueOrDefault(local) is var held && held.All == held.Reads => null,
        ArrayUse.Local { Target: var local } => $"{array} assigned to {local.Name}",
        ArrayUse.Parameter { OnlyRead: false } parameter => $"{array} passed to {parameter.Description}",
        ArrayUse.Held held => $"{array} assigned to {held.Target}",
        _ => null
      };
      if (copy is not null)
        this.ReportConstruct($"{copy}, which VBScript would copy where the IR shares it");
    }

    /// <summary>
    /// Refuses a second holder of an array another one holds (#1772). An array is a reference in the
    /// IR: two variables assigned one array are the same array. VBScript copies an array on
    /// assignment, so a change through the second holder would not reach the first. An array an
    /// expression makes has one owner and is assigned as it is, as is a copy no run can tell from
    /// sharing (<see cref="AnalyzeArrayCopies"/>).
    /// </summary>
    private void RefuseArrayCopy(IrStmt? statement, IrExpr value, string target, object? targetSlot) {
      this.RefuseSharedCopy(value, target, targetSlot);
      value = ArrayOf(value);
      if (!HoldsArray(value.Type) || (statement is not null && this._unobservableCopies.Contains(statement)))
        return;
      if (Alternatives(value) is { } alternatives) {
        foreach (var alternative in alternatives)
          this.RefuseArrayCopy(null, alternative, target, targetSlot);
        return;
      }

      // Places of one class share their array where a run could tell (#1785).
      if (this.JoinsSlots(this.Slot(value), targetSlot))
        return;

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
      value = ArrayOf(value);
      if (value is IrConditional conditional) {
        this.RefuseArrayReturn(conditional.WhenTrue);
        this.RefuseArrayReturn(conditional.WhenFalse);
        return;
      }

      if (value is IrLocalRef { Local: var local } && this._ownedLocals.Contains(local)) {
        this.RefuseSharedCopy(value, "the result", this._resultSlot);
        return;
      }
      this.RefuseArrayCopy(null, value, "the result", this._resultSlot);
    }

    /// <summary>The values an expression gives one of: a conditional's two or <c>??</c>'s two; otherwise <see langword="null"/>.</summary>
    private static IrExpr[]? Alternatives(IrExpr value) => value switch {
      IrConditional conditional => [conditional.WhenTrue, conditional.WhenFalse],
      IrCoalesce coalesce => [coalesce.Value, coalesce.Fallback],
      _ => null
    };

  }

}
