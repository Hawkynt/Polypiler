using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Acornima.Ast;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.JavaScript.Inference;

/// <summary>
/// Identifies the types of the variables, parameters and results of the functions of one file. A
/// number is a double; a place is an integer exactly when every value that reaches it is produced by
/// an operation whose result is that integer - the least fixed point over the assignments of the
/// functions and over the calls between them. Nothing is taken from a name or from how a value is
/// used, with the one exception the import announces: a parameter without a JSDoc type that a
/// function only ever reads under a coercion.
/// </summary>
internal sealed partial class TypeInference(string path, string source, List<Candidate> candidates, IReadOnlyDictionary<string, ModuleConstant> constants) {

  /// <summary>The shapes of the object literals of the file, which become its structs.</summary>
  public Shapes Shapes { get; } = new();

  /// <summary>The fields of both Arrays and typed arrays that Array.isArray tells apart, which carry the kind of their value (#2792).</summary>
  public KindTags Kinds { get; } = new();

  /// <summary>The enum objects of the file by name, which every function sees wherever no local, constant or variable of the module hides them.</summary>
  public IReadOnlyDictionary<string, EnumObject> Enums { get; init; } = new Dictionary<string, EnumObject>();

  private static readonly Regex _whiteSpace = new(@"\s+", RegexOptions.CultureInvariant);

  private readonly Dictionary<Candidate, FunctionModel> _models = [];
  private readonly Dictionary<FunctionModel, Binder> _binders = [];
  private readonly Dictionary<(FunctionModel?, Node, Coercion), JsType> _known = [];
  private readonly List<(Variable Place, JsType Stated, bool IsParameter)> _statedLongs = [];
  private readonly List<Variable> _storedByCall = [];

  /// <summary>
  /// The places JSDoc states as 64-bit integers that are BigInts only because nothing decided them (#1401): an operator on one and a
  /// Number literal stays refused, as a caller from outside may pass a Number, which never throws (#2755).
  /// </summary>
  private readonly HashSet<Variable> _defaultedLongs = [];

  /// <summary>
  /// The steps of loop counters whose bound had no type yet when they were met (#3844): a counter up to the length of an array of the
  /// module, which a function may meet before the module's initializer gives the array its type. Each waits until the bound has one,
  /// or until nothing else changes, then steps as any counter does.
  /// </summary>
  private readonly HashSet<Expression> _waitingSteps = new(ReferenceEqualityComparer.Instance);

  /// <summary>The steps that waited and no longer wait, because nothing else gave their bound a type (#3844).</summary>
  private readonly HashSet<Expression> _releasedSteps = new(ReferenceEqualityComparer.Instance);

  /// <summary>The values each loop counter that stays an <c>int32</c> takes, from its start to the value it leaves the loop with (#3356).</summary>
  private readonly Dictionary<Variable, (Int128 Low, Int128 High)> _counted = [];

  /// <summary>Whether a stated type is a 64-bit integer, which the values decide to be a Number or a <c>BigInt</c> (#1401).</summary>
  private static bool IsStatedLong(JsType stated) => stated is { Kind: JsKind.BigInt, IsStated: true };

  /// <summary>The copy of a function each call that the import gave one calls instead of the function, by the callee of the call.</summary>
  public IReadOnlyDictionary<CallSite, Candidate> Redirects { get; init; } = new Dictionary<CallSite, Candidate>();

  /// <summary>
  /// The int32 copy of each function that has one, by the function (#3410): a call of the function passes the copy what it passes the
  /// function, but at a parameter JSDoc states int32, which the copy takes as stated (#3881).
  /// </summary>
  public IReadOnlyDictionary<Candidate, Candidate> GuardedCopies { get; init; } = new Dictionary<Candidate, Candidate>();

  /// <summary>Whether a JSDoc integer type of a parameter is a contract rather than a hint (#2450).</summary>
  public bool Contracts { get; init; }

  /// <summary>The names the entry file of a linked script exports, whose assignments the script blanks (#3477).</summary>
  public IReadOnlyCollection<string> Exported { get; init; } = [];

  /// <summary>
  /// The warnings of the writes made on the promise of a read-only boundary (#3753), each once, in the order they were lowered: what a
  /// target that does not type the boundary reports.
  /// </summary>
  public List<Diagnostic> BoundaryWrites { get; } = [];

  /// <summary>The refusals of the same writes, for a module whose marks the IR cannot hold.</summary>
  public List<Diagnostic> BoundaryRefusals { get; } = [];

  /// <summary>2^53, the largest integer from which a Number counts by one: Number.MAX_SAFE_INTEGER + 1.</summary>
  private static readonly System.Int128 Safe = System.Int128.One << 53;

  /// <summary>A type JSDoc states, a contract under <see cref="Contracts"/> and a hint otherwise (#2450).</summary>
  private JsType? Stating(JsType? stated) => this.Contracts ? stated?.Contract() : stated;
  private FunctionModel? _scope;

  /// <summary>Makes a function the one whose expressions are typed.</summary>
  public void Enter(FunctionModel model) => this._scope = model;

  /// <summary>Whether a function is an int32 copy that reads a member as a field of one of its parameters it bounds (#3405).</summary>
  internal static bool IsBounded(FunctionModel model, MemberExpression member)
    => model.Candidate.Bounded.Count > 0 && member is { Computed: false, Object: Identifier held, Property: Identifier { Name: var key } }
      && model.Bindings.GetValueOrDefault(held) is Variable { IsParameter: true } parameter && model.Candidate.Bounded.Contains((model.Parameters.IndexOf(parameter), key));

  /// <summary>The names of the function whose expressions are typed.</summary>
  public Binder Names => this._binders[this._scope!];

  /// <summary>
  /// Whether an expression calls a function of the file that reads or writes a variable of the module, directly or through the
  /// functions it calls by name (#2652) or the classes of the file it makes objects of (#3839).
  /// </summary>
  public bool CallsModuleReader(Node expression) {
    var seen = new HashSet<Candidate>();
    bool Reads(Candidate candidate) {
      if (!seen.Add(candidate))
        return false;

      var model = this.ModelOf(candidate);
      return model.Bindings.Values.OfType<Variable>().Any(variable => variable.IsGlobal) || Calls(model, (Node)candidate.Function);
    }

    // A new of a class of the file runs its constructor and those of the classes it derives from, which store the values of their
    // field declarations first and may call any of their methods (#3839).
    bool Makes(ClassModel type) => type.Lineage.Any(each => each.Constructor is { } constructor
      && (Reads(constructor) || each.Fields.Any(field => field.Start is { } start && Calls(this.ModelOf(constructor), start))) || each.Members.Any(Reads));

    bool Calls(FunctionModel model, Node node)
      => node is CallExpression call && this._binders[model].Callee(call.Callee) is { } callee && Reads(callee)
        || node is NewExpression creation && this._binders[model].ClassNamed(creation.Callee) is { } type && Makes(type)
        || node.ChildNodes.Any(child => Calls(model, child));
    return Calls(this._scope!, expression);
  }

  /// <summary>The source text of a node on one line.</summary>
  public string Text(Node node) => _whiteSpace.Replace(source[node.Start..node.End], " ");

  /// <summary>A diagnostic at the start of a node.</summary>
  public Diagnostic Diagnose(Node node, DiagnosticDescriptor descriptor, string message) {
    var start = node.Location.Start;
    return descriptor.At(message, path, start.Line, start.Column + 1);
  }

  /// <summary>What is known about a function; its signature is read and its body bound the first time it is asked for.</summary>
  public FunctionModel ModelOf(Candidate candidate) {
    if (this._models.TryGetValue(candidate, out var known))
      return known;

    var model = new FunctionModel(candidate);
    this._models[candidate] = model;
    this._binders[model] = this.BinderOf(model);
    model.Problem = this.ReadSignature(model);
    if (model.Problem is null) {
      this._binders[model].Bind();
      // A local JSDoc states an integer or an array of integers of starts as that place (#1416).
      foreach (var local in model.Locals.Where(local => local.Spelling is not null))
        if (this.Stating(JsDoc.Stated(local.Spelling!, this.Named)?.Admitting()) is { } stated && (stated.AdmitsWhole || stated.Element is { AdmitsWhole: true })) {
          local.Stated = stated;
          local.Type = JsType.Join(local.Type, stated);
          local.Reason = $"@type {{{local.Spelling}}}";
        } else if (JsDoc.Stated(local.Spelling!, this.Named) is { Kind: JsKind.Object, Class.IsTypedef: true } typedef) {
          // So does a typedef: the object literal it is given is an object of its class (#1409).
          local.Stated = typedef;
          local.Type = JsType.Join(local.Type, typedef);
          local.Reason = $"@type {{{local.Spelling}}}";
        }
    }

    // A generator returns its generator object, of the values it yields; a function without a return
    // returns nothing, which is known before any type is; one that returns a value and can also end
    // without one returns undefined there.
    if (candidate.Function.Generator)
      (model.Result, model.ResultEvidence) = (JsType.SequenceOf(JsType.Unknown), candidate.Anchor);
    else if (!model.Flows.Exists(flow => flow.Kind == FlowKind.Return))
      // A body that never ends but by throwing - the method a base class leaves to its derived ones - says nothing about the result (#1365).
      model.Result = candidate.Function.Body is FunctionBody never && !Completes.MayComplete(never.Body) ? JsType.Unknown : JsType.Undefined;
    else if (model.Problem is null && candidate.Function.Body is FunctionBody block && Completes.MayComplete(block.Body))
      model.Result = JsType.UndefinedValue;

    model.Returned = model.Result;
    return model;
  }

  /// <summary>Reads the parameters and what JSDoc states; returns why the function cannot be imported whatever its body is.</summary>
  private Diagnostic? ReadSignature(FunctionModel model) {
    var candidate = model.Candidate;
    var function = candidate.Function;
    Diagnostic Unsupported(Node node, string what) => this.Diagnose(node, JavaScriptFrontend.UnsupportedDescriptor, $"'{what}' is not supported yet");
    if (candidate.Problem is not null)
      return Unsupported(candidate.Anchor, candidate.Problem);

    if (this.AsyncProblem(candidate) is { } asynchronous)
      return asynchronous;

    if (function.Generator && this.GeneratorProblem(candidate) is { } generator)
      return generator;

    if (candidate.Name.Contains('$') && candidate.Alternatives is null)
      return Unsupported(candidate.Anchor, $"the name {candidate.Name}");

    foreach (var declared in function.Params) {
      // A default that is a literal is what a call that leaves the parameter out passes (#1365).
      var (parameter, defaultValue) = declared is AssignmentPattern { Left: Identifier left, Right: var right } && IsLiteral(right) ? ((Node)left, (Expression?)right) : (declared, null);
      // Any other default the function evaluates where the argument is undefined (#2422).
      var initializer = declared is AssignmentPattern { Left: Identifier computed, Right: var start } && !IsLiteral(start) ? start : null;
      if (initializer is not null)
        parameter = ((AssignmentPattern)declared).Left;
      if (parameter is not Identifier { Name: var name })
        return Unsupported(declared, declared is RestElement ? "a rest parameter" : "a destructured parameter");

      if (name.Contains('$'))
        return Unsupported(parameter, $"the name {name}");

      if (model.Parameters.Exists(earlier => earlier.Name == name))
        return Unsupported(parameter, $"a second parameter named {name}");

      // A specialisation takes its alternative of the union the comment states (#2744).
      var (stated, given) = candidate.Alternatives?.GetValueOrDefault(name) is { } alternative
        ? (true, JsDoc.Stated(alternative, this.Named))
        : JsDoc.ParameterType(candidate.Documentation, name, this.Named, declared is AssignmentPattern);
      var type = this.Stating(given);
      var isFunction = stated && type is null && JsDoc.StatesFunction(candidate.Documentation, name, this.Named);
      if (stated && type is null && !isFunction)
        return this.Diagnose(parameter, JavaScriptFrontend.MissingTypeDescriptor, $"parameter '{name}' of '{candidate.Name}' has no supported JSDoc type");

      var variable = new Variable(name, parameter, true) { Declared = type, Default = defaultValue, Computed = initializer, StatesFunction = isFunction };
      model.Parameters.Add(variable);
      model.Bindings[parameter] = variable;
    }

    model.DeclaredResult = JsDoc.ResultType(candidate.Documentation);
    model.StatedResult = this.Stating(JsDoc.StatedResult(candidate.Documentation, this.Named)) ?? this.SetterType(candidate);
    return null;
  }

  /// <summary>
  /// The type the setter of the same key states for its value, for a getter that states no result and returns nothing but
  /// <c>null</c> - the seed of a generator that cannot be read back (#2526): the getter of a property returns what its setter
  /// takes, of which null is a value. <see langword="null"/> for anything else.
  /// </summary>
  private JsType? SetterType(Candidate candidate) {
    if (candidate is not { Member: MemberKind.Getter, Class: { } owner, Function.Body: FunctionBody body }
        || owner.OwnMember(MemberKind.Setter, candidate.Key) is not { Function.Params: [Identifier value] } setter)
      return null;

    var returns = new List<ReturnStatement>();
    Lowering.Contains(body, node => {
      if (node is ReturnStatement result)
        returns.Add(result);

      return false;
    });
    return returns.Count > 0 && returns.TrueForAll(result => result.Argument is NullLiteral)
      && JsDoc.ParameterType(setter.Documentation, value.Name, this.Named) is (true, { Ir.IsNullable: true } stated) ? stated : null;
  }

  /// <summary>Whether an expression is a literal: a number, a string, a truth value or <c>null</c>, negated or not.</summary>
  internal static bool IsLiteral(Expression expression)
    => expression is NumericLiteral or StringLiteral or BooleanLiteral or NullLiteral or UnaryExpression { Operator: Acornima.Operator.UnaryNegation, Argument: NumericLiteral };

  /// <summary>
  /// Infers the types of the given functions and of every function they call. Afterwards the types
  /// are final and <see cref="Of"/> answers from what it has computed once.
  /// </summary>
  /// <param name="roots">The functions to import.</param>
  /// <param name="isPublic">Whether a function is visible outside the module.</param>
  /// <returns>The functions, the called ones after their callers.</returns>
  public List<FunctionModel> Solve(IEnumerable<Candidate> roots, System.Func<Candidate, bool> isPublic) {
    this.Shapes.Classes.IsTaken = this.Classes.ContainsKey;
    // A field JSDoc states the type of holds values of it, whatever else reaches it: null alone is then that reference absent.
    // A stated 64-bit integer is left to the values that reach it, and a BigInt only where none does (#1401).
    foreach (var field in this.Classes.Values.Distinct().SelectMany(owner => owner.Fields).Where(field => field.Stated is not null))
      if (JsDoc.Stated(field.Stated!, this.Named) is { } stated && stated.Ir is not null) {
        if (IsStatedLong(stated))
          this._statedLongs.Add((field.Variable, stated, false));
        else
          // A stated integer takes an exact integer, checked where it is stored (#1416).
          field.Variable.Type = JsType.Join(field.Variable.Type, this.Stating(stated.Admitting())!);

        field.Variable.Reason ??= $"@type {{{field.Stated}}}";
      }

    var models = new List<FunctionModel>();
    // A function an initializer calls is imported as well.
    var pending = new Queue<Candidate>(roots.Concat(this.Initializers.Callees));
    while (pending.TryDequeue(out var candidate)) {
      var model = this.ModelOf(candidate);
      if (models.Contains(model))
        continue;

      model.IsPublic = !candidate.IsNested && isPublic(candidate);
      models.Add(model);
      foreach (var callee in model.Callees.Concat(model.Nested.Values))
        pending.Enqueue(callee);

      // The class of a constructor function an object holds comes whole with the constructor that makes its objects (#2521).
      if (candidate is { Member: MemberKind.Constructor, Class: { Path: not null } made })
        foreach (var member in made.Members)
          pending.Enqueue(member);
    }

    // A parameter of an override that JSDoc states nothing for takes what it states for the method it overrides, or for one that
    // overrides it, as a result does (#1413): a call through the base class passes what the base states (#2757).
    foreach (var slot in this._slots ??= Inheritance.Slots(this.Classes.Values)) {
      var overrides = slot.Select(this.ModelOf).ToList();
      for (var index = 0; index < overrides.Min(model => model.Parameters.Count); ++index)
        if (overrides.Select(model => model.Parameters[index].Declared).FirstOrDefault(declared => declared is not null) is { } stated)
          foreach (var parameter in overrides.Select(model => model.Parameters[index]).Where(parameter => parameter.Declared is null && !parameter.StatesFunction))
            parameter.Declared = stated;
    }

    var called = this.Flowing(models).SelectMany(model => model.Flows).Where(flow => flow.Kind == FlowKind.Argument).Select(flow => flow.Callee).ToHashSet();
    called.UnionWith(this.GuardedCopies.Where(entry => called.Contains(entry.Key)).Select(entry => entry.Value));
    // A function no call of the file can pass anything: not called, no method, no function value, no nested function.
    var values = this.Flowing(models).SelectMany(model => model.FunctionValues.Values).ToHashSet();
    // The keys of the methods a call of the file passes an argument at a place, whatever class the types later say the object is.
    var passedToMethods = this.Flowing(models).SelectMany(model => model.Flows)
      .Where(flow => flow is { Kind: FlowKind.MethodArgument, Missing: false, Source: CallExpression { Callee: MemberExpression invoked } } && Binder.KeyOf((MemberExpression)((CallExpression)flow.Source!).Callee) is not null)
      .Select(flow => (Binder.KeyOf((MemberExpression)((CallExpression)flow.Source!).Callee)!, flow.Index)).ToHashSet();
    // A nested function is called through its values only: its parameters take what those calls pass.
    foreach (var model in models)
      foreach (var parameter in model.Parameters) {
        var external = !model.Candidate.IsNested && (model.IsPublic || !called.Contains(model.Candidate));
        this.Seed(model, parameter, external,
          model.Candidate.IsNested || model.Candidate.Class is not null || called.Contains(model.Candidate) || values.Contains(model.Candidate),
          called.Contains(model.Candidate) || model.Candidate is { Member: MemberKind.Method, IsStatic: false } && passedToMethods.Contains((model.Candidate.Key, model.Parameters.IndexOf(parameter))));
        // A caller from outside may leave out a parameter with a computed default (#2422).
        if (external && parameter.Computed is not null)
          this.Omitted(parameter);
      }

    do {
      for (var changed = true; changed;) {
        changed = false;
        foreach (var model in this.Flowing(models)) {
          this.Enter(model);
          foreach (var flow in model.Flows.Where(Reached))
            changed |= this.Apply(model, flow);
        }

        changed |= this.Unify();
        changed |= this.RecordFields();
      }
    } while (this.Promote([.. this.Flowing(models)]) || this.SettlePresentReads() || this.WidenStoredInto(this.Flowing(models)));

    this.SettleShapes();

    // A parameter with a computed default that every call leaves out enters as the default's type or undefined (#2422).
    foreach (var parameter in models.SelectMany(model => model.Parameters).Where(parameter => parameter.Computed is not null && parameter.Entry is { MayBeUndefined: true, Present.Kind: JsKind.Unknown or JsKind.Null }))
      parameter.Entry = JsType.Join(parameter.Type, JsType.UndefinedValue);

    // Nothing in the file says what array a parameter is that no call passes one to; calls that pass arrays of two kinds say two.
    foreach (var model in models)
      foreach (var parameter in model.Parameters.Where(parameter => parameter.IsArrayByCall && parameter.Entry.Kind != JsKind.Array))
        model.Problem ??= parameter.Entry.Kind == JsKind.Conflict
          ? this.Diagnose(parameter.EntryEvidence ?? parameter.Declaration, JavaScriptFrontend.MixedKindsDescriptor,
            $"'{parameter.Name}' holds both {parameter.Entry.Kinds.First} and {parameter.Entry.Kinds.Second}")
          : this.Diagnose(parameter.Declaration, JavaScriptFrontend.MissingTypeDescriptor,
            $"parameter '{parameter.Name}' of '{model.Candidate.Name}' is used as an array and needs a JSDoc type");

    // A parameter JSDoc states as a function holds the functions the calls of the file pass, and nothing else: where none
    // passes one, nothing makes a value of its type (#1408).
    foreach (var model in models)
      foreach (var parameter in model.Parameters.Where(parameter => parameter.StatesFunction && parameter.Entry.Kind != JsKind.Function))
        model.Problem ??= parameter.Entry.Kind == JsKind.Unknown
          ? this.Diagnose(parameter.Declaration, JavaScriptFrontend.MissingTypeDescriptor, $"parameter '{parameter.Name}' of '{model.Candidate.Name}' is a function that no call of the file passes")
          : this.Diagnose(parameter.EntryEvidence ?? parameter.Declaration, JavaScriptFrontend.MixedKindsDescriptor,
            parameter.Entry.Kind == JsKind.Conflict ? $"'{parameter.Name}' holds both {parameter.Entry.Kinds.First} and {parameter.Entry.Kinds.Second}" : $"'{parameter.Name}' holds {parameter.Entry.Describe()} where JSDoc states a function");

    return models;
  }

  /// <summary>
  /// The type a parameter starts with. JSDoc states a contract. Without it, a parameter whose callers
  /// are not all known is a double, unless the function reads it under <c>ToInt32</c> or
  /// <c>ToUint32</c> only, or re-assigns it coerced before anything else: then it is that integer.
  /// A parameter whose callers are all known starts with nothing and takes what they pass, and so
  /// does one that is used as an array: a double it cannot be, and what array it is only a call says.
  /// A stated <c>int64</c> or <c>uint64</c> that a call of the file may pass (<paramref name="passed"/>)
  /// starts with nothing as well: a Number where the calls pass Numbers, a <c>BigInt</c> where they pass
  /// BigInts or nothing (#1401); one no call of the file can pass is the <c>BigInt</c> it states.
  /// </summary>
  private void Seed(FunctionModel model, Variable parameter, bool external, bool passed, bool byCall) {
    // A parameter with a default holds that literal too; without JSDoc an exported one is of its kind (a number a double).
    if (parameter.Default is { } given) {
      var literal = given switch {
        NumericLiteral number => JsType.Literal(number.Value),
        UnaryExpression { Argument: NumericLiteral negated } => JsType.Literal(-negated.Value),
        StringLiteral => JsType.String,
        BooleanLiteral => JsType.Boolean,
        _ => JsType.Null
      };
      // A stated one whose default is null may be null, as a caller that leaves it out makes it (#2654).
      parameter.Type = parameter.Entry = parameter.Declared is { } stated ? (given is NullLiteral ? JsType.Join(stated, JsType.Null) : stated)
        : external ? (literal.Kind == JsKind.Number ? JsType.F64 : literal) : literal;
      parameter.Evidence = parameter.EntryEvidence = given;
      return;
    }

    if (parameter.Declared is { } declared) {
      parameter.Reason = $"@param {{{JsType.Spell(declared.Ir!)}}}";
      // A stated 64-bit integer that a call of the file may pass starts with nothing: those calls decide what it is (#1401).
      if (IsStatedLong(declared) && passed) {
        // One the function tests with Number.isInteger or Number.isSafeInteger is a Number: a BigInt fails the test (#2623).
        if (parameter.Uses.Exists(use => use.Use is CallExpression { Arguments: [Identifier] } test && this._binders[model].Builtin(test) is "Number.isInteger" or "Number.isSafeInteger")) {
          parameter.Type = parameter.Entry = JsType.F64;
          return;
        }

        this._statedLongs.Add((parameter, declared, true));
        return;
      }

      // A stated 64-bit integer no call of the file passes is the BigInt it states only because nothing decides it.
      if (IsStatedLong(declared))
        this._defaultedLongs.Add(parameter);

      parameter.IsBigIntOnly = declared is { IsInteger: true, IsAbsent: false, Enum: null } && parameter.Prologue is null && parameter.Uses.Count > 0
        && parameter.Uses.TrueForAll(use => use.Use is CallExpression { Arguments: [Identifier] } converted && this._binders[model].Builtin(converted) == "BigInt")
        && !model.Flows.Exists(flow => flow.Target == parameter && flow.Kind is FlowKind.Assign or FlowKind.Compound or FlowKind.Step);
      // A stated T[] that the function tests with Array.isArray is an Array, unless a call of the file passes another (#1374).
      parameter.Type = parameter.Entry = declared is { IsStated: true } && parameter.TestedAsArray is not null ? declared.ShapedAs(JsType.ArrayOf(declared.Element!, true))! : declared;
      // An integer the function only coerces to 32 bits - or adds or subtracts under such a coercion, or tests whether it is zero (#2384) - sees the low 32 bits of any integer. A 32-bit one takes the other
      // 32-bit integer wrapped; a narrower one of a function only the file calls is widened to the 32 bits the coercion sees,
      // while one called from outside keeps the contract it states.
      if (declared is { IsInteger: true, IsAbsent: false, Enum: null } && declared.Ir is { IsInteger: true, IsLong: false } stated
          && (parameter.Prologue is { Coercion: Coercion.Int32 or Coercion.Uint32 } || parameter.Prologue is null && parameter.Uses.Count > 0 && parameter.Uses.TrueForAll(use => use.Coercion is Coercion.Int32 or Coercion.Uint32 or Coercion.Modulo32 or Coercion.ModuloU32 || use.Use is Identifier tested && model.Tests.Contains(tested)))) {
        parameter.IsCoercedOnly = true;
        parameter.IsTested = parameter.Uses.Exists(use => use.Use is Identifier tested && model.Tests.Contains(tested));
        if (!external)
          parameter.Type = parameter.Entry = stated.IsSigned ? JsType.I32 : JsType.U32;
      }

      // One the function compares with null or undefined is one a caller may pass them as (#2818), each it tests for, as for one
      // JSDoc does not state (#1322): === null admits null, === undefined undefined and == both, which strict tests then tell
      // apart (#2864). A number or a truth value admits none where the function assigns the parameter - value = value !== undefined
      // ? value : 0 replaces the absent value, which the variable then never holds - or where a call of the file reaches it, whose
      // arguments say what it takes (special/rc2wrap.js's getRC2Cipher).
      // A string, an array or an object holds both as its one null, which the tests then test for (#2818).
      if (parameter.ComparedWithAbsent && !parameter.Type.IsAbsent && parameter.Type.Ir is { IsNullable: false }
          && !passed && !model.Flows.Exists(flow => flow.Target == parameter && flow.Kind is FlowKind.Assign or FlowKind.Compound or FlowKind.Step)) {
        if (parameter.ComparedWithNull)
          parameter.Type = parameter.Entry = JsType.Join(parameter.Type, JsType.Null);
        if (parameter.ComparedWithUndefined)
          parameter.Type = parameter.Entry = JsType.Join(parameter.Type, JsType.UndefinedValue);
      }

      return;
    }

    // A function JSDoc states is one of the values the calls of the file pass, those of a method as well (#1408).
    if (parameter.StatesFunction)
      return;

    // A parameter only a string can be is one: it calls a method only strings have, or a for...of goes over it.
    if (external && parameter.UsedAsString is { } text) {
      parameter.Type = parameter.Entry = JsType.String;
      parameter.Evidence = parameter.EntryEvidence = text;
      return;
    }

    // An array has no type of its own to start with: it takes the type of the arrays the file passes.
    parameter.IsArrayByCall = external && parameter.UsedAsArray is not null;
    // A parameter of a method of the file that a call of the file may pass, of which a method no Number has is called, takes what
    // those calls pass (#2617).
    if (!external || parameter.IsArrayByCall || (passed && model.Candidate.Class is not null && !model.IsPublic && parameter.CalledAsObject is not null))
      return;

    // A parameter of a method a call of the file passes that the method only stores into fields takes what those calls pass, and
    // the other uses of the fields decide the rest (ADR 0300): nothing makes it a double.
    if (byCall && model.Candidate.Class is not null && StoredOnly(model, parameter)) {
      parameter.IsStoredByCall = true;
      this._storedByCall.Add(parameter);
      return;
    }

    var coerced = parameter.Prologue ?? (parameter.Uses.Count > 0 && parameter.Uses.TrueForAll(use => use.Coercion is not (Coercion.None or Coercion.Modulo32 or Coercion.ModuloU32))
      ? (parameter.Uses.TrueForAll(use => use.Coercion == Coercion.Uint32) ? Coercion.Uint32 : Coercion.Int32, parameter.Uses[0].Use)
      : null);
    if (coerced is { } integer) {
      parameter.Type = parameter.Entry = integer.Coercion == Coercion.Uint32 ? JsType.U32 : JsType.I32;
      parameter.Evidence = parameter.EntryEvidence = integer.Use;
      parameter.IsIntegerByUse = true;
    } else {
      parameter.Type = parameter.Entry = JsType.F64;
      parameter.Reason = "no JSDoc type";
    }

    // A parameter the function compares with null or undefined is one a caller may pass them as (#1322).
    if (parameter.ComparedWithNull)
      parameter.Type = parameter.Entry = JsType.Join(parameter.Type, JsType.Null);

    if (parameter.ComparedWithUndefined)
      parameter.Type = parameter.Entry = JsType.Join(parameter.Type, JsType.UndefinedValue);
  }

  /// <summary>Whether the function reads a parameter only as the value an assignment stores into a field, <c>this.d = k</c>, or as an argument it passes on to a function of the file, <c>super(k)</c>.</summary>
  private static bool StoredOnly(FunctionModel model, Variable parameter)
    => parameter.Uses.Count > 0 && parameter.Uses.TrueForAll(use => use is { Coercion: Coercion.None, Use: Identifier read }
      && model.Flows.Exists(flow => flow is { Kind: FlowKind.FieldStore, Node: AssignmentExpression { Right: var stored } } && ReferenceEquals(stored, read)
        || flow.Kind == FlowKind.Argument && ReferenceEquals(flow.Node, read)));

  /// <summary>
  /// Whether a flow may run: one behind an <c>Array.isArray</c> whose variable's type decides the test against its branch does not
  /// (#2650), as the lowering leaves that branch out. Types only widen, so a branch skipped while the variable is decided is taken
  /// up once it no longer is.
  /// </summary>
  private static bool Reached(Flow flow) => flow.Guards.All(Reached);

  /// <summary>
  /// Whether a branch a guard sets may run: unless the type the inference gives its variable - the join of what its callers pass, or
  /// for a function nobody of the file calls the type it is translated with, which its signature enforces - decides the test
  /// against it; an &amp;&amp; or || where all or any of its parts may.
  /// </summary>
  private static bool Reached(KindGuard guard) {
    if (guard.Parts is { } parts)
      return guard.All ? parts.All(Reached) : parts.Any(Reached);

    var type = guard.Tested.Type;
    var decided = guard.Truth ? Truthy(type)
      : guard.Typeof is null ? IsArray(type)
      : (guard.Member is null ? Typeof(type) : TypeofLength(type)) is { } kind ? kind == guard.Typeof : null;
    return decided != !guard.Holds;
  }

  /// <summary>The truth of a value of a type (ECMA-262 §7.1.2, ToBoolean): true of an array, an object, a Map, a Set or a function no absent value reaches; <see langword="null"/> where the type does not decide it.</summary>
  internal static bool? Truthy(JsType type)
    => type is { MayBeNull: false, MayBeUndefined: false, Kind: JsKind.Array or JsKind.Record or JsKind.Object or JsKind.Map or JsKind.Set or JsKind.Function } ? true : null;

  /// <summary>What <c>typeof</c> says of the <c>length</c> of a value of a type: <c>number</c> of an array or a string no absent value reaches; <see langword="null"/> where the type does not decide it.</summary>
  internal static string? TypeofLength(JsType type)
    => type is { MayBeNull: false, MayBeUndefined: false, Kind: JsKind.Array or JsKind.String } ? "number" : null;

  /// <summary>
  /// What <c>typeof</c> says of a value of a type (ECMA-262 §13.5.3): <c>object</c> of an array - an Array, a typed array or either - an
  /// object, a Map or a Set, which <c>null</c> is as well, and the kind of a number, a string, a boolean, a BigInt or a function no absent value reaches; <see langword="null"/> where
  /// the type does not decide it.
  /// </summary>
  internal static string? Typeof(JsType type) => type switch {
    { MayBeUndefined: true } => null,
    { Kind: JsKind.Array or JsKind.Record or JsKind.Object or JsKind.Map or JsKind.Set } => "object",
    { MayBeNull: true } => null,
    { Kind: JsKind.Number } => "number",
    { Kind: JsKind.String } => "string",
    { Kind: JsKind.Boolean } => "boolean",
    { Kind: JsKind.BigInt } => "bigint",
    { Kind: JsKind.Function } => "function",
    _ => null
  };

  /// <summary>What <c>Array.isArray</c> of a value of a type is: true of an <c>Array</c> no absent value reaches, false of a number, a string, a boolean or a BigInt; <see langword="null"/> where the type does not decide it.</summary>
  internal static bool? IsArray(JsType type) => type switch {
    { IsMixed: true } => null,
    { Kind: JsKind.Array, IsPlain: true, IsAbsent: false } => true,
    { Kind: JsKind.Number or JsKind.String or JsKind.Boolean or JsKind.BigInt } => false,
    _ => null
  };

  /// <summary>Lets the value of one flow reach its place; says whether the type of the place changed.</summary>
  private bool Apply(FunctionModel model, Flow flow) {
    switch (flow.Kind) {
      case FlowKind.Assign:
        // A const read only as a condition holds the truth of its value (#2930).
        var assigned = this.IsTruth(flow.Target!) ? JsType.Boolean : this.Of(flow.Node);
        return this.Reach(flow.Target!, Fresh(flow.Target!.Stated, flow.Node, assigned), flow.Node) | this.Alias(model, flow.Node, flow.Target!.Type);
      case FlowKind.Grow:
        return this.Grow(model, flow);
      case FlowKind.FieldGrow:
        var member = (MemberExpression)flow.Source!;
        return this.FieldsOf(member).Aggregate(false, (changed, grown) => changed | this.Grow(model, flow with { Kind = FlowKind.Grow, Target = grown.Variable }));
      case FlowKind.ElementGrow:
        return this.ElementGrow(model, flow);
      case FlowKind.Entry:
        return this.Entry(flow);
      // The counter of a for loop stepped by += or -= of a literal stays a 32-bit integer as one stepped by ++ does (#3196).
      // It waits for a bound without a type as well (#3844).
      case FlowKind.Compound when this.Waits(model, (AssignmentExpression)flow.Node):
        return false;
      case FlowKind.Compound when this.Counts(model, (AssignmentExpression)flow.Node):
        return this.Reach(flow.Target!, JsType.I32, flow.Node);
      case FlowKind.Compound:
        return this.Reach(flow.Target!, this.Combined((AssignmentExpression)flow.Node), flow.Node);
      // ++ of a local JSDoc states an integer is the exact integer one past it, which the local takes checked, as it takes x += 1 (#2394).
      // A step past the range a hint states goes on to 2^53, where adding 1 rounds back, rather than one integer a round (#2569).
      case FlowKind.Step when flow.Target!.Stated is { IsInteger: true, Ir: { } statedType } && flow.Target.Type is { IsExactInteger: true, Low: var low, High: var high }:
        return this.Reach(flow.Target, JsType.Whole(low - 1 < IrOperators.Minimum(statedType) ? -Safe : low - 1, high + 1 > IrOperators.Maximum(statedType) ? Safe : high + 1, false), flow.Node);
      // The counter of a for loop whose start and bound are 32-bit integers is one: the test holds before every step (#2398).
      // A counter whose bound has no type yet waits for it rather than become a double for good: types only widen (#3844).
      case FlowKind.Step when this.Waits(model, (UpdateExpression)flow.Node):
        return false;
      case FlowKind.Step when this.Counts(model, (UpdateExpression)flow.Node):
        return this.Reach(flow.Target!, JsType.I32, flow.Node);
      case FlowKind.Step:
        return this.Reach(flow.Target!, Stepped(flow.Target!.Type), flow.Node);
      case FlowKind.Store:
        var store = (AssignmentExpression)flow.Node;
        // An array stored as an element of an array of wider arrays widens where it comes from, as one assigned to a place does (#2438).
        return flow.Target!.Type is { Kind: JsKind.Array, IsPlain: true } stored
          && ((stored.Element is { Kind: JsKind.Array } inner && Binder.Compound(store.Operator) is null && this.Alias(model, store.Right, inner))
            | this.Reach(flow.Target, JsType.ArrayOf(Binder.Compound(store.Operator) is null ? this.Of(store.Right) : this.Combined(store), true), flow.Node)
            | (flow.Target.Type is { IsGrowable: false } fixedArray && !Bounds.Inside(model, flow.Target, store) && this.Reach(flow.Target, fixedArray.Grown, flow.Node))
            | this.Holes(model, flow.Target, store));
      // An element stored into the Array a field holds joins its elements as one stored into a variable's does (#2438).
      case FlowKind.FieldElement:
        var held = (MemberExpression)flow.Source!;
        return this.FieldsOf(held).Aggregate(false, (changed, array) => changed
          | (this.Apply(model, flow with { Kind = FlowKind.Store, Target = array.Variable })
            | (array.Variable.Type is { Kind: JsKind.Array, IsPlain: true, IsGrowable: false } fixedField && !this.Inside(model, array, (AssignmentExpression)flow.Node, held)
              && this.Reach(array.Variable, fixedField.Grown, flow.Node))
            | this.Holes(model, array, (AssignmentExpression)flow.Node, held)));
      case FlowKind.Fill:
        var fill = (CallExpression)flow.Node;
        return flow.Target!.Type is { Kind: JsKind.Array, IsPlain: true }
          && this.Reach(flow.Target, JsType.ArrayOf(this.Of(fill.Arguments[0]), true), flow.Node);
      case FlowKind.StepElement:
        return flow.Target!.Type is { Kind: JsKind.Array, IsPlain: true } stepped
          && this.Reach(flow.Target, JsType.ArrayOf(Stepped(stepped.Element!), true), flow.Node);
      // An element of a field's array that is a BigInt or a Number holds what the step of either leaves (#4394).
      case FlowKind.FieldStepElement:
        return this.FieldsOf((MemberExpression)flow.Source!).Aggregate(false, (changed, stepping) => changed
          | (stepping.Variable.Type is { Kind: JsKind.Array, IsPlain: true, Element: { IsBigOrNumber: true } either } && this.Reach(stepping.Variable, JsType.ArrayOf(Stepped(either), true), flow.Node)));
      case FlowKind.Return:
        var argument = Returned(flow);
        var given = argument is null ? JsType.UndefinedValue : this.Of(argument);
        model.Returned = JsType.Join(model.Returned, given);
        var result = JsType.Join(model.Result, given);
        // A returned variable is the list the result is (#1328), of the integers JSDoc states where its whole doubles fit them (#1413).
        var aliased = argument is not null && (this.Alias(model, argument, result) | this.Fit(model, argument, model.StatedResult));
        if (result == model.Result)
          return aliased;

        if (Decides(model.Result, result))
          model.ResultEvidence = argument ?? flow.Node;

        model.Result = result;
        this._known.Clear();
        return true;
      case FlowKind.Field:
        var key = ((Identifier)((Property)flow.Node).Key).Name;
        return this.Of(flow.Source!).Shape?.TypeOf(key) is { } value && this.Reach(flow.Target!, value, flow.Node);
      case FlowKind.FieldStore or FlowKind.FieldStep or FlowKind.MethodArgument:
        return this.ApplyMember(model, flow);
      case FlowKind.Delete:
        return this.Deleted(flow);
      case FlowKind.Invoke:
        return this.Invoke(model, (CallExpression)flow.Node);
      case FlowKind.Yield:
        return this.Yielded(model, flow);
      case FlowKind.KeyedStore:
        return this.KeyedStore(flow);
      default:
        // A call of a static method of a class reaches the specialisation of the kind it passes (#2744).
        var reached = flow.Source is CallExpression invoked ? this.Specialised(flow.Callee!, invoked) : flow.Callee!;
        var called = this.ModelOf(reached).Parameters.ElementAtOrDefault(flow.Index);
        if (called is { Computed: not null } && flow.Missing)
          return this.Omitted(called);

        // A stated 64-bit integer that only a BigInt nothing decided is passed is undecided as well (#2755).
        if (called is { Declared: { } long64 } && IsStatedLong(long64) && this.Defaulted(flow.Node) && this._defaultedLongs.Add(called)) {
          this._known.Clear();
          return true;
        }

        return (called is { Declared: null } parameter && this.Pass(parameter, flow.Missing ? JsType.UndefinedValue : this.Of(flow.Node), flow.Node))
          | (called is { Declared: not null } && !flow.Missing && this.Stated(model, this.ModelOf(reached), this.ModelOf(flow.Callee!), called, flow.Node))
          // A view passed for an array of its own is copied where the callee only reads it, or calls a copy for views: no alias (#2839).
          | (called is { Declared: null } && !flow.Missing && !this.IsCopiedPerArray(this.ModelOf(reached), called) && !(this.Of(flow.Node).IsView && !called.Type.IsView)
            && this.Alias(model, flow.Node, called.Type))
          | (called is { Declared: not null } absent && flow.Missing && this.LeftOut(this.ModelOf(flow.Callee!), absent))
          | (called is { Declared: null } && !flow.Missing && this.Overrun(model, flow.Node, this.ModelOf(flow.Callee!), called))
          | (called is { Type: { IsView: true, IsMemory: true } } && !flow.Missing && this.Kept(model, flow.Node))
          | (this.GuardedCopies.TryGetValue(reached, out var guardedCopy) && this.ModelOf(guardedCopy).Parameters.ElementAtOrDefault(flow.Index) is { } taken
            && !IsStatedInt32(taken) && this.Apply(model, flow with { Callee = guardedCopy }));
    }
  }

  /// <summary>Whether JSDoc states a parameter int32, which the int32 copy of its function takes as stated (#3410, #3881).</summary>
  internal static bool IsStatedInt32(Variable parameter)
    => parameter.Declared is { Kind: JsKind.Number, IsInteger: true, Enum: null } declared && declared.Ir == IrType.I32;

  /// <summary>Whether a function stores a parameter, or a part of it, into a field of an object.</summary>
  private static bool KeptInField(FunctionModel model, Variable parameter)
    => model.Flows.Exists(flow => flow is { Kind: FlowKind.FieldStore, Node: AssignmentExpression { Right: var stored } } && Origin(stored) is Identifier read
      && model.Bindings.GetValueOrDefault(read) == parameter);

  /// <summary>
  /// A view a variable holds and passes to a parameter a field keeps is that memory where it is made as well (#2851): the span it
  /// would be could be of the stack, and a memory made again of a span could not say what it views.
  /// </summary>
  private bool Kept(FunctionModel model, Node argument)
    => argument is Expression given && Origin(given) is Identifier read && model.Bindings.GetValueOrDefault(read) is Variable { Type: { IsView: true, IsMemory: false } } source
      && this.Reach(source, source.Type.Stored(), argument);

  /// <summary>
  /// Lets an argument a call passes reach a parameter JSDoc states, a contract or a hint: the shape of a stated type, an integer
  /// hint widened, a list for an Array (#2637), a general object, the argument aliased to the parameter, an absence the parameter
  /// takes. A call of a function of the file and a call of a nested function through its value take the same rules (#2916), but
  /// for the absent values a call through a value passes, which <paramref name="direct"/> leaves to <see cref="Nulled"/>. Says
  /// whether a type changed.
  /// </summary>
  private bool Stated(FunctionModel model, FunctionModel reached, FunctionModel callee, Variable called, Node argument, bool direct = true)
    => (called is { Declared.IsStated: true } && this.Shape(called, this.Of(argument), argument))
      // A view passed for a typed array JSDoc states is the view the parameter is, as for a stated T[], and a typed array passed beside
      // it the typed array, which the copies tell apart (#2839).
      | (called is { Declared: { IsStated: false, Kind: JsKind.Array, IsGrowable: false, IsView: false, IsPlain: false } }
        && this.Of(argument) is { Kind: JsKind.Array, IsGrowable: false, IsPlain: false } typed && this.Shape(called, typed, argument))
      | this.Hint(called, this.Of(argument))
      | (called is { Declared: { Kind: JsKind.Array, IsStated: false } } && this.Listed(called, this.Of(argument)))
      | (called is { Declared: { Kind: JsKind.Array, IsStated: false } } && this.NullArray(called, this.Of(argument)))
      | (called is { Declared: { Kind: JsKind.Array, IsStated: false } } && this.Emptied(called, this.Of(argument)))
      | (called is { Declared.Kind: JsKind.Object or JsKind.Array } && this.Generalized(called, this.Of(argument)))
      // A view passed for an array of its own is copied where the callee only reads it, or calls a copy for views: no alias (#2839).
      | (!this.IsCopiedPerArray(reached, called) && !(this.Of(argument).IsView && !called.Type.IsView) && this.Alias(model, argument, called.Type))
      // A call through a function value leaves the absent values to Nulled, which tells null from undefined (#2936).
      | (direct && !callee.IsPublic && this.Absent(called, this.Of(argument)))
      | this.Nulled(called, this.Of(argument))
      | this.Overrun(model, argument, callee, called);

  /// <summary>
  /// An Array the caller makes and passes to a function that writes the parameter past the length the caller made it with (#2576):
  /// JavaScript grows it, so the caller's variable is a list, and the parameter takes it. A write the function bounds - by a literal
  /// below the length, or a loop up to the parameter's own length - is inside, as one into an Array the function makes (#2431).
  /// Says whether a type changed.
  /// </summary>
  private bool Overrun(FunctionModel model, Node argument, FunctionModel callee, Variable parameter) {
    if (argument is not Identifier name || model.Bindings.GetValueOrDefault(name) is not Variable { IsParameter: false, Type: { Kind: JsKind.Array, IsPlain: true, IsGrowable: false } fixedArray } local)
      return false;

    var made = model.Flows.Where(flow => flow.Kind == FlowKind.Assign && flow.Target == local).Select(flow => flow.Node).ToList();
    if (made.Count == 0 || !made.TrueForAll(node => node is ArrayExpression or NewExpression { Callee: Identifier { Name: "Array" } }))
      return false;

    bool IsParameter(Expression read) => read is Identifier reader && callee.Bindings.GetValueOrDefault(reader) == parameter;
    var past = callee.Flows.Exists(flow => flow.Kind == FlowKind.Store && flow.Target == parameter
      && flow.Node is AssignmentExpression { Left: MemberExpression { Computed: true, Object: var into } } store && IsParameter(into)
      && !Bounds.Inside(callee, made, store, IsParameter));
    return past && this.Reach(local, fixedArray.Grown, argument);
  }

  /// <summary>
  /// A list a call of the file passes where JSDoc states an Array of strings, objects or arrays (#2637): JavaScript passes the one
  /// Array, which may grow, so the parameter is the list. The Arrays other calls pass become lists in turn, as an Array that reaches
  /// a list does (#2372). Says whether a type changed.
  /// </summary>
  private bool Listed(Variable parameter, JsType argument) {
    if (argument is not { Kind: JsKind.Array, IsPlain: true, IsGrowable: true, IsView: false }
        || parameter.Entry is not { Kind: JsKind.Array, IsPlain: true, IsView: false } entry
        || parameter.Type is not { Kind: JsKind.Array, IsPlain: true, IsView: false } type
        || JsType.Join(entry.Element!, argument.Element!).Kind == JsKind.Conflict)
      return false;

    // The holes of the list passed are holes of the parameter's, which its tests for undefined see (#3952).
    var holed = argument.Element!.IsHole && !entry.Element!.IsHole;
    if (!holed && (entry.IsGrowable || type.IsGrowable))
      return false;

    parameter.Entry = holed ? entry.WithHoles : entry.Grown;
    parameter.Type = holed ? type.WithHoles : type.Grown;
    this._known.Clear();
    return true;
  }

  /// <summary>
  /// An Array with null or undefined among its strings, objects or arrays that a call of the file passes where JSDoc states an Array of
  /// them (#4964): the stated elements are a hint, and the tests of the function for an absent element see it. Says whether a type changed.
  /// </summary>
  private bool Emptied(Variable parameter, JsType argument) {
    if (WithAbsences(parameter.Entry, argument) is not { } entry)
      return false;

    parameter.Entry = entry;
    parameter.Type = WithAbsences(parameter.Type, argument) ?? parameter.Type;
    this._known.Clear();
    return true;
  }

  /// <summary>
  /// A number a call of the file passes where JSDoc states an integer parameter whose type holds not every value of it (ADR 0300,
  /// #2450): the stated type is a hint, so the parameter holds what the calls pass - acorn.js hands 32-bit words to <c>_maj8</c>,
  /// which states bytes and masks them itself. JavaScript passes any Number as it is. A caller from outside passes what the
  /// stated type holds, which the wider parameter holds as well. With <see cref="Contracts"/> the stated type is checked instead.
  /// </summary>
  private bool Hint(Variable parameter, JsType argument) {
    if (this.Contracts || parameter.Declared is not { Kind: JsKind.Number, IsInteger: true, Enum: null, Ir.IsLong: false } || parameter.IsBigIntOnly
        || argument is not { Kind: JsKind.Number, IsAbsent: false, Enum: null } || parameter.Entry.Kind != JsKind.Number)
      return false;

    // One the function only coerces to 32 bits sees the low 32 bits of whatever comes, as one only the file calls does.
    var widened = parameter.IsCoercedOnly ? (parameter.Declared.Ir!.IsSigned ? JsType.I32 : JsType.U32) : JsType.Join(parameter.Entry.Read, argument.Read);
    if (widened == parameter.Entry.Read || argument.IsExactInteger && argument.Within(parameter.Entry.Ir!))
      return false;

    // A null or an undefined another call passes stays one the parameter takes (#2396, #2407).
    if (parameter.Entry.MayBeNull)
      widened = JsType.Join(widened, JsType.Null);
    if (parameter.Entry.MayBeUndefined)
      widened = JsType.Join(widened, JsType.UndefinedValue);
    if (widened == parameter.Entry)
      return false;
    parameter.Type = parameter.Entry = widened;
    parameter.Reason = $"@param {{{JsType.Spell(parameter.Declared.Ir!)}}} as a hint, widened to what the calls of the file pass";
    this._known.Clear();
    return true;
  }

  /// <summary>
  /// A parameter JSDoc states that a call of the file leaves out (#2407): undefined reaches it, as JavaScript
  /// passes, and it is the stated type or undefined from then on. A function called from outside keeps the
  /// contract it states.
  /// </summary>
  /// <summary>
  /// A parameter with a computed default that a call leaves out (#2422): undefined enters it, which the body
  /// never sees, as the default replaces it first. Says whether the entry changed.
  /// </summary>
  private bool Omitted(Variable parameter) {
    if (parameter.Entry.MayBeUndefined)
      return false;

    parameter.Entry = JsType.Join(parameter.Entry, JsType.UndefinedValue);
    parameter.EntryEvidence ??= parameter.Declaration;
    this._known.Clear();
    return true;
  }

  /// <summary>
  /// A shaped array of the elements the argument's are where those are wider numbers, at any depth of arrays of arrays
  /// (#2428, #2431): JavaScript stores any Number in an Array, so the stated elements are a hint.
  /// </summary>
  private static JsType Fitted(JsType shaped, JsType argument) {
    if (shaped is not { Kind: JsKind.Array, IsPlain: true, Element: { } element } || argument is not { Kind: JsKind.Array, Element: { } given })
      return shaped;

    // So does one of BigInts wider than the 64 bits JSDoc states (#2628), as one of 64-bit BigInts that reaches a place of any does (#2527).
    var fitted = element.Kind == given.Kind && element.Kind is JsKind.Number or JsKind.BigInt ? JsType.Join(element, given) : Fitted(element, given);
    // The holes of a list of arrays passed are holes of the parameter's, which its tests for undefined see (#3952).
    if (given.IsHole && !fitted.IsHole)
      fitted = JsType.Holed(fitted);

    return fitted == element ? shaped : shaped.IsGrowable ? JsType.ListOf(fitted) : JsType.ArrayOf(fitted, true);
  }

  /// <summary>
  /// A parameter JSDoc states a string or an object of, of a function the file alone calls, takes the absent values an argument may
  /// be besides the stated type, as it takes the undefined of a missing argument (#2407, #2505): a test of the parameter for null or
  /// undefined then sees them, where the IR's null of the type holds them. An array takes null where JSDoc's array types admit it
  /// (<see cref="Shape"/>); a number keeps the stated type, which the call converts the argument to, unless the function tests it for
  /// an absent value.
  /// </summary>
  private bool Absent(Variable parameter, JsType argument) {
    // A number or a truth value the function tests for null or undefined takes them as well, which its tests tell apart (#2864).
    if (!argument.IsAbsent || parameter.Declared!.Kind is not (JsKind.String or JsKind.Object) && !(parameter.ComparedWithAbsent && parameter.Declared.Kind is JsKind.Number or JsKind.Boolean)
        || (!argument.MayBeNull || parameter.Entry.MayBeNull) && (!argument.MayBeUndefined || parameter.Entry.MayBeUndefined))
      return false;

    var absence = argument.MayBeNull && argument.MayBeUndefined ? JsType.Join(JsType.Null, JsType.UndefinedValue) : argument.MayBeNull ? JsType.Null : JsType.UndefinedValue;
    // A string both reach is a variant, which holds either already (#2029).
    var entry = JsType.Join(parameter.Entry, absence);
    if (entry == parameter.Entry)
      return false;

    parameter.Type = parameter.Entry = entry;
    this._known.Clear();
    return true;
  }

  /// <summary>
  /// An optional parameter, <c>[name]</c>, is its stated type or undefined (#2936). A null an argument may be is one more absent value
  /// of it, also where the function is called from outside, so that what tells null from undefined sees both. Says whether a type
  /// changed.
  /// </summary>
  private bool Nulled(Variable parameter, JsType argument) {
    if (parameter.Declared is not { MayBeUndefined: true } || !argument.MayBeNull || parameter.Entry.MayBeNull || parameter.Entry.Kind == JsKind.Conflict)
      return false;

    parameter.Entry = parameter.Entry.OrNull();
    parameter.Type = parameter.Type.Kind == JsKind.Conflict ? parameter.Type : parameter.Type.OrNull();
    this._known.Clear();
    return true;
  }

  /// <summary>
  /// A parameter JSDoc states a class of, which a call of the file passes an object of a class above (#2824): JavaScript has no
  /// casts and uses the object as it is, so the parameter holds the class above. A member only the class below has is read through
  /// a cast at that member (#2619, #2437), which traps where JavaScript throws, and nowhere earlier. So do the elements of an Array
  /// JSDoc states, and those of its rows (#4156).
  /// </summary>
  private bool Generalized(Variable parameter, JsType argument) {
    if (Above(parameter.Entry, argument) is not { } general)
      return false;

    parameter.Type = parameter.Entry = general;
    parameter.Reason = $"@param {{{JsType.Spell(parameter.Declared!.Ir!)}}} as a hint, widened to the class the calls of the file pass";
    this._known.Clear();
    return true;
  }

  /// <summary>
  /// A type with the class of its objects - its own, or that of the elements of an Array at any depth - given way to the class above
  /// another has in the same place (#4156); <see langword="null"/> where the other has none.
  /// </summary>
  private static JsType? Above(JsType stated, JsType given) {
    if (stated is { Kind: JsKind.Object, Class: { } special } && given is { Kind: JsKind.Object, Class: { } general })
      return special != general && special.Lineage.Contains(general) ? JsType.Join(stated, given) : null;

    return stated is { Kind: JsKind.Array, IsPlain: true, IsView: false, Element: { } element } && given is { Kind: JsKind.Array, IsPlain: true, IsView: false, Element: { } held }
      && Above(element, held) is { } above ? stated.Holding(above) : null;
  }

  /// <summary>
  /// A stated parameter a call of the file leaves out: undefined reaches it (#2407). A function called from outside keeps the contract
  /// it states, so only a function of the file's top level without a default there takes it, and it does so in the copies the lowering
  /// makes for the calls that leave it out (#2828); anything else stays refused.
  /// </summary>
  private bool LeftOut(FunctionModel callee, Variable parameter) {
    if (callee.IsPublic) {
      if (callee.Candidate is not { Class: null, IsNested: false } || parameter.Default is not null || parameter.Computed is not null)
        return false;

      parameter.IsLeftOutByFile = true;
    }

    parameter.IsLeftOut = true;
    return this.Absent(parameter);
  }

  private bool Absent(Variable parameter) {
    // A string null reaches as well is a variant, which holds undefined already (#2029).
    var entry = JsType.Join(parameter.Entry, JsType.UndefinedValue);
    if (parameter.Entry.MayBeUndefined || entry == parameter.Entry)
      return false;

    parameter.Type = parameter.Entry = entry;
    this._known.Clear();
    return true;
  }

  /// <summary>
  /// A null passed where JSDoc states an array is the absent reference, which JSDoc's array types admit unless they say <c>!</c>
  /// (#2396): for a stated <c>T[]</c> and for a typed array alike, a null or an array that may be null (#4004), so that the truth of
  /// the parameter keeps the branch for null (#2912). Says whether the type changed.
  /// </summary>
  private bool NullArray(Variable parameter, JsType argument) {
    if (argument is not { Kind: JsKind.Null or JsKind.Array, MayBeNull: true } || parameter.Declared!.Kind != JsKind.Array || parameter.Entry.MayBeNull)
      return false;

    // A parameter whose calls pass arrays of two kinds is a conflict, which null leaves as it is: no change, or the inference never ends.
    var entry = JsType.Join(parameter.Entry, JsType.Null);
    if (entry == parameter.Entry)
      return false;

    parameter.Type = parameter.Entry = entry;
    this._known.Clear();
    return true;
  }

  /// <summary>
  /// Lets an argument decide which array a parameter JSDoc states as <c>T[]</c> is (#1374): an
  /// <c>Array</c>, a list or a typed array of the stated elements, as the calls of the file pass it;
  /// calls of two kinds make a conflict, which the lowering refuses. The elements stay the stated ones.
  /// </summary>
  private bool Shape(Variable parameter, JsType argument, Node node) {
    if (argument.Kind == JsKind.Null && this.NullArray(parameter, argument))
      return true;

    if (parameter.Declared!.ShapedAs(argument) is not { } shaped)
      return false;

    // A function called from outside keeps the array it states: the calls that pass a view call a copy of it for views (#2839).
    // A constructor has no copy: one that keeps the parameter in a field keeps the memory of what it is given, a typed array the
    // memory of all of it (#2851).
    if (shaped.IsView && this._binders.Keys.FirstOrDefault(model => model.Parameters.Contains(parameter)) is { IsPublic: true } outside && !KeptInField(outside, parameter))
      return false;

    // An Array or a list of wider numbers than JSDoc states is that array, which holds what it holds: the stated elements are a hint (ADR 0300, #2428).
    shaped = Fitted(shaped, argument);

    // A list passed is the list the parameter is: where its elements fit the stated ones, it holds the stated elements.
    var stated = parameter.Declared.Element!;
    if (argument.IsGrowable && node is Identifier name && this._scope?.Bindings.GetValueOrDefault(name) is Variable { Type.IsGrowable: true } list
        && JsType.Join(argument.Element!, stated) is var element && element.Ir == stated.Ir && element != argument.Element
        && this.Reach(list, JsType.ListOf(element), node))
      return true;

    var entry = parameter.IsShaped ? JsType.Join(parameter.Entry, shaped) : shaped;
    // A list and a typed array of numbers that reach a parameter the function only reads: the list of the elements of both,
    // into which a typed array passed is copied - nobody writes the copy, so nobody sees it is one (#2431).
    if (entry.Kind == JsKind.Conflict && parameter.IsShaped && Copyable(parameter.Entry, shaped)
        && this._binders.Keys.FirstOrDefault(model => model.Parameters.Contains(parameter)) is { } owner
        && this.OnlyRead(owner, parameter, IsOfBytesOrWords(parameter.Entry) || IsOfBytesOrWords(shaped))) {
      entry = JsType.MixedListOf(JsType.Join(parameter.Entry.Element!, shaped.Element!));
      parameter.IsCopiedIn = true;
    }

    // A null passed before stays one the parameter takes (#2396), as does a null the argument may be (#2427), and so does an argument a call left out (#2407)
    // or one that may be undefined, a parameter a caller's caller left out (#2521).
    if ((parameter.Entry.MayBeNull || argument.MayBeNull) && !entry.MayBeNull)
      entry = JsType.Join(entry, JsType.Null);
    if ((parameter.Entry.MayBeUndefined || argument.MayBeUndefined) && !entry.MayBeUndefined)
      entry = JsType.Join(entry, JsType.UndefinedValue);

    parameter.IsShaped = true;
    if (entry == parameter.Entry)
      return false;

    parameter.Type = parameter.Entry = entry;
    this._known.Clear();
    return true;
  }

  /// <summary>Whether one of two arrays of numbers is a list and the other an array of its own, no view.</summary>
  private static bool Copyable(JsType first, JsType second)
    => first is { Kind: JsKind.Array, IsView: false, Element.Kind: JsKind.Number } && second is { Kind: JsKind.Array, IsView: false, Element.Kind: JsKind.Number }
      && first.IsGrowable != second.IsGrowable;

  /// <summary>
  /// Whether an array may be a typed array, whose <c>slice</c> is a typed array again: it wraps what is stored and keeps its length,
  /// which the slice of a copy of other elements, or of a list, does not (#3542). One JSDoc states as <c>T[]</c>, which nothing decides, is taken as an Array.
  /// </summary>
  public static bool IsOfBytesOrWords(JsType type) => type.IsMixed || type is { Kind: JsKind.Array, IsPlain: false, IsStated: false };

  /// <summary>
  /// Whether its function only reads the elements and the length of a parameter (#2453), see <see cref="OnlyRead"/>;
  /// <paramref name="typed"/> says that a typed array is copied into it.
  /// </summary>
  public bool OnlyReads(Variable parameter, bool typed = false) {
    if (this._readOnly.TryGetValue((parameter, typed), out var known))
      return known;

    // A parameter handed on to the function that asks is read there while the question is open: a cycle of hand-overs writes nothing
    // the functions on it do not write themselves. Only an answer that rests on no open question is kept, and a no always.
    if (!this._reading.Add((parameter, typed)))
      return true;

    var reads = parameter.IsParameter
      && this._binders.Keys.FirstOrDefault(model => model.Parameters.Contains(parameter)) is { } owner && this.OnlyRead(owner, parameter, typed)
      && this.OverridesOf(owner).TrueForAll(below => below.Parameters.ElementAtOrDefault(owner.Parameters.IndexOf(parameter)) is { } overriding && this.OnlyReads(overriding, typed))
      && !this.IsOpen(owner);
    this._reading.Remove((parameter, typed));
    if (!reads || this._reading.Count == 0)
      this._readOnly[(parameter, typed)] = reads;

    return reads;
  }

  /// <summary>
  /// Whether a function keeps nothing of a parameter it only reads past the call (#2675): no closure that may run later names it or
  /// an array it holds, and the function is no generator or async function, whose body runs on after the caller has gone on. A
  /// function it is handed on to and an override of the method keep nothing either. A parameter stored into a field, a variable, a
  /// list or a result is not only read (<see cref="OnlyReads"/>).
  /// </summary>
  public bool KeepsNoReference(Variable parameter) => this.Uncaptured(parameter, []);

  private bool Uncaptured(Variable parameter, HashSet<Variable> seen) {
    if (!seen.Add(parameter))
      return true;
    if (this._binders.Keys.FirstOrDefault(model => model.Parameters.Contains(parameter)) is not { } owner || owner.Candidate.Function is { Generator: true } or { Async: true })
      return false;

    var parents = this.Parents(owner);
    bool Holds(Node node) => node is MemberExpression { Computed: true, Object: Identifier { Name: var held } } && held == parameter.Name;
    var names = parents.Keys.OfType<VariableDeclarator>().Where(local => local.Init is { } init && Holds(init)).Select(local => local.Id).OfType<Identifier>()
      .Select(local => local.Name).Append(parameter.Name).ToHashSet();
    bool Named(Node node) => node is Identifier { Name: var name } && names.Contains(name);
    foreach (var node in parents.Keys.Append((Node)owner.Candidate.Function.Body)) {
      if (node is IFunction && node.DescendantNodes().OfType<Identifier>().Any(name => Named(name) && !Declares(name, parents) && !this.IsOwn(name, node, parents)) && !RunsWithin(node, parents, []))
        return false;
      if (node is CallExpression call && call.Arguments.Where(argument => Named(argument) || Holds(argument))
          .Any(argument => this.HandedTo(owner, call, argument) is { } handed && !this.Uncaptured(handed, seen)))
        return false;
    }

    var index = owner.Parameters.IndexOf(parameter);
    return this.OverridesOf(owner).TrueForAll(below => below.Parameters.ElementAtOrDefault(index) is { } overriding && this.Uncaptured(overriding, seen));
  }

  /// <summary>
  /// Whether a name inside a nested function stands for a variable that function, or one inside it, declares (#3787): a parameter or a
  /// local of its own, which captures nothing. Each copy of a function has variables of its own, so the place of the declaration
  /// decides, not the variable.
  /// </summary>
  private bool IsOwn(Identifier name, Node nested, Dictionary<Node, Node> parents)
    => this._binders.Keys.Any(inner => inner.Candidate.Function is Node function && Within(function, nested, parents)
      && inner.Bindings.GetValueOrDefault(name) is Variable own && Within(own.Declaration, nested, parents));

  /// <summary>Whether a node is another or lies in it.</summary>
  private static bool Within(Node node, Node outer, Dictionary<Node, Node> parents) {
    for (var at = node; at is not null; at = parents.GetValueOrDefault(at))
      if (at == outer)
        return true;

    return false;
  }

  /// <summary>
  /// Whether a function inside another only runs while that one does: the callback of <c>map</c> and its like, or one whose name is
  /// only called, by the function around it or by another such one.
  /// </summary>
  private static bool RunsWithin(Node function, Dictionary<Node, Node> parents, HashSet<Node> seen) {
    if (!seen.Add(function))
      return true;
    if (function is IFunction { Generator: true } or IFunction { Async: true })
      return false;

    var parent = parents.GetValueOrDefault(function);
    if (parent is CallExpression call)
      return call.Callee == function || call.Callee is MemberExpression { Computed: false, Property: Identifier { Name: var method } } && CallingMethods.Contains(method);
    if ((function is FunctionDeclaration { Id: { } declared } ? declared : parent is VariableDeclarator { Id: Identifier local } ? local : null) is not { } name)
      return false;

    return parents.Keys.OfType<Identifier>().Where(use => use.Name == name.Name && !Declares(use, parents) && parents.GetValueOrDefault(use) != function).All(use => {
      if (parents.GetValueOrDefault(use) is not CallExpression called || called.Callee != use)
        return false;
      for (var around = parents.GetValueOrDefault(called); around is not null; around = parents.GetValueOrDefault(around))
        if (around is IFunction && !RunsWithin(around, parents, seen))
          return false;
      return true;
    });
  }

  /// <summary>
  /// Whether a method is one outside code is meant to implement (#2849): of a public class, its body only throws, and no override of
  /// the file implements it. What an implementation from outside does with an array is not known, so it reads none.
  /// </summary>
  private bool IsOpen(FunctionModel model)
    => model.Candidate.Class is { IsPublic: true } && model.Candidate.Function.Body is FunctionBody { Body: [ThrowStatement] } && this.OverridesOf(model).Count == 0;

  /// <summary>
  /// The functions of the methods that override the method of a function, directly or further down: a call of the method may reach any
  /// of them, so it only reads what all of them only read (#2756).
  /// </summary>
  private List<FunctionModel> OverridesOf(FunctionModel model) {
    if (this._models.FirstOrDefault(pair => pair.Value == model).Key is not { IsOverridden: true } method)
      return [];

    return [.. this.Classes.Values.Distinct().SelectMany(type => type.Members)
      .Where(member => member != method && Overrides(member, method)).Select(this.ModelOf)];

    static bool Overrides(Candidate member, Candidate method) {
      for (var above = member.Overrides; above is not null; above = above.Overrides)
        if (above == method)
          return true;

      return false;
    }
  }

  private readonly Dictionary<(Variable Parameter, bool Typed), bool> _readOnly = [];
  private readonly HashSet<(Variable Parameter, bool Typed)> _reading = [];

  /// <summary>
  /// The parameter a call of a function or a method of the file hands an argument to (#2756), or <see langword="null"/> for a call of
  /// anything else, a spread argument, or a method of a receiver of no class of the file.
  /// </summary>
  private Variable? HandedTo(FunctionModel scope, CallExpression call, Node argument) {
    var index = call.Arguments.ToList<Node>().IndexOf(argument);
    if (index < 0 || call.Arguments.Take(index + 1).Any(item => item is SpreadElement))
      return null;

    // The callee is named and its receiver typed in the function that hands the argument on, whichever function asks (#2849).
    var asking = this._scope;
    this.Enter(scope);
    try {
      if (this.Names.Callee(call.Callee) is { } callee)
        return this.ModelOf(callee).Parameters.ElementAtOrDefault(index);

      return call.Callee is MemberExpression { Computed: false } member && this.Of(member.Object).Class is { } type && Binder.KeyOf(member) is { } name
        && this.MethodOf(type, name) is { } method ? this.ModelOf(method).Parameters.ElementAtOrDefault(index) : null;
    } finally {
      this._scope = asking;
    }
  }

  /// <summary>
  /// Whether its function only reads a parameter that holds arrays and only reads the arrays it holds as well (#2839): every
  /// element it takes goes into a variable it only reads, and the parameter is only read besides.
  /// </summary>
  public bool OnlyReadsElements(Variable parameter) {
    if (this._elementsReadOnly.TryGetValue(parameter, out var reads))
      return reads;

    // A parameter handed on in a cycle of calls reads nothing for certain there.
    this._elementsReadOnly[parameter] = false;
    return this._elementsReadOnly[parameter] = this.OnlyReads(parameter)
      && this._binders.Keys.FirstOrDefault(model => model.Parameters.Contains(parameter)) is { } owner && this.ElementsRead(owner, parameter);
  }

  private readonly Dictionary<Variable, bool> _elementsReadOnly = new(ReferenceEqualityComparer.Instance);

  private bool ElementsRead(FunctionModel model, Variable parameter) {
    bool Reads(Node node, Node? parent, Node? above, FunctionModel scope) {
      if (node is IFunction nested && node != model.Candidate.Function && this._binders.Keys.FirstOrDefault(inner => inner.Candidate.Function == nested) is { } inner)
        scope = inner;

      if (node is Identifier { Name: var name } && name == parameter.Name && scope.Bindings.GetValueOrDefault(node) is var bound && (bound is not Variable || bound == parameter))
        return parent switch {
          MemberExpression { Computed: false } named when named.Property == node => true,
          // A function declared inside may run after the call and read what the arrays hold then (#3131).
          _ when scope != model => false,
          MemberExpression { Computed: false, Property: Identifier { Name: "length" } } counted when counted.Object == node => true,
          // The new Array of a slice holds the rows themselves, and a write through it reaches them (#3542).
          MemberExpression { Computed: false, Property: Identifier { Name: "slice" } } sliced when sliced.Object == node => false,
          MemberExpression { Computed: true } element when element.Object == node => above is VariableDeclarator { Id: Identifier held } declared && declared.Init == parent
            && scope.Bindings.GetValueOrDefault(held) is Variable local && this.OnlyRead(scope, local)
            || above is CallExpression handing && this.HandedTo(scope, handing, element) is { } next && this.OnlyReads(next)
            // A row read in place, an element or its length, where the function writes no row (#3131).
            || above is MemberExpression { Computed: true } or MemberExpression { Computed: false, Property: Identifier { Name: "length" } } && ((MemberExpression)above).Object == parent
              && !WritesRows(model.Candidate.Function, parameter.Name),
          // Handed on whole, the function it is handed to has to read only the arrays as well; whatever else it does with the
          // parameter, OnlyReads tells it is a read.
          CallExpression handing => this.HandedTo(scope, handing, node) is { } next && this.OnlyReadsElements(next),
          _ => true
        };

      return node.ChildNodes.All(child => Reads(child, node, parent, scope));
    }

    return Reads(model.Candidate.Function.Body, null, null, model);
  }

  /// <summary>Whether a function writes an element or the length of a row of a name: <c>p[i][j] = …</c>, <c>p[i].length = …</c>, a step or a delete of one.</summary>
  private static bool WritesRows(IFunction function, string name) {
    static bool Row(Node target, string name) => target is MemberExpression { Object: MemberExpression { Computed: true, Object: Identifier { Name: var read } } } && read == name;
    bool Writes(Node node) => node switch {
      AssignmentExpression assigned when Row(assigned.Left, name) => true,
      UpdateExpression stepped when Row(stepped.Argument, name) => true,
      UnaryExpression { Operator: Acornima.Operator.Delete, Argument: var deleted } when Row(deleted, name) => true,
      _ => node.ChildNodes.Any(Writes)
    };

    return Writes((Node)function.Body);
  }

  /// <summary>
  /// Whether the function only reads the elements and the length of a parameter (#2431): every use of it takes an element
  /// that nothing writes, or its length, or hands it on to a parameter of a function or a method of the file that only reads it (#2839). Calling a method of it but
  /// <c>slice</c> (#3542), or writing an element of it, is no read.
  /// </summary>
  private bool OnlyRead(FunctionModel model, Variable parameter, bool typed = false) {
    // A nested function reads its own names: one it declares itself is another variable.
    bool Reads(Node node, Node? parent, Node? above, FunctionModel scope) {
      if (node is IFunction nested && node != model.Candidate.Function && this._binders.Keys.FirstOrDefault(inner => inner.Candidate.Function == nested) is { } inner)
        scope = inner;

      if (node is Identifier { Name: var name } && name == parameter.Name) {
        if (parent is MemberExpression { Computed: false } named && named.Property == node || parent is Property { Computed: false, Shorthand: false } key && key.Key == node
            || scope.Bindings.GetValueOrDefault(node) is Variable other && other != parameter)
          return true;

        // Handed on to a function or a method of the file that only reads it there, it is read (#2756).
        if (parent is CallExpression handing && handing.Callee != node && this.HandedTo(scope, handing, node) is { } handed)
          return this.OnlyReads(handed, typed);
        // A variable of the function's own is declared there; what it starts as is no use of it (#2839).
        if (parent is VariableDeclarator { Id: var declared } && declared == node && !parameter.IsParameter)
          return true;


        // Its elements appended to a list, l.push(...a) or l.push.apply(l, a), are read (#2849): the list holds the elements, not a.
        // Elements that are references stay shared, and a write through the list's reaches the caller's: those are kept, not read.
        if ((parameter.Declared ?? parameter.Entry) is { Kind: JsKind.Array, Element.Kind: JsKind.Number or JsKind.BigInt or JsKind.Boolean or JsKind.String }
          && (parent is SpreadElement && above is CallExpression { Callee: MemberExpression { Computed: false, Property: Identifier { Name: "push" or "unshift" } } }
            || parent is CallExpression { Callee: MemberExpression { Computed: false, Property: Identifier { Name: "apply" }, Object: MemberExpression { Computed: false, Property: Identifier { Name: "push" or "unshift" } } }, Arguments: [_, var appended] }
              && appended == node))
          return true;

        // A test of the reference, !a or a == null, and a typed array or an Array made of its elements read it as well (#2611).
        if (parent is UnaryExpression { Operator: Acornima.Operator.LogicalNot }
            || parent is BinaryExpression { Operator: Acornima.Operator.Equality or Acornima.Operator.Inequality or Acornima.Operator.StrictEquality or Acornima.Operator.StrictInequality } compared
              && (compared.Left == node ? compared.Right : compared.Left) is Literal { Value: null } or Identifier { Name: "undefined" }
            || parent is NewExpression { Callee: Identifier { Name: var made }, Arguments: [var copied] } && copied == node && TypedArrays.ContainsKey(made)
            || parent is CallExpression { Callee: MemberExpression { Computed: false, Object: Identifier { Name: "Array" }, Property: Identifier { Name: "from" } }, Arguments: [var from] } && from == node)
          return true;

        // slice reads the length and the elements and writes only the new Array (ECMA-262 §23.1.3.28, #3542); its arguments are read on.
        // The slice of a typed array is one of its own type (§23.2.3.27), which the slice of a copy is not.
        if (parent is MemberExpression { Computed: false, Property: Identifier { Name: "slice" } } sliced && sliced.Object == node && above is CallExpression slicing && slicing.Callee == parent)
          return !typed;

        return parent is MemberExpression { Object: var held } read && held == node && (read.Computed || read.Property is Identifier { Name: "length" })
          && above switch {
            AssignmentExpression assignment => assignment.Left != parent,
            UpdateExpression step => step.Argument != parent,
            CallExpression call => call.Callee != parent,
            UnaryExpression { Operator: Acornima.Operator.Delete } => false,
            ForInStatement each => each.Left != parent,
            ForOfStatement each => each.Left != parent,
            ArrayPattern or ObjectPattern or Property or AssignmentPattern or RestElement => false,
            _ => true
          };
      }

      return node.ChildNodes.All(child => Reads(child, node, parent, scope));
    }

    return Reads(model.Candidate.Function.Body, null, null, model);
  }

  /// <summary>
  /// Lets the value of an argument reach a parameter. A parameter with a JSDoc type is not reached:
  /// its type is a contract, which a call either keeps or is refused for.
  /// </summary>
  private bool Pass(Variable parameter, JsType type, Node argument) {
    var entry = JsType.Join(parameter.Entry, type);
    if (Decides(parameter.Entry, entry))
      parameter.EntryEvidence = argument;

    parameter.Entry = entry;

    return this.Reach(parameter, type, argument);
  }

  /// <summary>The type of the value a compound assignment stores.</summary>
  private JsType Combined(AssignmentExpression assignment)
    => this.Decide(Binder.Compound(assignment.Operator)!.Value, assignment.Left, assignment.Right, Coercion.None).Result;

  /// <summary>
  /// Whether a step is the update of a loop counter that stays a 32-bit integer (#2398): its start and its
  /// bound are integers of 32 bits, and a step from a value the test admitted cannot leave them - the last
  /// value the test admits, the bound or one short of it, plus the step is still one (#3196 for <c>+=</c> and <c>-=</c>).
  /// </summary>
  public bool Counts(FunctionModel model, Expression step) {
    if (!model.Counters.TryGetValue(step, out var counter))
      return false;

    if (this.Of(counter.Start) is not { IsInteger: true } start || !start.Within(IrType.I32)
        || this.Of(counter.Bound) is not { IsExactInteger: true } bound || !bound.Within(IrType.I32))
      return this.Uncounted(counter);

    var (low, high) = counter.Up
      ? (start.Low, Int128.Max(start.High, (counter.Inclusive ? bound.High : bound.High - 1) + counter.By))
      : (Int128.Min(start.Low, (counter.Inclusive ? bound.Low : bound.Low + 1) - counter.By), start.High);
    if (low < int.MinValue || high > int.MaxValue)
      return this.Uncounted(counter);

    // Every value the counter takes, the one it leaves the loop with included: the arithmetic of whole doubles reads it so (#3356).
    // A range that changes forgets what was typed of the old one.
    if (this._counted.GetValueOrDefault(counter.Variable) != (low, high)) {
      this._counted[counter.Variable] = (low, high);
      this._known.Clear();
    }

    return true;
  }

  /// <summary>A counter that is no longer one forgets its range, and what was typed of it (#3356); always <see langword="false"/>.</summary>
  private bool Uncounted(LoopCounter counter) {
    if (this._counted.Remove(counter.Variable))
      this._known.Clear();
    return false;
  }

  /// <summary>
  /// A counter of a loop read in the arithmetic of whole doubles, as the range of the values it takes (#3356): the counter stays
  /// an <c>int32</c>, but <c>2 * x</c> of <c>for (let x = 0; x &lt; 5; ++x)</c> is a whole double from 0 to 8, which the integer
  /// elements JSDoc states hold, not one of the whole range of 32 bits times two.
  /// </summary>
  private JsType Counted(Node node, JsType type)
    => node is Identifier && type is { IsInteger: true, IsAbsent: false, Enum: null } && this._scope!.Bindings.GetValueOrDefault(node) is Variable variable
      && this._counted.TryGetValue(variable, out var range) && range.Low >= type.Low && range.High <= type.High
      ? JsType.Integer(range.Low, range.High)
      : type;

  /// <summary>Whether the step of a loop counter waits for its bound to have a type (#3844); a step that waits is kept for <see cref="Promote"/>.</summary>
  private bool Waits(FunctionModel model, Expression step) {
    if (this._releasedSteps.Contains(step) || !model.Counters.TryGetValue(step, out var counter) || this.Of(counter.Bound).Kind != JsKind.Unknown)
      return false;

    this._waitingSteps.Add(step);
    return true;
  }

  /// <summary>
  /// The least value of the counter of a loop up that stays a 32-bit integer from a start proven non-negative (#2850), wherever it
  /// is read: nothing but the update writes it, and the update only adds; <see langword="null"/> for any other value.
  /// </summary>
  private System.Int128? CountedFrom(Node value)
    => value is Identifier name && this._scope is { } model && model.Bindings.GetValueOrDefault(name) is Variable counter
      && model.Counters.FirstOrDefault(entry => entry.Value.Up && entry.Value.Variable == counter && this.Counts(model, entry.Key)) is { Value: { } loop }
      && this.Of(loop.Start) is { IsInteger: true } start && start.Low >= 0 ? start.Low : null;

  /// <summary>What <c>++</c> leaves in a place: the old value plus one, in double arithmetic or as a <c>BigInt</c> without a bound; either in a place of both (#4394).</summary>
  private static JsType Stepped(JsType type) => type.IsBigOrNumber ? JsType.Join(JsType.UnboundedBigInt, JsType.F64) : type.Kind == JsKind.BigInt ? JsType.UnboundedBigInt : JsType.F64;

  /// <summary>
  /// Whether the calls of a function get a copy per kind of array they pass to a parameter it writes (#2611): one the file does not
  /// export, of no class, not nested, whose array parameter JSDoc does not state and holds no wider numbers than enter it. Its
  /// callers' arrays then keep their own elements, a list of bytes and one of words, rather than all becoming the widest.
  /// </summary>
  internal bool IsCopiedPerArray(FunctionModel model, Variable parameter)
    => !model.IsPublic && model.Candidate is { Class: null, IsNested: false } && parameter is { Declared: null, Entry: { Kind: JsKind.Array, IsPlain: true } entry }
      && !parameter.HoldsWider && model.Flows.Exists(flow => flow.Kind == FlowKind.Store && flow.Target == parameter)
      && !model.Parameters.Exists(other => other.Declared is null && other.Entry.Kind == JsKind.Conflict)
      && !this.Initializers.Flows.Exists(flow => flow.Kind == FlowKind.Argument && flow.Callee == model.Candidate);

  /// <summary>Joins a type into a variable. What was computed from the old type of the variable is forgotten.</summary>
  private bool Reach(Variable variable, JsType type, Node evidence) {
    var joined = JsType.Join(variable.Type, type);
    if (joined == variable.Type)
      return false;

    if (Decides(variable.Type, joined))
      variable.Evidence = evidence;

    variable.Type = joined;
    // A parameter that holds a list or an Array of wider numbers than enter it is that one array, so what enters it holds them as well (#2428),
    // and so is one that holds BigInts and Numbers where one of either enters it, as an Array of BigInts a helper clears with 0 (#3015).
    if (variable.IsParameter && joined is { Kind: JsKind.Array, IsPlain: true, Element: { } holds } && variable.Entry is { Kind: JsKind.Array, IsPlain: true, Element: { } entered } entry
        && (holds.Kind == JsKind.Number && entered.Kind == JsKind.Number || holds.IsBigOrNumber && (entered.Kind is JsKind.Number or JsKind.BigInt || entered.IsBigOrNumber)) && entry.IsGrowable == joined.IsGrowable && holds != entered && JsType.Join(entered, holds) == holds) {
      var widened = joined.IsGrowable ? JsType.ListOf(holds) : JsType.ArrayOf(holds, true);
      variable.Entry = entry.MayBeNull ? JsType.Join(widened, JsType.Null) : widened;
      variable.HoldsWider = true;
    }

    this._known.Clear();
    return true;
  }

  /// <summary>
  /// Whether a value changed what a place is in the IR, so that its expression is the evidence for
  /// the type: a second literal that the type of the first one holds as well decides nothing.
  /// </summary>
  private static bool Decides(JsType before, JsType after)
    // A record is compared by its shape: its struct is made only once the shapes are named.
    => before.Kind == JsKind.Unknown || (after.HasRecord || before.HasRecord ? before != after : before.Ir != after.Ir);

  /// <summary>
  /// Gives a place that values reach, but none with a type, the type of a number: it is fed only by
  /// itself, as the result of a recursion without an end is. Says whether there was such a place.
  /// </summary>
  private bool Promote(List<FunctionModel> models) {
    // A counter whose bound nothing gave a type steps as any counter does (#3844).
    if (this._waitingSteps.Except(this._releasedSteps).Any()) {
      this._releasedSteps.UnionWith(this._waitingSteps);
      this._known.Clear();
      return true;
    }

    // A stated 64-bit integer no Number and no BigInt reached is the BigInt it states, before anything it feeds is promoted.
    var promoted = false;
    // What enters a parameter decides it, what a field holds decides the field.
    foreach (var (place, stated, isParameter) in this._statedLongs.Where(item => (item.IsParameter ? item.Place.Entry : item.Place.Type).Kind is JsKind.Unknown or JsKind.Null)) {
      this._defaultedLongs.Add(place);
      if (isParameter)
        place.Entry = JsType.Join(place.Entry, stated.Decided);

      place.Type = JsType.Join(place.Type, stated.Decided);
      promoted = true;
    }

    // A parameter a method only stores that the calls of the file pass a number or nothing is the double a caller from outside
    // may pass as well: only an object, an array or another kind the calls pass decides it otherwise.
    foreach (var place in this._storedByCall.Where(place => place.Entry.Present is { Kind: JsKind.Unknown or JsKind.Null } or { Kind: JsKind.Number, Float: not 64 })) {
      place.Entry = JsType.Join(place.Entry, JsType.F64);
      place.Type = JsType.Join(place.Type, JsType.F64);
      promoted = true;
    }

    if (promoted) {
      this._known.Clear();
      return true;
    }

    if (this.StringRecords())
      return true;

    // An array whose elements nothing decides holds what the JSDoc of the nested function it is passed to states (#2916).
    if (this.FillFromHints())
      return true;

    foreach (var model in models) {
      this.Enter(model);
      foreach (var flow in model.Flows.Where(Reached)) {
        if (flow.Kind == FlowKind.Argument && this.ModelOf(flow.Callee!).Parameters.ElementAtOrDefault(flow.Index) is { Type.Kind: JsKind.Unknown } parameter)
          promoted |= this.Pass(parameter, JsType.F64, flow.Node);
        else if (flow.Kind is FlowKind.Assign or FlowKind.Compound or FlowKind.Step && flow.Target!.Type.Kind == JsKind.Unknown)
          promoted |= this.Reach(flow.Target, this.StatedCall(flow.Node) ?? JsType.F64, flow.Node);
        else if (flow.Kind == FlowKind.Return && model.Result.Kind == JsKind.Unknown && Returned(flow) is { } argument) {
          model.Result = JsType.F64;
          model.ResultEvidence = argument;
          this._known.Clear();
          promoted = true;
        }
      }
    }

    return promoted;
  }

  /// <summary>
  /// The type JSDoc states for the result of a call no value comes out of - of a method whose every
  /// implementation only throws (#1389), alone or as a branch of a <c>?:</c> - or <see langword="null"/>:
  /// a local that takes it is of that type rather than a double, which a stated place of the code
  /// after it, never run, would refuse (#1413).
  /// </summary>
  private JsType? StatedCall(Node node) => node switch {
    ConditionalExpression choice => this.StatedCall(choice.Consequent) ?? this.StatedCall(choice.Alternate),
    CallExpression { Callee: MemberExpression { Computed: false } invoked } when this.Of(invoked.Object).Class is { } owner && Binder.KeyOf(invoked) is { } key
      && this.MethodOf(owner, key) is { } called && this.ModelOf(called) is { Result.Kind: JsKind.Unknown, StatedResult: { Ir: not null } stated }
      => stated.Decided,
    _ => null
  };

  /// <summary>Why every parameter, local and result of a function has its type.</summary>
  public IEnumerable<TypeExplanation> Explain(FunctionModel model) {
    TypeExplanation Explanation(string role, string name, IrType type, Node at, string evidence) {
      var start = at.Location.Start;
      return new TypeExplanation(model.Candidate.Name, role, name, type, evidence, start.Line, start.Column + 1);
    }

    foreach (var parameter in model.Parameters) {
      var at = parameter.EntryEvidence ?? parameter.Declaration;
      yield return Explanation("parameter", parameter.Name, parameter.Parameter!.Type, at, parameter.EntryEvidence is null ? parameter.Reason! : this.Text(at));
    }

    // A parameter the body assigns another type has a variable of its own there, which is explained like a local.
    foreach (var variable in model.Parameters.Concat(model.Locals).Where(variable => variable.Local is not null && variable.Local != variable.Parameter)) {
      var at = variable.Evidence ?? variable.Declaration;
      yield return Explanation("local", variable.Name, variable.Local!.Type, at, variable.Evidence is null ? "no value" : this.Text(at));
    }

    if (model.ReturnType != IrType.Void)
      yield return Explanation("result", "", model.ReturnType, model.ResultEvidence!, this.Text(model.ResultEvidence!));
  }

}
