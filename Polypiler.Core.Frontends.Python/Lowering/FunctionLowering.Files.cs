using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.Python.Ast;
using Polypiler.Core.Frontends.Python.Model;
using Polypiler.Core.Frontends.Python.Typing;
using Polypiler.Core.IR;
using static Polypiler.Core.Frontends.Python.Lowering.Ir;

namespace Polypiler.Core.Frontends.Python.Lowering;

/// <summary>
/// The files of the host (#1761): <c>open()</c> onto the IR's open (ADR 0010), the methods and
/// <c>closed</c> of a file object, <c>for line in f</c>, <c>os.path.exists</c>, <c>os.remove</c>, and
/// <c>errno</c>, <c>filename</c> and <c>strerror</c> of an OS exception. The encoding is UTF-8 where the
/// call names none, never the locale (ADR 0010 item 4).
/// </summary>
internal sealed partial class FunctionLowering {

  /// <summary>The class of a file object, declared by the module on first use.</summary>
  private PyFileClass FileClass(PyType file) {
    var type = PyFileClass.Of(file.Element!.Kind == PyKind.Bytes);
    if (this._context.Files.Add(type)) {
      this._context.Types.Add(type.Type);
      this._context.Made.Add(type.ConstructorFunction());
    }

    return type;
  }

  /// <summary>
  /// <c>open(file, mode, encoding=…, newline=…)</c>: the mode, the encoding and the newline are constants.
  /// What CPython refuses of them raises its exception where CPython raises it: <c>ValueError</c> for a
  /// mode, or an encoding or a newline given to a binary file, before the file is opened; <c>ValueError</c>
  /// for a newline and then <c>LookupError</c> for an encoding no codec has after it was opened - created
  /// or emptied as its mode says - and closed again.
  /// </summary>
  private (IrExpr, PyType) Open(PyNode call) {
    var arguments = Files.Arguments(call);
    if (arguments.Other.Count > 0)
      throw this.Refuse(call, PythonFrontend.UnresolvedDescriptor, $"'open(…, {arguments.Other[0]}=…)' is neither part of this import nor in the Python call map");

    if (arguments.File is null)
      throw this.Unsupported(call, this.Quote(call));

    var modeText = arguments.Mode is null ? "r" : Files.Text(arguments.Mode) ?? throw this.Unsupported(arguments.Mode, $"open() of the mode {this.Quote(arguments.Mode)}, which is no constant,");
    var encodingName = arguments.Encoding is null || Files.IsNone(arguments.Encoding) ? null
      : Files.Text(arguments.Encoding) ?? throw this.Unsupported(arguments.Encoding, $"open() of the encoding {this.Quote(arguments.Encoding)}, which is no constant,");
    var newlineGiven = arguments.Newline is not null && !Files.IsNone(arguments.Newline);
    var newlineText = !newlineGiven ? null
      : Files.Text(arguments.Newline) ?? throw this.Unsupported(arguments.Newline!, $"open() of the newline {this.Quote(arguments.Newline!)}, which is no constant,");
    if (encodingName is not null && Files.Encoding(encodingName) is null && Files.IsOtherCodec(encodingName))
      throw this.Refuse(arguments.Encoding!, PythonFrontend.UnresolvedDescriptor, $"'open(…, encoding='{encodingName}')' is neither part of this import nor in the Python call map");

    var parsed = Files.Mode(modeText);
    if (parsed is { Updating: true })
      throw this.Refuse(arguments.Mode!, PythonFrontend.UnresolvedDescriptor, $"'open(…, '{modeText}')' is neither part of this import nor in the Python call map");

    var type = parsed is { Binary: true } || (parsed is null && Files.IsBinary(call)) ? PyType.BinaryFile : PyType.TextFile;
    var file = this.FileClass(type);
    var path = this.Value(arguments.File);
    if (path.Type.Kind != PyKind.Str)
      throw this.Unsupported(arguments.File, $"open() of a path of the type {path.Type}");

    // The path is evaluated before CPython looks at the other arguments, which are constants.
    var refused = parsed is null ? $"invalid mode: '{modeText}'"
      : parsed.Value.Binary && encodingName is not null ? "binary mode doesn't take an encoding argument"
      : parsed.Value.Binary && newlineGiven ? "binary mode doesn't take a newline argument"
      : null;
    if (refused is not null)
      return (this.Effect(this.Helpers.FileThrow(ValueError(refused), file, null)), type);

    var (mode, binary, _) = parsed!.Value;
    IrExpr? wrapping = newlineGiven && Files.Newline(newlineText) is null ? ValueError($"illegal newline value: {newlineText}")
      : encodingName is not null && Files.Encoding(encodingName) is null ? this.NewDeclared("LookupError", $"unknown encoding: {encodingName}")
      : null;
    if (wrapping is not null)
      return (this.Effect(this.Helpers.FileThrow(wrapping, file, IrHost.Open(path.Value, IrFileOpen.Bytes(mode)))), type);

    var how = binary ? IrFileOpen.Bytes(mode) : IrFileOpen.Text(mode, encodingName is null ? IrTextEncoding.Utf8 : Files.Encoding(encodingName)!.Value, Files.Newline(newlineText)!.Value);
    var opened = new IrNew(IrType.Object(file.Type), file.Constructor, [IrHost.Open(path.Value, how), Bool(mode == IrHostMode.Read), Bool(mode != IrHostMode.Read)]);
    return (this.Effect(opened), type);
  }

  private static IrNew ValueError(string message)
    => new(IrType.Object(IrExceptionClass.ArgumentException), IrExceptionClass.Constructor(IrExceptionClass.ArgumentException, 1), [new IrStrConst(message)]);

  private IrNew NewDeclared(string name, string message) {
    var declared = this.DeclaredException(name);
    return new(IrType.Object(declared.Type), declared.Constructor, [new IrStrConst(message)]);
  }

  /// <summary>A method of a file object: <c>read</c>, <c>readline</c>, <c>readlines</c>, <c>write</c>, <c>close</c>, and <c>__enter__</c> and <c>__exit__</c> of a <c>with</c>.</summary>
  private (IrExpr, PyType) FileMethod(PyNode call, PyNode callee, string name, (IrExpr Value, PyType Type) file) {
    var type = this.FileClass(file.Type);
    var arguments = call.Nodes("args");
    var content = file.Type.Element!;
    if (!Files.Methods.Contains(name) || call.Nodes("keywords").Count > 0 || (name is not ("write" or "__exit__") && arguments.Count > 0))
      throw this.Refuse(callee, PythonFrontend.UnresolvedDescriptor, $"'{this.Quote(arguments.Count > 0 && Files.Methods.Contains(name) ? call : callee)}' is neither part of this import nor in the Python call map");

    switch (name) {
      case "read" or "readline":
        return (this.Effect(this.Helpers.FileRead(file.Value, type, name == "readline")), content);
      case "readlines":
        return (this.Effect(this.Helpers.FileReadLines(file.Value, type)), PyType.List(content));
      case "close":
        return (this.Helpers.FileClose(file.Value, type), PyType.None);
      case "__enter__":
        return (this.Effect(this.Helpers.FileEnter(file.Value, type)), file.Type);
      case "__exit__":
        return (this.Effect(this.Helpers.FileExit(file.Value, type)), PyType.Bool);
    }

    if (arguments.Count != 1)
      throw this.Unsupported(call, this.Quote(call));

    var value = this.Value(arguments[0]);
    if (value.Type.Kind != content.Kind)
      throw this.Unsupported(call, $"{this.Quote(callee)} of a {value.Type}, which raises TypeError,");

    return (this.Effect(this.Helpers.FileWrite(file.Value, value.Value, type)), PyType.Int);
  }

  /// <summary><c>os.remove(path)</c> and <c>os.path.exists(path)</c>.</summary>
  private (IrExpr, PyType) Os(PyNode call, string module, string name) {
    var arguments = call.Nodes("args");
    if (name is "getenv" or "get" or "fspath" && call.Nodes("keywords").Count == 0)
      return name == "fspath" ? this.FsPath(call, arguments) : this.Environment(call, arguments);
    if (LibraryCallMap.HostResult(module, name) is null || arguments.Count != 1 || call.Nodes("keywords").Count > 0)
      throw this.Refuse(call, PythonFrontend.UnresolvedDescriptor, $"'{module}.{name}' is neither part of this import nor in the Python call map");

    var path = this.Value(arguments[0]);
    if (path.Type.Kind != PyKind.Str)
      throw this.Unsupported(call, $"{module}.{name} of a path of the type {path.Type}");

    return name == "remove" ? (IrHost.Of(IrHostOp.Remove, path.Value), PyType.None) : (this.Effect(IrHost.Of(IrHostOp.Exists, path.Value)), PyType.Bool);
  }

  /// <summary><c>f.closed</c>, and <c>errno</c>, <c>filename</c> and <c>strerror</c> of an OS exception; <see langword="null"/> for any other attribute.</summary>
  private (IrExpr, PyType)? FileAttribute(string name, (IrExpr Value, PyType Type) owner) {
    if (owner.Type.Kind == PyKind.File)
      return name == "closed" ? (new IrFieldLoad(owner.Value, this.FileClass(owner.Type).Closed), PyType.Bool) : null;

    if (Files.OsErrorAttribute(owner.Type, name) is null)
      return null;

    if (name == "filename")
      return (new IrFieldLoad(owner.Value, IrExceptionClass.Path), PyType.Str);

    if (name == "strerror")
      return (new IrFieldLoad(owner.Value, IrExceptionClass.Message), PyType.Str);

    return (this.Effect(this.Helpers.Errno(owner.Value)), PyType.Int);
  }

  /// <summary><c>for line in f</c>: a line at a time, with its end, until a read gives the empty line.</summary>
  private List<IrStmt> Lines(PyNode target, (IrExpr Value, PyType Type) file, System.Func<List<IrStmt>> body) {
    var setup = new List<IrStmt>();
    var held = this.Once(file, setup);
    var type = this.FileClass(file.Type);
    var content = file.Type.Element!;
    var line = this.Fresh("line", PyTypes.Ir(content));
    IrExpr empty = content.Kind == PyKind.Bytes
      ? Equal(new IrArrayLength(Ref(line)), Int32(0))
      : Equal(Intrinsic(IrIntrinsicOp.StrLength, IrType.I32, Ref(line)), Int32(0));
    var pass = new List<IrStmt> { new IrDeclare(line, this.Helpers.FileRead(held.Value, type, true)), If(empty, Block(new IrBreak())) };
    pass.AddRange(this.BindTarget(target, (Ref(line), content)));
    pass.AddRange(body());
    return [.. setup, new IrWhile(Bool(true), new(pass))];
  }

}
