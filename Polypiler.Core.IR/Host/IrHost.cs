using System.Collections.Generic;
using System.Linq;

namespace Polypiler.Core.IR;

/// <summary>The operations of the process a program runs in and of its files (ADR 0010), which <see cref="IrHost"/> names.</summary>
public enum IrHostOp {

  /// <summary>The command-line arguments after the program, a <c>list&lt;string&gt;</c>; without operands.</summary>
  Arguments,

  /// <summary>Writes its one string operand to standard output without a line terminator; a null string writes nothing.</summary>
  WriteOutput,

  /// <summary>Writes its one string operand to standard error without a line terminator; a null string writes nothing.</summary>
  WriteError,

  /// <summary>Ends the process with the status of its one <c>i32</c> operand. It never completes: no finally block and no disposal runs after it.</summary>
  Exit,

  /// <summary>The value of the environment variable its one string operand names, a string; null when the variable is not set.</summary>
  Environment,

  /// <summary>The platform, one of <see cref="IrHostOperations.Platforms"/>; without operands.</summary>
  Platform,

  /// <summary>
  /// Opens the file its one string operand names as <see cref="IrHost.File"/> says (#1760): a
  /// <see cref="IrHostFiles.TextFile"/> or a <see cref="IrHostFiles.BinaryFile"/>. It raises
  /// <see cref="IrExceptionClass.IoError"/> where the host cannot.
  /// </summary>
  Open,

  /// <summary>All the rest of its one file operand: a string of a text file, a <c>u8[]</c> of a binary one; empty at the end.</summary>
  Read,

  /// <summary>The next line of its one file operand with its terminator, a string or a <c>u8[]</c>; empty at the end.</summary>
  ReadLine,

  /// <summary>Writes its second operand to its first, a file: a string to a text file, a <c>u8[]</c> to a binary one.</summary>
  WriteFile,

  /// <summary>Closes its one file operand; a file closed already stays closed.</summary>
  Close,

  /// <summary>Whether the path of its one string operand names a file or a directory, a bool.</summary>
  Exists,

  /// <summary>Removes the file its one string operand names; it raises <see cref="IrExceptionClass.IoError"/> where the host cannot.</summary>
  Remove,

  /// <summary>
  /// The wall clock (#2067): an <c>i64</c> count of nanoseconds since 1970-01-01T00:00Z, without operands.
  /// It reads the clock, so it is never merged, hoisted or folded at compile time.
  /// </summary>
  WallClock,

  /// <summary>
  /// The whole seconds east of UTC the host's zone has at the instant of its one <c>i64</c> operand, a
  /// count of nanoseconds since 1970-01-01T00:00Z as <see cref="WallClock"/> gives it, daylight saving
  /// included. It takes the instant rather than reading the offset now, so that local time,
  /// <c>w + LocalOffset(w) * 1e9</c>, reads the clock once and cannot straddle a change of the offset.
  /// </summary>
  LocalOffset,

  /// <summary>A monotonic clock: an <c>i64</c> count of nanoseconds from an origin of the host's choosing that never decreases, without operands.</summary>
  MonotonicClock,

  /// <summary>Waits at least the nanoseconds of its one <c>i64</c> operand; a count below zero waits for none. It stands in an <see cref="IrExprStmt"/>.</summary>
  Sleep,

  /// <summary>
  /// Standard input as a <see cref="IrHostFiles.TextFile"/> opened as <see cref="IrHostOperations.InputFile"/>
  /// says (#1844); without operands. <see cref="ReadLine"/>, <see cref="Read"/> and <see cref="Close"/>
  /// apply to it as to a file the program opened.
  /// </summary>
  Input,

  /// <summary>
  /// The full path of the program that runs, a string; without operands (#1874). It is an operation of
  /// the process, not of the files: a translated program gives its own path, as a script host gives the
  /// script's.
  /// </summary>
  Program,

  /// <summary>
  /// Makes the directory its one string operand names, whose parent must exist (#1942); it raises
  /// <see cref="IrExceptionClass.IoError"/> for a path that exists, a missing parent or one that is a file.
  /// </summary>
  MakeDirectory,

  /// <summary>
  /// Removes the empty directory its one string operand names (#1942); it raises
  /// <see cref="IrExceptionClass.IoError"/> for a missing directory, a file, and one that is not empty.
  /// </summary>
  RemoveDirectory,

  /// <summary>
  /// The names of the entries of the directory its one string operand names, files and directories
  /// alike, in ordinal order: a <c>list&lt;string&gt;</c> (#1942). It raises
  /// <see cref="IrExceptionClass.IoError"/> for a missing directory and a file.
  /// </summary>
  List,

  /// <summary>
  /// The length in bytes of the file its one string operand names, an <c>f64</c>, exact up to 2^53
  /// (#1942). It raises <see cref="IrExceptionClass.IoError"/> for a missing file and a directory.
  /// </summary>
  Size,

  /// <summary>
  /// Whether the type of the host's zone in force at the instant of its one <c>i64</c> operand, as
  /// <see cref="LocalOffset"/> takes it, is daylight saving time, a <c>bool</c> (#2077): the flag of the
  /// zone file's type record, which offsets cannot tell (Europe/Dublin keeps daylight time in winter).
  /// </summary>
  LocalIsDst,

  /// <summary>
  /// The abbreviation of the type of the host's zone in force at the instant of its one <c>i64</c>
  /// operand, as <see cref="LocalOffset"/> takes it, a string (#2077): <c>CEST</c>, <c>IST</c>, <c>+04</c>.
  /// </summary>
  LocalAbbreviation,

  /// <summary>
  /// A random number (#2574): an <c>f64</c> drawn from [0, 1) with an approximately uniform distribution, without operands,
  /// as ECMA-262's <c>Math.random</c> gives it. It moves the state of the host's source, so it is never merged, hoisted or folded.
  /// </summary>
  Random,

  /// <summary>
  /// Bytes of the host's cryptographically secure source (#2687): a new <c>u8[]</c> of as many bytes as its one <c>i32</c>
  /// operand says, as Web Crypto's <c>getRandomValues</c> fills a view; a negative count traps with an integer overflow, as
  /// an array of that length does. Like <see cref="Random"/> it moves the state of the source, so it is never merged or folded.
  /// </summary>
  SecureRandomBytes,

  /// <summary>
  /// Whether the path of its one string operand names a directory, a <c>bool</c> (#2720): false for a
  /// file and for nothing; it raises nothing.
  /// </summary>
  IsDirectory,

  /// <summary>
  /// When the file or directory its one string operand names last changed, an <c>i64</c> count of
  /// nanoseconds since 1970-01-01T00:00Z as <see cref="WallClock"/> counts them (#2720), at the precision
  /// the host keeps. It raises <see cref="IrExceptionClass.IoError"/> for a path that names nothing.
  /// </summary>
  Modified,

  /// <summary>
  /// Renames the file or directory its first string operand names to the path of its second (#2720),
  /// replacing a file there as POSIX <c>rename</c> does; it stands in an <see cref="IrExprStmt"/> and raises
  /// <see cref="IrExceptionClass.IoError"/> where the host cannot: a missing source, a missing directory
  /// of the target.
  /// </summary>
  Rename,

  /// <summary>
  /// The working directory of the process, the absolute path a relative path is resolved against, a
  /// string (#2720); without operands.
  /// </summary>
  WorkingDirectory,

  /// <summary>
  /// Opens the file its one string operand names for reading as a stream of bytes (#2745, ADR 0010): a
  /// <see cref="IrHostFiles.ReadStreamType"/>, <c>stream&lt;u8, rsl&gt;</c>, whose position is set and read
  /// and whose length is the file's; a position past the end reads nothing. It raises
  /// <see cref="IrExceptionClass.IoError"/> where <see cref="Open"/> to read would.
  /// </summary>
  StreamOpen,

  /// <summary>
  /// Creates the file its one string operand names, or empties it, as a stream of bytes written in order
  /// (#2745): a <see cref="IrHostFiles.WriteStreamType"/>, <c>stream&lt;u8, w&gt;</c>. It raises
  /// <see cref="IrExceptionClass.IoError"/> where <see cref="Open"/> to write would.
  /// </summary>
  StreamCreate,

  /// <summary>
  /// A new digest (#2993) of the algorithm its one string operand names, a constant of
  /// <see cref="IrHostDigests.Algorithms"/>: an object of <see cref="IrHostDigests.DigestType"/> that has
  /// hashed nothing yet.
  /// </summary>
  DigestNew,

  /// <summary>
  /// Hashes a range of bytes (#2993): the digest, a <c>u8[]</c>, the offset and the length of the range,
  /// both <c>i32</c>; it stands in an <see cref="IrExprStmt"/>, and a range outside the array traps with
  /// <see cref="IrTrap.IndexOutOfRange"/>.
  /// </summary>
  DigestUpdate,

  /// <summary>
  /// The hash of the bytes its one digest has hashed since it was made or last finished, a new
  /// <c>u8[]</c> of the algorithm's length (#2993); the digest is reset, as <c>MessageDigest.digest</c> and
  /// <c>IncrementalHash.GetHashAndReset</c> reset theirs.
  /// </summary>
  DigestFinish

}

/// <summary>An operation of the process a program runs in or of its files (<see cref="IrHostOp"/>); a write, the exit, a close, a removal, a renaming and a sleep stand in an <see cref="IrExprStmt"/>.</summary>
/// <param name="Op">The operation.</param>
/// <param name="Type">Its type (<see cref="IrHostOperations.TypeOf(IrHostOp, IReadOnlyList{IrExpr})"/>).</param>
/// <param name="Arguments">The operands.</param>
public sealed record IrHost(IrHostOp Op, IrType Type, IReadOnlyList<IrExpr> Arguments) : IrExpr(Type) {

  /// <summary>How <see cref="IrHostOp.Open"/> opens its file; <see langword="null"/> for every other operation.</summary>
  public IrFileOpen? File { get; init; }

  /// <summary>An operation of its own type, which for a read follows the type of the file.</summary>
  /// <param name="op">The operation.</param>
  /// <param name="arguments">The operands.</param>
  /// <returns>The node.</returns>
  public static IrHost Of(IrHostOp op, params IrExpr[] arguments) => new(op, IrHostOperations.TypeOf(op, arguments), arguments);

  /// <summary>The open of a file.</summary>
  /// <param name="path">The path, a string.</param>
  /// <param name="file">How it is opened.</param>
  /// <returns>The node.</returns>
  public static IrHost Open(IrExpr path, IrFileOpen file) => new(IrHostOp.Open, IrHostFiles.TypeOf(file.Binary), [path]) { File = file };

}

/// <summary>The rules of the host operations (ADR 0010): their types, names and the refusal of a target without a process or a file system.</summary>
public static class IrHostOperations {

  /// <summary>
  /// How <see cref="IrHostOp.Input"/> opens standard input: a text file read as UTF-8 whose lines end at
  /// <c>\n</c>, <c>\r\n</c> or <c>\r</c> and whose text is not translated, so that a read gives the
  /// line ends the input holds.
  /// </summary>
  public static IrFileOpen InputFile { get; } = IrFileOpen.Text(IrHostMode.Read, IrTextEncoding.Utf8, IrNewline.Untranslated);

  /// <summary>The names <see cref="IrHostOp.Platform"/> gives: Linux, Windows, macOS, and every other system.</summary>
  public static IReadOnlyList<string> Platforms { get; } = ["linux", "windows", "darwin", "other"];

  /// <summary>The type of an operation that does not read a file.</summary>
  /// <param name="op">The operation.</param>
  /// <returns>Its type; a text file for <see cref="IrHostOp.Open"/>, a string for a read.</returns>
  public static IrType TypeOf(IrHostOp op) => op switch {
    IrHostOp.Arguments or IrHostOp.List => IrType.List(IrType.String),
    IrHostOp.Size or IrHostOp.Random => IrType.F64,
    IrHostOp.Environment or IrHostOp.Platform or IrHostOp.Program or IrHostOp.Read or IrHostOp.ReadLine or IrHostOp.LocalAbbreviation or IrHostOp.WorkingDirectory => IrType.String,
    IrHostOp.Exists or IrHostOp.LocalIsDst or IrHostOp.IsDirectory => IrType.Bool,
    IrHostOp.SecureRandomBytes or IrHostOp.DigestFinish => IrType.Array(IrType.U8),
    IrHostOp.DigestNew => IrHostDigests.DigestType,
    IrHostOp.WallClock or IrHostOp.LocalOffset or IrHostOp.MonotonicClock or IrHostOp.Modified => IrType.I64,
    IrHostOp.Open or IrHostOp.Input => IrHostFiles.TextFileType,
    IrHostOp.StreamOpen => IrHostFiles.ReadStreamType,
    IrHostOp.StreamCreate => IrHostFiles.WriteStreamType,
    _ => IrType.Void
  };

  /// <summary>The type of an operation on its operands: a read of a file gives what the file holds.</summary>
  /// <param name="op">The operation.</param>
  /// <param name="arguments">The operands.</param>
  /// <returns>Its type.</returns>
  public static IrType TypeOf(IrHostOp op, IReadOnlyList<IrExpr> arguments)
    => op is IrHostOp.Read or IrHostOp.ReadLine && arguments.Count > 0 ? IrHostFiles.ContentOf(arguments[0].Type) : TypeOf(op);

  /// <summary>Whether an operation is one of the files (#1760), which a target without a file system cannot express.</summary>
  /// <param name="op">The operation.</param>
  /// <returns><see langword="true"/> for the open, read, write, close, test and removal of a file, for standard input, which is read as one, for the operations on directories, for the status, the renaming and the working directory (#2720), and for a file opened or created as a stream (#2745).</returns>
  public static bool IsFile(IrHostOp op) => op is IrHostOp.Open or IrHostOp.Read or IrHostOp.ReadLine or IrHostOp.WriteFile or IrHostOp.Close
    or IrHostOp.Exists or IrHostOp.Remove or IrHostOp.Input or IrHostOp.MakeDirectory or IrHostOp.RemoveDirectory or IrHostOp.List or IrHostOp.Size
    or IrHostOp.StreamOpen or IrHostOp.StreamCreate || IsFileStatus(op);

  /// <summary>Whether an operation is one of the status of a path (#2720), which a host may have files without: the test of a directory, the time of the last change, the renaming and the working directory.</summary>
  /// <param name="op">The operation.</param>
  /// <returns><see langword="true"/> for <see cref="IrHostOp.IsDirectory"/>, <see cref="IrHostOp.Modified"/>, <see cref="IrHostOp.Rename"/> and <see cref="IrHostOp.WorkingDirectory"/>.</returns>
  public static bool IsFileStatus(IrHostOp op) => op is IrHostOp.IsDirectory or IrHostOp.Modified or IrHostOp.Rename or IrHostOp.WorkingDirectory;

  /// <summary>Whether an operation is one of the clock (#2067), which reads or waits for the time.</summary>
  /// <param name="op">The operation.</param>
  /// <returns><see langword="true"/> for the wall clock, the local offset, the monotonic clock, the sleep and the zone's type record.</returns>
  public static bool IsClock(IrHostOp op) => op is IrHostOp.WallClock or IrHostOp.LocalOffset or IrHostOp.MonotonicClock or IrHostOp.Sleep || IsZoneRecord(op);

  /// <summary>Whether an operation reads the type record of the zone (#2077), which a host may have a clock without.</summary>
  /// <param name="op">The operation.</param>
  /// <returns><see langword="true"/> for the DST flag and the abbreviation of the zone.</returns>
  public static bool IsZoneRecord(IrHostOp op) => op is IrHostOp.LocalIsDst or IrHostOp.LocalAbbreviation;

  /// <summary>The types of the operands of an operation that is given no file.</summary>
  /// <param name="op">The operation.</param>
  /// <returns>Their types, in order; a text file for an operation on a file.</returns>
  public static IReadOnlyList<IrType> OperandsOf(IrHostOp op) => op switch {
    IrHostOp.Arguments or IrHostOp.Platform or IrHostOp.Input or IrHostOp.Program or IrHostOp.WallClock or IrHostOp.MonotonicClock or IrHostOp.Random or IrHostOp.WorkingDirectory => [],
    IrHostOp.Rename => [IrType.String, IrType.String],
    IrHostOp.LocalOffset or IrHostOp.Sleep or IrHostOp.LocalIsDst or IrHostOp.LocalAbbreviation => [IrType.I64],
    IrHostOp.Exit or IrHostOp.SecureRandomBytes => [IrType.I32],
    IrHostOp.Read or IrHostOp.ReadLine or IrHostOp.Close => [IrHostFiles.TextFileType],
    IrHostOp.WriteFile => [IrHostFiles.TextFileType, IrType.String],
    IrHostOp.DigestUpdate => [IrHostDigests.DigestType, IrType.Array(IrType.U8), IrType.I32, IrType.I32],
    IrHostOp.DigestFinish => [IrHostDigests.DigestType],
    _ => [IrType.String]
  };

  /// <summary>The types of the operands of an operation on what it is given: a binary file takes and gives bytes.</summary>
  private static IReadOnlyList<IrType> OperandsOf(IrHost operation)
    => operation.Arguments.Count > 0 && operation.Arguments[0].Type == IrHostFiles.BinaryFileType && operation.Op is IrHostOp.Read or IrHostOp.ReadLine or IrHostOp.Close or IrHostOp.WriteFile
      ? [.. OperandsOf(operation.Op).Select(type => type == IrHostFiles.TextFileType ? IrHostFiles.BinaryFileType : IrHostFiles.ContentOf(IrHostFiles.BinaryFileType))]
      : OperandsOf(operation.Op);

  /// <summary>Why an operation does not fit its operands and type, or <see langword="null"/> when it does.</summary>
  /// <param name="operation">The operation.</param>
  /// <returns>The problem, or <see langword="null"/>.</returns>
  public static string? Problem(IrHost operation) {
    if ((operation.Op == IrHostOp.Open) != (operation.File is not null))
      return operation.File is null ? "HostOpen without a mode" : $"{Name(operation.Op)} with a mode, which only HostOpen has";

    if (operation.File is { } file && IrHostFiles.Problem(file) is { } mode)
      return mode;

    var expected = OperandsOf(operation);
    if (operation.Arguments.Count != expected.Count)
      return $"{Name(operation.Op)} takes {expected.Count} operands, not {operation.Arguments.Count}";

    var wrong = operation.Arguments.Select((argument, index) => (Given: argument.Type, Wanted: expected[index])).FirstOrDefault(pair => pair.Given != pair.Wanted);
    if (wrong.Given is not null)
      return operation.Op == IrHostOp.WriteFile && wrong.Wanted != expected[0]
        ? $"a {(expected[0] == IrHostFiles.BinaryFileType ? "binary" : "text")} write of a {wrong.Given}"
        : $"{Name(operation.Op)} of a {wrong.Given}, expected a {wrong.Wanted}";

    if (operation.Op == IrHostOp.DigestNew && !(operation.Arguments[0] is IrStrConst { Value: var algorithm } && IrHostDigests.Algorithms.Contains(algorithm)))
      return $"{Name(operation.Op)} of an algorithm but the constants {string.Join(", ", IrHostDigests.Algorithms)}";

    var type = operation.File is { } opened ? IrHostFiles.TypeOf(opened.Binary) : TypeOf(operation.Op, operation.Arguments);
    return operation.Type == type ? null : $"{Name(operation.Op)} has the type {operation.Type}, expected {type}";
  }

  /// <summary>The name of an operation as a diagnostic gives it, for example <c>HostArguments</c>.</summary>
  /// <param name="op">The operation.</param>
  /// <returns>The name.</returns>
  public static string Name(IrHostOp op) => op is IrHostOp.WriteOutput or IrHostOp.WriteError or IrHostOp.WriteFile ? "HostWrite" : "Host" + op;

  /// <summary>What a backend says of an operation that a profile without a process, or without a file system, cannot express.</summary>
  /// <param name="op">The operation.</param>
  /// <param name="profile">The name of the profile.</param>
  /// <returns>The message.</returns>
  public static string Refusal(IrHostOp op, string profile) => $"host operation '{Name(op)}' cannot be expressed in profile '{profile}': it has no {(IsFile(op) ? "file system" : IsZoneRecord(op) ? "zone record" : IsClock(op) ? "clock" : IrHostDigests.IsDigest(op) ? "digest" : "process")}";

  /// <summary>What a backend says of an operation of the status of a path (#2720) that it does not write yet.</summary>
  /// <param name="op">The operation.</param>
  /// <param name="backend">The name of the backend.</param>
  /// <returns>The message.</returns>
  public static string StatusRefusal(IrHostOp op, string backend) => $"host operation '{Name(op)}' is not written by the {backend} backend: the status of a path (#2720)";

  /// <summary>What a backend says of an operation of the clock that it does not write yet.</summary>
  /// <param name="op">The operation.</param>
  /// <param name="backend">The name of the backend.</param>
  /// <returns>The message.</returns>
  public static string ClockRefusal(IrHostOp op, string backend) => $"host operation '{Name(op)}' is not written by the {backend} backend: the clock (#2068)";

}
