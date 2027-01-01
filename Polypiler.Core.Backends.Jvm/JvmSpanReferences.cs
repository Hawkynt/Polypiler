using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Jvm;

/// <summary>
/// The spans passed by reference on the JVM (#4476). A span is stored nowhere, so no array and no closure can hold the
/// variable: it lives as a memory, which the JVM has the same class for, in the one field of an object,
/// <c>static int Next(SpanReference s)</c>, that the caller and the call share. What such a variable gets is made a memory
/// where it comes from; a variable, a parameter or a result it comes from is a memory as well. A span passed <c>in</c> is
/// the span itself where no argument beside it can give the variable another one.
/// </summary>
internal static class JvmSpanReferences {

  /// <summary>The module without references to spans.</summary>
  /// <param name="module">A module that verifies, without reference locals.</param>
  /// <returns>
  /// The lowered module; the module itself when it has none, and <see langword="null"/> when a span that has to be a memory comes
  /// from where none can: a method others override or implement, a reinterpretation, a volatile span.
  /// </returns>
  public static IrModule? Lower(IrModule module) {
    if (!module.Functions.Any(function => function.Parameters.Any(IsSpan)))
      return module;

    var plan = new Plan(module);
    if (!plan.Holds)
      return null;

    var holders = new Holders(module);
    var functions = module.Functions.Select(function => new Lowering(function, plan, holders).Function()).ToList();
    return module with { Functions = [.. functions, .. holders.Constructors], Types = [.. module.Types, .. holders.Classes] };
  }

  private static bool IsSpan(IrLocal local) => local.IsReference && local.Type.IsView;

  private static IrType MemoryOf(IrType span) => span.Kind == IrTypeKind.Span ? IrType.Memory(span.Element!) : IrType.ReadOnlyMemory(span.Element!);

  /// <summary>The function a call names and the parameter its first argument is for; <see langword="null"/> for any other expression.</summary>
  private static (string Function, int First, IReadOnlyList<IrExpr> Arguments)? Called(IrExpr expression) => expression switch {
    IrCall call => (call.Function, 0, call.Arguments),
    IrMethodCall call => (call.Method.Function, call.Method.IsStatic ? 0 : 1, call.Arguments),
    IrNew creation => (creation.Constructor.Function, 1, creation.Arguments),
    _ => null
  };

  /// <summary>Which variables are objects, which are memories, which results are, and which references are the span itself.</summary>
  private sealed class Plan {

    private readonly Dictionary<string, IrFunction> _functions;
    private readonly HashSet<(string Function, int Index)> _values = [];
    private readonly HashSet<(string Function, IrLocal Variable)> _held = [];
    private readonly HashSet<(string Function, IrLocal Variable)> _memories = [];
    private readonly HashSet<string> _results = new(StringComparer.Ordinal);
    private readonly ILookup<(string Function, IrLocal Variable), IrExpr> _writes;
    private readonly ILookup<(string Function, int Index), (string Caller, IrExpr Argument)> _arguments;
    private readonly HashSet<string> _bound;

    public Plan(IrModule module) {
      this._functions = module.Functions.ToDictionary(function => function.Name, StringComparer.Ordinal);
      var calls = module.Functions
        .SelectMany(caller => IrTree.Nodes(caller.Body).Select(Called).OfType<(string Function, int First, IReadOnlyList<IrExpr> Arguments)>().Select(call => (Caller: caller, Call: call)))
        .ToList();
      this._arguments = calls
        .SelectMany(entry => entry.Call.Arguments.Select((argument, index) => (Key: (entry.Call.Function, entry.Call.First + index), Value: (entry.Caller.Name, argument))))
        .ToLookup(entry => entry.Key, entry => entry.Value);
      this._writes = module.Functions.SelectMany(function => Writes(function).Select(write => (Key: (function.Name, write.Variable), write.Value))).ToLookup(entry => entry.Key, entry => entry.Value);
      // The signature of these is one of others too: of an override, of an interface, of a property, of a function value.
      this._bound = module.Types.OfType<IrClassType>().SelectMany(type => type.Methods).Where(method => method.IsVirtual || method.Implements.Count > 0 || method.Kind != IrMethodKind.Method).Select(method => method.Function)
        .Concat(module.Functions.SelectMany(function => IrTree.Nodes(function.Body)).Select(node => node switch {
          IrFunctionRef reference => reference.Function,
          IrBoundMethod method => method.Method.Function,
          _ => ""
        })).ToHashSet(StringComparer.Ordinal);

      foreach (var function in module.Functions)
        for (var index = 0; index < function.Parameters.Count; ++index)
          if (IsSpan(function.Parameters[index]) && function.Parameters[index].Mode == IrLocalMode.In)
            this._values.Add((function.Name, index));

      foreach (var (_, call) in calls)
        for (var index = 0; index < call.Arguments.Count; ++index)
          if (this._values.Contains((call.Function, index)) && call.Arguments.Where((_, other) => other != index).Any(other => this.Changes(other, call.Function, call.Arguments)))
            this._values.Remove((call.Function, index));

      this.Holds = this.Decide();
    }

    /// <summary>Whether everything that has to be a memory can be one.</summary>
    public bool Holds { get; }

    /// <summary>Whether a parameter that is a reference to a span takes the span itself.</summary>
    public bool IsValue(string function, int index) => this._values.Contains((function, index));

    /// <summary>Whether a variable, or the place a parameter refers to, is in an object.</summary>
    public bool IsHeld(string function, IrLocal variable) => this._held.Contains((function, variable));

    public bool IsMemory(string function, IrLocal variable) => this._memories.Contains((function, variable));

    public bool GivesMemory(string function) => this._results.Contains(function);

    /// <summary>The function of a name; <see langword="null"/> for a constructor of the library's exceptions.</summary>
    public IrFunction? Function(string name) => this._functions.GetValueOrDefault(name);

    /// <summary>Whether an argument of a call may give a span variable of the caller another value while the call runs or before it.</summary>
    private bool Changes(IrExpr argument, string function, IReadOnlyList<IrExpr> arguments) {
      if (argument is IrRef { Place: { Type.IsView: true } } && this.Mode(function, Position(arguments, argument)) != IrLocalMode.In)
        return true;

      return IrTree.Nodes(argument).Any(node => node is IrBlockValue or IrBind { Local.Type.IsView: true }
        || node is IrCall call && call.Arguments.Where((passed, index) => passed is IrRef { Place.Type.IsView: true } && this.Mode(call.Function, index) != IrLocalMode.In).Any());
    }

    private static int Position(IReadOnlyList<IrExpr> arguments, IrExpr argument)
      => Enumerable.Range(0, arguments.Count).First(index => ReferenceEquals(arguments[index], argument));

    private IrLocalMode Mode(string function, int index) => this._functions[function].Parameters[index].Mode;

    /// <summary>Everything a function gives a span variable, its declaration without a value left out.</summary>
    private static IEnumerable<(IrLocal Variable, IrExpr Value)> Writes(IrFunction function)
      => JvmReferences.Statements(function.Body).Select(statement => statement switch {
        IrDeclare { Local.Type.IsView: true, Initializer: { } initializer } declare => (declare.Local, initializer),
        IrAssign { Local.Type.IsView: true } assign => (assign.Local, assign.Value),
        IrRefStore { Reference.Type.IsView: true } store => (store.Reference, store.Value),
        _ => ((IrLocal, IrExpr)?)null
      }).OfType<(IrLocal, IrExpr)>().Concat(IrTree.Nodes(function.Body).OfType<IrBind>().Where(bind => bind.Local.Type.IsView).Select(bind => (bind.Local, bind.Value)));

    private bool Decide() {
      foreach (var function in this._functions.Values)
        for (var index = 0; index < function.Parameters.Count; ++index) {
          if (!IsSpan(function.Parameters[index]) || this.IsValue(function.Name, index))
            continue;

          // The place itself, and what each call binds it to.
          if (!this.Hold(function.Name, function.Parameters[index]))
            return false;
          foreach (var (caller, argument) in this._arguments[(function.Name, index)])
            if (!(argument is IrRef { Place: IrLocalRef { Local: var variable } } ? this.Hold(caller, variable) : this.Memory(caller, argument is IrRef reference ? reference.Place : argument)))
              return false;
        }

      return true;
    }

    /// <summary>Puts a variable into an object: all it gets has to be a memory.</summary>
    private bool Hold(string function, IrLocal variable)
      => !variable.Type.IsVolatile
        && !JvmReferences.Statements(this._functions[function].Body).OfType<IrFor>().Any(loop => loop.PerIteration.Contains(variable))
        && (!this._held.Add((function, variable)) || this.Gets(function, variable));

    /// <summary>Whether all a variable gets can be a memory, the arguments for it as a parameter included.</summary>
    private bool Gets(string function, IrLocal variable) {
      if (!this._writes[(function, variable)].All(value => this.Memory(function, value)))
        return false;

      var index = this._functions[function].Parameters.ToList().IndexOf(variable);
      if (index < 0 || (variable.IsReference && !this.IsValue(function, index)))
        return true;

      return !this._bound.Contains(function) && this._arguments[(function, index)].All(entry => this.Memory(entry.Caller, entry.Argument is IrRef { Place: var place } ? place : entry.Argument));
    }

    /// <summary>Whether a span can be a memory; what it comes from becomes one.</summary>
    private bool Memory(string function, IrExpr value) => !value.Type.IsVolatile && value switch {
      IrLocalRef { Local: var variable } => this.Variable(function, variable),
      IrRefLoad { Reference: var reference } => this.Variable(function, reference),
      IrBind { Local: var variable } => this.Variable(function, variable),
      IrIntrinsic { Op: IrIntrinsicOp.ViewOf, Arguments: [var source, ..] } => !source.Type.IsView || this.Memory(function, source),
      IrIntrinsic { Op: IrIntrinsicOp.Slice, Arguments: [var source, ..] } => this.Memory(function, source),
      IrIntrinsic { Op: IrIntrinsicOp.StackAlloc } => true,
      IrConditional choice => this.Memory(function, choice.WhenTrue) && this.Memory(function, choice.WhenFalse),
      IrBlockValue block => this.Memory(function, block.Value),
      _ => Called(value) is { } call && this.Result(call.Function)
    };

    private bool Variable(string function, IrLocal variable)
      => this._held.Contains((function, variable)) || !this._memories.Add((function, variable)) || this.Gets(function, variable);

    private bool Result(string name)
      => !this._bound.Contains(name)
        && (!this._results.Add(name) || JvmReferences.Statements(this._functions[name].Body).OfType<IrReturn>().All(statement => statement.Value is not { Type.IsView: true } value || this.Memory(name, value)));

  }

  /// <summary>The classes of the objects, one per type of the span, each with a constructor that takes the memory.</summary>
  private sealed class Holders(IrModule module) {

    private readonly Dictionary<IrType, IrClassType> _made = [];
    private readonly HashSet<string> _taken = new(module.Types.Select(type => type.Name).Concat(module.Functions.Select(function => function.Name)), StringComparer.Ordinal);

    public IEnumerable<IrClassType> Classes => this._made.Values;

    public List<IrFunction> Constructors { get; } = [];

    public IrType Of(IrType span) => IrType.Object(this.Class(span));

    /// <summary>The span variable an object holds.</summary>
    public static IrFieldLoad Value(IrLocal holder) => new(new IrLocalRef(holder), holder.Type.ClassType!.Fields[0]);

    public static IrFieldStore Store(IrLocal holder, IrExpr memory) => new(new IrLocalRef(holder), holder.Type.ClassType!.Fields[0], memory);

    /// <summary>A new object that holds a memory, or an empty one.</summary>
    public IrNew Made(IrType span, IrExpr? memory) {
      var type = this.Class(span);
      return new(IrType.Object(type), type.Constructors[0], [memory ?? New(span, new IrConst(IrType.I32, 0))]);
    }

    /// <summary>A memory of a new array.</summary>
    public static IrIntrinsic New(IrType span, IrExpr length) => new(IrIntrinsicOp.ViewOf, MemoryOf(span), [new IrNewArray(IrType.Array(span.Element!), length)]);

    private IrClassType Class(IrType span) {
      if (this._made.TryGetValue(span, out var type))
        return type;

      // Named after the module, as the class of its views is: two translations may be loaded together.
      var first = module.Name + "$SpanReference";
      var name = first;
      for (var index = 1; !this._taken.Add(name) || this._taken.Contains(name + ".ctor"); ++index)
        name = $"{first}{index}";

      type = new(name);
      var field = new IrField("value", MemoryOf(span), false);
      var constructor = new IrConstructor(name + ".ctor");
      type.Define([field]);
      type.DefineMembers([constructor], [], [], []);
      var (self, value) = (new IrLocal("this", IrType.Object(type)), new IrLocal("value", field.Type));
      this.Constructors.Add(new(constructor.Function, false, IrType.Void, [self, value], [], new IrBlock([Store(self, new IrLocalRef(value)), new IrReturn(null)])));
      return this._made[span] = type;
    }

  }

  /// <summary>One function with its span variables where the plan has them.</summary>
  private sealed class Lowering(IrFunction function, Plan plan, Holders holders) {

    /// <summary>The variables that are something else now; the emitter tells variables apart by instance, so each is made once.</summary>
    private readonly Dictionary<IrLocal, IrLocal> _made = [];

    public IrFunction Function() {
      var taken = function.Parameters.Concat(function.Locals).Select(local => local.Name).ToHashSet(StringComparer.Ordinal);
      var parameters = new List<IrLocal>();
      var moved = new List<IrDeclare>();
      foreach (var parameter in function.Parameters) {
        if (parameter.IsReference || !plan.IsHeld(function.Name, parameter)) {
          parameters.AddRange(this.Variables([parameter]));
          continue;
        }

        // A parameter that is passed on by reference: its value goes into the object first.
        var name = parameter.Name + "Value";
        while (!taken.Add(name))
          name += "_";
        var value = new IrLocal(name, MemoryOf(parameter.Type));
        parameters.Add(value);
        moved.Add(new(this.Variable(parameter), holders.Made(parameter.Type, new IrLocalRef(value))));
      }

      var body = this.Block(function.Body);
      return function with {
        ReturnType = plan.GivesMemory(function.Name) ? MemoryOf(function.ReturnType) : function.ReturnType,
        Parameters = parameters,
        Locals = [.. moved.Select(declare => declare.Local), .. this.Variables(function.Locals)],
        Body = new([
          .. moved,
          .. body.Statements])
      };
    }

    /// <summary>The variable a local is now: an object, a memory, or itself.</summary>
    private IrLocal Variable(IrLocal local) {
      if (!this._made.TryGetValue(local, out var variable))
        this._made[local] = variable = plan.IsHeld(function.Name, local) ? new(local.Name, holders.Of(local.Type))
          : plan.IsMemory(function.Name, local) ? new(local.Name, MemoryOf(local.Type))
          : new(local.Name, local.Type);

      return variable;
    }

    private bool IsChanged(IrLocal local) => IsSpan(local) || this.IsMoved(local);

    /// <summary>The variables of a body, one that stays as it is by its instance.</summary>
    private IrLocal[] Variables(IEnumerable<IrLocal> locals) => [.. locals.Select(local => this.IsChanged(local) ? this.Variable(local) : local)];

    private IrBlock Block(IrBlock block) => new([.. block.Statements.Select(this.Statement)]);

    private IrStmt Statement(IrStmt statement) {
      switch (statement) {
        case IrBlock block:
          return this.Block(block);
        case IrDeclare declare when plan.IsHeld(function.Name, declare.Local):
          return new IrDeclare(this.Variable(declare.Local), holders.Made(declare.Local.Type, declare.Initializer is { } initializer ? this.Memory(initializer) : null));
        case IrDeclare declare when plan.IsMemory(function.Name, declare.Local):
          return new IrDeclare(this.Variable(declare.Local), declare.Initializer is { } first ? this.Memory(first) : null);
        case IrAssign assign when plan.IsHeld(function.Name, assign.Local):
          return Holders.Store(this.Variable(assign.Local), this.Memory(assign.Value));
        case IrAssign assign when plan.IsMemory(function.Name, assign.Local):
          return new IrAssign(this.Variable(assign.Local), this.Memory(assign.Value));
        case IrRefStore store when IsSpan(store.Reference):
          return Holders.Store(this.Variable(store.Reference), this.Memory(store.Value));
        case IrReturn { Value: { Type.IsView: true } value } when plan.GivesMemory(function.Name):
          return new IrReturn(this.Memory(value));
        default:
          return IrTree.With(statement, [.. IrTree.Expressions(statement).Select(this.Expression)], [.. IrTree.Blocks(statement).Select(this.Block)]);
      }
    }

    private IrExpr Expression(IrExpr expression) {
      switch (expression) {
        case IrLocalRef { Local: { Type.IsView: true } local } when this.IsMoved(local):
        case IrBind { Local: { Type.IsView: true } bound } when this.IsMoved(bound):
          return Span(expression.Type, this.Memory(expression));
        case IrRefLoad { Reference: var reference } when IsSpan(reference):
          return this.IsMoved(reference) ? Span(expression.Type, this.Memory(expression)) : new IrLocalRef(this.Variable(reference));
        case IrLambda lambda:
          return lambda with { Captures = this.Variables(lambda.Captures), Locals = this.Variables(lambda.Locals), Body = this.Block(lambda.Body) };
        case IrBlockValue block:
          return new IrBlockValue(this.Block(block.Body), this.Expression(block.Value));
      }

      if (Called(expression) is { } call && plan.Function(call.Function) is not null)
        return expression.Type.IsView && plan.GivesMemory(call.Function) ? Span(expression.Type, this.Call(expression, call)) : this.Call(expression, call);

      var operands = IrTree.Operands(expression);
      return operands.Count == 0 ? expression : IrTree.With(expression, [.. operands.Select(this.Expression)]);
    }

    private bool IsMoved(IrLocal local) => plan.IsHeld(function.Name, local) || plan.IsMemory(function.Name, local);

    private static IrIntrinsic Span(IrType type, IrExpr memory) => new(IrIntrinsicOp.ViewOf, type, [memory]);

    private IrExpr Call(IrExpr expression, (string Function, int First, IReadOnlyList<IrExpr> Arguments) call) {
      IrExpr[] arguments = [.. call.Arguments.Select((argument, index) => this.Argument(argument, call.Function, call.First + index))];
      return expression switch {
        IrCall own => own with { Type = plan.GivesMemory(call.Function) ? MemoryOf(own.Type) : own.Type, Arguments = arguments },
        IrMethodCall own => own with { Type = plan.GivesMemory(call.Function) ? MemoryOf(own.Type) : own.Type, Target = own.Target is { } target ? this.Expression(target) : null, Arguments = arguments },
        _ => (IrNew)expression with { Arguments = arguments }
      };
    }

    private IrExpr Argument(IrExpr argument, string callee, int index) {
      var parameter = plan.Function(callee)!.Parameters[index];
      if (!parameter.Type.IsView)
        return this.Expression(argument);

      var value = argument is IrRef { Place: var place } ? place : argument;
      if (!parameter.IsReference || plan.IsValue(callee, index))
        return plan.IsMemory(callee, parameter) || (!parameter.IsReference && plan.IsHeld(callee, parameter)) ? this.Memory(value) : this.Expression(value);

      // The object of the variable itself, or of a reference passed on; any other value gets one of its own.
      return argument is IrRef && value is IrLocalRef { Local: var variable } && plan.IsHeld(function.Name, variable) ? new IrLocalRef(this.Variable(variable))
        : argument is IrRef && value is IrRefLoad { Reference: var reference } && plan.IsHeld(function.Name, reference) ? new IrLocalRef(this.Variable(reference))
        : holders.Made(parameter.Type, this.Memory(value));
    }

    /// <summary>A span as a memory, which the plan has found it can be.</summary>
    private IrExpr Memory(IrExpr value) {
      switch (value) {
        case IrLocalRef { Local: var variable }:
          return this.Read(variable);
        case IrRefLoad { Reference: var reference }:
          return this.Read(reference);
        case IrBind bind when plan.IsHeld(function.Name, bind.Local):
          return new IrBlockValue(new([Holders.Store(this.Variable(bind.Local), this.Memory(bind.Value))]), this.Read(bind.Local));
        case IrBind bind:
          return new IrBind(this.Variable(bind.Local), this.Memory(bind.Value));
        case IrConditional choice:
          return new IrConditional(this.Expression(choice.Condition), this.Memory(choice.WhenTrue), this.Memory(choice.WhenFalse));
        case IrBlockValue block:
          return new IrBlockValue(this.Block(block.Body), this.Memory(block.Value));
        case IrIntrinsic { Op: IrIntrinsicOp.StackAlloc } made:
          return Holders.New(made.Type, this.Expression(made.Arguments[0]));
        case IrIntrinsic part:
          var source = part.Arguments[0].Type.IsView ? this.Memory(part.Arguments[0]) : this.Expression(part.Arguments[0]);
          return part with { Type = MemoryOf(part.Type), Arguments = [source, .. part.Arguments.Skip(1).Select(this.Expression)] };
        default:
          return this.Call(value, Called(value)!.Value);
      }
    }

    private IrExpr Read(IrLocal variable) => plan.IsHeld(function.Name, variable) ? Holders.Value(this.Variable(variable)) : new IrLocalRef(this.Variable(variable));

  }

}
