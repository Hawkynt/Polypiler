using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.Python.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Python;

public static partial class PythonEmitter {

  private sealed partial class Writer {

    /// <summary>A loop or switch the statements being written are inside, innermost last.</summary>
    private abstract record Frame;

    /// <summary>A loop: what a <c>continue</c> of it has to do first.</summary>
    /// <param name="Test">The test of a post-test loop, which a <c>continue</c> evaluates before it goes on.</param>
    /// <param name="Step">The step of a <c>for</c> written as <c>while</c>, which a <c>continue</c> runs before it goes on.</param>
    private sealed record LoopFrame(IrExpr? Test, IrBlock? Step) : Frame {

      /// <summary>The cells of the variables of every pass, made anew before the step.</summary>
      public IReadOnlyList<PyStatement> Renew { get; init; } = [];

    }

    /// <summary>A switch; <paramref name="Wrapped"/> when it stands in a loop of one pass, which a <c>break</c> of the switch leaves.</summary>
    private sealed record SwitchFrame(bool Wrapped) : Frame;

    private readonly Dictionary<IrLocal, string> _locals = [];
    private readonly HashSet<string> _localNames = new(StringComparer.Ordinal);
    private readonly HashSet<string> _annotated = new(StringComparer.Ordinal);
    private readonly SortedSet<string> _assignedGlobals = new(StringComparer.Ordinal);
    private readonly HashSet<IrLocal> _nonNegative = [];
    private readonly List<Frame> _frames = [];
    private int _temporaries;

    /// <summary>Forgets the names of the function written before.</summary>
    private void BeginFunction(string name) {
      this._function = name;
      this._pending = [];
      this._lambdaDepth = 0;
      this._inPlace = false;
      this._locals.Clear();
      this._localNames.Clear();
      this._annotated.Clear();
      this._assignedGlobals.Clear();
      this._nonNegative.Clear();
      this._frames.Clear();
      this._temporaries = 0;
    }

    /// <summary>The Python name of a parameter or local: one per IR variable, none of them a name of the module.</summary>
    private string LocalName(IrLocal local) {
      if (this._locals.TryGetValue(local, out var name))
        return name;

      // A span always has a representation, and its class is declared where something is annotated with it.
      if (!local.Type.IsView)
        this.Annotation(local.Type);

      name = PythonNaming.Free(PythonNaming.Local(local.Name), candidate => this._localNames.Contains(candidate) || this._moduleNames.Contains(candidate));
      this._localNames.Add(name);
      this._locals[local] = name;
      return name;
    }

    /// <summary>A variable of the function's own for a value computed once.</summary>
    private string Temporary() {
      var name = PythonNaming.Free("_t" + (++this._temporaries).ToString(System.Globalization.CultureInfo.InvariantCulture), candidate => this._localNames.Contains(candidate) || this._moduleNames.Contains(candidate));
      this._localNames.Add(name);
      return name;
    }

    /// <summary>The statements of nested blocks in one list: Python's locals belong to the function, not to a block.</summary>
    private static List<IrStmt> Flattened(IEnumerable<IrStmt> statements) {
      var flat = new List<IrStmt>();
      foreach (var statement in statements)
        if (statement is IrBlock block)
          flat.AddRange(Flattened(block.Statements));
        else
          flat.Add(statement);

      return flat;
    }

    private List<PyStatement> Statements(IEnumerable<IrStmt> statements) {
      var flat = Flattened(statements);
      var written = new List<PyStatement>();
      for (var index = 0; index < flat.Count; ++index) {
        var outer = this._pending;
        this._pending = [];
        var mark = written.Count;
        if (flat[index] is IrDeclare { Initializer: not null } declaration && index + 1 < flat.Count && Counted(flat[index + 1]) is { } loop
          && this.RangeLoop(declaration, loop.Condition, loop.Body, loop.Step, flat.Skip(index + 2).ToList()) is { } counted) {
          written.Add(counted);
          ++index;
        } else {
          this.Statement(flat[index], written);
        }

        // The nested functions its expressions need are declared in front of the statement.
        written.InsertRange(mark, this._pending);
        this._pending = outer;
      }

      return written;
    }

    private PyAssign Assign(string name, PyExpression value, IrType type) {
      var annotation = this._annotated.Add(name) ? this.Annotation(type) : null;
      return new PyAssign(Name(name), value) { Annotation = annotation };
    }

    private void Statement(IrStmt statement, List<PyStatement> written) {
      if (this.HeldFunction(statement, written) || this.ObjectStatement(statement, written) || this.ExceptionStatement(statement, written) || this.SequenceStatement(statement, written))
        return;

      switch (statement) {
        case IrDeclare { Initializer: null } declaration when this.IsCell(declaration.Local):
          written.Add(this.Declare(declaration.Local, this.FieldDefault(declaration.Local.Type)));
          break;
        case IrDeclare { Initializer: null } declaration:
          var declared = this.LocalName(declaration.Local);
          if (this._annotated.Add(declared))
            written.Add(new PyAnnotation(declared, this.Annotation(declaration.Local.Type)));

          break;
        case IrDeclare declaration:
          written.Add(this.Declare(declaration.Local, this.Expression(declaration.Initializer!)));
          break;
        case IrAssign assignment when this.IsCell(assignment.Local):
          written.Add(new PyAssign(this.Target(assignment.Local), this.Expression(assignment.Value)));
          break;
        case IrAssign assignment:
          written.Add(this.Assign(this.LocalName(assignment.Local), this.Expression(assignment.Value), assignment.Local.Type));
          break;
        case IrGlobalAssign assignment:
          written.Add(new PyAssign(this.GlobalPlace(assignment.Global), this.Expression(assignment.Value)));
          break;
        case IrStore store:
          this.Store(store, written);
          break;
        case IrExprStmt { Expression: IrStep step }:
          this.Step(step, written);
          break;
        case IrExprStmt { Expression: IrCollection { Op: IrCollectionOp.MapPut, Arguments: [var map, var key, var value] } }:
          // The map and the key are evaluated before the value, as the IR evaluates them.
          var (target, index) = this.HeldPlace((map, this.Expression(map)), (key, this.Key(key)), value, written);
          written.Add(new PyAssign(new PySubscript(target, index), this.Expression(value)));
          break;
        case IrExprStmt expression:
          var evaluated = this.Expression(expression.Expression);
          // An await of the completed task waits for nothing and gives nothing: it is left out.
          if (evaluated is not PyNone || expression.Expression is not IrAwait)
            written.Add(new PyExpressionStatement(evaluated));

          break;
        case IrIf conditional:
          written.Add(this.If(conditional));
          break;
        case IrWhile loop:
          written.Add(new PyWhile(this.Expression(loop.Condition), this.Inside(new LoopFrame(null, null), loop.Body.Statements)));
          break;
        case IrDoWhile loop:
          // A post-test loop: the body first, then the test, which a continue evaluates as well.
          var body = this.Inside(new LoopFrame(loop.Condition, null), loop.Body.Statements);
          if (loop.Condition is not IrConst { Value: not 0 })
            body.Add(new PyIf(Not(this.Expression(loop.Condition)), [new PyBreak()], []));

          written.Add(new PyWhile(new PyBool(true), body));
          break;
        case IrFor loop:
          // A for whose counter is no plain range: a while whose every pass ends with the step, which a continue runs as well.
          // A variable of every pass that a closure captures is a cell made anew, holding the last value, before the step.
          List<PyStatement> renew = [.. loop.PerIteration.Where(this.IsCell).Select(local => (PyStatement)new PyAssign(Name(this.LocalName(local)), new PyList([this.Read(local)])))];
          var passes = this.Inside(new LoopFrame(null, loop.Step) { Renew = renew }, loop.Body.Statements);
          passes.AddRange(renew);
          passes.AddRange(this.Statements(loop.Step.Statements));
          written.Add(new PyWhile(this.Expression(loop.Condition), passes));
          break;
        case IrSwitch selection:
          this.Switch(selection, written);
          break;
        case IrBreak:
          // A break of a loop, or of a switch in a loop of one pass: Eliminated took every other one out.
          written.Add(new PyBreak());
          break;
        case IrContinue:
          this.Continue(written);
          break;
        case IrReturn { Value: IrLocalRef } @return:
          // A local's struct is a value of its own, which nothing reads after the return.
          written.Add(new PyReturn(this.Place(@return.Value!)));
          break;
        case IrReturn @return:
          written.Add(new PyReturn(@return.Value is null ? null : this.Expression(@return.Value)));
          break;
        case IrWriteLine write:
          written.Add(new PyExpressionStatement(new PyCall(Name("print"), [this.WriteLineValue(write.Value)])));
          break;
        default:
          this.Inexpressible(KindOf(statement));
          break;
      }
    }

    /// <summary>The argument of <c>print</c> for an <see cref="IrWriteLine"/>: <c>""</c> for <c>None</c>, evaluating the operand once.</summary>
    private PyExpression WriteLineValue(IrExpr text) {
      switch (text) {
        case IrNull:
          return new PyString("");
        case IrStrConst or IrIntrinsic:
          return this.Expression(text);
        case IrLocalRef { Local: var local } when !this.IsCell(local):
          var value = this.Expression(text);
          return new PyConditional(Compare(value, "is", new PyNone()), new PyString(""), value);
        default:
          var held = this.Temporary();
          return new PyConditional(Compare(new PyNamedExpression(held, this.Expression(text)), "is", new PyNone()), new PyString(""), Name(held));
      }
    }

    /// <summary>The statements of a loop body or a switch section, written inside its frame.</summary>
    private List<PyStatement> Inside(Frame frame, IEnumerable<IrStmt> statements) {
      this._frames.Add(frame);
      try {
        return this.Statements(statements);
      } finally {
        this._frames.RemoveAt(this._frames.Count - 1);
      }
    }

    /// <summary>
    /// <c>continue</c> of the innermost loop, after the step of a <c>for</c> written as <c>while</c>,
    /// or after the test of a post-test loop, which leaves the loop when it fails.
    /// </summary>
    private void Continue(List<PyStatement> written) {
      // The verifier admits a continue only inside a loop.
      var index = this._frames.FindLastIndex(frame => frame is LoopFrame);
      if (this._frames.Skip(index + 1).Any(frame => frame is SwitchFrame { Wrapped: true }))
        this.Refuse(ControlUnsupportedDescriptor, "control construct 'a continue inside a switch that is left early' has no Python form");

      var loop = (LoopFrame)this._frames[index];
      written.AddRange(loop.Renew);
      if (loop.Step is { } step)
        written.AddRange(this.Statements(step.Statements));

      if (loop.Test is { } test && test is not IrConst { Value: not 0 })
        written.Add(new PyIf(Not(this.Expression(test)), [new PyBreak()], []));

      written.Add(new PyContinue());
    }

    /// <summary><c>if</c>, with an <c>else</c> that holds one <c>if</c> printed as <c>elif</c>; an empty branch disappears.</summary>
    private PyStatement If(IrIf conditional) {
      var test = this.Expression(conditional.Condition);
      var then = this.Under(conditional.Condition, conditional.Then);
      var otherwise = conditional.Else is { } branch ? this.Statements(branch.Statements) : [];
      if (then.Count == 0 && otherwise.Count == 0)
        return new PyExpressionStatement(test);

      return then.Count == 0 ? new PyIf(Not(test), otherwise, []) : new PyIf(test, then, otherwise);
    }

    /// <summary>The place a global is assigned to: the attribute of the class that owns it, or its name, which the function declares <c>global</c>.</summary>
    private PyExpression GlobalPlace(IrGlobal global) {
      if (this._staticOwners.ContainsKey(global.Name))
        return this.StaticField(global);

      var name = this._globals[global.Name];
      this._assignedGlobals.Add(name);
      return Name(name);
    }

    /// <summary>
    /// A write to an array element. Python evaluates the value before the place, the IR the array and
    /// the index first: where the value would be seen in the place (<see cref="IsUndisturbed"/>), the
    /// array or the index is computed into a variable of its own first.
    /// </summary>
    private void Store(IrStore store, List<PyStatement> written) {
      // A double as the index is converted and checked in one call where the value cannot tell when that happens.
      if (TrappingDouble(store.Index) is not null && IsQuiet(store.Value)) {
        written.Add(new PyAssign(new PySubscript(this.Expression(store.Array), this.Index(store.Index)), this.Expression(store.Value)));
        return;
      }

      var (array, index) = this.HeldPlace((store.Array, this.Expression(store.Array)), (store.Index, this.Expression(store.Index)), store.Value, written);

      // The index is checked after the value is computed, as the IR checks it.
      var place = new PySubscript(array, this.NonNegative(store.Index) ? index : this.Helper(PythonHelpers.Index, index));
      written.Add(new PyAssign(place, this.Expression(store.Value)));
    }

    /// <summary>
    /// Whether a part of a place may be evaluated after the value stored there: the value can neither
    /// trap nor have an effect, or the part is a constant or a variable that neither the value itself
    /// nor a closure or pointer it may reach writes (#3571).
    /// </summary>
    private bool IsUndisturbed(IrExpr part, IrExpr value) {
      if (IsQuiet(value) || this.IsWholeIndex(part))
        return true;

      if (part is not IrLocalRef { Local: var local })
        return IsPlain(part);

      var writes = new HashSet<IrLocal>();
      Written(value, writes);
      return !writes.Contains(local) && !this._writtenByClosures.Contains(local);
    }

    /// <summary>A part of a place: as it is written where the value leaves it alone (<see cref="IsUndisturbed"/>), otherwise a variable that takes it in front of the statement.</summary>
    private PyExpression Held(IrExpr part, PyExpression place, IrExpr value, List<PyStatement> written) {
      if (this.IsUndisturbed(part, value))
        return place;

      var holder = this.Temporary();
      written.Add(new PyAssign(Name(holder), place));
      return Name(holder);
    }

    /// <summary>An element's container and its index or key, each held where the value, or for the container an index held in front of it, would be seen in it.</summary>
    private (PyExpression Container, PyExpression Index) HeldPlace((IrExpr Part, PyExpression Place) container, (IrExpr Part, PyExpression Place) index, IrExpr value, List<PyStatement> written) {
      var moved = !this.IsUndisturbed(index.Part, value) && !this.IsUndisturbed(container.Part, index.Part);
      var held = this.Held(container.Part, container.Place, moved ? index.Part : value, written);
      return (held, this.Held(index.Part, index.Place, value, written));
    }

    /// <summary>A variable or a constant: reading it has no effect and cannot trap.</summary>
    private static bool IsPlain(IrExpr expression) => expression is IrLocalRef or IrConst or IrConstRef;

    /// <summary>
    /// Whether an expression can neither trap nor have an effect, so that Python may evaluate it at
    /// any point: variables, constants, comparisons, and the operators that wrap or are exact on such
    /// operands.
    /// </summary>
    private static bool IsQuiet(IrExpr expression) => expression switch {
      IrLocalRef or IrConst or IrConstRef or IrGlobalRef => true,
      IrUnary unary => unary.Op != IrUnaryOp.NegateChecked && IsQuiet(unary.Operand),
      IrBinary binary => !IrOperators.Traps(binary.Op) && (binary.Left.Type.IsFloat || binary.Op is not (IrBinaryOp.Divide or IrBinaryOp.Remainder))
        && IsQuiet(binary.Left) && IsQuiet(binary.Right),
      IrConvert conversion => (conversion.Contract == IrConversion.Wrap || !conversion.Operand.Type.IsFloat && conversion.Contract != IrConversion.Trap) && IsQuiet(conversion.Operand),
      IrConditional choice => IsQuiet(choice.Condition) && IsQuiet(choice.WhenTrue) && IsQuiet(choice.WhenFalse),
      _ => false
    };

    /// <summary>A step as a statement: an assignment of the stepped value to the local, the global or the array element, the only targets of a step.</summary>
    private void Step(IrStep step, List<PyStatement> written) {
      if (step.Target is IrLocalRef reference) {
        var place = this.Read(reference.Local);
        written.Add(new PyAssign(place, this.Stepped(place, step)));
        return;
      }

      if (step.Target is IrGlobalRef { Global: var global }) {
        var field = this.GlobalPlace(global);
        written.Add(new PyAssign(field, this.Stepped(field, step)));
        return;
      }

      var load = (IrArrayLoad)step.Target;
      var array = this.Expression(load.Array);
      var index = this.Expression(load.Index);
      if (!IsPlain(load.Array) || !IsPlain(load.Index)) {
        var (arrayName, indexName) = (this.Temporary(), this.Temporary());
        written.Add(new PyAssign(Name(arrayName), array));
        written.Add(new PyAssign(Name(indexName), index));
        (array, index) = (Name(arrayName), Name(indexName));
      }

      // The element is read, and its index checked, before the new value is stored.
      var read = new PySubscript(array, this.NonNegative(load.Index) ? index : this.Helper(PythonHelpers.Index, index));
      written.Add(new PyAssign(new PySubscript(array, index), this.Stepped(read, step)));
    }

  }

}
