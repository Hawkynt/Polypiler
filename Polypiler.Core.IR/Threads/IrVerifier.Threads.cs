namespace Polypiler.Core.IR;

public static partial class IrVerifier {

  private sealed partial class FunctionCheck {

    /// <summary>A monitor: its target is a reference to a class instance, an object that has a monitor; its body is a block like any other.</summary>
    private void Monitor(IrMonitor monitor) {
      this.Expression(monitor.Target);
      this.Require(monitor.Target.Type.IsObject, $"the target of a monitor is {monitor.Target.Type}, not a reference to an object");
      this.Block(monitor.Body);
    }

  }

}
