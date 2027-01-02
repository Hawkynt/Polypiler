using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.Go.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go;

public static partial class GoEmitter {

  // The files of the host (#4583, ADR 0010): an open file is a type of the package around an os.File, an
  // operation on a path a helper. What fails panics with a plyFileError, which keeps the kind and the path an
  // IoError has; a module that has files or asks for either makes its own of that type too.
  private sealed partial class Writer {

    /// <summary>Whether an <c>IoError</c> of the module has a kind and a path: a file operation makes one, or the program makes or reads one with them.</summary>
    private bool _tellsIoErrors;

    /// <summary>Finds out what a node says of the files: whether an <c>IoError</c> has a kind, and which traps of a file there are.</summary>
    private void FindFiles(IrExpr node) {
      if (node is IrHost { Op: IrHostOp.Read or IrHostOp.ReadLine or IrHostOp.WriteFile })
        this._unraised.ExceptWith([GoHelpers.FileClosed, GoHelpers.UnsupportedOperation]);

      if (node is IrIntrinsic operation && IsStreamCall(operation)) {
        this._unraised.ExceptWith(operation.Op == IrIntrinsicOp.StreamReadExact ? [GoHelpers.FileClosed, GoHelpers.StreamEnded] : [GoHelpers.FileClosed]);
        this._tellsIoErrors = true;
      }

      this._tellsIoErrors |= node is IrHost { Op: var op } && IrHostOperations.IsFile(op)
        || node is IrNew { Constructor: var made } && ReferenceEquals(made, IrExceptionClass.IoErrorOfKind)
        || node is IrFieldLoad { Field: var field } && (ReferenceEquals(field, IrExceptionClass.Kind) || ReferenceEquals(field, IrExceptionClass.Path));
    }

    /// <summary>A helper of the files and those it calls.</summary>
    private GoIdent FileHelper(string name) {
      foreach (var part in GoHelpers.PartsOfFile(name))
        this.Helper(part);

      return this.Helper(name);
    }

    /// <summary>The pointer to an open file, <c>*plyTextFile</c> or <c>*plyBinaryFile</c>.</summary>
    private GoStar FileType(IrType type) => new(this.FileHelper(type == IrHostFiles.BinaryFileType ? GoHelpers.BinaryFile : GoHelpers.TextFile));

    /// <summary>The error of an <c>IoError</c> the program makes, with the kind it names or none.</summary>
    private GoExpr FileErrorOf(GoExpr message, IrExpr? kind) {
      var fields = new List<GoExpr>();
      if (kind is not null)
        fields.Add(new GoKeyValue(Name("kind"), this.Expression(kind)));

      fields.Add(new GoKeyValue(Name("err"), Call(Member("errors", "New"), message)));
      return new GoUnary("&", new GoComposite(this.Helper(GoHelpers.FileError), fields));
    }

    /// <summary>The kind or the path of an <c>IoError</c>, which has to be one.</summary>
    private GoExpr IoErrorField(IrFieldLoad load) {
      var error = this.Expression(load.Target);
      return this.CallFile(ReferenceEquals(load.Field, IrExceptionClass.Kind) ? GoHelpers.IoKind : GoHelpers.IoPath, load.Type, this.IsObject(load.Target) ? error : Call(this.Helper(GoHelpers.NotNilError), error));
    }

    private GoCall CallFile(string name, IrType type, params GoExpr[] arguments) => new(this.FileHelper(name), arguments) { Type = type };

    /// <summary>An operation on a file or a path; <see langword="null"/> for one of the process or the clock.</summary>
    private GoCall? FileOperation(IrHost operation) {
      GoCall OnPath(string helper) => this.CallFile(helper, operation.Type, this.Operands(operation.Arguments));
      GoCall OnFile(string method) {
        var operands = this.Operands(operation.Arguments);
        // The nil slice writes nothing, where a null reference is no array.
        if (operands.Length > 1 && operation.Arguments[1].Type.IsArray)
          operands[1] = this.Measured(operation.Arguments[1], operands[1]);

        return new GoCall(new GoSelector(operands[0], method), [.. operands.Skip(1)]) { Type = operation.Type };
      }

      return operation.Op switch {
        IrHostOp.Open => this.Open(operation.File!, this.Expression(operation.Arguments[0]), operation.Type),
        IrHostOp.Input => OnPath(this._streams == IrTextEncoding.Latin1 ? GoHelpers.InputBytes : GoHelpers.Input),
        IrHostOp.Read => OnFile("read"),
        IrHostOp.ReadLine => OnFile("readLine"),
        IrHostOp.WriteFile => OnFile("write"),
        IrHostOp.Close => OnFile("close"),
        IrHostOp.Exists => OnPath(GoHelpers.PathExists),
        IrHostOp.IsDirectory => OnPath(GoHelpers.IsDirectory),
        IrHostOp.Remove => OnPath(GoHelpers.RemoveFile),
        IrHostOp.MakeDirectory => OnPath(GoHelpers.MakeDirectory),
        IrHostOp.RemoveDirectory => OnPath(GoHelpers.RemoveDirectory),
        IrHostOp.List => OnPath(GoHelpers.ListDirectory),
        IrHostOp.Size => OnPath(GoHelpers.FileSize),
        IrHostOp.Modified => OnPath(GoHelpers.Modified),
        IrHostOp.Rename => OnPath(GoHelpers.Rename),
        IrHostOp.WorkingDirectory => OnPath(GoHelpers.WorkingDirectory),
        IrHostOp.StreamOpen => OnPath(GoHelpers.OpenStream),
        IrHostOp.StreamCreate => OnPath(GoHelpers.CreateStream),
        _ => null
      };
    }

    /// <summary>The open of a file, <c>plyOpenText(path, os.O_RDONLY, "utf-8", "universal")</c>.</summary>
    private GoCall Open(IrFileOpen file, GoExpr path, IrType type) {
      static GoExpr Flags(params string[] names) => names.Select(name => (GoExpr)Member("os", name)).Aggregate((all, next) => new GoBinary(all, "|", next));
      var flags = file.Mode switch {
        IrHostMode.Read => Flags("O_RDONLY"),
        IrHostMode.Write => Flags("O_WRONLY", "O_CREATE", "O_TRUNC"),
        IrHostMode.Append => Flags("O_WRONLY", "O_CREATE", "O_APPEND"),
        _ => Flags("O_WRONLY", "O_CREATE", "O_EXCL")
      };
      return file is { Encoding: { } encoding, Newline: { } newline }
        ? this.CallFile(GoHelpers.OpenText, type, path, flags, new GoString(IrHostFiles.Name(encoding)), new GoString(newline switch {
          IrNewline.Universal => "universal",
          IrNewline.Untranslated => "",
          IrNewline.Lf => "\n",
          IrNewline.Crlf => "\r\n",
          _ => "\r"
        }))
        : this.CallFile(GoHelpers.OpenBinary, type, path, flags);
    }

  }

}
