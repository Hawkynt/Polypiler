using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

public static partial class CppEmitter {

  // The writes, random numbers and the clocks of the host (#3244, ADR 0010). The rest of the process and the files are refused by name.
  private sealed partial class Writer {

    /// <summary>A host operation: a helper where the library takes more than one call, the wait as the library has it.</summary>
    private string EmitHost(IrHost operation) {
      switch (operation.Op) {
        case IrHostOp.WriteOutput or IrHostOp.WriteError:
          this._sourceIncludes.Add("<iostream>");
          return $"std::{(operation.Op == IrHostOp.WriteOutput ? "cout" : "cerr")} << {this.EmitWritten(operation.Arguments[0])}";
        case IrHostOp.Random:
          return this.CallHost(CppHelpers.HostRandom, operation);
        case IrHostOp.SecureRandomBytes:
          return this.CallHost(CppHelpers.HostSecureBytes, operation);
        case IrHostOp.WallClock:
          return this.CallHost(CppHelpers.HostWallClock, operation);
        case IrHostOp.MonotonicClock:
          return this.CallHost(CppHelpers.HostMonotonicClock, operation);
        case IrHostOp.Sleep:
          this._sourceIncludes.UnionWith(["<chrono>", "<thread>"]);
          return $"std::this_thread::sleep_for(std::chrono::nanoseconds({this.EmitAlone(operation.Arguments[0])}))";
        default:
          return this.ReportUnsupportedConstruct($"host operation '{IrHostOperations.Name(operation.Op)}'");
      }
    }

    private string CallHost(string helper, IrHost operation) {
      this.UseHelper(helper);
      return $"{helper}({string.Join(", ", operation.Arguments.Select(this.EmitAlone))})";
    }

  }

}
