using System.Collections.Generic;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Python.Model;

/// <summary>
/// A file object of <c>open()</c> (#1761) as the module holds it: a class of the module around the
/// IR's open file (ADR 0010) that also keeps what the IR's file does not tell - whether it was closed,
/// so that a read or a write of a closed file raises <c>ValueError</c> as CPython's does, and whether
/// its mode reads and writes, so that the wrong one raises <c>io.UnsupportedOperation</c>, an
/// <c>OSError</c>. A text file and a binary file are a class each, as the IR's are.
/// </summary>
internal sealed class PyFileClass {

  private PyFileClass(bool binary) {
    this.Binary = binary;
    var name = binary ? "PyBinaryFile" : "PyTextFile";
    this.Type = new IrClassType(name);
    this.Handle = new IrField("handle", IrHostFiles.TypeOf(binary), true);
    this.Closed = new IrField("closed", IrType.Bool, false);
    this.Readable = new IrField("readable", IrType.Bool, true);
    this.Writable = new IrField("writable", IrType.Bool, true);
    this.Type.Inherit(null, []);
    this.Type.Define([this.Handle, this.Closed, this.Readable, this.Writable]);
    this.Constructor = new IrConstructor($"{name}.__init__");
    this.Type.DefineMembers([this.Constructor], [], [], []);
  }

  /// <summary>The class of a text file.</summary>
  public static PyFileClass Text { get; } = new(false);

  /// <summary>The class of a binary file.</summary>
  public static PyFileClass Bytes { get; } = new(true);

  /// <summary>The class of a text file or of a binary one.</summary>
  public static PyFileClass Of(bool binary) => binary ? Bytes : Text;

  /// <summary>Whether its file reads and writes bytes.</summary>
  public bool Binary { get; }

  /// <summary>The class.</summary>
  public IrClassType Type { get; }

  /// <summary>The IR's open file.</summary>
  public IrField Handle { get; }

  /// <summary>Whether <c>close()</c> ran.</summary>
  public IrField Closed { get; }

  /// <summary>Whether the mode reads: <c>r</c>.</summary>
  public IrField Readable { get; }

  /// <summary>Whether the mode writes: <c>w</c>, <c>a</c>, <c>x</c>.</summary>
  public IrField Writable { get; }

  /// <summary>The constructor: the handle, whether it reads, whether it writes; not closed.</summary>
  public IrConstructor Constructor { get; }

  /// <summary>The function of the constructor, which the module declares with the class.</summary>
  public IrFunction ConstructorFunction() {
    var self = new IrLocal("self", IrType.Object(this.Type));
    var handle = new IrLocal("handle", this.Handle.Type);
    var readable = new IrLocal("readable", IrType.Bool);
    var writable = new IrLocal("writable", IrType.Bool);
    return new IrFunction(this.Constructor.Function, false, IrType.Void, [self, handle, readable, writable], [], new IrBlock([
      new IrFieldStore(new IrLocalRef(self), this.Handle, new IrLocalRef(handle)),
      new IrFieldStore(new IrLocalRef(self), this.Closed, new IrConst(IrType.Bool, 0)),
      new IrFieldStore(new IrLocalRef(self), this.Readable, new IrLocalRef(readable)),
      new IrFieldStore(new IrLocalRef(self), this.Writable, new IrLocalRef(writable))
    ]));
  }

}

/// <summary>
/// The OS exceptions of Python over the IR's <see cref="IrExceptionClass.IoError"/> (#1761, PEP 3151):
/// <c>OSError</c> is the class, each subclass the class with the kind it stands for, and
/// <c>errno</c> the number POSIX gives the kind.
/// </summary>
internal static class PyOsErrors {

  /// <summary>The subclasses of <c>OSError</c> the import knows, by the kind of the IR's error each one is.</summary>
  public static IReadOnlyDictionary<string, IrIoErrorKind> Subclasses { get; } = new Dictionary<string, IrIoErrorKind> {
    ["FileNotFoundError"] = IrIoErrorKind.NotFound,
    ["PermissionError"] = IrIoErrorKind.PermissionDenied,
    ["FileExistsError"] = IrIoErrorKind.AlreadyExists,
    ["IsADirectoryError"] = IrIoErrorKind.IsADirectory,
    ["NotADirectoryError"] = IrIoErrorKind.NotADirectory
  };

  /// <summary>
  /// <c>strerror</c> of a kind of <see cref="Subclasses"/>, as glibc's <c>strerror</c> words its number on Linux (#2097): the text
  /// CPython puts in an error of the host, whatever the host's own message says.
  /// </summary>
  public static string Strerror(IrIoErrorKind kind) => kind switch {
    IrIoErrorKind.NotFound => "No such file or directory",
    IrIoErrorKind.PermissionDenied => "Permission denied",
    IrIoErrorKind.AlreadyExists => "File exists",
    IrIoErrorKind.IsADirectory => "Is a directory",
    _ => "Not a directory"
  };

  /// <summary>The kinds whose <c>errno</c> POSIX fixes: those of the subclasses, and <c>EOVERFLOW</c> and <c>EINVAL</c>, which a plain <c>OSError</c> carries.</summary>
  public static IReadOnlyList<IrIoErrorKind> Numbered { get; } = [.. Subclasses.Values, IrIoErrorKind.ValueTooLarge, IrIoErrorKind.InvalidArgument];

  /// <summary>
  /// The kinds of a plain <c>OSError</c> that only the host raises, about no path, with the platform's text
  /// as their message: <c>EOVERFLOW</c> of <c>time.gmtime</c> and <c>time.localtime</c> (#2069).
  /// </summary>
  public static IReadOnlyList<IrIoErrorKind> Pathless { get; } = [IrIoErrorKind.ValueTooLarge];

  /// <summary><c>errno</c> of a kind: <c>ENOENT</c> 2, <c>EACCES</c> 13, <c>EEXIST</c> 17, <c>EISDIR</c> 21, <c>ENOTDIR</c> 20, <c>EOVERFLOW</c> 75, <c>EINVAL</c> 22 (Linux); 0 for one the host does not classify.</summary>
  public static long Errno(IrIoErrorKind kind) => kind switch {
    IrIoErrorKind.NotFound => 2,
    IrIoErrorKind.PermissionDenied => 13,
    IrIoErrorKind.AlreadyExists => 17,
    IrIoErrorKind.IsADirectory => 21,
    IrIoErrorKind.NotADirectory => 20,
    IrIoErrorKind.ValueTooLarge => 75,
    IrIoErrorKind.InvalidArgument => 22,
    _ => 0
  };

}
