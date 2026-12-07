using System.Linq;
using Polypiler.Core.Frontends.Python.Ast;
using Polypiler.Core.Frontends.Python.Model;
using Polypiler.Core.IR;
using static Polypiler.Core.Frontends.Python.Lowering.Ir;

namespace Polypiler.Core.Frontends.Python.Lowering;

/// <summary>
/// <c>time</c> on the clock of the IR (#2068, #2067): <c>time()</c>, <c>monotonic()</c> and
/// <c>perf_counter()</c> as CPython divides the nanoseconds into a <c>float</c> of seconds, their
/// <c>_ns</c> forms as the nanoseconds themselves, and <c>sleep(secs)</c> of an <c>int</c>, a
/// <c>bool</c> or a <c>float</c> with CPython's checks.
/// </summary>
internal sealed partial class FunctionLowering {

  /// <summary>A call of a function of <c>time</c>; a keyword or a count of arguments CPython refuses is refused here with its <c>TypeError</c>.</summary>
  private (IrExpr, PyType) Time(PyNode call, string name) {
    if (name is "struct_time" or "gmtime" or "localtime" or "mktime" or "asctime" or "ctime" or "strftime")
      return this.Calendar(call, name);

    var arguments = call.Nodes("args");
    var sleep = name == "sleep";
    if (call.Nodes("keywords").Count > 0 || arguments.Count != (sleep ? 1 : 0))
      throw this.Unsupported(call, $"{this.Quote(call)}, which raises TypeError,");

    if (sleep)
      return (this.Sleep(call, arguments[0]), PyType.None);

    var clock = this.Effect(IrHost.Of(name.StartsWith("time", System.StringComparison.Ordinal) ? IrHostOp.WallClock : IrHostOp.MonotonicClock));
    return name.EndsWith("_ns", System.StringComparison.Ordinal)
      ? (Exact(clock), PyType.Int)
      : (Binary(IrBinaryOp.Divide, Convert(IrType.F64, clock), Float(1e9)), PyType.Float);
  }

  /// <summary><c>time.sleep(secs)</c>: the seconds as nanoseconds, checked as CPython checks them, then the sleep of the host.</summary>
  private IrExpr Sleep(PyNode call, PyNode argument) {
    var value = this.Value(argument);
    return value.Type.Kind switch {
      PyKind.Float => this.Effect(this.Helpers.SleepFloat(value.Value)),
      PyKind.Int or PyKind.Bool => this.Effect(this.Helpers.SleepInt(this.Integer(value).Item1)),
      _ => throw this.Unsupported(call, $"{this.Quote(call)} of a value of the type {value.Type}, which raises TypeError,")
    };
  }

}
