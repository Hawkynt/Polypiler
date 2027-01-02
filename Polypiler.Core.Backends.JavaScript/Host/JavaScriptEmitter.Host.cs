using System;
using Polypiler.Core.Backends.JavaScript.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.JavaScript;

public static partial class JavaScriptEmitter {

  /// <summary>A host operation as the writer writes it, outside any module: how a test reaches the arms of its switch (#2978).</summary>
  internal static JsExpression HostOperation(IrHost operation) => new Writer(JavaScriptProfile.Default, JavaScriptCapabilities.Standard).Host(operation);

  private sealed partial class Writer {

    /// <summary>Whether the standard streams of the module are a byte per character (#3977).</summary>
    private bool WritesBytes => this._module?.StandardStreams == IrTextEncoding.Latin1;

    /// <summary>
    /// A host operation (ADR 0010) on node: <c>process.argv</c> after the script, a write to
    /// <c>process.stdout</c> or <c>process.stderr</c>, <c>process.exit</c>, <c>process.env</c> and
    /// <c>process.platform</c>, the script's path in <c>process.argv</c>, <c>Math.random()</c>, and the files through node's <c>fs</c> (#1760). A profile without node's
    /// process refuses it, once per operation. Standard input is file descriptor 0 (#1844). The directories (#1942) are <c>mkdirSync</c>,
    /// <c>rmdirSync</c>, <c>readdirSync</c> sorted by code unit, and <c>statSync</c>'s size.
    /// </summary>
    internal JsExpression Host(IrHost operation) {
      if (IrHostOperations.IsZoneRecord(operation.Op)) {
        // Neither Intl nor the offsets give the zone file's type record (#2077): Dublin keeps daylight time in winter, and Intl's short names are no abbreviations.
        var refusal = IrHostOperations.Refusal(operation.Op, this._profile.LevelName);
        if (this._refused.Add(refusal))
          this._problems.Add(InexpressibleDescriptor.At(refusal));

        this.Text(operation.Arguments[0]);
        return new JsNull();
      }

      if (IrHostOperations.IsFileStatus(operation.Op)) {
        // The status of a path (#2720) has no helper on node yet.
        var refusal = IrHostOperations.StatusRefusal(operation.Op, "JavaScript");
        if (this._refused.Add(refusal))
          this._problems.Add(InexpressibleDescriptor.At(refusal));

        foreach (var argument in operation.Arguments)
          this.Text(argument);

        return new JsNull();
      }

      if (IrHostOperations.IsClock(operation.Op))
        return this.Clock(operation);

      // A random number is the language's own, on every host (#2574).
      if (operation.Op == IrHostOp.Random)
        return Invoke("Math.random");

      // Secure random bytes come from node's crypto module (#2687), which process.getBuiltinModule gives as it gives fs.
      if (!this._capabilities.Has(IrHostOperations.IsFile(operation.Op) || operation.Op == IrHostOp.SecureRandomBytes ? "process.getBuiltinModule" : "process", this._profile)) {
        // A write of the process and one of a file share their name, not their refusal.
        var refusal = IrHostOperations.Refusal(operation.Op, this._profile.LevelName);
        if (this._refused.Add(refusal))
          this._problems.Add(InexpressibleDescriptor.At(refusal));

        // The operands are written still, so that an operation in one is refused too.
        foreach (var argument in operation.Arguments)
          this.Text(argument);

        return new JsNull();
      }

      return operation.Op switch {
        IrHostOp.Arguments => this.Helper("$hostArgs", (IrExpr[])[]),
        IrHostOp.WriteOutput => this.Helper(this.WritesBytes ? "$hostWriteBytes" : "$hostWrite", [Dotted("process.stdout"), this.Text(operation.Arguments[0])]),
        IrHostOp.WriteError => this.Helper(this.WritesBytes ? "$hostWriteBytes" : "$hostWrite", [Dotted("process.stderr"), this.Text(operation.Arguments[0])]),
        IrHostOp.Exit => Invoke("process.exit", this.Text(operation.Arguments[0])),
        IrHostOp.Environment => this.Helper("$hostEnv", [this.Text(operation.Arguments[0])]),
        IrHostOp.Platform => this.Helper("$hostPlatform", (IrExpr[])[]),
        IrHostOp.Program => this.Helper("$hostProgram", (IrExpr[])[]),
        IrHostOp.SecureRandomBytes => this.Helper("$hostSecure", operation.Arguments[0]),
        IrHostOp.Open => this.Helper("$fileOpen", [
          this.Text(operation.Arguments[0]),
          new JsNumber((int)operation.File!.Mode),
          new JsBoolean(operation.File.Binary),
          new JsNumber((int)(operation.File.Encoding ?? 0)),
          new JsNumber((int)(operation.File.Newline ?? 0))
        ]),
        IrHostOp.Read or IrHostOp.ReadLine => this.Helper("$fileRead", [this.Text(operation.Arguments[0]), new JsBoolean(operation.Op == IrHostOp.ReadLine)]),
        IrHostOp.WriteFile => this.Helper("$fileWrite", operation.Arguments[0], operation.Arguments[1]),
        IrHostOp.Close => this.Helper("$fileClose", operation.Arguments[0]),
        IrHostOp.Exists => this.Helper("$fileExists", operation.Arguments[0]),
        IrHostOp.Input => this.Helper(this.WritesBytes ? "$fileInputBytes" : "$fileInput", (IrExpr[])[]),
        IrHostOp.MakeDirectory => this.Helper("$dirMake", operation.Arguments[0]),
        IrHostOp.RemoveDirectory => this.Helper("$dirRemove", operation.Arguments[0]),
        IrHostOp.List => this.Helper("$dirList", operation.Arguments[0]),
        IrHostOp.Size => this.Helper("$fileSize", operation.Arguments[0]),
        IrHostOp.Remove => this.Helper("$fileRemove", operation.Arguments[0]),
        // An operation without an arm is a defect of this switch, never another operation (#2978).
        _ => throw new ArgumentException($"The host operation '{IrHostOperations.Name(operation.Op)}' has no form in the JavaScript backend.", nameof(operation))
      };
    }

    /// <summary>
    /// An operation of the clock (#2068), which every host has: <c>Date.now()</c> for the wall clock and
    /// the zone, node's <c>process.hrtime</c> or <c>performance.now()</c> for the monotonic clock, and a
    /// sleep by <c>Atomics.wait</c> where the thread may block, else a busy wait.
    /// </summary>
    private JsExpression Clock(IrHost operation) => operation.Op switch {
      IrHostOp.WallClock => this.Helper("$clockWall", (IrExpr[])[]),
      IrHostOp.LocalOffset => this.Helper("$clockOffset", operation.Arguments[0]),
      IrHostOp.MonotonicClock => this.Helper("$clockMono", (IrExpr[])[]),
      _ => this.Helper("$clockSleep", operation.Arguments[0])
    };

  }

}
