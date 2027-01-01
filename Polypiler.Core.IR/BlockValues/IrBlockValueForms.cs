using System;

namespace Polypiler.Core.IR;

/// <summary>
/// The forms a target writes a block value in (#1994) where it does not run first in its statement: a
/// row of the target's capabilities, which legalization passes to <see cref="IrBlockValues.Lower(IrModule, IrBlockValueForms)"/>.
/// Every target writes a block value that runs first in its statement, as statements in front of it.
/// </summary>
[Flags]
public enum IrBlockValueForms {

  /// <summary>Only the statements in front of the statement.</summary>
  None = 0,

  /// <summary>The call of a lambda made where the block value stands, which assigns the variables of the function it captures.</summary>
  Lambda = 1,

  /// <summary>
  /// A block value whose body only declares and assigns variables and evaluates expressions (<see cref="IrBlockValues.IsAssignments"/>)
  /// as one expression where it stands: Python's tuple of assignment expressions, evaluated left to right, whose last element is the value.
  /// </summary>
  Assignments = 2

}
