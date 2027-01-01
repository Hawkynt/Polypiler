using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.DataFlow;
using Polypiler.Core.IR;

namespace Polypiler.Core.Optimize.DataFlow;

/// <summary>
/// O0603 (#2212): removes the block parameters nothing needs, with the instructions that only compute their
/// arguments. A value is needed when a terminator reads it, when an instruction that may trap or has an
/// effect reads it, when a needed instruction reads it, or when it is passed to a needed parameter. Every
/// other parameter of a block other than the entry is removed with its argument on every edge, and every
/// other instruction, each pure and so free to drop, with it.
/// </summary>
public sealed class O0603DeadBlockParameterRemoval : IDirPass {

  /// <summary>The optimization number.</summary>
  public const string Id = "O0603";

  /// <summary>What the pass does.</summary>
  public const string Name = "dead block-parameter removal";

  string IDirPass.Id => Id;

  string IDirPass.Name => Name;

  /// <summary>A function with a loop or a conditional: the joins where a parameter can be dead.</summary>
  /// <param name="function">The function.</param>
  /// <returns><see langword="true"/> when a statement of it holds a block.</returns>
  public bool Wants(IrFunction function) => function.Body.Statements.Any(statement => IrTree.Blocks(statement).Any());

  /// <inheritdoc/>
  public bool Run(DirFunction function, DirPassContext context) {
    var needed = new HashSet<DirValue>();
    var work = new Stack<DirValue>();
    void Need(DirValue value) {
      if (needed.Add(value))
        work.Push(value);
    }

    // The edges into each parameter, so that a needed parameter needs what every edge passes it.
    var incoming = new Dictionary<DirValue, List<DirValue>>();
    foreach (var block in function.Blocks) {
      if (function.TerminatorOf(block) is not { } terminator)
        continue;

      foreach (var operand in terminator.Operands)
        Need(operand);
      foreach (var edge in terminator.Edges) {
        var parameters = function.ParametersOf(edge.Target);
        for (var position = 0; position < edge.Arguments.Count && position < parameters.Count; ++position) {
          if (!incoming.TryGetValue(parameters[position], out var arguments))
            incoming[parameters[position]] = arguments = [];
          arguments.Add(edge.Arguments[position]);
        }
      }

      foreach (var value in function.InstructionsOf(block))
        if (!IsPure(function, function.InstructionOf(value)))
          Need(value);
    }

    foreach (var parameter in function.Parameters)
      Need(parameter);

    while (work.TryPop(out var value)) {
      context.Spend(1);
      switch (function.KindOf(value)) {
        case DirValueKind.Instruction:
          foreach (var argument in function.InstructionOf(value).Arguments)
            Need(argument);
          break;
        case DirValueKind.Parameter:
          foreach (var argument in incoming.GetValueOrDefault(value) ?? [])
            Need(argument);
          break;
      }
    }

    var changed = false;
    foreach (var block in function.Blocks.Skip(1)) {
      var parameters = function.ParametersOf(block);
      for (var position = parameters.Count - 1; position >= 0; --position) {
        context.Spend(1);
        if (needed.Contains(parameters[position]))
          continue;

        context.Apply($"parameter {function.NameOf(parameters[position]) ?? parameters[position].ToString()} of block {function.NameOf(block) ?? block.ToString()}");
        function.RemoveParameter(block, position);
        changed = true;
      }
    }

    if (changed)
      foreach (var value in function.Blocks.SelectMany(function.InstructionsOf).Where(value => !needed.Contains(value)).ToList())
        function.RemoveInstruction(value);

    return changed;
  }

  /// <summary>
  /// Whether an instruction may be dropped when nothing reads it: an operator or a conversion over booleans
  /// and fixed-size numbers that neither traps nor has an effect.
  /// </summary>
  private static bool IsPure(DirFunction function, DirInstruction instruction) => instruction.Operation switch {
    DirBinary { Op: IrBinaryOp.Divide or IrBinaryOp.Remainder or IrBinaryOp.AddChecked or IrBinaryOp.SubtractChecked or IrBinaryOp.MultiplyChecked } => false,
    DirUnary { Op: IrUnaryOp.NegateChecked } => false,
    DirConvert { Mode: IrConversion.Trap } => false,
    DirBinary or DirUnary or DirConvert => Scalar(instruction.Type) && instruction.Arguments.All(argument => Scalar(function.TypeOf(argument))),
    _ => false
  };

  private static bool Scalar(IrType type) => type.Kind is IrTypeKind.Bool or (>= IrTypeKind.I8 and <= IrTypeKind.F64);

}
