using System.Linq;
using Polypiler.Core.Frontends.Python.Model;
using Polypiler.Core.IR;
using static Polypiler.Core.Frontends.Python.Lowering.Ir;

namespace Polypiler.Core.Frontends.Python.Lowering;

/// <summary>
/// The methods of a file object (#1761) over the IR's open file: each one raises <c>ValueError</c> on
/// a closed file and <c>io.UnsupportedOperation</c>, an <c>OSError</c>, in the wrong direction, with
/// CPython's messages, before it reaches the host.
/// </summary>
internal sealed partial class PythonHelpers {

  /// <summary>CPython's message of a closed file.</summary>
  public const string ClosedFile = "I/O operation on closed file.";

  private static string Suffix(PyFileClass file) => file.Binary ? "Binary" : "Text";

  private static IrStmt Usable(IrLocal f, PyFileClass file, bool writing)
    => Block(
      If(new IrFieldLoad(Ref(f), file.Closed), Raise(IrExceptionClass.ArgumentException, ClosedFile)),
      If(Not(new IrFieldLoad(Ref(f), writing ? file.Writable : file.Readable)), Raise(IrExceptionClass.IoError, writing ? "not writable" : "not readable")));

  /// <summary><c>f.read()</c> or <c>f.readline()</c>: the rest of the file, or its next line with its end.</summary>
  public IrCall FileRead(IrExpr target, PyFileClass file, bool line)
    => this.Call($"PyFile{(line ? "ReadLine" : "Read")}{Suffix(file)}", IrHostFiles.ContentOf(IrHostFiles.TypeOf(file.Binary)), [target], made => {
      var f = Local("f", IrType.Object(file.Type));
      return Function(made, IrHostFiles.ContentOf(IrHostFiles.TypeOf(file.Binary)), [f], [],
        Usable(f, file, false),
        Return(IrHost.Of(line ? IrHostOp.ReadLine : IrHostOp.Read, new IrFieldLoad(Ref(f), file.Handle))));
    });

  /// <summary><c>f.readlines()</c>: every line left, each with its end.</summary>
  public IrCall FileReadLines(IrExpr target, PyFileClass file)
    => this.Call($"PyFileReadLines{Suffix(file)}", IrType.List(IrHostFiles.ContentOf(IrHostFiles.TypeOf(file.Binary))), [target], made => {
      var content = IrHostFiles.ContentOf(IrHostFiles.TypeOf(file.Binary));
      var (f, lines, line) = (Local("f", IrType.Object(file.Type)), Local("lines", IrType.List(content)), Local("line", content));
      IrExpr Empty() => file.Binary
        ? Equal(new IrArrayLength(Ref(line)), Int32(0))
        : Equal(Intrinsic(IrIntrinsicOp.StrLength, IrType.I32, Ref(line)), Int32(0));
      return Function(made, IrType.List(content), [f], [lines, line],
        new IrDeclare(lines, new IrCollection(IrCollectionOp.ListNew, IrType.List(content), [])),
        new IrWhile(Bool(true), Block(
          new IrDeclare(line, this.FileRead(Ref(f), file, true)),
          If(Empty(), Block(new IrBreak())),
          new IrExprStmt(new IrCollection(IrCollectionOp.ListAdd, IrType.Void, [Ref(lines), Ref(line)])))),
        Return(Ref(lines)));
    });

  /// <summary><c>f.write(s)</c>: the count written, of code points in a text file and of bytes in a binary one.</summary>
  public IrCall FileWrite(IrExpr target, IrExpr value, PyFileClass file)
    => this.Call($"PyFileWrite{Suffix(file)}", IrType.BigInt, [target, value], made => {
      var content = IrHostFiles.ContentOf(IrHostFiles.TypeOf(file.Binary));
      var (f, s) = (Local("f", IrType.Object(file.Type)), Local("s", content));
      return Function(made, IrType.BigInt, [f, s], [],
        Usable(f, file, true),
        new IrExprStmt(IrHost.Of(IrHostOp.WriteFile, new IrFieldLoad(Ref(f), file.Handle), Ref(s))),
        Return(file.Binary ? Convert(IrType.BigInt, new IrArrayLength(Ref(s))) : Convert(IrType.BigInt, this.CodePointCount(Ref(s)))));
    });

  /// <summary><c>f.close()</c>, also as <c>__exit__</c> calls it: the first one closes the file, any later one does nothing.</summary>
  public IrCall FileClose(IrExpr target, PyFileClass file)
    => this.Call($"PyFileClose{Suffix(file)}", IrType.Void, [target], made => {
      var f = Local("f", IrType.Object(file.Type));
      return Function(made, IrType.Void, [f], [],
        If(Not(new IrFieldLoad(Ref(f), file.Closed)), Block(
          new IrFieldStore(Ref(f), file.Closed, Bool(true)),
          new IrExprStmt(IrHost.Of(IrHostOp.Close, new IrFieldLoad(Ref(f), file.Handle))))));
    });

  /// <summary><c>f.__exit__(…)</c>: closes the file and lets an exception pass, false.</summary>
  public IrCall FileExit(IrExpr target, PyFileClass file)
    => this.Call($"PyFileExit{Suffix(file)}", IrType.Bool, [target], made => {
      var f = Local("f", IrType.Object(file.Type));
      return Function(made, IrType.Bool, [f], [], new IrExprStmt(this.FileClose(Ref(f), file)), Return(Bool(false)));
    });

  /// <summary>
  /// An exception thrown where a file object is expected: of a call of <c>open()</c> whose arguments
  /// CPython refuses, before it opens the file or, given the file it opened in binary, after it, which
  /// is closed first.
  /// </summary>
  public IrCall FileThrow(IrExpr exception, PyFileClass file, IrExpr? opened) {
    exception = new IrCast(IrType.Object(IrExceptionClass.Exception), exception);
    return opened is null
      ? this.Call($"PyFileThrow{Suffix(file)}", IrType.Object(file.Type), [exception], made => {
        var e = Local("e", IrType.Object(IrExceptionClass.Exception));
        return Function(made, IrType.Object(file.Type), [e], [], new IrThrow(Ref(e)));
      })
      : this.Call($"PyFileThrowOpened{Suffix(file)}", IrType.Object(file.Type), [opened, exception], made => {
        var (h, e) = (Local("h", IrHostFiles.BinaryFileType), Local("e", IrType.Object(IrExceptionClass.Exception)));
        return Function(made, IrType.Object(file.Type), [h, e], [], new IrExprStmt(IrHost.Of(IrHostOp.Close, Ref(h))), new IrThrow(Ref(e)));
      });
  }

  /// <summary><c>e.errno</c> of an OS exception: the number POSIX gives the kind of the IR's error, 0 for one the host does not classify.</summary>
  public IrCall Errno(IrExpr error)
    => this.Call("PyErrno", IrType.BigInt, [error], made => {
      var e = Local("e", IrType.Object(IrExceptionClass.IoError));
      IrExpr errno = Big(0);
      foreach (var kind in PyOsErrors.Subclasses.Values.Reverse())
        errno = Choose(Equal(new IrFieldLoad(Ref(e), IrExceptionClass.Kind), Int32((int)kind)), Big(PyOsErrors.Errno(kind)), errno);

      return Function(made, IrType.BigInt, [e], [], Return(errno));
    });

  /// <summary><c>f.__enter__()</c>: the file itself; <c>ValueError</c> for a closed one.</summary>
  public IrCall FileEnter(IrExpr target, PyFileClass file)
    => this.Call($"PyFileEnter{Suffix(file)}", IrType.Object(file.Type), [target], made => {
      var f = Local("f", IrType.Object(file.Type));
      return Function(made, IrType.Object(file.Type), [f], [],
        If(new IrFieldLoad(Ref(f), file.Closed), Raise(IrExceptionClass.ArgumentException, ClosedFile)),
        Return(Ref(f)));
    });

}
