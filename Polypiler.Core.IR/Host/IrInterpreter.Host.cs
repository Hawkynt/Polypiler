using System;

namespace Polypiler.Core.IR;

public static partial class IrInterpreter {

  /// <summary>What a host operation says when the run has no host to run it against.</summary>
  public const string NoHost = "This invocation has no host; instantiate the module with InstantiateHosted to run host operations.";

  private sealed partial class Machine {

    /// <summary>The host the host operations run against; <see langword="null"/> when the caller gave none.</summary>
    public IIrHost? Host { get; init; }

    /// <summary>Whether the process is ending: no finally block runs any more.</summary>
    private bool Exiting { get; set; }

    /// <summary>A host operation (ADR 0010), run against the host; a null string written writes nothing.</summary>
    private object HostOperation(IrHost operation, Frame frame) {
      var operands = new object[operation.Arguments.Count];
      for (var index = 0; index < operands.Length; ++index)
        operands[index] = this.Evaluate(operation.Arguments[index], frame);

      var host = this.Host ?? throw new InvalidOperationException(NoHost);
      switch (operation.Op) {
        case IrHostOp.Arguments:
          var list = new ListValue();
          list.Items.AddRange(host.Arguments);
          return list;
        case IrHostOp.WriteOutput or IrHostOp.WriteError:
          if (operands[0] is string text)
            host.Write(operation.Op == IrHostOp.WriteOutput ? IrHostStream.Output : IrHostStream.Error, text);

          return NullReference.Value;
        case IrHostOp.Exit:
          this.Exiting = true;
          throw new IrExitException((int)System.Convert.ToInt64(operands[0], System.Globalization.CultureInfo.InvariantCulture));
        case IrHostOp.Environment:
          return operands[0] is string name && host.Environment(name) is { } value ? value : NullReference.Value;
        default:
          return host.Platform;
      }
    }

  }

}
