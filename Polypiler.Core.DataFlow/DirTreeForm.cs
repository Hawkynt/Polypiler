using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.DataFlow;

/// <summary>
/// An instruction as the tree node that means it, over one variable per argument (ADR 0015 §2): the
/// interpreter evaluates the node, and the verifier holds it to the rules of the tree verifier.
/// </summary>
/// <param name="Expression">The node of an instruction that computes a value or has an effect as an expression.</param>
/// <param name="Statement">The node of an instruction that is a statement of the tree: a store into an element.</param>
/// <param name="Operands">One variable per argument, <c>o0</c>, <c>o1</c>, … of the argument's type.</param>
internal sealed record DirTreeForm(IrExpr? Expression, IrStmt? Statement, IrLocal[] Operands) {

  /// <summary>The number of arguments an operation takes, or <see langword="null"/> for any number.</summary>
  /// <param name="operation">The operation.</param>
  /// <returns>The count for the operations whose tree node has fixed operands.</returns>
  public static int? ArityOf(DirOperation operation) => operation switch {
    DirBinary or DirLoadElement => 2,
    DirUnary or DirConvert or DirArrayLength or DirNewArray => 1,
    DirStoreElement => 3,
    _ => null
  };

  /// <summary>The tree form of an instruction other than a call, whose arguments number <see cref="ArityOf"/>.</summary>
  /// <param name="instruction">The instruction.</param>
  /// <param name="function">The function that holds it, which gives the types of the arguments.</param>
  /// <returns>The form.</returns>
  public static DirTreeForm Of(DirInstruction instruction, DirFunction function) {
    var operands = instruction.Arguments.Select((argument, index) => new IrLocal($"o{index}", function.TypeOf(argument))).ToArray();
    var reads = operands.Select(IrExpr (operand) => new IrLocalRef(operand)).ToArray();
    return instruction.Operation switch {
      DirStoreElement => new DirTreeForm(null, new IrStore(reads[0], reads[1], reads[2]), operands),
      var operation => new DirTreeForm(operation switch {
        DirBinary binary => new IrBinary(binary.Op, reads[0], reads[1]),
        DirUnary unary => new IrUnary(unary.Op, reads[0]),
        DirConvert conversion => new IrConvert(instruction.Type, reads[0], conversion.Mode),
        DirIntrinsic intrinsic => new IrIntrinsic(intrinsic.Op, instruction.Type, reads),
        DirLoadElement => new IrArrayLoad(reads[0], reads[1]),
        DirArrayLength => new IrArrayLength(reads[0]),
        DirNewArray => new IrNewArray(instruction.Type, reads[0]),
        _ => new IrHost(((DirHost)operation).Op, instruction.Type, reads)
      }, null, operands)
    };
  }

}
