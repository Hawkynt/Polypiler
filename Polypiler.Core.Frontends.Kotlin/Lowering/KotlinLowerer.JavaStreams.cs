using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.Kotlin.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Kotlin.Lowering;

/// <summary>
/// <c>java.io.InputStream</c> and <c>OutputStream</c> with <c>FileInputStream</c>, <c>FileOutputStream</c>,
/// <c>ByteArrayInputStream</c>, <c>ByteArrayOutputStream</c> and the <c>kotlin.io</c> extensions (#2745), as
/// the JDK has them. An input stream is a class <c>InputStream</c> of the module: a file opened as the IR's
/// stream of bytes by <see cref="IrHostOp.StreamOpen"/> (ADR 0010), or a <c>ByteArray</c> with its position and
/// its end; an output stream is a class <c>OutputStream</c>: a file created as a stream by
/// <see cref="IrHostOp.StreamCreate"/>, or a <c>ByteArray</c> that grows. The members are functions of the
/// module that check what the JDK checks: an <c>IndexOutOfBoundsException</c> for a range outside the array,
/// an <c>IOException("Stream Closed")</c> for a file stream used after its close, which a byte-array stream
/// ignores, and a <c>FileNotFoundException</c> whose message is the path and the reason.
/// <c>channel.position(p)</c> of a file input stream seeks it.
/// </summary>
internal sealed partial class KotlinLowerer {

  #region java.io streams

  /// <summary>The class of the input streams, made at the first use.</summary>
  private Container? _inputStream;

  /// <summary>The class of the output streams, made at the first use.</summary>
  private Container? _outputStream;

  /// <summary>The class of a file opened to read: its stream and whether it was closed.</summary>
  private Container? _fileSource;

  /// <summary>The class of a file created to write: its stream and whether it was closed.</summary>
  private Container? _fileSink;

  /// <summary>The class of the channel of a file input stream: the file.</summary>
  private Container? _fileChannel;

  /// <summary>The bytes <c>readBytes</c> reads at a time, <c>DEFAULT_BUFFER_SIZE</c> of <c>kotlin.io</c>.</summary>
  private const int StreamChunk = 8192;

  /// <summary>The names of the input streams of <c>java.io</c>.</summary>
  private static readonly HashSet<string> _inputStreams = new(System.StringComparer.Ordinal) { "InputStream", "FileInputStream", "ByteArrayInputStream" };

  /// <summary>The names of the output streams of <c>java.io</c>.</summary>
  private static readonly HashSet<string> _outputStreams = new(System.StringComparer.Ordinal) { "OutputStream", "FileOutputStream", "ByteArrayOutputStream" };

  /// <summary>Whether a type is the class of the input streams.</summary>
  private bool IsInputStream(IrType type) => this._inputStream is { } made && type == IrType.Object(made.Type!);

  /// <summary>Whether a type is the class of the output streams.</summary>
  private bool IsOutputStream(IrType type) => this._outputStream is { } made && type == IrType.Object(made.Type!);

  /// <summary>Whether a type is the class of the channels.</summary>
  private bool IsFileChannel(IrType type) => this._fileChannel is { } made && type == IrType.Object(made.Type!);

  /// <summary>Whether a simple name stands for the stream class of <c>java.io</c> of that name: imported, and no class of the program of the name.</summary>
  private bool ImportsJavaStream(string name) => this.ImportsJavaIo(name) && this.TypeNamed(name) is null;

  /// <summary>The type of a name of a stream class of <c>java.io</c>, simple where it is imported, or <see langword="null"/>.</summary>
  private IrType? JavaStreamTypeNamed(KTypeRef type) {
    var name = type.Name.StartsWith("java.io.", System.StringComparison.Ordinal) ? type.Name["java.io.".Length..] : this.ImportsJavaStream(type.Name) ? type.Name : null;
    return name is null ? null : _inputStreams.Contains(name) ? this.InputStreamType(type) : _outputStreams.Contains(name) ? this.OutputStreamType(type) : null;
  }

  private Container FileSourceClass(KNode at) => this._fileSource ??= this.LibraryClass("FileSource", [
    ("stream", TypeRef("Any"), IrHostFiles.ReadStreamType), ("closed", TypeRef("Boolean"), IrType.Bool)
  ], at, ["closed"]);

  private Container FileSinkClass(KNode at) => this._fileSink ??= this.LibraryClass("FileSink", [
    ("stream", TypeRef("Any"), IrHostFiles.WriteStreamType), ("closed", TypeRef("Boolean"), IrType.Bool)
  ], at, ["closed"]);

  /// <summary>The class of the input streams: the file, or none for one over the bytes from the position to the end.</summary>
  private Container InputStreamClass(KNode at) => this._inputStream ??= this.LibraryClass("InputStream", [
    ("source", TypeRef("Any"), IrType.Optional(IrType.Object(this.FileSourceClass(at).Type!))), ("bytes", TypeRef("ByteArray"), IrType.Array(IrType.I8)),
    ("position", TypeRef("Int"), IrType.I32), ("end", TypeRef("Int"), IrType.I32)
  ], at, ["position"]);

  /// <summary>The class of the output streams: the file, or none for one that writes the first <c>count</c> bytes of its array.</summary>
  private Container OutputStreamClass(KNode at) => this._outputStream ??= this.LibraryClass("OutputStream", [
    ("sink", TypeRef("Any"), IrType.Optional(IrType.Object(this.FileSinkClass(at).Type!))), ("bytes", TypeRef("ByteArray"), IrType.Array(IrType.I8)),
    ("count", TypeRef("Int"), IrType.I32)
  ], at, ["bytes", "count"]);

  private Container FileChannelClass(KNode at) => this._fileChannel ??= this.LibraryClass("FileChannel", [("source", TypeRef("Any"), IrType.Object(this.FileSourceClass(at).Type!))], at);

  private IrType InputStreamType(KNode at) => IrType.Object(this.InputStreamClass(at).Type!);

  private IrType OutputStreamType(KNode at) => IrType.Object(this.OutputStreamClass(at).Type!);

  private IrType FileSourceType => IrType.Object(this._fileSource!.Type!);

  private IrType FileSinkType => IrType.Object(this._fileSink!.Type!);

  private IrType FileChannelType(KNode at) => IrType.Object(this.FileChannelClass(at).Type!);

  private IrExpr InSource(IrExpr input) => new IrFieldLoad(input, this._inputStream!.Fields[0]);

  private IrExpr InBytes(IrExpr input) => new IrFieldLoad(input, this._inputStream!.Fields[1]);

  private IrExpr InPosition(IrExpr input) => new IrFieldLoad(input, this._inputStream!.Fields[2]);

  private IrExpr InEnd(IrExpr input) => new IrFieldLoad(input, this._inputStream!.Fields[3]);

  private IrStmt SetInPosition(IrExpr input, IrExpr value) => new IrFieldStore(input, this._inputStream!.Fields[2], value);

  private IrExpr OutSink(IrExpr output) => new IrFieldLoad(output, this._outputStream!.Fields[0]);

  private IrExpr OutBytes(IrExpr output) => new IrFieldLoad(output, this._outputStream!.Fields[1]);

  private IrExpr OutCount(IrExpr output) => new IrFieldLoad(output, this._outputStream!.Fields[2]);

  private IrExpr SourceStream(IrExpr source) => new IrFieldLoad(source, this._fileSource!.Fields[0]);

  private IrExpr SinkStream(IrExpr sink) => new IrFieldLoad(sink, this._fileSink!.Fields[0]);

  /// <summary>Whether a file of either kind was closed: the field <c>closed</c> of a <c>FileSource</c> or a <c>FileSink</c>.</summary>
  private static IrExpr Closed(IrExpr file, Container type) => new IrFieldLoad(file, type.Fields[1]);

  /// <summary>Whether a call of a simple name stands for the constructor of a stream class of <c>java.io</c>.</summary>
  private bool IsJavaStreamConstructor(string name)
    => name is "FileInputStream" or "FileOutputStream" or "ByteArrayInputStream" or "ByteArrayOutputStream" && this.ImportsJavaStream(name);

  /// <summary>
  /// <c>FileInputStream(f)</c> and <c>FileOutputStream(f)</c> of a <c>File</c> or a path,
  /// <c>ByteArrayInputStream(a)</c>, <c>ByteArrayInputStream(a, offset, length)</c>,
  /// <c>ByteArrayOutputStream()</c> and <c>ByteArrayOutputStream(size)</c>; <see langword="null"/> for any other name.
  /// </summary>
  private IrExpr? NewJavaStream(string name, KCall call) {
    if (name is not ("FileInputStream" or "FileOutputStream" or "ByteArrayInputStream" or "ByteArrayOutputStream"))
      return null;

    var arguments = call.Arguments;
    if (call.Trailing is not null || arguments.Any(argument => argument is KNamedArgument or KSpread))
      throw Refuse(KotlinFrontend.Function, call, $"{name} with named, spread or trailing arguments is outside the imported subset");

    switch (name, arguments.Count) {
      case ("FileInputStream" or "FileOutputStream", 1):
        return this.OpenedStream(name == "FileInputStream", this.StreamPath(arguments[0], name), call);
      case ("ByteArrayInputStream", 1): {
        var bytes = this.Once(this.ByteArrayArgument(arguments[0], name), "bytes");
        return this.NewInput(new IrNone(IrType.Optional(this.FileSourceOf(call))), bytes, Integer(0), new IrArrayLength(bytes), call);
      }
      case ("ByteArrayInputStream", 3): {
        var bytes = this.Once(this.ByteArrayArgument(arguments[0], name), "bytes");
        var offset = this.Once(this.IntArgument(arguments[1]), "offset");
        var end = new IrIntrinsic(IrIntrinsicOp.Min, IrType.I32, [Binary(IrBinaryOp.Add, offset, this.IntArgument(arguments[2])), new IrArrayLength(bytes)]);
        return this.NewInput(new IrNone(IrType.Optional(this.FileSourceOf(call))), bytes, offset, end, call);
      }
      case ("ByteArrayOutputStream", 0 or 1):
        return new IrCall(this.StreamBuffer(call), this.OutputStreamType(call), [arguments.Count == 0 ? Integer(32) : this.IntArgument(arguments[0])]);
      default:
        throw Refuse(KotlinFrontend.Function, call, $"{name} of {arguments.Count} arguments is outside the imported subset");
    }
  }

  private IrType FileSourceOf(KNode at) => IrType.Object(this.FileSourceClass(at).Type!);

  /// <summary>The path of <c>FileInputStream(f)</c>: a <c>File</c>'s path, or a <c>String</c> normalised as <c>File(name)</c> normalises it.</summary>
  private IrExpr StreamPath(KExpression argument, string name) {
    var value = this.Value(this.Expression(argument, null));
    if (this.IsJavaFile(value.Type))
      return this.PathOf(value);

    if (value.Type.IsString)
      return new IrCall(this.FileNormalized(), IrType.String, [value]);

    throw Refuse(KotlinFrontend.Function, argument, $"{name} of a {Spelled(value.Type)}, which is no File and no String, is outside the imported subset");
  }

  /// <summary>A file opened as an input stream, or created as an output stream.</summary>
  private IrExpr OpenedStream(bool input, IrExpr path, KNode at)
    => new IrCall(this.StreamOpened(input, at), input ? this.InputStreamType(at) : this.OutputStreamType(at), [path]);

  private IrExpr NewInput(IrExpr source, IrExpr bytes, IrExpr position, IrExpr end, KNode at) {
    var type = this.InputStreamClass(at).Type!;
    return new IrNew(IrType.Object(type), type.Constructors[0], [source, bytes, position, end]);
  }

  /// <summary>
  /// The properties of a stream or a channel: <c>channel</c> of a file input stream; <see langword="null"/> for
  /// any other name.
  /// </summary>
  private IrExpr? JavaStreamProperty(IrExpr receiver, KMember member)
    => this.IsInputStream(receiver.Type) && member.Name == "channel"
      ? new IrNew(this.FileChannelType(member), this._fileChannel!.Type!.Constructors[0], [new IrUnwrap(this.InSource(receiver))])
      : null;

  /// <summary>The functions of an input stream, or <see langword="null"/> for a name and a count of arguments it has none of.</summary>
  private IrExpr? InputStreamCall(IrExpr receiver, KMember member, KCall call) {
    var arguments = call.Arguments;
    if (call.Trailing is not null || arguments.Any(argument => argument is KNamedArgument or KSpread))
      return null;

    var stream = this.Once(receiver, "stream");
    switch (member.Name, arguments.Count) {
      case ("read", 0):
        return new IrCall(this.StreamReadByte(call), IrType.I32, [stream]);
      case ("read", 1 or 3): {
        var bytes = this.Once(this.ByteArrayArgument(arguments[0], "read"), "bytes");
        IrExpr offset = arguments.Count == 3 ? this.IntArgument(arguments[1]) : Integer(0);
        IrExpr length = arguments.Count == 3 ? this.IntArgument(arguments[2]) : new IrArrayLength(bytes);
        return new IrCall(this.StreamReadRange(call), IrType.I32, [stream, bytes, offset, length]);
      }
      case ("readBytes", 0):
        return new IrCall(this.StreamReadAll(call), IrType.Array(IrType.I8), [stream, Integer(int.MaxValue)]);
      case ("readNBytes", 1):
        return new IrCall(this.StreamReadSome(call), IrType.Array(IrType.I8), [stream, this.IntArgument(arguments[0])]);
      case ("skip", 1):
        return new IrCall(this.StreamSkip(call), IrType.I64, [stream, this.Coerce(this.Expression(arguments[0], IrType.I64), IrType.I64, arguments[0])]);
      case ("available", 0):
        return new IrCall(this.StreamAvailable(call), IrType.I32, [stream]);
      case ("close", 0):
        return new IrCall(this.InputClose(call), IrType.Void, [stream]);
      default:
        return null;
    }
  }

  /// <summary>The functions of an output stream, or <see langword="null"/> for a name and a count of arguments it has none of.</summary>
  private IrExpr? OutputStreamCall(IrExpr receiver, KMember member, KCall call) {
    var arguments = call.Arguments;
    if (call.Trailing is not null || arguments.Any(argument => argument is KNamedArgument or KSpread))
      return null;

    var stream = this.Once(receiver, "stream");
    switch (member.Name, arguments.Count) {
      case ("write", 1): {
        // The argument tells a write of the bytes of a ByteArray from one of the low byte of an Int.
        var value = this.Value(this.Expression(arguments[0], null));
        if (value.Type != IrType.Array(IrType.I8))
          return new IrCall(this.StreamWriteByte(call), IrType.Void, [stream, this.Coerce(value, IrType.I32, arguments[0])]);

        var bytes = this.Once(value, "bytes");
        return new IrCall(this.StreamWriteRange(call), IrType.Void, [stream, bytes, Integer(0), new IrArrayLength(bytes)]);
      }
      case ("write", 3):
        return new IrCall(this.StreamWriteRange(call), IrType.Void, [stream, this.ByteArrayArgument(arguments[0], "write"), this.IntArgument(arguments[1]), this.IntArgument(arguments[2])]);
      case ("flush", 0):
        // Neither a file output stream nor a byte-array one holds bytes back, closed or not.
        return Unit;
      case ("close", 0):
        return new IrCall(this.OutputClose(call), IrType.Void, [stream]);
      case ("toByteArray", 0):
        return new IrCall(this.StreamBytes(call), IrType.Array(IrType.I8), [stream]);
      case ("size", 0):
        return this.OutCount(stream);
      default:
        return null;
    }
  }

  /// <summary><c>channel.position(p)</c>, a seek of the file, and <c>channel.position()</c>; <see langword="null"/> for any other function.</summary>
  private IrExpr? FileChannelCall(IrExpr receiver, KMember member, KCall call) {
    if (member.Name != "position" || call.Trailing is not null || call.Arguments.Count > 1 || call.Arguments.Any(argument => argument is KNamedArgument or KSpread))
      return null;

    var source = new IrFieldLoad(receiver, this._fileChannel!.Fields[0]);
    if (call.Arguments is [var position])
      return new IrCall(this.ChannelSeek(call), this.FileChannelType(call), [receiver, this.Coerce(this.Expression(position, IrType.I64), IrType.I64, position)]);

    return new IrCall(this.ChannelPosition(), IrType.I64, [source]);
  }

  /// <summary><c>File.inputStream()</c> and <c>File.outputStream()</c> of <c>kotlin.io</c>, or <see langword="null"/>.</summary>
  private IrExpr? FileStreamCall(IrExpr path, string name, KNode at) => name switch {
    "inputStream" => this.OpenedStream(true, path, at),
    "outputStream" => this.OpenedStream(false, path, at),
    _ => null
  };

  /// <summary>A refusal of a member of a stream or a channel the subset does not have.</summary>
  private static KotlinRefusal JavaStreamMemberRefused(KNode at, string type, string name)
    => Refuse(KotlinFrontend.Function, at, $"the member '{name}' of {type} is outside the imported subset");

  /// <summary>The name of the class of a stream or a channel, for a refusal.</summary>
  private string JavaStreamName(IrType type)
    => this.IsInputStream(type) ? "java.io.InputStream" : this.IsOutputStream(type) ? "java.io.OutputStream" : "java.nio.channels.FileChannel";

  /// <summary>Whether a type is one of the streams or of the channels.</summary>
  private bool IsJavaStream(IrType type) => this.IsInputStream(type) || this.IsOutputStream(type) || this.IsFileChannel(type);

  /// <summary>An <c>IOException</c> of a message, which a catch of <c>FileNotFoundException</c> does not select.</summary>
  private IrStmt ThrowIo(string message) => new IrThrow(this.NewException(IrExceptionClass.IoError, message));

  /// <summary>The <c>IOException("Stream Closed")</c> of a file stream used after its close, where it was.</summary>
  private IrStmt UnlessOpen(IrExpr file, Container type, string message = "Stream Closed")
    => new IrIf(Closed(file, type), new IrBlock([this.ThrowIo(message)]), null);

  /// <summary>
  /// The <c>IndexOutOfBoundsException</c> of <c>Objects.checkFromIndexSize</c> a byte-array stream throws:
  /// <c>Range [1, 1 + 2) out of bounds for length 2</c>.
  /// </summary>
  private IrStmt ThrowRange(IrExpr offset, IrExpr length, IrExpr size) => new IrThrow(this.NewException(IrExceptionClass.IndexOutOfRangeException,
    Concat(new IrStrConst("Range ["), Decimal(offset), new IrStrConst(", "), Decimal(offset), new IrStrConst(" + "), Decimal(length), new IrStrConst(") out of bounds for length "), Decimal(size))));

  /// <summary>
  /// <c>FileInputStream(path)</c> or <c>FileOutputStream(path)</c>: the file opened or created as a stream; where
  /// the host cannot, a <c>FileNotFoundException</c> of the path and the reason, <c>a.bin (No such file or directory)</c>,
  /// of the kind the host gave.
  /// </summary>
  private string StreamOpened(bool input, KNode at) {
    var type = input ? this.InputStreamType(at) : this.OutputStreamType(at);
    return this.Helper(input ? "java stream open" : "java stream create", type, [new IrLocal("path", IrType.String)], parameters => {
      var path = Local(parameters[0]);
      var failure = new IrLocal("failure", IrType.Object(IrExceptionClass.IoError));
      var kind = new IrFieldLoad(Local(failure), IrExceptionClass.Kind);
      IrExpr Is(IrIoErrorKind expected) => Binary(IrBinaryOp.Equal, kind, Integer((int)expected));
      var reason = new IrConditional(Is(IrIoErrorKind.NotFound), new IrStrConst("No such file or directory"),
        new IrConditional(Is(IrIoErrorKind.IsADirectory), new IrStrConst("Is a directory"),
          new IrConditional(Is(IrIoErrorKind.PermissionDenied), new IrStrConst("Permission denied"),
            new IrConditional(Is(IrIoErrorKind.NotADirectory), new IrStrConst("Not a directory"), new IrFieldLoad(Local(failure), IrExceptionClass.Message)))));
      IrExpr made;
      if (input) {
        var source = this._fileSource!.Type!;
        made = this.NewInput(new IrSome(new IrNew(this.FileSourceType, source.Constructors[0], [IrHost.Of(IrHostOp.StreamOpen, path), False])), new IrNewArray(IrType.Array(IrType.I8), Integer(0)), Integer(0), Integer(0), at);
      } else {
        var sink = this._fileSink!.Type!;
        var output = this._outputStream!.Type!;
        made = new IrNew(type, output.Constructors[0], [new IrSome(new IrNew(this.FileSinkType, sink.Constructors[0], [IrHost.Of(IrHostOp.StreamCreate, path), False])), new IrNewArray(IrType.Array(IrType.I8), Integer(0)), Integer(0)]);
      }

      var rethrown = new IrNew(IrType.Object(IrExceptionClass.IoError), IrExceptionClass.IoErrorOfKind, [Concat(path, new IrStrConst(" ("), reason, new IrStrConst(")")), kind]);
      return [new IrTry(new IrBlock([new IrReturn(made)]), [new IrCatch(IrExceptionClass.IoError, failure, null, new IrBlock([new IrThrow(rethrown)]))], null)];
    });
  }

  /// <summary><c>ByteArrayOutputStream(size)</c>: an empty stream of an array of the size; a size below 0 is the JDK's <c>IllegalArgumentException</c>.</summary>
  private string StreamBuffer(KNode at) {
    var type = this.OutputStreamType(at);
    return this.Helper("java stream buffer", type, [new IrLocal("size", IrType.I32)], parameters => {
      var size = Local(parameters[0]);
      return [
        new IrIf(Binary(IrBinaryOp.Less, size, Integer(0)), new IrBlock([
          new IrThrow(this.NewException(IrExceptionClass.ArgumentException, Concat(new IrStrConst("Negative initial size: "), Decimal(size))))
        ]), null),
        new IrReturn(new IrNew(type, this._outputStream!.Type!.Constructors[0], [new IrNone(IrType.Optional(this.FileSinkType)), new IrNewArray(IrType.Array(IrType.I8), size), Integer(0)]))
      ];
    });
  }

  /// <summary>
  /// <c>read()</c>: the next byte as 0 to 255, or -1 at the end. A file stream reads one byte of the host's
  /// stream and throws <c>IOException("Stream Closed")</c> after its close.
  /// </summary>
  private string StreamReadByte(KNode at) {
    var type = this.InputStreamType(at);
    return this.Helper("java stream read byte", IrType.I32, [new IrLocal("stream", type)], parameters => {
      var stream = Local(parameters[0]);
      var source = new IrLocal("source", this.FileSourceType);
      var one = new IrLocal("one", IrHostFiles.Bytes);
      var position = new IrLocal("position", IrType.I32);
      return [
        new IrIf(new IrIsNone(this.InSource(stream)), new IrBlock([
          new IrIf(Binary(IrBinaryOp.GreaterOrEqual, this.InPosition(stream), this.InEnd(stream)), Returning(Integer(-1)), null),
          new IrDeclare(position, this.InPosition(stream)),
          this.SetInPosition(stream, Binary(IrBinaryOp.Add, Local(position), Integer(1))),
          new IrReturn(Binary(IrBinaryOp.And, new IrConvert(IrType.I32, new IrArrayLoad(this.InBytes(stream), Local(position))), Integer(0xFF)))
        ]), null),
        new IrDeclare(source, new IrUnwrap(this.InSource(stream)) { IsTested = true }),
        this.UnlessOpen(Local(source), this._fileSource!),
        new IrDeclare(one, new IrNewArray(IrHostFiles.Bytes, Integer(1))),
        new IrIf(Binary(IrBinaryOp.Equal, Read(this.SourceStream(Local(source)), new IrIntrinsic(IrIntrinsicOp.ViewOf, IrType.Span(IrType.U8), [Local(one)])), new IrConst(IrType.I64, 0)),
          Returning(Integer(-1)), null),
        new IrReturn(new IrConvert(IrType.I32, new IrArrayLoad(Local(one), Integer(0))))
      ];
    });
  }

  private static IrExpr Read(IrExpr stream, IrExpr view) => new IrIntrinsic(IrIntrinsicOp.StreamRead, IrType.I64, [stream, view]);

  /// <summary>
  /// <c>read(b, offset, length)</c>: the range checked against the array, then at most <c>length</c> bytes
  /// stored from <c>offset</c> on, and how many; -1 at the end. A byte-array stream gives -1 at its end even for
  /// a length of 0 and 0 for one before it; a file stream gives 0 for a length of 0, closed or not, and throws
  /// <c>IOException("Stream Closed")</c> after its close otherwise. A file stream's range error has no message.
  /// </summary>
  private string StreamReadRange(KNode at) {
    var type = this.InputStreamType(at);
    return this.Helper("java stream read range", IrType.I32,
      [new IrLocal("stream", type), new IrLocal("bytes", IrType.Array(IrType.I8)), new IrLocal("offset", IrType.I32), new IrLocal("length", IrType.I32)], parameters => {
        var (stream, bytes, offset, length) = (Local(parameters[0]), Local(parameters[1]), Local(parameters[2]), Local(parameters[3]));
        var count = new IrLocal("count", IrType.I32);
        var source = new IrLocal("source", this.FileSourceType);
        var buffer = new IrLocal("buffer", IrHostFiles.Bytes);
        var step = new IrLocal("step", IrType.I32);
        var outside = OutsideRange(offset, length, new IrArrayLength(bytes));
        return [
          new IrIf(new IrIsNone(this.InSource(stream)), new IrBlock([
            new IrIf(outside, new IrBlock([this.ThrowRange(offset, length, new IrArrayLength(bytes))]), null),
            new IrIf(Binary(IrBinaryOp.GreaterOrEqual, this.InPosition(stream), this.InEnd(stream)), Returning(Integer(-1)), null),
            new IrDeclare(count, new IrIntrinsic(IrIntrinsicOp.Min, IrType.I32, [length, Binary(IrBinaryOp.Subtract, this.InEnd(stream), this.InPosition(stream))])),
            new IrDeclare(step, Integer(0)),
            new IrWhile(Binary(IrBinaryOp.Less, Local(step), Local(count)), new IrBlock([
              new IrStore(bytes, Binary(IrBinaryOp.Add, offset, Local(step)), new IrArrayLoad(this.InBytes(stream), Binary(IrBinaryOp.Add, this.InPosition(stream), Local(step)))),
              Increment(step)
            ])),
            this.SetInPosition(stream, Binary(IrBinaryOp.Add, this.InPosition(stream), Local(count))),
            new IrReturn(Local(count))
          ]), null),
          new IrIf(outside, new IrBlock([new IrThrow(Thrown(IrExceptionClass.IndexOutOfRangeException))]), null),
          new IrIf(Binary(IrBinaryOp.Equal, length, Integer(0)), Returning(Integer(0)), null),
          new IrDeclare(source, new IrUnwrap(this.InSource(stream)) { IsTested = true }),
          this.UnlessOpen(Local(source), this._fileSource!),
          new IrDeclare(buffer, new IrNewArray(IrHostFiles.Bytes, length)),
          new IrDeclare(count, new IrConvert(IrType.I32, Read(this.SourceStream(Local(source)), new IrIntrinsic(IrIntrinsicOp.ViewOf, IrType.Span(IrType.U8), [Local(buffer)])))),
          new IrIf(Binary(IrBinaryOp.Equal, Local(count), Integer(0)), Returning(Integer(-1)), null),
          new IrDeclare(step, Integer(0)),
          new IrWhile(Binary(IrBinaryOp.Less, Local(step), Local(count)), new IrBlock([
            new IrStore(bytes, Binary(IrBinaryOp.Add, offset, Local(step)), new IrConvert(IrType.I8, new IrArrayLoad(Local(buffer), Local(step)))),
            Increment(step)
          ])),
          new IrReturn(Local(count))
        ];
      });
  }

  /// <summary>
  /// The rest of a stream, at most <c>limit</c> bytes: read in parts of up to 8192 bytes into an array that
  /// grows, until the end; <c>readBytes()</c> takes everything, <c>readNBytes(n)</c> at most <c>n</c>.
  /// </summary>
  private string StreamReadAll(KNode at) {
    var type = this.InputStreamType(at);
    return this.Helper("java stream read all", IrType.Array(IrType.I8), [new IrLocal("stream", type), new IrLocal("limit", IrType.I32)], parameters => {
      var (stream, limit) = (Local(parameters[0]), Local(parameters[1]));
      var bytes = new IrLocal("bytes", IrType.Array(IrType.I8));
      var count = new IrLocal("count", IrType.I32);
      var read = new IrLocal("read", IrType.I32);
      return [
        new IrDeclare(bytes, new IrNewArray(IrType.Array(IrType.I8), Integer(0))),
        new IrDeclare(count, Integer(0)),
        new IrWhile(Binary(IrBinaryOp.Less, Local(count), limit), new IrBlock([
          new IrIf(Binary(IrBinaryOp.Equal, Local(count), new IrArrayLength(Local(bytes))), new IrBlock([
            new IrAssign(bytes, new IrCall(this.BytesResized(), IrType.Array(IrType.I8), [Local(bytes), Local(count),
              new IrIntrinsic(IrIntrinsicOp.Min, IrType.I32, [limit, this.Grown(Local(count))])]))
          ]), null),
          new IrDeclare(read, new IrCall(this.StreamReadRange(at), IrType.I32, [stream, Local(bytes), Local(count),
            Binary(IrBinaryOp.Subtract, new IrIntrinsic(IrIntrinsicOp.Min, IrType.I32, [new IrArrayLength(Local(bytes)), limit]), Local(count))])),
          new IrIf(Binary(IrBinaryOp.Less, Local(read), Integer(0)), new IrBlock([new IrBreak()]), null),
          new IrAssign(count, Binary(IrBinaryOp.Add, Local(count), Local(read)))
        ])),
        new IrReturn(new IrCall(this.BytesResized(), IrType.Array(IrType.I8), [Local(bytes), Local(count), Local(count)]))
      ];
    });
  }

  /// <summary>The size an array that holds <c>count</c> bytes grows to: twice that, at least 8192, at most <see cref="int.MaxValue"/>.</summary>
  private IrExpr Grown(IrExpr count) => new IrCall(this.BytesGrown(), IrType.I32, [count]);

  private string BytesGrown() => this.Helper("bytes grown", IrType.I32, [new IrLocal("count", IrType.I32)], parameters => {
    var count = Local(parameters[0]);
    return [
      new IrIf(Binary(IrBinaryOp.Greater, count, Integer(int.MaxValue / 2)), Returning(Integer(int.MaxValue)), null),
      new IrReturn(new IrIntrinsic(IrIntrinsicOp.Max, IrType.I32, [Binary(IrBinaryOp.Multiply, count, Integer(2)), Integer(StreamChunk)]))
    ];
  });

  /// <summary>A new array of a size holding the first <c>count</c> bytes of another.</summary>
  private string BytesResized() => this.Helper("bytes resized", IrType.Array(IrType.I8),
    [new IrLocal("bytes", IrType.Array(IrType.I8)), new IrLocal("count", IrType.I32), new IrLocal("size", IrType.I32)], parameters => {
      var (bytes, count, size) = (Local(parameters[0]), Local(parameters[1]), Local(parameters[2]));
      var resized = new IrLocal("resized", IrType.Array(IrType.I8));
      var step = new IrLocal("step", IrType.I32);
      return [
        new IrDeclare(resized, new IrNewArray(IrType.Array(IrType.I8), size)),
        new IrDeclare(step, Integer(0)),
        new IrWhile(Binary(IrBinaryOp.Less, Local(step), count), new IrBlock([new IrStore(Local(resized), Local(step), new IrArrayLoad(bytes, Local(step))), Increment(step)])),
        new IrReturn(Local(resized))
      ];
    });

  /// <summary><c>readNBytes(n)</c>: at most <c>n</c> bytes of the rest; a count below 0 is the JDK's <c>IllegalArgumentException("len &lt; 0")</c>.</summary>
  private string StreamReadSome(KNode at) {
    var type = this.InputStreamType(at);
    return this.Helper("java stream read some", IrType.Array(IrType.I8), [new IrLocal("stream", type), new IrLocal("count", IrType.I32)], parameters => {
      var (stream, count) = (Local(parameters[0]), Local(parameters[1]));
      return [
        new IrIf(Binary(IrBinaryOp.Less, count, Integer(0)), new IrBlock([new IrThrow(this.NewException(IrExceptionClass.ArgumentException, "len < 0"))]), null),
        new IrReturn(new IrCall(this.StreamReadAll(at), IrType.Array(IrType.I8), [stream, count]))
      ];
    });
  }

  /// <c>skip(n)</c>. A byte-array stream skips at most what remains, its end less its position as the JDK counts it, and none for a negative count. A file stream
  /// <c>skip(n)</c>. A byte-array stream skips at most what remains and none for a negative count. A file stream
  /// moves its position by <c>n</c> and gives <c>n</c>, past the end too and back for a negative count, as
  /// <c>lseek</c> does; a position before the start is <c>IOException("Invalid argument")</c>, a closed stream
  /// <c>IOException("Bad file descriptor")</c>.
  /// </summary>
  private string StreamSkip(KNode at) {
    var type = this.InputStreamType(at);
    return this.Helper("java stream skip", IrType.I64, [new IrLocal("stream", type), new IrLocal("count", IrType.I64)], parameters => {
      var (stream, count) = (Local(parameters[0]), Local(parameters[1]));
      var skipped = new IrLocal("skipped", IrType.I64);
      var source = new IrLocal("source", this.FileSourceType);
      var target = new IrLocal("target", IrType.I64);
      var file = this.SourceStream(Local(source));
      return [
        new IrIf(new IrIsNone(this.InSource(stream)), new IrBlock([
          new IrDeclare(skipped, new IrConvert(IrType.I64, Binary(IrBinaryOp.Subtract, this.InEnd(stream), this.InPosition(stream)))),
          new IrIf(Binary(IrBinaryOp.Less, count, Local(skipped)), new IrBlock([new IrAssign(skipped, new IrIntrinsic(IrIntrinsicOp.Max, IrType.I64, [new IrConst(IrType.I64, 0L), count]))]), null),
          this.SetInPosition(stream, Binary(IrBinaryOp.Add, this.InPosition(stream), new IrConvert(IrType.I32, Local(skipped)))),
          new IrReturn(Local(skipped))
        ]), null),
        new IrDeclare(source, new IrUnwrap(this.InSource(stream)) { IsTested = true }),
        this.UnlessOpen(Local(source), this._fileSource!, "Bad file descriptor"),
        new IrDeclare(target, Binary(IrBinaryOp.Add, new IrConvert(IrType.I64, new IrIntrinsic(IrIntrinsicOp.StreamPos, IrType.U64, [file])), count)),
        new IrIf(Binary(IrBinaryOp.Less, Local(target), new IrConst(IrType.I64, 0L)), new IrBlock([this.ThrowIo("Invalid argument")]), null),
        new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.StreamSeek, IrType.Void, [file, Local(target)])),
        new IrReturn(count)
      ];
    });
  }

  /// <summary><c>available()</c>: the bytes that remain, 0 past the end; a closed file stream is <c>IOException("Stream Closed")</c>.</summary>
  private string StreamAvailable(KNode at) {
    var type = this.InputStreamType(at);
    return this.Helper("java stream available", IrType.I32, [new IrLocal("stream", type)], parameters => {
      var stream = Local(parameters[0]);
      var source = new IrLocal("source", this.FileSourceType);
      var file = this.SourceStream(Local(source));
      var rest = Binary(IrBinaryOp.Subtract, new IrConvert(IrType.I64, new IrIntrinsic(IrIntrinsicOp.StreamLen, IrType.U64, [file])),
        new IrConvert(IrType.I64, new IrIntrinsic(IrIntrinsicOp.StreamPos, IrType.U64, [file])));
      return [
        new IrIf(new IrIsNone(this.InSource(stream)), Returning(Binary(IrBinaryOp.Subtract, this.InEnd(stream), this.InPosition(stream))), null),
        new IrDeclare(source, new IrUnwrap(this.InSource(stream)) { IsTested = true }),
        this.UnlessOpen(Local(source), this._fileSource!),
        new IrReturn(new IrConvert(IrType.I32, new IrIntrinsic(IrIntrinsicOp.Max, IrType.I64, [new IrConst(IrType.I64, 0L),
          new IrIntrinsic(IrIntrinsicOp.Min, IrType.I64, [rest, new IrConst(IrType.I64, (long)int.MaxValue)])])))
      ];
    });
  }

  /// <summary><c>close()</c> of an input stream: a file's stream closed once; a byte-array stream is unchanged, as the JDK's is.</summary>
  private string InputClose(KNode at) {
    var type = this.InputStreamType(at);
    return this.Helper("java stream close input", IrType.Void, [new IrLocal("stream", type)], parameters => {
      var stream = Local(parameters[0]);
      var source = new IrLocal("source", this.FileSourceType);
      return [
        new IrIf(new IrIsNone(this.InSource(stream)), new IrBlock([new IrReturn(null)]), null),
        new IrDeclare(source, new IrUnwrap(this.InSource(stream)) { IsTested = true }),
        new IrIf(Closed(Local(source), this._fileSource!), new IrBlock([new IrReturn(null)]), null),
        new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.StreamClose, IrType.Void, [this.SourceStream(Local(source))])),
        new IrFieldStore(Local(source), this._fileSource!.Fields[1], True)
      ];
    });
  }

  /// <summary><c>close()</c> of an output stream: a file's stream closed once; a byte-array stream is unchanged and is written to still.</summary>
  private string OutputClose(KNode at) {
    var type = this.OutputStreamType(at);
    return this.Helper("java stream close output", IrType.Void, [new IrLocal("stream", type)], parameters => {
      var stream = Local(parameters[0]);
      var sink = new IrLocal("sink", this.FileSinkType);
      return [
        new IrIf(new IrIsNone(this.OutSink(stream)), new IrBlock([new IrReturn(null)]), null),
        new IrDeclare(sink, new IrUnwrap(this.OutSink(stream)) { IsTested = true }),
        new IrIf(Closed(Local(sink), this._fileSink!), new IrBlock([new IrReturn(null)]), null),
        new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.StreamClose, IrType.Void, [this.SinkStream(Local(sink))])),
        new IrFieldStore(Local(sink), this._fileSink!.Fields[1], True)
      ];
    });
  }

  /// <summary><c>write(b)</c> of an <c>Int</c>: its low byte.</summary>
  private string StreamWriteByte(KNode at) {
    var type = this.OutputStreamType(at);
    return this.Helper("java stream write byte", IrType.Void, [new IrLocal("stream", type), new IrLocal("value", IrType.I32)], parameters => {
      var (stream, value) = (Local(parameters[0]), Local(parameters[1]));
      var one = new IrLocal("one", IrType.Array(IrType.I8));
      return [
        new IrDeclare(one, new IrNewArray(IrType.Array(IrType.I8), Integer(1))),
        new IrStore(Local(one), Integer(0), new IrConvert(IrType.I8, value)),
        new IrExprStmt(new IrCall(this.StreamWriteRange(at), IrType.Void, [stream, Local(one), Integer(0), Integer(1)]))
      ];
    });
  }

  /// <summary>
  /// <c>write(b, offset, length)</c>: the range checked against the array, then its bytes added to a byte-array
  /// stream, which grows, or written to a file and handed on at once, as <c>FileOutputStream</c> holds nothing
  /// back. A closed file stream is <c>IOException("Stream Closed")</c> for a length above 0.
  /// </summary>
  private string StreamWriteRange(KNode at) {
    var type = this.OutputStreamType(at);
    return this.Helper("java stream write range", IrType.Void,
      [new IrLocal("stream", type), new IrLocal("bytes", IrType.Array(IrType.I8)), new IrLocal("offset", IrType.I32), new IrLocal("length", IrType.I32)], parameters => {
        var (stream, bytes, offset, length) = (Local(parameters[0]), Local(parameters[1]), Local(parameters[2]), Local(parameters[3]));
        var sink = new IrLocal("sink", this.FileSinkType);
        var buffer = new IrLocal("buffer", IrHostFiles.Bytes);
        var step = new IrLocal("step", IrType.I32);
        var outside = OutsideRange(offset, length, new IrArrayLength(bytes));
        var file = this.SinkStream(Local(sink));
        var count = this.OutCount(stream);
        var held = this.OutBytes(stream);
        return [
          new IrIf(new IrIsNone(this.OutSink(stream)), new IrBlock([
            new IrIf(outside, new IrBlock([this.ThrowRange(offset, length, new IrArrayLength(bytes))]), null),
            new IrIf(Binary(IrBinaryOp.Greater, length, Binary(IrBinaryOp.Subtract, new IrArrayLength(held), count)), new IrBlock([
              new IrFieldStore(stream, this._outputStream!.Fields[1], new IrCall(this.BytesResized(), IrType.Array(IrType.I8), [held, count,
                new IrIntrinsic(IrIntrinsicOp.Max, IrType.I32, [Binary(IrBinaryOp.Add, count, length), this.Grown(new IrArrayLength(held))])]))
            ]), null),
            new IrDeclare(step, Integer(0)),
            new IrWhile(Binary(IrBinaryOp.Less, Local(step), length), new IrBlock([
              new IrStore(held, Binary(IrBinaryOp.Add, count, Local(step)), new IrArrayLoad(bytes, Binary(IrBinaryOp.Add, offset, Local(step)))),
              Increment(step)
            ])),
            new IrFieldStore(stream, this._outputStream!.Fields[2], Binary(IrBinaryOp.Add, count, length)),
            new IrReturn(null)
          ]), null),
          new IrIf(outside, new IrBlock([new IrThrow(Thrown(IrExceptionClass.IndexOutOfRangeException))]), null),
          new IrIf(Binary(IrBinaryOp.Equal, length, Integer(0)), new IrBlock([new IrReturn(null)]), null),
          new IrDeclare(sink, new IrUnwrap(this.OutSink(stream)) { IsTested = true }),
          this.UnlessOpen(Local(sink), this._fileSink!),
          new IrDeclare(buffer, new IrNewArray(IrHostFiles.Bytes, length)),
          new IrDeclare(step, Integer(0)),
          new IrWhile(Binary(IrBinaryOp.Less, Local(step), length), new IrBlock([
            new IrStore(Local(buffer), Local(step), new IrConvert(IrType.U8, new IrArrayLoad(bytes, Binary(IrBinaryOp.Add, offset, Local(step))))),
            Increment(step)
          ])),
          new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.StreamWrite, IrType.Void, [file, new IrIntrinsic(IrIntrinsicOp.ViewOf, IrType.Span(IrType.U8), [Local(buffer)])])),
          new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.StreamFlush, IrType.Void, [file]))
        ];
      });
  }

  /// <summary><c>toByteArray()</c>: a copy of the bytes written.</summary>
  private string StreamBytes(KNode at) {
    var type = this.OutputStreamType(at);
    return this.Helper("java stream bytes", IrType.Array(IrType.I8), [new IrLocal("stream", type)], parameters => {
      var stream = Local(parameters[0]);
      return [new IrReturn(new IrCall(this.BytesResized(), IrType.Array(IrType.I8), [this.OutBytes(stream), this.OutCount(stream), this.OutCount(stream)]))];
    });
  }

  /// <summary>
  /// <c>position(p)</c> of a channel: the file's position set, past the end too, and the channel returned; a
  /// position below 0 is an <c>IllegalArgumentException</c>, a closed file a <c>ClosedChannelException</c>, an
  /// <c>IOException</c>.
  /// </summary>
  private string ChannelSeek(KNode at) {
    var type = this.FileChannelType(at);
    return this.Helper("java channel seek", type, [new IrLocal("channel", type), new IrLocal("position", IrType.I64)], parameters => {
      var (channel, position) = (Local(parameters[0]), Local(parameters[1]));
      var source = new IrFieldLoad(channel, this._fileChannel!.Fields[0]);
      return [
        new IrIf(Binary(IrBinaryOp.Less, position, new IrConst(IrType.I64, 0L)), new IrBlock([new IrThrow(Thrown(IrExceptionClass.ArgumentException))]), null),
        new IrIf(Closed(source, this._fileSource!), new IrBlock([new IrThrow(Thrown(IrExceptionClass.IoError))]), null),
        new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.StreamSeek, IrType.Void, [this.SourceStream(source), position])),
        new IrReturn(channel)
      ];
    });
  }

  /// <summary><c>position()</c> of a channel: the file's position; a closed file a <c>ClosedChannelException</c>.</summary>
  private string ChannelPosition() => this.Helper("java channel position", IrType.I64, [new IrLocal("source", this.FileSourceType)], parameters => {
    var source = Local(parameters[0]);
    return [
      new IrIf(Closed(source, this._fileSource!), new IrBlock([new IrThrow(Thrown(IrExceptionClass.IoError))]), null),
      new IrReturn(new IrConvert(IrType.I64, new IrIntrinsic(IrIntrinsicOp.StreamPos, IrType.U64, [this.SourceStream(source)])))
    ];
  });

  #endregion

}
