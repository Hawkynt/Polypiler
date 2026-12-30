using System.Linq;

namespace Polypiler.Core.IR;

public static partial class IrInterpreter {

  private sealed partial class Machine {

    /// <summary>
    /// A foreign call, or the last error one left (#1332). The interpreter has no native library to call and is no
    /// oracle for one: the arguments are evaluated, left to right, and then it traps <see cref="IrTrap.InvalidOperation"/>
    /// - the <see cref="IrForeign.Trap"/>. A run of <see cref="Run"/> calls the model of its options instead (#119).
    /// </summary>
    private object Foreign(IrExpr expression, Frame frame) {
      var arguments = IrTree.Operands(expression).Select(argument => this.Evaluate(argument, frame)).ToArray();
      if (this.Session is { } session)
        return session.External(expression, arguments)!;

      throw new IrTrapException(IrTrap.InvalidOperation);
    }

  }

}
