using System.Linq;

namespace Polypiler.Core.IR;

public static partial class IrModuleFormat {

  private sealed partial class Writer {

    /// <summary>The table of the frozen boundary (#3753), last, only when the module marks anything or lists a write.</summary>
    private void FrozenBoundary(IrModule module) {
      var boundary = module.FrozenBoundary;
      if (boundary.IsEmpty)
        return;

      writer.Write(FrozenTable);
      this.Count(boundary.Fields.Count);
      foreach (var field in boundary.Fields)
        this.Field(field);

      this.Count(boundary.Globals.Count);
      foreach (var global in boundary.Globals)
        this.Global(global);

      this.Count(boundary.Constants.Count);
      foreach (var constant in boundary.Constants)
        this.Count(this._constants[constant]);

      this.Count(boundary.Results.Count);
      foreach (var result in boundary.Results)
        writer.Write(result);

      this.Count(boundary.Writes.Count);
      foreach (var write in boundary.Writes) {
        writer.Write(write.Code);
        this.Count((int)write.Severity);
        writer.Write(write.Message);
        writer.Write(write.File ?? "");
        this.Count(write.Line);
        this.Count(write.Column);
        this.Count(write.ExitCode is { } code ? (int)code + 1 : 0);
        writer.Write(write.Rule ?? "");
      }
    }

  }

  private sealed partial class Reader {

    /// <summary>The table of the frozen boundary, when the bytes go on with it; any other byte is left for the check of the end.</summary>
    private IrFrozenBoundary FrozenBoundary() {
      var stream = reader.BaseStream;
      if (stream.Position == stream.Length)
        return IrFrozenBoundary.None;

      if (reader.ReadByte() != FrozenTable) {
        --stream.Position;
        return IrFrozenBoundary.None;
      }

      var fields = this.List(this.Field);
      var globals = this.List(() => Of(this._globals, this.Count(), "global"));
      var constants = this.List(() => Of(this._constants, this.Count(), "constant"));
      var results = this.List(reader.ReadString);
      var writes = this.List(() => {
        var code = reader.ReadString();
        var severity = (DiagnosticSeverity)this.Count();
        var message = reader.ReadString();
        var file = reader.ReadString();
        var line = this.Count();
        var column = this.Count();
        var exit = this.Count();
        var rule = reader.ReadString();
        return new Diagnostic(code, severity, message, file.Length == 0 ? null : file, line, column) {
          ExitCode = exit == 0 ? null : (ExitCode)(exit - 1), Rule = rule.Length == 0 ? null : rule
        };
      });
      return new IrFrozenBoundary(fields, globals, constants, results, writes);
    }

  }

}
