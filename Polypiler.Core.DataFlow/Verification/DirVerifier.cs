using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using Polypiler.Core.DataFlow.Analysis;
using Polypiler.Core.IR;

namespace Polypiler.Core.DataFlow.Verification;

/// <summary>
/// The verifier of DIR (#130): checks a function against the invariants of ADR 0100 and collects every
/// violation, never throwing on bad DIR. A pass that leaves malformed DIR is found at that pass.
/// <list type="bullet">
/// <item>Types (<c>PLY4100</c>): every instruction is held to the rules the tree verifier applies to the tree
/// operation of the same name (ADR 0015 §2), over its argument types; a branch takes a <c>bool</c>, a switch
/// an integer, and a return the function's type.</item>
/// <item>Dominance (<c>PLY4101</c>): a parameter is defined at the start of its block, an instruction at its
/// position; constants are values of the whole function and exempt. A block the entry does not reach is
/// legal and checked for everything but dominance.</item>
/// <item>Edges (<c>PLY4102</c>): as many arguments as the target has parameters, each of exactly the
/// parameter's type; with a wrong count the types are not compared.</item>
/// <item>Structure (<c>PLY4104</c>): a terminator ends every block, the entry has no predecessor and its
/// parameters are those of the function's signature, switch labels are distinct.</item>
/// <item>Calls (<c>PLY4108</c>): arity and argument types against the callee's signature, when the context knows it.</item>
/// </list>
/// The arena makes the other invariants of the issue unrepresentable, so there is nothing to check: a block
/// holds one terminator slot, <see cref="DirFunction.SetTerminator"/> refuses an edge to a block the function
/// lacks, and every read resolves the aliases <see cref="DirFunction.ReplaceUses"/> recorded.
/// </summary>
public static class DirVerifier {

  /// <summary>Checks a function.</summary>
  /// <param name="function">The function.</param>
  /// <param name="context">The signatures of the module and the rules to run; <see langword="null"/> for none.</param>
  /// <returns>Every violation.</returns>
  public static DirVerification Verify(DirFunction function, DirModuleContext? context = null) {
    ArgumentNullException.ThrowIfNull(function);
    return Verify([function], context);
  }

  /// <summary>Checks functions, each against the same context.</summary>
  /// <param name="functions">The functions.</param>
  /// <param name="context">The signatures of the module and the rules to run; <see langword="null"/> for none.</param>
  /// <returns>Every violation, function by function.</returns>
  public static DirVerification Verify(IEnumerable<DirFunction> functions, DirModuleContext? context = null) {
    ArgumentNullException.ThrowIfNull(functions);
    var diagnostics = new List<Diagnostic>();
    var shapes = new Dictionary<Shape, IReadOnlyList<string>>();
    foreach (var function in functions)
      new Check(function ?? throw new ArgumentException("A function is null.", nameof(functions)), context ?? DirModuleContext.Empty, shapes, diagnostics).Run();
    return new DirVerification([.. diagnostics]);
  }

  /// <summary>The <c>PLY4100</c> of an instruction.</summary>
  internal static Diagnostic IllTyped(DirFunction function, DirBlock block, int index, DirValue instruction, string problem)
    => DataFlowDiagnostics.IllTypedAt(function.Name, Name(function, block), "instruction " + index.ToString(CultureInfo.InvariantCulture), problem, OriginOf(function, instruction));

  private static string Name(DirFunction function, DirBlock block) => function.NameOf(block) ?? block.ToString();

  private static string Name(DirFunction function, DirValue value) => function.NameOf(value) ?? value.ToString();

  private static string Name(IrType type) => type.ToString();

  private static SourceSpan? OriginOf(DirFunction function, DirValue value) => function.OriginsOf(value).OfType<SourceSpan>().FirstOrDefault();

  /// <summary>An operation over argument types with a result type: what the tree verifier judges, the same for every instruction of that shape.</summary>
  private readonly record struct Shape(DirOperation Operation, IrType Type, IrType[] Arguments) {

    public bool Equals(Shape other)
      => this.Operation == other.Operation && this.Type == other.Type && this.Arguments.SequenceEqual(other.Arguments);

    public override int GetHashCode() {
      var hash = new HashCode();
      hash.Add(this.Operation);
      hash.Add(this.Type);
      foreach (var argument in this.Arguments)
        hash.Add(argument);
      return hash.ToHashCode();
    }

  }

  private sealed class Check(DirFunction function, DirModuleContext context, Dictionary<Shape, IReadOnlyList<string>> shapes, List<Diagnostic> diagnostics) {

    /// <summary>The name the tree function of a shape gets; its diagnostics begin with it.</summary>
    private const string TreeName = "dir";

    private readonly DominatorTree _dominators = DominatorTree.Compute(function);
    private readonly HashSet<(DirValue, DirBlock)> _undominated = [];

    /// <summary>The position of every instruction in its block.</summary>
    private readonly Dictionary<DirValue, int> _positions = function.Blocks
      .SelectMany(block => function.InstructionsOf(block).Select((value, index) => KeyValuePair.Create(value, index)))
      .ToDictionary();

    public void Run() {
      var entry = function.Entry;
      if (function.Predecessors(entry).Count > 0)
        this.Malformed(entry, "the entry block has predecessors");
      if (context.SignatureOf(function.Name) is { } signature && !signature.Parameters.SequenceEqual(function.Parameters.Select(function.TypeOf)))
        this.Malformed(entry, "entry parameters differ from the function's");

      foreach (var block in function.Blocks) {
        var instructions = function.InstructionsOf(block);
        for (var index = 0; index < instructions.Count; ++index) {
          var instruction = function.InstructionOf(instructions[index]);
          var origin = OriginOf(function, instruction.Result);
          foreach (var argument in instruction.Arguments)
            this.Dominated(argument, block, index, origin);
          this.Types(block, index, instruction);
          foreach (var rule in context.Rules.RulesFor(instruction.Operation))
            rule.Check(new DirRuleContext(function, block, index, instruction, context, diagnostics));
        }

        if (function.TerminatorOf(block) is not { } terminator) {
          this.Malformed(block, "no terminator");
          continue;
        }

        foreach (var operand in terminator.Operands.Concat(terminator.Edges.SelectMany(edge => edge.Arguments)))
          this.Dominated(operand, block, instructions.Count, null);
        this.Terminator(block, terminator);
      }
    }

    /// <summary>Whether the definition of a value dominates its use at a position of a block; a position past the instructions is the terminator.</summary>
    private void Dominated(DirValue value, DirBlock block, int position, SourceSpan? origin) {
      if (function.KindOf(value) == DirValueKind.Constant || !this._dominators.IsReachable(block))
        return;

      var holds = function.BlockOf(value) is { } definition
        && (definition == block
          ? function.KindOf(value) == DirValueKind.Parameter || this._positions[value] < position
          : this._dominators.StrictlyDominates(definition, block));
      if (!holds && this._undominated.Add((value, block)))
        diagnostics.Add(DataFlowDiagnostics.NotDominatedAt(function.Name, Name(function, value), Name(function, block), origin));
    }

    private void Types(DirBlock block, int index, DirInstruction instruction) {
      void Report(string problem) => diagnostics.Add(IllTyped(function, block, index, instruction.Result, problem));
      var name = OperationName(instruction);
      var arguments = instruction.Arguments.Select(function.TypeOf).ToArray();
      if (instruction.Operation is DirCall call) {
        this.Call(call, instruction, arguments, Report);
        return;
      }

      if (DirTreeForm.ArityOf(instruction.Operation) is { } arity && arity != arguments.Length) {
        Report($"'{name}' takes {Count(arity, "operand")}, it has {arguments.Length}");
        return;
      }

      // The operators name the type of their operands, so a wrong one is named against it.
      if (Named(instruction) is { } named) {
        var wrong = false;
        for (var position = 0; position < arguments.Length; ++position)
          if (DirSyntax.ExpectedOperand(instruction.Operation, named, position)! is var expected && arguments[position] != expected) {
            Report($"operand {position} of '{name}' has type {Name(arguments[position])}, expected {Name(expected)}");
            wrong = true;
          }

        if (wrong)
          return;
      }

      var form = DirTreeForm.Of(instruction, function);
      var computed = form.Expression?.Type ?? IrType.Void;
      if (computed != instruction.Type) {
        Report($"the result of '{name}' has type {Name(instruction.Type)}, expected {Name(computed)}");
        return;
      }

      var shape = new Shape(instruction.Operation, instruction.Type, arguments);
      if (!shapes.TryGetValue(shape, out var problems))
        shapes[shape] = problems = TreeProblems(form, computed);
      foreach (var problem in problems)
        Report($"'{name}' is not well-typed: {problem}");
    }

    private void Call(DirCall call, DirInstruction instruction, IrType[] arguments, Action<string> report) {
      if (context.SignatureOf(call.Callee) is not { } signature)
        return;

      var origin = OriginOf(function, instruction.Result);
      if (signature.Parameters.Count != arguments.Length)
        diagnostics.Add(DataFlowDiagnostics.CallArgumentsAt(function.Name, call.Callee, $" with {arguments.Length} arguments, it takes {signature.Parameters.Count}", origin));
      else
        for (var position = 0; position < arguments.Length; ++position)
          if (arguments[position] != signature.Parameters[position])
            diagnostics.Add(DataFlowDiagnostics.CallArgumentsAt(function.Name, call.Callee, $": argument {position} has type {Name(arguments[position])}, expected {Name(signature.Parameters[position])}", origin));

      if (instruction.Type != signature.ReturnType)
        report($"the result of 'call @{call.Callee}' has type {Name(instruction.Type)}, expected {Name(signature.ReturnType)}");
    }

    /// <summary>What the tree verifier says of the tree form of a shape, as a function of its own over one parameter per operand.</summary>
    private static IReadOnlyList<string> TreeProblems(DirTreeForm form, IrType type) {
      var body = form.Statement ?? (type == IrType.Void ? new IrExprStmt(form.Expression!) : new IrReturn(form.Expression));
      var tree = new IrFunction(TreeName, false, type, form.Operands, [], new IrBlock([body]));
      var prefix = $"ill-typed IR in '{TreeName}': ";
      return [.. IrVerifier.Verify(new IrModule(TreeName, [tree])).Select(diagnostic => diagnostic.Message.Replace(prefix, "", StringComparison.Ordinal))];
    }

    private void Terminator(DirBlock block, DirTerminator terminator) {
      void Report(string problem) => diagnostics.Add(DataFlowDiagnostics.IllTypedAt(function.Name, Name(function, block), "terminator", problem));
      switch (terminator) {
        case DirBranch branch when function.TypeOf(branch.Condition) != IrType.Bool:
          Report($"the condition of 'branch' has type {Name(function.TypeOf(branch.Condition))}, expected bool");
          break;
        case DirSwitch choice:
          if (!function.TypeOf(choice.Value).IsInteger)
            Report($"the selector of 'switch' has type {Name(function.TypeOf(choice.Value))}, expected an integer");
          foreach (var label in choice.Cases.GroupBy(@case => @case.Label).Where(group => group.Count() > 1).Select(group => group.Key))
            this.Malformed(block, "duplicate switch label " + label.ToString(CultureInfo.InvariantCulture));
          break;
        case DirReturn @return:
          var actual = @return.Value is { } value ? function.TypeOf(value) : IrType.Void;
          if (actual != function.ReturnType)
            Report($"the value of 'return' has type {Name(actual)}, expected {Name(function.ReturnType)}");
          break;
      }

      for (var index = 0; index < terminator.Edges.Count; ++index) {
        var edge = terminator.Edges[index];
        var parameters = function.ParametersOf(edge.Target);
        void Edge(string problem) => diagnostics.Add(DataFlowDiagnostics.EdgeArgumentsAt(function.Name, index, Name(function, block), Name(function, edge.Target), problem));
        if (edge.Arguments.Count != parameters.Count) {
          Edge($"passes {Count(edge.Arguments.Count, "argument")}, the target has {Count(parameters.Count, "parameter")}");
          continue;
        }

        for (var position = 0; position < parameters.Count; ++position)
          if (function.TypeOf(edge.Arguments[position]) is var type && type != function.TypeOf(parameters[position]))
            Edge($"argument {position} has type {Name(type)}, parameter has {Name(function.TypeOf(parameters[position]))}");
      }
    }

    private void Malformed(DirBlock block, string reason) => diagnostics.Add(DataFlowDiagnostics.MalformedAt(function.Name, Name(function, block), reason));

    /// <summary>The type an operator's name carries: its result type, or for a comparison the type of its first operand.</summary>
    private IrType? Named(DirInstruction instruction) => instruction.Operation switch {
      DirBinary { Op: IrBinaryOp.LogicalAnd or IrBinaryOp.LogicalOr } => IrType.Bool,
      DirBinary { IsTruthValued: true } when instruction.Arguments.Count > 0 => function.TypeOf(instruction.Arguments[0]),
      DirBinary or DirUnary => instruction.Type,
      _ => null
    };

    /// <summary>The operation as the text writes it, for example <c>add.i32</c> or <c>convert_wrap.i64</c>.</summary>
    private string OperationName(DirInstruction instruction) {
      if (instruction.Operation is DirCall call)
        return "call @" + call.Callee;

      var name = instruction.Operation is DirHost { Op: IrHostOp.Open } ? "host_open" : DirSyntax.NameOf(instruction.Operation);
      var typed = this.Named(instruction) ?? instruction.Type;
      return typed == IrType.Void ? name : $"{name}.{Name(typed)}";
    }

    private static string Count(int count, string noun) => $"{count.ToString(CultureInfo.InvariantCulture)} {noun}{(count == 1 ? "" : "s")}";

  }

}
