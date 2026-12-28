using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.VisualBasic.Net;

internal sealed partial class VbNetWriter {

  /// <summary>A loop or a switch the statements written are inside: where a <c>break</c> and a <c>continue</c> go.</summary>
  private sealed class Frame(string kind, bool hasStep) {

    /// <summary>What <c>Exit</c> and <c>Continue</c> call it: <c>Do</c>, <c>For</c> or <c>Select</c>.</summary>
    public string Kind { get; } = kind;

    public bool IsLoop => this.Kind != "Select";

    /// <summary>Whether a <c>continue</c> has to run a step first: it jumps to <see cref="Label"/> instead of <c>Continue Do</c>.</summary>
    public bool HasStep { get; } = hasStep;

    /// <summary>The label before the step, made when the first <c>continue</c> needs it.</summary>
    public string? Label { get; set; }

  }

  private readonly Dictionary<IrLocal, string> _locals = [];
  private readonly HashSet<string> _localNames = new(StringComparer.OrdinalIgnoreCase);
  private Stack<Frame> _frames = new();
  private readonly Stack<Scope> _scopes = new();
  private readonly HashSet<IrLocal> _declared = [];
  private int _labels;

  /// <summary>A block of Visual Basic being written: the names it declares and those the blocks inside it have declared.</summary>
  private sealed class Scope {

    public HashSet<string> Own { get; } = new(StringComparer.OrdinalIgnoreCase);

    public HashSet<string> Inner { get; } = new(StringComparer.OrdinalIgnoreCase);

  }

  /// <summary>Starts the names and the state of a procedure; a local is named like nothing at the level of the module.</summary>
  private void BeginFunction(string name, IEnumerable<string> taken) {
    this._function = name;
    this._locals.Clear();
    this._localNames.Clear();
    this._localNames.UnionWith(this._moduleNames);
    this._localNames.UnionWith(taken);
    this._frames.Clear();
    this._declared.Clear();
    this._captured = new HashSet<IrLocal>();
    this._labels = 0;
  }

  /// <summary>The name of a local or parameter, unique in the procedure without regard to case, as Visual Basic forbids a local hiding another.</summary>
  private string LocalName(IrLocal local) {
    if (this._locals.TryGetValue(local, out var known))
      return known;

    var name = VbNetNaming.Free(VbNetNaming.Valid(local.Name, "value"), this._localNames.Contains);
    this._localNames.Add(name);
    this._locals[local] = name;
    return name;
  }

  /// <summary>A name of the procedure no local has, for a catch variable or a label.</summary>
  private string Fresh(string stem) {
    var name = VbNetNaming.Free(stem, this._localNames.Contains);
    this._localNames.Add(name);
    return name;
  }

  /// <summary>
  /// The name of a local where it is declared. The IR may declare a variable again once the block it
  /// was declared in is over, such as the counters of two loops; Visual Basic refuses that where its
  /// own block still has the name, or a block inside it had: the variable then takes another one.
  /// </summary>
  private string Declare(IrLocal local) {
    var name = this.LocalName(local);
    if (!this._declared.Add(local) && (this._scopes.Any(scope => scope.Own.Contains(name)) || this._scopes.Peek().Inner.Contains(name)))
      this._locals[local] = name = this.Fresh(name);
    this._scopes.Peek().Own.Add(name);
    return name;
  }

  /// <summary>The statements of a block of Visual Basic, as they are written into it.</summary>
  private List<VnStatement> Block(Action<List<VnStatement>> write) {
    this._scopes.Push(new());
    var statements = new List<VnStatement>();
    write(statements);
    var closed = this._scopes.Pop();
    if (this._scopes.TryPeek(out var around))
      around.Inner.UnionWith(closed.Own.Concat(closed.Inner));
    return statements;
  }

  private void Write(IrBlock block, List<VnStatement> statements) {
    for (var index = 0; index < block.Statements.Count; ++index) {
      var elements = this.ElementsAt(block.Statements, index);
      var counted = elements is null ? this.CountedAt(block.Statements, index) : null;
      if ((elements?.Position ?? counted?.Position) is not { } position) {
        this.Statement(block.Statements[index], statements);
        continue;
      }

      foreach (var between in block.Statements.Take(position).Skip(index + 1))
        this.Statement(between, statements);
      statements.Add(elements is null ? this.For((IrDeclare)block.Statements[index], counted!) : this.ForEach(elements.Element, this.Expression(elements.Array), elements.Body));
      index = position;
    }
  }

  private List<VnStatement> Statements(IrBlock block) => this.Block(statements => this.Write(block, statements));

  private List<VnStatement> Within(Frame frame, IrBlock block) => this.Block(statements => this.Framed(frame, block, statements));

  /// <summary>Writes the body of a loop or a section of a switch, whose jumps go where the frame says.</summary>
  private void Framed(Frame frame, IrBlock block, List<VnStatement> statements) {
    this._frames.Push(frame);
    this.Write(block, statements);
    this._frames.Pop();
  }

  private void Statement(IrStmt statement, List<VnStatement> statements) {
    switch (statement) {
      case IrBlock block:
        this.Write(block, statements);
        break;
      case IrDeclare declare:
        statements.Add(this.Declaration(declare));
        break;
      case IrAssign assign:
        statements.Add(Assignment(new VnName(this.LocalName(assign.Local)), this.Stored(assign.Value)));
        break;
      case IrGlobalAssign assign:
        statements.Add(Assignment(this.Global(assign.Global), this.Stored(assign.Value)));
        break;
      case IrStore { Array.Type.IsView: true } store:
        statements.Add(new VnCallStatement(new VnInvoke(this.Helper(VbNetHelpers.ViewSet), [this.Expression(store.Array), this.Index(store.Index), this.Expression(store.Value)])));
        break;
      case IrStore store:
        statements.Add(Assignment(new VnInvoke(this.Place(this.Expression(store.Array), store.Array.Type, statements), [this.Index(store.Index)]), this.Stored(store.Value)));
        break;
      case IrFieldStore store:
        statements.Add(Assignment(new VnMember(this.Place(this.Expression(store.Target), store.Target.Type, statements), this.MemberOf(store.Target, store.Field)), this.Stored(store.Value)));
        break;
      case IrExprStmt { Expression: IrMethodCall call }:
        this.MethodStatement(call, statements);
        break;
      case IrExprStmt { Expression: IrCollection operation }:
        this.CollectionStatement(operation, statements);
        break;
      case IrExprStmt { Expression: var expression }:
        statements.Add(this.Effect(expression));
        break;
      case IrWriteLine line:
        statements.Add(new VnCallStatement(new VnInvoke(new VnName("System.Console.WriteLine"), [this.Expression(line.Value)])));
        break;
      case IrIf branch:
        statements.Add(new VnIf(this.Expression(branch.Condition), this.Statements(branch.Then), branch.Else is null ? null : this.Statements(branch.Else)));
        break;
      case IrWhile loop:
        statements.Add(new VnDo(this.Expression(loop.Condition), false, this.Within(new Frame("Do", false), loop.Body)));
        break;
      case IrDoWhile loop:
        statements.Add(new VnDo(this.Expression(loop.Condition), true, this.Within(new Frame("Do", false), loop.Body)));
        break;
      case IrFor { PerIteration.Count: > 0 } loop:
        statements.Add(this.PerIteration(loop));
        break;
      case IrFor loop:
        var frame = new Frame("Do", loop.Step.Statements.Count > 0);
        statements.Add(new VnDo(this.Expression(loop.Condition), false, this.Block(body => {
          this.Framed(frame, loop.Body, body);
          if (frame.Label is not null)
            body.Add(new VnLabel(frame.Label));
          this.Write(loop.Step, body);
        })));
        break;
      case IrForEachCollection { Collection.Type.IsList: true } loop:
        this.ForEachList(loop, statements);
        break;
      case IrForEachCollection loop:
        statements.Add(this.ForEachKeyed(loop));
        break;
      case IrSwitch choice:
        statements.Add(this.Select(choice));
        break;
      case IrBreak:
        statements.Add(new VnExit(this._frames.Peek().Kind));
        break;
      case IrContinue:
        var target = this._frames.FirstOrDefault(candidate => candidate.IsLoop);
        if (target is { HasStep: true }) {
          target.Label ??= this.Fresh("ContinueAt" + (++this._labels).ToString(CultureInfo.InvariantCulture));
          statements.Add(new VnGoTo(target.Label));
        } else {
          statements.Add(new VnContinue(target!.Kind));
        }

        break;
      case IrReturn returned:
        statements.Add(new VnReturn(returned.Value is null ? null : this.Stored(returned.Value)));
        break;
      case IrThrow thrown:
        statements.Add(new VnThrow(this.Expression(thrown.Exception)));
        break;
      case IrRethrow:
        statements.Add(new VnThrow(null));
        break;
      case IrTry attempt:
        statements.Add(this.Try(attempt));
        break;
      default:
        this.ControlRefused(statement.GetType().Name[2..]);
        break;
    }
  }

  /// <summary>
  /// An assignment; one of the target's own value and another is a compound one, <c>x += y</c> (#3537),
  /// where the target names a place that evaluating it once or twice makes no difference to.
  /// </summary>
  private static VnAssign Assignment(VnExpression target, VnExpression value)
    => value is VnBinary { Operator: "+" or "-" or "*" or "/" or "\\" or "<<" or ">>" } combined && IsSame(target, combined.Left)
      ? new(target, combined.Operator + "=", combined.Right)
      : new(target, "=", value);

  /// <summary>Whether two expressions name one place: a variable, a field of one, or an element at a variable or a constant.</summary>
  private static bool IsSame(VnExpression left, VnExpression right) => (left, right) switch {
    (VnName or VnLiteral, _) => left == right,
    (VnMember field, VnMember other) => field.Name == other.Name && IsSame(field.Target, other.Target),
    (VnInvoke { Arguments: [VnName or VnLiteral] } element, VnInvoke { Arguments: [var index] } other) => element.Arguments[0] == index && element.Target is VnName or VnMember && IsSame(element.Target, other.Target),
    _ => false
  };

  /// <summary>A declaration; the value is written before the variable takes its name, as it may read the one before it.</summary>
  private VnDim Declaration(IrDeclare declare) {
    var value = declare.Initializer is null ? this.Default(declare.Local.Type) : this.Stored(declare.Initializer);
    return new VnDim(this.Declare(declare.Local), this.TypeName(declare.Local.Type), value);
  }

  /// <summary>
  /// An expression evaluated for its effect: a call as a statement, a step of a variable as a compound
  /// assignment, an assignment as one; anything else through <c>PlyDiscard</c>, which evaluates it.
  /// </summary>
  private VnStatement Effect(IrExpr expression) {
    switch (expression) {
      case IrCall or IrInvoke or IrIntrinsic { Type.Kind: IrTypeKind.Void } or IrHost { Type.Kind: IrTypeKind.Void }:
        return new VnCallStatement(this.Expression(expression));
      case IrStep { Trap: false, Target: IrLocalRef or IrGlobalRef, Type: var type } step when type.IsFloat || type.IsArithmetic && !this.Checks:
        return new VnAssign(this.Expression(step.Target), step.Increment ? "+=" : "-=", Literal(type, type.IsFloat ? IrOperators.Bits(type, 1.0) : 1));
      case IrStep { Trap: false, Target: IrLocalRef { Local: var local }, Type: { IsInteger: true, IsArithmetic: false } type } step when !this.Checks:
        // A narrow integer is an Integer in arithmetic, for the IR as for Visual Basic.
        var stepped = new IrBinary(step.Increment ? IrBinaryOp.Add : IrBinaryOp.Subtract, new IrConvert(IrType.I32, step.Target), new IrConst(IrType.I32, 1));
        return new VnAssign(new VnName(this.LocalName(local)), "=", this.Expression(new IrConvert(type, stepped)));
      case IrBind bind:
        return new VnAssign(new VnName(this.LocalName(bind.Local)), "=", this.Expression(bind.Value));
      case IrStep step:
        return new VnCallStatement(this.Expression(step));
      default:
        return new VnCallStatement(new VnInvoke(this.Helper(VbNetHelpers.Discard), [this.Expression(expression)]));
    }
  }

  /// <summary>A switch as <c>Select Case</c>; the default section is <c>Case Else</c>, written last, its labels dropped, as nothing else selects them.</summary>
  private VnSelect Select(IrSwitch choice) {
    var value = this.Expression(choice.Value);
    var cases = new List<VnCase>();
    List<VnStatement>? otherwise = null;
    foreach (var section in choice.Sections) {
      var body = this.Within(new Frame("Select", false), section.Body);
      if (section.IsDefault)
        otherwise = body;
      else
        cases.Add(new VnCase([.. section.Labels.Select(label => Literal(choice.Value.Type, label))], body));
    }

    return new VnSelect(value, cases, otherwise);
  }

  /// <summary>A try: every catch clause with its variable, a clause without one with a name of its own.</summary>
  private VnTry Try(IrTry attempt) {
    var body = this.Statements(attempt.Body);
    var catches = new List<VnCatch>();
    foreach (var clause in attempt.Catches) {
      var (name, type) = ("", this.ClassName(clause.Class));
      VnExpression? filter = null;
      var handler = this.Block(statements => {
        name = clause.Local is { } local ? this.Declare(local) : this.Fresh("caught");
        filter = clause.Filter is null ? null : this.Expression(clause.Filter);
        this.Write(clause.Body, statements);
      });
      catches.Add(new VnCatch(name, type, filter, handler));
    }

    return new VnTry(body, catches, attempt.Finally is null ? null : this.Statements(attempt.Finally));
  }

  /// <summary>The name of a class: its own for one of the module, .NET's for an exception class of the library, which refuses one .NET lacks.</summary>
  private string ClassName(IrClassType type) {
    if (this._typeNames.TryGetValue(type, out var own))
      return own;
    if (type.IsLibrary && ExceptionName(type) is { } name)
      return name;

    this.Refuse(VisualBasicEmitter.TypeUnsupportedDescriptor, $"the class '{type.Name}' has no Visual Basic representation in profile '{profile.Name}'");
    return "System.Exception";
  }

  private string FieldName(IrField field)
    => field == IrExceptionClass.Message ? "Message"
      : field == IrExceptionClass.InnerException ? "InnerException"
      : this._fieldNames.TryGetValue(field, out var name) ? name
      : VbNetNaming.Valid(field.Name, "Field");

}
