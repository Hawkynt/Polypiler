namespace Polypiler.Core.IR;

public static partial class IrInterpreter {

  private sealed partial class Machine {

    /// <summary>A monitor, on the one thread of the interpreter: the target, which traps where it is <c>null</c>, then the body.</summary>
    private Flow Monitor(IrMonitor monitor, Frame frame) {
      NotNull(this.Evaluate(monitor.Target, frame));
      return this.Run(monitor.Body, frame);
    }

  }

}
