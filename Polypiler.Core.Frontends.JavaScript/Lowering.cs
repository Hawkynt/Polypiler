using System;
using System.Collections.Generic;
using System.Linq;
using Acornima;
using Acornima.Ast;
using Polypiler.Core.Frontends.JavaScript.Inference;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.JavaScript;

/// <summary>
/// Lowers the functions of one parsed file to IR once their types are inferred. Every number is
/// computed the way ECMA-262 computes it: <c>+ - * / %</c> in doubles, the bitwise operators and
/// <c>&lt;&lt;</c>, <c>&gt;&gt;</c> on <c>ToInt32</c> of their operands, <c>&gt;&gt;&gt;</c> on
/// <c>ToUint32</c>. An integer operation of the IR stands only where it is the same operation: a
/// <c>+</c> or <c>-</c> of 32-bit integers directly under a coercion, <c>Math.imul</c>, and the
/// operators on bounded <c>BigInt</c>s under <c>BigInt.asIntN(64, …)</c> and <c>asUintN</c>. A
/// construct outside the subset ends the function it stands in with one diagnostic; nothing is
/// guessed and no function is imported in part.
/// </summary>
internal sealed partial class Lowering(TypeInference types) {

  private readonly List<IrLocal> _locals = [];
  private readonly Dictionary<Node, IrExpr> _substitutes = [];
  private HashSet<Variable> _assigned = [];
  private FunctionModel _model = null!;
  private IrType _returnType = IrType.Void;

  /// <summary>Whether a lowered function reads or writes an array element where the imported code traps and JavaScript does not.</summary>
  public bool AccessesElements { get => this._accessesElements || this._trappingReads.Count > 0; private set => this._accessesElements = value; }

  private bool _accessesElements;

  /// <summary>Whether a lowered function divides integers, which traps where JavaScript does not.</summary>
  public bool Divides { get; private set; }

  /// <summary>Whether a lowered function stores a whole double into a place of integers JSDoc states, which traps on a NaN (#1413).</summary>
  public bool TrapsNaN { get; private set; }

  /// <summary>Whether a lowered function stores an exact integer where JSDoc states an integer type that may not hold it, which traps there (#1416).</summary>
  public bool TrapsRange { get; private set; }

  /// <summary>Whether a lowered function stores a Number that may have a fraction where JSDoc states an integer type, which is checked there.</summary>
  public bool TrapsFraction { get; private set; }


  /// <summary>Whether an Array another place may hold is copied into a list where a list is expected (#2571).</summary>
  public bool CopiesArray { get; private set; }

  /// <summary>Whether a lowered function throws a string out to its caller, which receives an Error of that message instead (#1365).</summary>
  public bool ThrowsText { get; private set; }

  /// <summary>How many blocks the lowering is inside of.</summary>
  private int _depth;

  /// <summary>The function of the statements the module runs when it is loaded, or <see langword="null"/>.</summary>
  public Candidate? ModuleInitializer { get; init; }

  /// <summary>The methods that hide an inherited method of the same key with another number of parameters (#2371).</summary>
  public IReadOnlyList<Candidate> Hiders { get; init; } = [];

  /// <summary>
  /// Whether the module may hold an object of exactly a class (#4165): one it makes with <c>new</c> or exports, which outside code
  /// may make; any class where it makes objects of a class it computes.
  /// </summary>
  public Func<ClassModel, bool> MayHold { get; init; } = _ => true;

  /// <summary>Whether the module makes an object of exactly a class itself (#4165), or of a class it computes, which may be any.</summary>
  public Func<ClassModel, bool> Makes { get; init; } = _ => true;

  /// <summary>Every statement of the body of <see cref="ModuleInitializer"/> as lowered, with the statement of the source it comes from.</summary>
  public Dictionary<IrStmt, Node> ModuleSites { get; } = new(ReferenceEqualityComparer.Instance);

  /// <summary>
  /// The variables and constants of the module that folded case labels read, by the lowered function they stand in, each with its
  /// place in the source: the switch keeps the integer alone, and the order of the module is checked with these (#4129).
  /// </summary>
  public Dictionary<string, List<(IrExpr Read, Node At)>> LabelReads { get; } = [];

  private readonly List<(IrExpr Read, Node At)> _labelReads = [];

  /// <summary>The constants of the enclosing scope that the lowered functions use.</summary>
  public HashSet<ModuleConstant> Constants { get; } = [];

  /// <summary>Lowers one function, or adds the reason it is refused to the diagnostics.</summary>
  public IrFunction? Function(FunctionModel model, List<Diagnostic> diagnostics, int? given = null) {
    // A copy for the calls that leave the last parameters out (#2828) has those as variables of its own, which start undefined;
    // the function itself keeps the parameters as they were for the calls lowered after it.
    if (given is { } kept && kept < model.Parameters.Count) {
      var held = model.Parameters.Select(parameter => (parameter.Parameter, parameter.Local)).ToList();
      try {
        return this.Function(model, diagnostics, kept, true);
      } finally {
        foreach (var (parameter, (entered, local)) in model.Parameters.Zip(held))
          (parameter.Parameter, parameter.Local) = (entered, local);
      }
    }

    return this.Function(model, diagnostics, model.Parameters.Count, false);
  }

  private IrFunction? Function(FunctionModel model, List<Diagnostic> diagnostics, int given, bool shaped) {
    this._model = model;
    this._locals.Clear();
    this._unassigned.Clear();
    this._labelReads.Clear();
    this.ResetJumps();
    this._assigned = [];
    this._receiver = null;
    this._diverged = false;
    types.Enter(model);
    try {
      if (model.Problem is { } problem)
        throw new Refusal(problem);

      foreach (var variable in model.Parameters.Concat(model.Locals))
        this.CheckType(variable.Type, variable.Name, variable.Evidence ?? variable.Declaration, true, model.Parameters.Contains(variable) && !TypeInference.HoldsStoredKinds(variable));

      this.CheckType(model.Result, model.Candidate.Name, model.ResultEvidence ?? model.Candidate.Anchor);
      // A parameter has the type it is called with. Where the body assigns it something else, the body
      // works on a variable of its own that starts with the argument; its name carries a $, which no
      // name of the source can.
      var entry = new List<IrStmt>();
      foreach (var (parameter, index) in model.Parameters.Select((parameter, index) => (parameter, index))) {
        // A parameter the copy leaves out is a variable that starts undefined.
        if (index >= given) {
          var held = this.Storable(parameter.Type, parameter.Declaration);
          parameter.Parameter = null;
          parameter.Local = new IrLocal(parameter.Name, held);
          this._locals.Add(parameter.Local);
          entry.Add(new IrDeclare(parameter.Local, held.IsOptional ? None(held, true) : new IrNull(held)));
          continue;
        }

        // One a call of the file leaves out takes what JSDoc states where it is passed (#2828).
        var entered = parameter.IsLeftOutByFile ? parameter.Declared! : parameter.Entry;
        // A view the function keeps in a field is the memory the field keeps from where it enters: a span could be of the stack (#2839).
        if (entered is { IsView: true, IsMemory: false } && parameter.Type is { IsView: true, IsMemory: true } kept && kept.Element?.Ir == entered.Element?.Ir)
          entered = entered.Stored();
        parameter.Parameter = parameter.Local = new IrLocal(parameter.Name, this.Storable(entered, parameter.Declaration));
        if (Initializes(parameter))
          continue;

        var type = this.Storable(parameter.Type, parameter.Declaration);
        if (type == parameter.Parameter.Type)
          continue;

        parameter.Local = new IrLocal(parameter.Name + "$0", type);
        this._locals.Add(parameter.Local);
        // A null a call passes stays null where the array is copied into the type the function works on.
        var arrives = entered.Ir is { IsNullable: true } ? entered.AbsentAs(parameter.Entry) : entered;
        entry.Add(new IrDeclare(parameter.Local, this.To(new Typed(new IrLocalRef(parameter.Parameter), arrives), type, parameter.Declaration)));
      }

      this._returnType = model.ReturnType;
      var (receiver, prologue) = this.Member(model);
      entry.AddRange(this.Initialized(model));
      this._bound.Clear();
      var statements = this.Block(((FunctionBody)model.Candidate.Function.Body).Body).Statements;
      var inherited = model.Candidate is { Member: MemberKind.Constructor, Class.Base: { } @base } ? @base : null;
      // A constructor of a derived class calls that of its base class first; the fields of its own class get their values after it.
      if (inherited is not null && !(statements is [IrExprStmt { Expression: IrCall { Function: var first } }, ..]
          && (inherited.IsLibrary ? IrExceptionClass.ConstructorOf(first) is { } library && inherited.Ir.Constructors.Contains(library) : first == inherited.Creator!.Function || inherited.Forwarding.Values.Any(forwarded => forwarded.Function == first))))
        throw this.Unsupported(model.Candidate.Anchor, "a constructor of a derived class that does not begin with the call of the constructor of its base class");

      var bound = this.TakeBound();
      var body = new IrBlock(inherited is null ? [.. this.JumpDeclaration(), .. entry, .. bound, .. prologue, .. statements]
        : [.. this.JumpDeclaration(), .. entry, statements[0], .. bound, .. prologue, .. statements.Skip(1)]);
      if (this._returnType != IrType.Void && !this._returnType.IsLazySequence && !AlwaysReturns(body)) {
        // A function that can end without its value returns undefined there (#1322).
        if (!this._returnType.IsOptional && !this._returnType.IsNullable)
          throw this.Unsupported(model.Candidate.Anchor, "a function that can end without returning its value");

        body = new IrBlock([.. body.Statements, new IrReturn(this._returnType.IsOptional ? None(this._returnType, true) : new IrNull(this._returnType))]);
      }

      // A member is reached through its class, never by its name from outside the module.
      if (shaped) {
        (body, var unused) = Settled(body, [.. model.Parameters.Skip(given).Select(parameter => parameter.Local!)]);
        this._locals.RemoveAll(unused.Contains);
      }

      List<IrLocal> parameters = [.. receiver is null ? [] : (IrLocal[])[receiver], .. model.Parameters.Take(given).Select(parameter => parameter.Parameter!)];
      var name = shaped ? ShapeName(model, given) : model.Candidate.Name;
      if (this._labelReads.Count > 0)
        this.LabelReads[name] = [.. this._labelReads];

      return new IrFunction(name, model.IsPublic && model.Candidate.Class is null, this.Declared(model), parameters, this._locals.ToList(), body) {
        Absent = this._returnType.IsOptional ? AbsentResult(model) : IrAbsent.Null,
        OverloadOf = shaped ? model.Candidate.Name : null
      };
    } catch (Refusal refusal) {
      diagnostics.Add(refusal.Diagnostic);
      return null;
    }
  }

  /// <summary>
  /// Refuses a place that values of two kinds reach; for a
  /// variable also an Array the program stores values of two kinds no variant holds, and for a parameter any such Array.
  /// </summary>
  private void CheckType(JsType type, string name, Node evidence, bool variable = false, bool parameter = false) {

    if (type is { Kind: JsKind.Conflict, IsDynamic: false, IsBigOrNumber: false })
      throw this.Refuse(evidence, JavaScriptFrontend.MixedKindsDescriptor, $"'{name}' holds both {type.Kinds.First} and {type.Kinds.Second}");

    // An Array the program stores values of two kinds into - new Array(n), then a string and a number (#1406) - unless a
    // variant holds both, whose members and methods the elements then have (#4185). A parameter's Array is its caller's,
    // whose elements the stores of the callee do not reach, so it stays refused, unless they were made variants there too (#4159).
    if (variable && type is { Kind: JsKind.Array, Element: { Kind: JsKind.Conflict, IsBigOrNumber: false } } && (!type.Element.IsDynamic || parameter))
      throw this.Refuse(evidence, JavaScriptFrontend.MixedKindsDescriptor, $"the elements of '{name}' hold both {type.Element.Kinds.First} and {type.Element.Kinds.Second}");

    // An object literal that may be absent has no type of the IR: a struct is never null. A string only undefined reaches is a
    // string that may be null, whose null the types read as undefined, as one only null reaches reads it as null (#2505).
    if (type.IsAbsent && type.Kind == JsKind.Record)
      throw this.Unsupported(evidence, $"'{name}', a {type.Present.Describe()} that may be {(type.MayBeNull && type.MayBeUndefined ? "null or undefined" : type.MayBeNull ? "null" : "undefined")}");
  }

  /// <summary>The IR type of a variable; a place nothing reached is a number.</summary>
  private IrType Storable(JsType type, Node node) {
    if (type is { Kind: JsKind.Map, Key.Kind: JsKind.Record } or { Kind: JsKind.Set, Element.Kind: JsKind.Record })
      throw this.Unsupported(node, $"a {(type.Kind == JsKind.Map ? "Map keyed" : "Set")} by objects of an object literal");

    var storable = type.Ir ?? IrType.F64;
    return storable.IsStorable ? storable : throw this.Unsupported(node, $"{JsType.Spell(storable)} as the value of a variable");
  }

  /// <summary>
  /// Whether a block never ends: it returns on every path, or runs a loop without a condition that
  /// nothing breaks out of. Then no call ends without its value.
  /// </summary>
  private static bool AlwaysReturns(IrBlock block) => block.Statements.Any(statement => statement switch {
    IrReturn or IrThrow or IrRethrow => true,
    IrTry attempt => (AlwaysReturns(attempt.Body) && attempt.Catches.All(clause => AlwaysReturns(clause.Body))) || (attempt.Finally is { } final && AlwaysReturns(final)),
    IrBlock inner => AlwaysReturns(inner),
    IrIf { Else: not null } choice => AlwaysReturns(choice.Then) && AlwaysReturns(choice.Else),
    IrSwitch choice => choice.Sections.Any(section => section.IsDefault) && choice.Sections.All(section => AlwaysReturns(section.Body)),
    IrWhile { Condition: IrConst { Value: 1 } } loop => !Breaks(loop.Body),
    IrFor { Condition: IrConst { Value: 1 } } loop => !Breaks(loop.Body),
    _ => false
  });

  /// <summary>Whether a statement holds a <c>break</c> at any depth; one of a loop or switch inside it counts as well, which errs on the safe side.</summary>
  private static bool Breaks(IrStmt statement) => statement switch {
    IrBreak => true,
    IrBlock block => block.Statements.Any(Breaks),
    IrIf choice => Breaks(choice.Then) || (choice.Else is not null && Breaks(choice.Else)),
    IrWhile loop => Breaks(loop.Body),
    IrDoWhile loop => Breaks(loop.Body),
    IrFor loop => Breaks(loop.Body),
    IrSwitch choice => choice.Sections.Any(section => Breaks(section.Body)),
    _ => false
  };

  private IrBlock Block(IEnumerable<Statement> statements) {
    var into = new List<IrStmt>();
    var list = statements.ToList();
    var hoisted = this.Hoisted(list, into);
    var start = into.Count;
    // The statements of the module's initializer are noted with the statement of the source each comes from (#1410).
    var sites = this._model.Candidate == this.ModuleInitializer && this._depth == 0 ? this.ModuleSites : null;
    ++this._depth;
    var guarded = new List<IrLocal>();
    try {
      var lowering = list.Where(statement => statement is not FunctionDeclaration).ToList();
      for (var index = 0; index < lowering.Count; ++index) {
        var statement = lowering[index];
        var before = into.Count;
        this.Statement(statement, into);
        if (sites is not null)
          foreach (var lowered in into.Skip(before))
            sites[lowered] = statement;

        // Behind if (x === null) return ...; the rest of the block reads x present, unless it assigns it (#2850).
        if (statement is IfStatement { Alternate: null } guard && Ends(guard.Consequent) && this.Narrowed(guard.Test).WhenFalse is { } present
            && !this._present.Contains(present) && !lowering.Skip(index + 1).Any(rest => Assigns(rest, present))) {
          this._present.Add(present);
          guarded.Add(present);
        }

        // Nor does what follows the branch a specialisation takes, where that one leaves (#4759).
        if (this._model.Closing.Contains(statement))
          break;

        // What follows a call of no value is never run (#1389).
        if (this._diverged) {
          this._diverged = false;
          break;
        }
      }
    } finally {
      --this._depth;
      foreach (var present in guarded)
        this._present.Remove(present);
    }

    this.Assign(hoisted, into, start);
    return new IrBlock(into);
  }

  private IrBlock Body(Statement statement)
    => this.Block(statement is BlockStatement block ? block.Body : [statement]);

  private void Statement(Statement statement, List<IrStmt> into) {
    switch (statement) {
      case ExpressionStatement when this._model.Candidate is { Member: MemberKind.Constructor, Class: { } owner } && owner.Defining.Contains(statement):
        break;
      case Acornima.Ast.Statement when this.Diverging(statement, into):
        break;
      case ExpressionStatement or ForOfStatement when this.KeyLoop(statement, into):
        break;
      case BlockStatement block:
        into.Add(this.Block(block.Body));
        break;
      case EmptyStatement or Directive:
        break;
      case VariableDeclaration declaration:
        this.Declaration(declaration, into);
        break;
      case ExpressionStatement { Expression: AssignmentExpression named } when this.NamesError(named):
        break;
      case ExpressionStatement { Expression: CallExpression written } when this.Console(written, into):
        break;
      case ExpressionStatement { Expression: YieldExpression produced }:
        into.Add(this.Yield(produced));
        break;
      case ExpressionStatement expression:
        this.Effect(expression.Expression, into);
        break;
      case IfStatement conditional:
        into.Add(this.If(conditional));
        break;
      case WhileStatement loop:
        this.Targeted(JumpKind.Loop, () => {
          var before = this._assigned;
          var condition = this.Condition(loop.Test);
          var repeated = new IrWhile(condition, this.Body(loop.Body));
          this._assigned = loop.Test is BooleanLiteral { Value: true } ? this.AssignedAtBreaks(before) : before;
          return repeated;
        }, into);
        break;
      case DoWhileStatement loop:
        this.Targeted(JumpKind.Loop, () => {
          var entered = this._assigned;
          var pass = this.Body(loop.Body);

          // A pass that can be left early has not assigned what stands behind the jump.
          if (Contains(loop.Body, node => node is BreakStatement or ContinueStatement))
            this._assigned = entered;

          return new IrDoWhile(pass, this.Condition(loop.Test));
        }, into);
        break;
      case ForStatement loop:
        // A var of the header that is used after the loop is declared in front of it, where the use sees it (#3685).
        var outliving = loop.Init is VariableDeclaration { Kind: VariableDeclarationKind.Var } header
          && header.Declarations.Any(declarator => declarator.Id is Identifier id && this._model.Bindings.GetValueOrDefault(id) is Variable { Outlives: true });
        if (outliving)
          this.Declaration((VariableDeclaration)loop.Init!, into);

        this.Targeted(JumpKind.Loop, () => this.For(loop, outliving), into);
        break;
      case ForOfStatement loop:
        this.Targeted(JumpKind.Loop, () => this.SequenceForOf(loop) ?? this.KeyedForOf(loop) ?? this.ListForOf(loop) ?? this.ForOf(loop), into);
        break;
      case SwitchStatement choice:
        this.Switch(choice, into);
        break;
      case LabeledStatement labelled:
        this.Labelled(labelled, into);
        break;
      case BreakStatement jump:
        this.Jump(jump.Label?.Name, false, into);
        break;
      case ContinueStatement jump:
        this.Jump(jump.Label?.Name, true, into);
        break;
      case ReturnStatement result:
        this.Return(result, into);
        break;
      default:
        if (this.ExceptionStatement(statement, into))
          break;

        // Every other statement that can stand in a function has a name of its own.
        throw this.Unsupported(statement, Describe(statement)!);
    }
  }

  /// <summary>
  /// An <c>if</c>. A variable declared without a value is assigned behind it when both branches
  /// assign it, or when the branch that does not leaves the function or the loop.
  /// </summary>
  private IrStmt If(IfStatement conditional) {
    // The branch a specialisation's test of its own parameter rules out is not lowered, nor the test (#2744).
    if (this._model.Taken.TryGetValue(conditional, out var decided))
      return this.Taken(decided ? conditional.Consequent : conditional.Alternate);
    // A test of whether an array has a method is decided by its type: only the branch taken is lowered (#3019).
    if (this.FeatureBranch(conditional.Test, has => this.Taken(has ? conditional.Consequent : conditional.Alternate)) is { } feature)
      return feature;

    var condition = this.Condition(conditional.Test);
    // A test of the key of a key loop is decided as the loop is written out (#1373): only the branch taken is lowered.
    // So is a test of what typeof says of a value whose type decides it (#2373): the branch for a kind the value never is
    // cannot run, and is not lowered, as the string branch of a key setter whose key is always an array.
    // So is a test of the truth of an array and of what typeof says of its length (#2912), decided by the types the inference gives
    // the values - the join of what the callers pass, or the type a function nobody of the file calls is translated with - as the
    // inference decides the flows of the branch (TypeInference.Reached).
    if ((this._keys.Count > 0 || TestsKind(conditional.Test)) && (Decided(condition) ?? this.KindDecided(conditional.Test)) is { } taken)
      return this.Taken(taken ? conditional.Consequent : conditional.Alternate);
    var (whenTrue, whenFalse) = this.Narrowed(conditional.Test);
    var before = this._assigned;
    var then = this.Within(whenTrue, conditional.Consequent, () => this.Body(conditional.Consequent));
    // A branch that never reaches its end - it jumps, returns or throws on every path - assigns nothing behind the if (#2621).
    var afterThen = Ends(conditional.Consequent) ? null : this._assigned;
    this._assigned = before;
    IrBlock? otherwise = null;
    var afterElse = before;
    if (conditional.Alternate is not null) {
      otherwise = this.Within(whenFalse, conditional.Alternate, () => this.Body(conditional.Alternate));
      afterElse = Ends(conditional.Alternate) ? null : this._assigned;
    }

    this._assigned = afterThen is null ? afterElse ?? before
      : afterElse is null ? afterThen
      : afterThen.Intersect(afterElse).ToHashSet();
    return new IrIf(condition, then, otherwise);
  }

  /// <summary>The branch a decided <c>if</c> takes, if any; what follows a branch that never runs to its end is never run either.</summary>
  private IrBlock Taken(Statement? branch) {
    if (branch is null)
      return new IrBlock([]);

    var lowered = this.Body(branch);
    this._diverged |= Ends(branch) || Jumps(lowered);
    return lowered;
  }

  /// <summary>Whether a lowered statement always ends with a jump: a return, a throw, a break or a continue.</summary>
  private static bool Jumps(IrStmt statement) => statement switch {
    IrReturn or IrThrow or IrBreak or IrContinue => true,
    IrBlock block => block.Statements.Count > 0 && Jumps(block.Statements[^1]),
    IrIf { Else: { } otherwise } choice => Jumps(choice.Then) && Jumps(otherwise),
    _ => false
  };

  /// <summary>The name of a variable's local: its own, and of one that hides another of its name in an inner block a number as well (#2374).</summary>
  private static string LocalName(Variable variable) => variable.Shadow == 0 ? variable.Name : $"{variable.Name}${variable.Shadow}";

  /// <summary>
  /// What a kind test comes out as by the types of the values it tests (#2912): the truth of a name, <c>typeof</c> of a name or of its
  /// <c>length</c> beside a string literal and <c>Array.isArray</c> of a name, under !, &amp;&amp; and ||; <see langword="null"/> where
  /// the types do not decide it.
  /// </summary>
  private bool? KindDecided(Node test) {
    switch (test) {
      case UnaryExpression { Operator: Operator.LogicalNot, Argument: var negated }:
        return !this.KindDecided(negated);
      case LogicalExpression { Operator: Operator.LogicalAnd or Operator.LogicalOr } both:
        var or = both.Operator == Operator.LogicalOr;
        var (left, right) = (this.KindDecided(both.Left), this.KindDecided(both.Right));
        var decided = left == or || right == or ? or : left is not null && right is not null ? !or : (bool?)null;
        // A side the other decides alone is not evaluated: where it reads a variable the deciding side does not, as isView in
        // Array.isArray(v) || isView, that variable would be left unread, and the test stays as it is.
        if (decided is not null && (left is null || right is null)) {
          var (deciding, skipped) = left is null ? (both.Right, both.Left) : (both.Left, both.Right);
          if (this.Variables(skipped).Except(this.Variables(deciding)).Any())
            return null;
        }

        return decided;
      case Identifier name when this.ByCallers(name):
        return TypeInference.Truthy(types.Of(name));
      case CallExpression { Callee: MemberExpression { Computed: false, Object: Identifier { Name: "Array" } holder, Property: Identifier { Name: "isArray" } }, Arguments: [Identifier tested] }
        when !this._model.Bindings.ContainsKey(holder) && this.ByCallers(tested):
        return TypeInference.IsArray(types.Of(tested));
      case BinaryExpression { Operator: Operator.StrictEquality or Operator.Equality or Operator.StrictInequality or Operator.Inequality } comparison
        when (comparison.Left is StringLiteral ? (comparison.Right, comparison.Left) : (comparison.Left, comparison.Right)) is (UnaryExpression { Operator: Operator.TypeOf, Argument: var operand }, StringLiteral { Value: var kind }):
        var said = operand switch {
          Identifier name when this.ByCallers(name) => TypeInference.Typeof(types.Of(name)),
          MemberExpression { Computed: false, Object: Identifier name, Property: Identifier { Name: "length" } } when this.ByCallers(name) => TypeInference.TypeofLength(types.Of(name)),
          _ => null
        };
        return said is null ? null : (said == kind) == (comparison.Operator is Operator.StrictEquality or Operator.Equality);
      default:
        return null;
    }
  }

  /// <summary>
  /// Whether a name is a parameter the function never writes, whose type is what its callers pass: a local, or a parameter written
  /// in the body, may hold an element JavaScript reads past the end of an Array, which is undefined where the type of the elements
  /// says nothing of it (classic-mceliece.js, <c>const cached = FIELD_CACHE[m]; if (cached) return cached;</c>).
  /// </summary>
  private bool ByCallers(Identifier name) {
    if (this._model.Bindings.GetValueOrDefault(name) is not Variable { IsParameter: true } parameter)
      return false;

    bool Writes(Node target) => target is Identifier written ? this._model.Bindings.GetValueOrDefault(written) == parameter
      : target is not MemberExpression && target.ChildNodes.Any(Writes);
    bool Written(Node node) => node switch {
      AssignmentExpression assignment => Writes(assignment.Left),
      UpdateExpression step => Writes(step.Argument),
      ForInStatement each => Writes(each.Left),
      ForOfStatement each => Writes(each.Left),
      _ => false
    } || node.ChildNodes.Any(Written);
    return !Written(this._model.Candidate.Function.Body);
  }

  /// <summary>The variables a part of a test names.</summary>
  private IEnumerable<Variable> Variables(Node part)
    => part.DescendantNodesAndSelf().OfType<Identifier>().Select(name => this._model.Bindings.GetValueOrDefault(name)).OfType<Variable>();

  /// <summary>Whether a test is the truth of a name, a typeof comparison, <c>Array.isArray</c> or <c>ArrayBuffer.isView</c>, alone or under !, &amp;&amp; and ||.</summary>
  private static bool TestsKind(Node test) => test switch {
    Identifier => true,
    BinaryExpression { Left: UnaryExpression { Operator: Operator.TypeOf } } or BinaryExpression { Right: UnaryExpression { Operator: Operator.TypeOf } } => true,
    CallExpression { Callee: MemberExpression { Computed: false, Object: Identifier { Name: "Array" or "ArrayBuffer" }, Property: Identifier { Name: "isArray" or "isView" } } } => true,
    UnaryExpression { Operator: Operator.LogicalNot } not => TestsKind(not.Argument),
    LogicalExpression both => TestsKind(both.Left) && TestsKind(both.Right),
    _ => false
  };

  /// <summary>
  /// A conditional expression whose value is dropped (#1699): ECMA-262 evaluates the test and then the
  /// chosen arm for its effects (13.15.4: the value of an expression statement is discarded), so it is a
  /// branch, as if it were spelt with <c>if</c> and <c>else</c>; no value of either arm is made.
  /// </summary>
  private IrStmt Choice(ConditionalExpression choice) {
    if (this._model.Chosen(choice) is { } chosen)
      return this.Dropped(chosen);
    if (this.FeatureBranch(choice.Test, has => this.Dropped(has ? choice.Consequent : choice.Alternate)) is { } feature)
      return feature;

    var condition = this.Condition(choice.Test);
    var (whenTrue, whenFalse) = this.Narrowed(choice.Test);
    var before = this._assigned;
    var then = this.Within(whenTrue, choice.Consequent, () => this.Dropped(choice.Consequent));
    var afterThen = this._assigned;
    this._assigned = before;
    var otherwise = this.Within(whenFalse, choice.Alternate, () => this.Dropped(choice.Alternate));
    this._assigned = afterThen.Intersect(this._assigned).ToHashSet();
    return new IrIf(condition, then, otherwise.Statements.Count == 0 ? null : otherwise);
  }

  /// <summary>An arm of a dropped conditional, evaluated for its effects: nothing for a literal, a name or <c>this</c>, which have none.</summary>
  private IrBlock Dropped(Expression arm) {
    var into = new List<IrStmt>();
    switch (arm) {
      case Acornima.Ast.Literal or Identifier or ThisExpression:
        break;
      case UnaryExpression { Operator: Operator.Void, Argument: Acornima.Ast.Literal }:
        break;
      case AssignmentExpression or UpdateExpression or CallExpression or AwaitExpression or SequenceExpression or ConditionalExpression:
        this.Effect(arm, into);
        break;
      default:
        into.Add(new IrExprStmt(this.Expression(arm)));
        break;
    }
    return new IrBlock(into);
  }

  /// <summary>Whether a statement always ends with a jump, so that nothing behind it runs after it.</summary>
  private static bool Leaves(Statement statement) => statement switch {
    ReturnStatement or BreakStatement or ContinueStatement => true,
    BlockStatement block => block.Body.Count > 0 && Leaves(block.Body[^1]),
    IfStatement { Alternate: not null } choice => Leaves(choice.Consequent) && Leaves(choice.Alternate),
    _ => false
  };

  /// <summary>Whether a branch never runs to its end: it leaves by a jump, or every path returns or throws.</summary>
  internal static bool Ends(Statement branch) => Leaves(branch) || !Completes.MayComplete([branch]);

  /// <summary>Whether a node or anything inside it, other than a function, matches.</summary>
  internal static bool Contains(Node node, Func<Node, bool> matches)
    => matches(node) || (node is not IFunction && node.ChildNodes.Any(child => Contains(child, matches)));

  private void Return(ReturnStatement result, List<IrStmt> into) {
    if (result.Argument is null || (this._returnType == IrType.Void && types.Names.IsAbsentLiteral(result.Argument) && result.Argument is not NullLiteral)) {
      into.Add(new IrReturn(this._returnType.IsOptional ? None(this._returnType, result.Argument is not NullLiteral) : this._returnType.IsNullable ? new IrNull(this._returnType) : null));
      return;
    }

    if (this._returnType != IrType.Void) {
      into.Add(new IrReturn(this.UndefinedOf(result.Argument, this._returnType, into) ?? this.Value(result.Argument, this._returnType)));
      return;
    }

    // The value has no type: the expression is refused for what it is, or it is a call that returns nothing, which
    // runs before the function returns nothing itself (#1408: return finalize(…) of a finalizer that returns nothing).
    var value = this.Expression(result.Argument);
    if (value is IrNull)
      throw this.Unsupported(result.Argument, "null");

    into.Add(new IrExprStmt(value));
    into.Add(new IrReturn(null));
  }

  /// <summary>
  /// A <c>for</c> becomes a block holding its initializer and the loop. Without a <c>continue</c> the
  /// loop is a <c>while</c> whose body ends with the update, which is the same loop; with one it is
  /// the <c>for</c> of the IR, whose step also follows a pass that <c>continue</c> ended. A header the block
  /// around has <paramref name="declared"/> already is not declared again (#3685).
  /// </summary>
  private IrBlock For(ForStatement loop, bool declared) {
    var statements = new List<IrStmt>();
    if (loop.Init is VariableDeclaration declaration && !declared)
      this.Declaration(declaration, statements);
    else if (loop.Init is Expression initializer)
      this.Effect(initializer, statements);

    // A let or a const of the header is a variable of every pass; a var is one variable of the loop.
    var perPass = loop.Init is VariableDeclaration { Kind: VariableDeclarationKind.Let or VariableDeclarationKind.Const }
      ? statements.OfType<IrDeclare>().Select(declare => declare.Local).ToList() : [];

    var before = this._assigned;
    var condition = loop.Test is null ? new IrConst(IrType.Bool, 1) : this.Condition(loop.Test);
    var bounding = this.Bounding(loop) ?? this.BoundingField(loop);
    if (bounding is { } bound)
      this._inRange.Add(bound);

    var body = this.Body(loop.Body);
    if (bounding is not null)
      this._inRange.RemoveAt(this._inRange.Count - 1);

    this._assigned = before;
    var step = new List<IrStmt>();
    if (loop.Update is not null)
      this.Effect(loop.Update, step);

    this._assigned = loop.Test is null ? this.AssignedAtBreaks(before) : before;
    var renewed = PerIteration(perPass, condition, body, step);
    statements.Add(renewed.Count > 0 ? new IrFor(condition, body, new IrBlock(step)) { PerIteration = renewed }
      : Contains(loop.Body, node => node is ContinueStatement) ? new IrFor(condition, body, new IrBlock(step))
      // A body that never reaches its end - it returns or throws on every path - never reaches the update either.
      : new IrWhile(condition, AlwaysReturns(body) ? body : new IrBlock([.. body.Statements, .. step])));
    return new IrBlock(statements);
  }

  /// <summary>A <c>switch</c>, a statement <c>break</c> leaves (#229).</summary>
  private void Switch(SwitchStatement choice, List<IrStmt> into) {
    var fallsThrough = FallsThrough(choice);
    this.Targeted(fallsThrough ? JumpKind.FallingSwitch : JumpKind.Switch, () => this.Choose(choice, into, fallsThrough), into);
  }

  /// <summary>
  /// A <c>switch</c> on an integer. Labels without statements are grouped with the section that
  /// follows; a section ends in <c>break</c>, <c>return</c> or <c>continue</c> - as its last
  /// statement, or as the last one of every branch of that - or is the last one. A variable declared
  /// without a value is assigned behind the switch when there is a default and every section that
  /// reaches the end assigns it. The IR has no fall-through: a <c>switch</c> one of whose sections falls
  /// through into the next chooses only the first section to run, and the sections run behind it
  /// (<see cref="Passes"/>).
  /// </summary>
  private IrStmt Choose(SwitchStatement choice, List<IrStmt> into, bool fallsThrough) {
    var selector = this.Evaluate(choice.Discriminant);
    // A switch on a string chooses by the position of the section whose label is equal to the value, found in source order: the first of two equal labels wins.
    var text = selector.Type.Kind == JsKind.String ? this.Once(selector.Expr, into) : null;
    // So does one on a number that may be no integer of 32 bits, by ===: a NaN matches no label, -0 the label 0 (#2450).
    var number = text is null && selector.Type is { Kind: JsKind.Number, Enum: null, IsWord: false } ? this.Chooser(this.Float(selector, choice.Discriminant), choice, into) : null;
    var chosen = new List<(int Section, List<IrExpr> Labels)>();
    var group = new List<IrExpr>();
    if (text is null && number is null && !selector.Type.IsWord)
      throw this.Unsupported(choice.Discriminant, $"a switch on {selector.Type.Describe()}");

    // A switch on a value of an enum chooses by its members.
    var type = selector.Type.Enum is { } named ? named.Type : text is not null || number is not null || selector.Type.Within(IrType.I32) ? IrType.I32 : IrType.U32;
    // A switch on an integer with a label that is no constant of its type chooses, as the one on a number does, by the position of the
    // first label that is === to the value, the labels evaluated in source order and none behind the one that matches (#4129).
    var word = text is null && number is null && selector.Type.Enum is null
      && choice.Cases.Any(section => section.Test is { } test && !(this.Label(test) is { } value && value >= IrOperators.Minimum(type) && value <= IrOperators.Maximum(type)))
      ? this.Chooser(Convert(selector.Expr, type), choice, into) : null;
    var before = this._assigned;
    var sections = new List<IrSwitchSection>();
    var seen = new HashSet<long>();
    var labels = new List<long>();
    var isDefault = false;
    var hasDefault = false;
    HashSet<Variable>? after = null;
    var entry = fallsThrough ? new IrLocal($"$entry{this._locals.Count}", IrType.I32) : null;
    var bodies = new List<List<Statement>>();
    if (entry is not null)
      this._locals.Add(entry);
    for (var index = 0; index < choice.Cases.Count; ++index) {
      var section = choice.Cases[index];
      if (section.Test is null) {
        isDefault = true;
      } else if (text is not null) {
        group.Add(section.Test is StringLiteral label ? Str(IrIntrinsicOp.StrEquals, IrType.Bool, text, new IrStrConst(label.Value)) : throw this.Unsupported(section.Test, $"the case label {types.Text(section.Test)}"));
        if (labels.Count == 0)
          labels.Add(sections.Count);
      } else if (number is not null || word is not null) {
        group.Add(this.Matches(section.Test, number, word, type));
        if (labels.Count == 0)
          labels.Add(sections.Count);
      } else {
        // On a value of an enum, a label of its members; on any other integer each label is a constant of its type, or the word above chooses.
        if (this.Label(section.Test) is not { } label || label < IrOperators.Minimum(type) || label > IrOperators.Maximum(type))
          throw this.Unsupported(section.Test, $"the case label {types.Text(section.Test)}");

        if (!seen.Add(label))
          throw this.Unsupported(section.Test, $"a second case label {label}");

        this.NoteReads(section.Test);
        labels.Add(label);
      }

      var last = index + 1 == choice.Cases.Count;
      var statements = section.Consequent.ToList();
      if (statements.Count == 0 && !last)
        continue;

      // Behind a switch that falls through, the break of a section is what ends the sections that run.
      if (entry is null && statements.Count > 0 && statements[^1] is BreakStatement { Label: null })
        statements.RemoveAt(statements.Count - 1);

      this._assigned = before;
      hasDefault |= isDefault;
      if (group.Count > 0)
        chosen.Add((sections.Count, group));

      group = [];
      if (entry is not null) {
        bodies.Add(statements);
        sections.Add(new IrSwitchSection(labels, isDefault, new IrBlock([new IrAssign(entry, I32(sections.Count))])));
        labels = [];
        isDefault = false;
        continue;
      }

      sections.Add(new IrSwitchSection(labels, isDefault, this.Block(statements)));
      labels = [];
      isDefault = false;

      // What stands behind the switch runs after every section that neither leaves the function or
      // the loop - by return, continue or throw (#2659) - nor is left early by a break inside it.
      if (statements.Count == 0 || statements[^1] is not (ReturnStatement or ContinueStatement or ThrowStatement)) {
        var ended = statements.Exists(statement => Contains(statement, node => node is BreakStatement)) ? before : this._assigned;
        after = after is null ? ended : after.Intersect(ended).ToHashSet();
      }
    }

    this._assigned = hasDefault && after is not null ? after : before;
    if (text is null && number is null && word is null)
      return Fallen(new IrSwitch(Convert(selector.Expr, type), sections));

    IrExpr position = I32(-1);
    foreach (var (section, matches) in Enumerable.Reverse(chosen)) {
      var test = matches.Aggregate((a, b) => new IrBinary(IrBinaryOp.LogicalOr, a, b));
      position = new IrConditional(test, I32(section), position);
    }

    return Fallen(new IrSwitch(this.Once(position, into), sections));

    // A switch that falls through chooses the first section, then runs the sections from it on.
    IrStmt Fallen(IrSwitch chosen) {
      if (entry is null)
        return chosen;

      var passes = this.Passes(entry, bodies, before);
      this._assigned = before;
      return new IrBlock([new IrDeclare(entry, I32(sections.Count)), chosen, passes]);
    }
  }

  /// <summary>
  /// The integer a case label stands for: a literal, or a member of a frozen object that always holds one (#4129), which a target
  /// writes as a label of its own switch; <see langword="null"/> for any other label, and for one that does more than give its value,
  /// <c>case (c++, 3)</c>, which runs where the switch evaluates it.
  /// </summary>
  private long? Label(Expression test) {
    if (Acts(test))
      return null;

    var label = types.Of(test);
    return label.IsInteger && label.IsLiteral && label.Low == label.High ? (long)label.Low : types.FrozenConstant(test);
  }

  /// <summary>Whether a label may do more than give its value: assign, step, call, make an object or wait.</summary>
  private static bool Acts(Expression test)
    => test.DescendantNodesAndSelf().Any(node => node is AssignmentExpression or UpdateExpression or CallExpression or NewExpression or AwaitExpression or YieldExpression);

  /// <summary>The number a <c>switch</c> chooses by, evaluated once before its labels: a copy of a variable where a label may write that variable.</summary>
  private IrExpr Chooser(IrExpr value, SwitchStatement choice, List<IrStmt> into) {
    if (value is not IrLocalRef || !choice.Cases.Any(section => section.Test is { } test && Acts(test)))
      return this.Once(value, into);

    var copy = new IrLocal($"$t{this._locals.Count}", value.Type);
    this._locals.Add(copy);
    into.Add(new IrDeclare(copy, value));
    return new IrLocalRef(copy);
  }

  /// <summary>Notes the variables and constants of the module a folded label reads, of which the lowered switch has no trace.</summary>
  private void NoteReads(Expression test) {
    foreach (var name in test.DescendantNodesAndSelf().OfType<Identifier>())
      switch (this._model.Bindings.GetValueOrDefault(name)) {
        case Variable { Global: { } global }:
          this._labelReads.Add((new IrGlobalRef(global), name));
          break;
        case ModuleConstant constant:
          this._labelReads.Add((new IrConstRef(constant.Constant), name));
          break;
      }
  }

  /// <summary>
  /// Whether the value a <c>switch</c> chooses by, as a double or as an integer of <paramref name="type"/>, is <c>===</c> to a label
  /// (ECMA-262 §14.12.4, CaseClauseIsSelected): an integer label compared as an integer, any other number as a double, so that a NaN
  /// matches nothing and -0 the label 0. A label that is no number is refused, as is one that may be absent.
  /// </summary>
  private IrExpr Matches(Expression test, IrExpr? number, IrExpr? word, IrType type) {
    var constant = this.Label(test);
    if (constant is not null)
      this.NoteReads(test);

    if (word is not null && constant is { } value && value >= IrOperators.Minimum(type) && value <= IrOperators.Maximum(type))
      return new IrBinary(IrBinaryOp.Equal, word, new IrConst(type, value));

    if (number is not null && constant is { } whole)
      return new IrBinary(IrBinaryOp.Equal, number, new IrConst(IrType.F64, IrOperators.Bits(IrType.F64, (double)whole)));

    var label = types.Of(test);
    if (label.Kind != JsKind.Number || label.IsAbsent)
      throw this.Unsupported(test, $"the case label {types.Text(test)}");

    var evaluated = this.Evaluate(test);
    if (word is not null && label.IsInteger && label.Within(type))
      return new IrBinary(IrBinaryOp.Equal, word, Convert(evaluated.Expr, type));

    return new IrBinary(IrBinaryOp.Equal, number ?? Convert(word!, IrType.F64), this.Float(evaluated, test));
  }

  /// <summary>
  /// Declares locals. A local has the type the inference found for it and lives until its block
  /// ends, also when it is a <c>var</c>: a <c>var</c> used outside its block is then simply an
  /// unknown name, and a name declared while it is visible is refused, so no hoisting can be observed.
  /// </summary>
  private void Declaration(VariableDeclaration declaration, List<IrStmt> into) {
    foreach (var declarator in declaration.Declarations) {
      if (declarator is { Id: ObjectPattern pattern, Init: not null }) {
        this.Destructure(declarator, pattern, into);
        continue;
      }

      if (declarator is { Id: ArrayPattern elements, Init: not null }) {
        this.Destructure(elements, declarator.Init, into, true);
        continue;
      }

      if (declarator.Id is not Identifier id)
        throw this.Unsupported(declarator.Id, "a destructuring declaration");

      // A var that is declared already takes the value, and without one keeps its own (#3685).
      if (this._model.Redeclared.Contains(id)) {
        if (declarator.Init is not null)
          this.Effect(new AssignmentExpression(Operator.Assignment, id, declarator.Init) { Range = declarator.Range, Location = declarator.Location }, into);

        continue;
      }

      this.Declared(id, declarator.Init, into, declarator);
    }
  }

  /// <summary>Declares the local of a name, with the value of the initializer if there is one; a DataView is a view of its bytes.</summary>
  private void Declared(Identifier id, Node? init, List<IrStmt> into, VariableDeclarator? declarator = null) {
    if (id.Name.Contains('$'))
      throw this.Unsupported(id, $"the name {id.Name}");

    if (this._model.Refused.TryGetValue(id, out var refused))
      throw this.Unsupported(id, refused);

    var variable = (Variable)this._model.Bindings[id];
    // A table of strings is no object of the program: its reads are lookups of the literal (#2825).
    if (init is ObjectExpression && types.IsTable(id))
      return;

    if (declarator is not null && (this.View(declarator, variable, into) || this.TypedView(declarator, variable, into)))
      return;

    this.ViewedBuffer(id, init, variable);

    var local = new IrLocal(LocalName(variable), this.Storable(variable.Type, init ?? id));
    if (this.KeyedDeclaration(init, local, into)) {
      variable.Local = local;
      this._locals.Add(local);
      return;
    }

    // A const read only as a condition is the truth of its value (#2930).
    var value = init is null ? null : types.IsTruth(variable) ? this.Condition(init) : this.Value(init, local.Type);
    variable.Local = local;
    this._locals.Add(local);
    if (variable.IsConstant && local.Type == IrType.F64 && value is not null && this.Magnitude(value) is { } bits)
      this._magnitudes[local] = bits;

    if (value is null && (local.Type.IsArray || local.Type.IsObject))
      this._unassigned[variable] = (into, into.Count);

    into.Add(new IrDeclare(local, value));
  }

  /// <summary>The declarations without a value of the arrays and objects of the function, where they stand in their block (#2659).</summary>
  private readonly Dictionary<Variable, (List<IrStmt> Into, int At)> _unassigned = [];

  /// <summary>Lowers an expression that stands as a statement: an assignment, a step, a call, or several separated by commas.</summary>
  private void Effect(Expression expression, List<IrStmt> into) {
    // A write to an Array that may be frozen throws, or is refused (#3477).
    if (this.FrozenWrite(expression) is { } frozen) {
      into.Add(new IrExprStmt(frozen));
      return;
    }

    if (expression is AssignmentExpression { Right: AssignmentExpression } chained)
      this.FrozenChain(chained);

    if (expression is AssignmentExpression { Operator: Operator.Assignment, Right: AssignmentExpression { Operator: Operator.Assignment } } chain) {
      this.Chain(chain, into);
      return;
    }

    if (this.ListEffect(expression, into) || this.Delete(expression, into))
      return;

    switch (expression) {
      case AssignmentExpression assignment:
        this.Assignment(assignment, into);
        break;
      case UpdateExpression step:
        this.Step(step, into);
        break;
      case CallExpression call when this.ByteStore(call) is { } store:
        into.Add(store);
        break;
      case CallExpression missing when this.MissingSuper(missing, into):
        break;
      // Object.freeze(a) as a statement changes nothing the translation keeps: a name it hands over is not even read.
      case CallExpression freeze when types.Names.Builtin(freeze) == "Object.freeze":
        if (this.Frozen(freeze) is not (Identifier or ThisExpression))
          into.Add(new IrExprStmt(this.Expression(freeze.Arguments[0])));

        break;
      case CallExpression or AwaitExpression:
        this._statement = expression;
        into.Add(new IrExprStmt(this.Expression(expression)));
        break;
      case SequenceExpression sequence:
        foreach (var part in sequence.Expressions)
          this.Effect(part, into);

        break;
      case ConditionalExpression choice:
        into.Add(this.Choice(choice));
        break;
      default:
        throw this.Unsupported(expression, Describe(expression) ?? $"{types.Text(expression)} as a statement");
    }
  }

  /// <summary>
  /// A chain of assignments as a statement, <c>x[i] = y[i] = v</c> (#2424), in the order of ECMA-262 §13.15.2:
  /// the object and the key of every place, outermost first, then the value once, then the stores, innermost
  /// first, each of the value itself - not of what the place before it stored. An object or a key that the
  /// value cannot change is read where the store reads it; any other is held from its place in that order.
  /// </summary>
  private IrExpr Chain(AssignmentExpression chain, List<IrStmt> into) {
    var links = new List<AssignmentExpression> { chain };
    while (links[^1].Right is AssignmentExpression { Operator: Operator.Assignment } inner)
      links.Add(inner);

    var substituted = new List<Node>();
    void Hold(Node part, IrExpr value) {
      this._substitutes[part] = value;
      substituted.Add(part);
    }

    try {
      // A variable a nested function writes is copied as well: the value may call that function; and so is a variable of the module
      // the file assigns, where the value runs code (#3938).
      var runs = Contains(links[^1].Right, part => part is CallExpression or NewExpression or AssignmentExpression or UpdateExpression or AwaitExpression or YieldExpression or TaggedTemplateExpression);
      foreach (var part in links.SelectMany(link => Parts(link.Left)).Where(part => !this.Settled(part, runs))) {
        var read = this.Expression(part);
        var copy = new IrLocal($"$t{this._locals.Count}", read.Type);
        this._locals.Add(copy);
        into.Add(new IrDeclare(copy, read));
        Hold(part, new IrLocalRef(copy));
      }

      var value = links[^1].Right;
      // null takes the type of each place it goes to, as x = null does, so it is not held in a temporary of its own (#3711).
      var lowered = this.Expression(value);
      var held = lowered is IrNull { Type.Kind: IrTypeKind.Void } ? lowered : this.Once(lowered, into);
      Hold(value, held);
      for (var at = links.Count - 1; at >= 0; --at) {
        if (!this.ListEffect(links[at], into))
          this.Assignment(links[at], into);

        Hold(links[at], held);
      }

      return held;
    } finally {
      foreach (var part in substituted)
        this._substitutes.Remove(part);
    }
  }

  /// <summary>
  /// The stores of an assignment inside an expression whose value is <c>null</c> and has no type of its own (#3711):
  /// <c>this.a = null</c>, or a link of a chain; <see langword="null"/> for any other expression. An assignment to a
  /// variable outside a chain is not one: it yields the variable.
  /// </summary>
  private IrBlock? NullStores(Node node) {
    if (this._substitutes.ContainsKey(node) || node is not AssignmentExpression assignment || !Binder.AssignsNull(node)
        || assignment.Left is not MemberExpression && !this._model.NullLinks.Contains(node))
      return null;

    var into = new List<IrStmt>();
    this.Effect(assignment, into);
    return new IrBlock(into);
  }

  /// <summary>What a place evaluates before the value it takes: the object of a member, and the key of a computed one.</summary>
  private static IEnumerable<Node> Parts(Node place) => place switch {
    MemberExpression { Computed: true } element => [element.Object, element.Property],
    MemberExpression field => [field.Object],
    _ => []
  };

  /// <summary>
  /// Whether an expression reads only what nothing evaluated after it can change (#2424): a variable no nested
  /// function writes, <c>this</c>, a literal, and arithmetic of them; where what follows <paramref name="runs"/> code, no variable of
  /// the module the file assigns.
  /// </summary>
  private bool Settled(Node node, bool runs) => node switch {
    Identifier name => this._model.Bindings.GetValueOrDefault(name) is Variable variable && !this.WrittenInside(variable) && !(runs && variable.IsGlobal && types.IsReassigned(variable)),
    ThisExpression or Acornima.Ast.Literal => true,
    BinaryExpression binary => this.Settled(binary.Left, runs) && this.Settled(binary.Right, runs),
    // ++ and -- are unary expressions of the parser too, and they write.
    UpdateExpression => false,
    UnaryExpression unary => this.Settled(unary.Argument, runs),
    _ => false
  };

  /// <summary>Whether a nested function of the one being lowered assigns or steps a variable.</summary>
  private bool WrittenInside(Variable variable)
    => this._model.Nested.Values.Any(nested => types.ModelOf(nested).Flows.Exists(flow => flow.Target == variable && flow.Kind is FlowKind.Assign or FlowKind.Compound or FlowKind.Step));

  private void Assignment(AssignmentExpression assignment, List<IrStmt> into) {
    if (this.CoalescingAssignment(assignment, into) || this.KeyedStore(assignment, into))
      return;

    var compound = Binder.Compound(assignment.Operator);
    if (compound is null && assignment.Operator != Operator.Assignment)
      throw this.Unsupported(assignment, OperatorText(assignment.Operator));

    if (assignment.Left is ArrayPattern pattern && compound is null) {
      this.Destructure(pattern, assignment.Right, into, false);
      return;
    }

    if (this.ObjectAssignment(assignment, compound, into))
      return;

    switch (assignment.Left) {
      case Identifier { Name: var name } target when this._model.Bindings.GetValueOrDefault(target) is Variable variable:
        if (variable.IsConstant)
          throw this.Unsupported(assignment, $"an assignment to the constant {name}");

        var place = Read(variable);
        // The counter of a for loop steps by its literal inside its 32 bits, which the test proves, as one stepped by ++ does (#3196).
        if (compound is { } counted && place.Type == IrType.I32 && types.Counts(this._model, assignment)) {
          var by = new IrConst(IrType.I32, (long)((NumericLiteral)assignment.Right).Value);
          this._assigned = [.. this._assigned, variable];
          into.Add(Write(variable, new IrBinary(counted == Operator.Addition ? IrBinaryOp.Add : IrBinaryOp.Subtract, place, by)));
          break;
        }

        // undefined from a call of a function that returns nothing: the call, then the value (#1593).
        if (compound is null && this.UndefinedOf(assignment.Right, place.Type, into) is { } undefined) {
          this._assigned = [.. this._assigned, variable];
          into.Add(Write(variable, undefined));
          break;
        }

        var value = compound is { } op
          ? this.To(this.Binary(op, target, assignment.Right, Coercion.None, assignment), place.Type, assignment)
          : this.Value(assignment.Right, place.Type);
        this._assigned = [.. this._assigned, variable];

        // x = x | 0 on an int32 coerces to what the variable already holds: nothing is left to do.
        if (value != place)
          into.Add(Write(variable, value));

        break;
      case Identifier { Name: var name } target when this._model.Bindings.ContainsKey(target):
        throw this.Unsupported(assignment, $"an assignment to the constant {name}");
      case MemberExpression { Computed: false } member when types.Of(member.Object).Shape is { } shape:
        throw this.Written(member, shape, assignment);
      case MemberExpression { Computed: true } element when this.ElementsOver(element.Object) is { } over:
        // An element of a typed array over a buffer of the function is the store of its bytes (#2926).
        if (compound is not null)
          throw this.Unsupported(assignment, $"{types.Text(assignment)}, a compound assignment of an element of a typed array over an ArrayBuffer");

        var position = this.Once(this.Index(element.Property), into);
        var written = this.Stored(this.Element(assignment.Right, Coercion.None) ?? this.Evaluate(assignment.Right), over.Element, false, assignment.Right);
        into.Add(StoreOver(over, position, written));
        break;
      case MemberExpression { Computed: true } element:
        var holder = types.Of(element.Object);
        var array = this.Array(element.Object);
        var index = this.Index(element.Property);
        var elementType = array.Type.Element!;
        var coercion = holder.IsPlain || !elementType.IsInteger || elementType.IsLong ? Coercion.None : Coercion.Int32;
        // A typed array ignores a store outside it; an Array grows, and a stated T[] may be either (#1374).
        var typed = !holder.IsPlain && !holder.IsStated;
        Typed stored;
        if (compound is { } combining) {
          // What a compound assignment reads and writes is evaluated once, as JavaScript evaluates it once.
          array = this.Once(array, into);
          index = this.Once(index, into);
          this._substitutes[element] = Read(new IrArrayLoad(array, index));
          stored = this.Binary(combining, element, assignment.Right, coercion, assignment);
          this._substitutes.Remove(element);
        } else {
          // A typed array stores what ToNumber makes of the element read outside an array (#1367).
          stored = (typed ? this.Element(assignment.Right, coercion) : null) ?? this.Evaluate(assignment.Right, coercion);
        }

        var storedValue = this.Stored(stored, elementType, holder.IsPlain, assignment.Right);
        if (this.Inside(element, new IrArrayLoad(array, index))) {
          into.Add(new IrStore(array, index, storedValue));
        } else if (!typed || compound is not null) {
          this.AccessesElements = true;
          into.Add(new IrStore(array, index, storedValue));
        } else {
          this.TypedStore(array, index, storedValue, into);
        }
        break;
      default:
        throw this.Unsupported(assignment.Left, types.Text(assignment.Left));
    }
  }

  /// <summary>
  /// A value as an array element holds it. A JavaScript <c>Array</c> keeps the value, whose type the
  /// inference made the type of the elements. A typed array converts: an integer array takes the
  /// number modulo the width of its elements, a <c>Float32Array</c> rounds to binary32.
  /// </summary>
  private IrExpr Stored(Typed value, IrType element, bool plain, Node node) {
    if (plain || element == IrType.F64)
      return this.To(value, element, node);

    if (element.IsLong)
      return value.Type.Kind == JsKind.BigInt ? Convert(value.Expr, element) : throw this.Unsupported(node, $"{value.Type.Describe()} as an element of a {JsType.Spell(element)} array");

    if (element == IrType.F32)
      return new IrConvert(element, this.Float(value, node));

    return Convert(value.Type.IsInteger ? value.Expr : this.Int32(value, node), element);
  }

  /// <summary>
  /// <c>i++</c> and <c>i--</c> as statements. On a variable it is <c>i = i + 1</c> in doubles; nothing
  /// proves the sum an integer. On an element of a typed array the store wraps or rounds as every
  /// store into that array does, which is the step of the IR.
  /// </summary>
  private void Step(UpdateExpression step, List<IrStmt> into) {
    // A step of a BigInt or a Number adds a one of the kind it holds (#4394).
    if (types.Of(step.Argument).IsBigOrNumber) {
      this.StepUnion(step, into, false);
      return;
    }

    if (this.ObjectStep(step, into))
      return;

    if (step.Argument is not Identifier { Name: var name } target) {
      into.Add(new IrExprStmt(this.StepElement(step)));
      return;
    }

    var read = this.Expression(target);
    if (this._model.Bindings[target] is not Variable { IsConstant: false } variable)
      throw this.Unsupported(step, $"an assignment to the constant {name}");

    // A variable undefined or null may reach is stepped as the number ToNumber makes of it, which it then holds (#2645).
    if (read.Type.IsOptional) {
      into.Add(Write(variable, this.OptionalStep(step, this.Present(new Typed(read, types.Of(target)), step).Expr, read.Type)));
      return;
    }

    // The counter of a for loop steps inside its 32 bits, which the test proves (#2398).
    if (read.Type == IrType.I32 && types.Counts(this._model, step)) {
      into.Add(Write(variable, new IrBinary(step.Operator == Operator.Increment ? IrBinaryOp.Add : IrBinaryOp.Subtract, read, new IrConst(IrType.I32, 1))));
      return;
    }

    // A local JSDoc states an integer takes the step checked, as it takes x += 1 (#2394).
    if (read.Type.IsInteger) {
      into.Add(Write(variable, this.StatedStep(step, read)));
      return;
    }

    // A variant that may hold a BigInt steps by 1n where it holds one, which no helper of the table does yet (#4184).
    if (types.Of(target).MayBeBig)
      throw this.Unsupported(step, "a ++ or -- of a variant that may hold a BigInt");

    var op = step.Operator == Operator.Increment ? IrBinaryOp.Add : IrBinaryOp.Subtract;
    IrExpr one = read.Type.IsBigInt ? new IrBigConst(1) : new IrConst(IrType.F64, IrOperators.Bits(IrType.F64, 1));
    // A variant is stepped as the number ToNumber makes of it, which it then holds (#1593).
    into.Add(Write(variable, read.Type == IrType.Variant
      ? new IrVariantOf(IrVariantTag.F64, new IrBinary(op, this.Unboxed(read, IrType.F64, step), one))
      : new IrBinary(op, read, one)));
  }

  /// <summary>The value <c>++</c> or <c>--</c> leaves in a variable of an optional type: the number before, stepped in doubles, in the variable's type (#2645).</summary>
  private IrExpr OptionalStep(UpdateExpression step, IrExpr number, IrType type) {
    var sum = new IrBinary(step.Operator == Operator.Increment ? IrBinaryOp.Add : IrBinaryOp.Subtract, number, new IrConst(IrType.F64, IrOperators.Bits(IrType.F64, 1)));
    return this.To(new Typed(sum, JsType.F64), type, step);
  }

  /// <summary>
  /// The value <c>++</c> or <c>--</c> leaves in a local JSDoc states an integer (#2394): the sum in doubles,
  /// an exact integer, converted back into the local with a check, as <c>x += 1</c> is.
  /// </summary>
  private IrExpr StatedStep(UpdateExpression step, IrExpr read) {
    var type = types.Of(step.Argument);
    var sum = new IrBinary(step.Operator == Operator.Increment ? IrBinaryOp.Add : IrBinaryOp.Subtract, Convert(read, IrType.F64), new IrConst(IrType.F64, IrOperators.Bits(IrType.F64, 1)));
    return this.To(new Typed(sum, JsType.Whole(type.Low - 1, type.High + 1, false)), read.Type, step);
  }

  /// <summary>A step of an array element: the IR's step, which reads and writes the element once and yields the value from before.</summary>
  private IrExpr StepElement(UpdateExpression step) {
    // What is stepped is a variable or a member; a member that is no element is a property, which the subset does not have.
    var element = (MemberExpression)step.Argument;
    if (!element.Computed && types.Of(element.Object).Shape is { } shape)
      throw this.Written(element, shape, step);

    if (!element.Computed)
      throw this.Unsupported(step, types.Text(step));

    var array = this.Array(element.Object);
    if (array.Type.Element == IrType.Variant)
      throw this.Unsupported(step, "a ++ or -- of an element of an Array of variants");

    var index = this.Index(element.Property);
    this.AccessesElements = true;
    return new IrStep(new IrArrayLoad(array, index), step.Operator == Operator.Increment, true, false);
  }

  /// <summary>
  /// What a compound assignment reads and writes is evaluated once, as JavaScript evaluates it once:
  /// anything more than a variable or a constant goes into a temporary.
  /// </summary>
  private IrExpr Once(IrExpr expression, List<IrStmt> into) {
    // An array of the module no statement replaces is one array for good; any other variable of the module may change meanwhile.
    if (expression is IrLocalRef or IrConst || this.IsOneArray(expression))
      return expression;

    return this.Kept(expression, into);
  }

  /// <summary>The value an expression has now, kept in a temporary that nothing evaluated later changes.</summary>
  private IrExpr Kept(IrExpr expression, List<IrStmt> into) {
    var temporary = new IrLocal($"$t{this._locals.Count}", expression.Type);
    this._locals.Add(temporary);
    into.Add(new IrDeclare(temporary, expression));
    return new IrLocalRef(temporary);
  }

  private Refusal Unsupported(Node node, string what)
    => this.Refuse(node, JavaScriptFrontend.UnsupportedDescriptor, $"'{what}' is not supported yet");

  private Refusal Refuse(Node node, DiagnosticDescriptor descriptor, string message) => new(types.Diagnose(node, descriptor, message));

  /// <summary>The name a diagnostic gives a statement or an expression outside the subset, where it has one.</summary>
  private static string? Describe(Node node) => node switch {
    ThrowStatement => "throw",
    TryStatement => "try",
    ForInStatement => "for-in",
    ForOfStatement => "for-of",
    LabeledStatement => "a label",
    WithStatement => "with",
    DebuggerStatement => "debugger",
    ClassDeclaration or ClassExpression => "class",
    FunctionDeclaration or FunctionExpression or ArrowFunctionExpression => "a function inside a function",
    ThisExpression => "this",
    ObjectExpression => "an object literal",
    TemplateLiteral or TaggedTemplateExpression => "a template string",
    AssignmentExpression => "an assignment inside an expression",
    ChainExpression => "?.",
    _ => null
  };

  private static string OperatorText(Operator op) => op switch {
    Operator.BitwiseOr => "|",
    Operator.BitwiseXor => "^",
    Operator.BitwiseAnd => "&",
    Operator.LeftShift => "<<",
    Operator.RightShift => ">>",
    Operator.UnsignedRightShift => ">>>",
    Operator.Addition => "+",
    Operator.Subtraction => "-",
    Operator.Multiplication => "*",
    Operator.Division => "/",
    Operator.Remainder => "%",
    Operator.Exponentiation => "**",
    Operator.Equality => "==",
    Operator.Inequality => "!=",
    Operator.StrictEquality => "===",
    Operator.StrictInequality => "!==",
    Operator.LessThan => "<",
    Operator.LessThanOrEqual => "<=",
    Operator.GreaterThan => ">",
    Operator.GreaterThanOrEqual => ">=",
    Operator.LogicalAnd => "&&",
    Operator.LogicalOr => "||",
    Operator.NullishCoalescing => "??",
    Operator.NullishCoalescingAssignment => "??=",
    Operator.LogicalAndAssignment => "&&=",
    Operator.LogicalOrAssignment => "||=",
    Operator.In => "in",
    Operator.InstanceOf => "instanceof",
    Operator.TypeOf => "typeof",
    Operator.Void => "void",
    _ => "delete"
  };

  /// <summary>Ends the lowering of the function a refused construct stands in.</summary>
  private sealed class Refusal(Diagnostic diagnostic) : Exception {

    public Diagnostic Diagnostic { get; } = diagnostic;

  }

}
