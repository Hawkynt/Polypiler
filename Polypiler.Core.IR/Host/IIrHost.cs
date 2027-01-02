using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Polypiler.Core.IR;

/// <summary>The streams a host operation writes to.</summary>
public enum IrHostStream {

  /// <summary>Standard output.</summary>
  Output,

  /// <summary>Standard error.</summary>
  Error

}

/// <summary>The process the interpreter runs the host operations of a module against (ADR 0010).</summary>
public interface IIrHost {

  /// <summary>The command-line arguments after the program.</summary>
  IReadOnlyList<string> Arguments { get; }

  /// <summary>The platform, one of <see cref="IrHostOperations.Platforms"/>.</summary>
  string Platform { get; }

  /// <summary>The full path of the program that runs (#1874).</summary>
  string Program { get; }
  /// <summary>The wall clock: nanoseconds since 1970-01-01T00:00Z (#2067).</summary>
  long WallClock { get; }

  /// <summary>The monotonic clock: nanoseconds from an origin of the host's choosing, never decreasing.</summary>
  long MonotonicClock { get; }

  /// <summary>The next random number of the host's source (#2574), in [0, 1).</summary>
  /// <returns>The number.</returns>
  double Random();

  /// <summary>Bytes of the host's cryptographically secure source (#2687).</summary>
  /// <param name="count">How many, 0 or more.</param>
  /// <returns>The bytes, a new array.</returns>
  byte[] SecureRandomBytes(int count);

  /// <summary>The whole seconds east of UTC the host's zone has at an instant, daylight saving included.</summary>
  /// <param name="utcNanoseconds">The instant, as <see cref="WallClock"/> gives it.</param>
  /// <returns>The offset in seconds.</returns>
  long LocalOffset(long utcNanoseconds);

  /// <summary>Whether the type of the host's zone in force at an instant is daylight saving time (#2077).</summary>
  /// <param name="utcNanoseconds">The instant, as <see cref="WallClock"/> gives it.</param>
  /// <returns>The flag of the zone type.</returns>
  bool LocalIsDst(long utcNanoseconds);

  /// <summary>The abbreviation of the type of the host's zone in force at an instant (#2077).</summary>
  /// <param name="utcNanoseconds">The instant, as <see cref="WallClock"/> gives it.</param>
  /// <returns>The abbreviation.</returns>
  string LocalAbbreviation(long utcNanoseconds);

  /// <summary>Waits at least a count of nanoseconds; a count below zero waits for none.</summary>
  /// <param name="nanoseconds">The count.</param>
  void Sleep(long nanoseconds);

  /// <summary>Writes text to a stream, without a terminator.</summary>
  /// <param name="stream">The stream.</param>
  /// <param name="text">The text.</param>
  void Write(IrHostStream stream, string text);

  /// <summary>
  /// Writes text to a stream of a module whose standard streams are not UTF-8 (<see cref="IrModule.StandardStreams"/>,
  /// #3997), with its bytes in that encoding, which a host that writes bytes writes.
  /// </summary>
  /// <param name="stream">The stream.</param>
  /// <param name="text">The text.</param>
  /// <param name="bytes">The bytes of the text in the module's encoding.</param>
  void Write(IrHostStream stream, string text, byte[] bytes);

  /// <summary>The value of an environment variable.</summary>
  /// <param name="name">The name.</param>
  /// <returns>The value, or <see langword="null"/> when it is not set.</returns>
  string? Environment(string name);

  /// <summary>Opens a file as bytes (#1760); the interpreter reads and writes its text (<see cref="IrFileText"/>).</summary>
  /// <param name="path">The path.</param>
  /// <param name="mode">What it is opened for.</param>
  /// <returns>The open file.</returns>
  /// <exception cref="IrIoException">The host cannot open it.</exception>
  IIrHostFile Open(string path, IrHostMode mode);

  /// <summary>Whether a path names a file or a directory.</summary>
  /// <param name="path">The path.</param>
  /// <returns><see langword="true"/> when it does.</returns>
  bool Exists(string path);

  /// <summary>Removes a file.</summary>
  /// <param name="path">The path.</param>
  /// <exception cref="IrIoException">The host cannot remove it.</exception>
  void Remove(string path);

  /// <summary>Standard input as a file read as bytes (#1844); every call gives the same stream.</summary>
  /// <returns>The stream.</returns>
  IIrHostFile Input();

  /// <summary>Makes a directory, whose parent must exist (#1942).</summary>
  /// <param name="path">The path.</param>
  /// <exception cref="IrIoException">The path exists, or its parent is missing or a file.</exception>
  void MakeDirectory(string path);

  /// <summary>Removes an empty directory (#1942).</summary>
  /// <param name="path">The path.</param>
  /// <exception cref="IrIoException">The directory is missing, a file or not empty.</exception>
  void RemoveDirectory(string path);

  /// <summary>The names of the entries of a directory, in ordinal order (#1942).</summary>
  /// <param name="path">The path.</param>
  /// <returns>The names.</returns>
  /// <exception cref="IrIoException">The directory is missing or a file.</exception>
  IReadOnlyList<string> List(string path);

  /// <summary>The length of a file in bytes (#1942).</summary>
  /// <param name="path">The path.</param>
  /// <returns>The length.</returns>
  /// <exception cref="IrIoException">The file is missing or a directory.</exception>
  long Size(string path);

  /// <summary>Whether a path names a directory (#2720).</summary>
  /// <param name="path">The path.</param>
  /// <returns><see langword="true"/> when it does; <see langword="false"/> for a file and for nothing.</returns>
  bool IsDirectory(string path);

  /// <summary>When a file or a directory last changed (#2720), in nanoseconds since 1970-01-01T00:00Z.</summary>
  /// <param name="path">The path.</param>
  /// <returns>The time.</returns>
  /// <exception cref="IrIoException">The path names nothing.</exception>
  long Modified(string path);

  /// <summary>Renames a file or a directory, replacing a file at the target (#2720).</summary>
  /// <param name="from">The path it has.</param>
  /// <param name="to">The path it is given.</param>
  /// <exception cref="IrIoException">The source is missing, or a directory of the target is missing or a file.</exception>
  void Rename(string from, string to);

  /// <summary>The working directory of the process, an absolute path (#2720).</summary>
  string WorkingDirectory { get; }

}

/// <summary>A transition of a zone (#2077): from an instant on, the type in force, as a zone file's type record gives it.</summary>
/// <param name="From">The instant, in nanoseconds since 1970-01-01T00:00Z.</param>
/// <param name="Offset">The offset in seconds east of UTC.</param>
/// <param name="IsDst">Whether the type is daylight saving time.</param>
/// <param name="Abbreviation">The abbreviation of the type.</param>
public readonly record struct IrZoneType(long From, long Offset, bool IsDst = false, string Abbreviation = "UTC") {

  /// <summary>A transition of an offset alone, standard time named UTC, as a test gives one that reads no more.</summary>
  /// <param name="transition">The instant and the offset.</param>
  public static implicit operator IrZoneType((long From, long Offset) transition) => new(transition.From, transition.Offset);

}

/// <summary>A file a host opened, read and written as bytes.</summary>
public interface IIrHostFile {

  /// <summary>Whether the file held nothing when it was opened: a mark of its encoding is due at the start of a text file appended to.</summary>
  bool WasEmpty { get; }

  /// <summary>Reads the rest of the file.</summary>
  /// <returns>The bytes; none at the end.</returns>
  byte[] Read();

  /// <summary>Writes bytes at the end of what was written.</summary>
  /// <param name="bytes">The bytes.</param>
  void Write(byte[] bytes);

  /// <summary>Closes the file.</summary>
  void Close();

}

/// <summary>
/// A host of fixed arguments, environment and platform that records what is written: the one the tests
/// run a module against. A line <see cref="IrWriteLine"/> writes goes to standard output with <c>\n</c>.
/// Its files are an in-memory directory: the current directory <c>.</c> holds the files and directories
/// added to it, a path's parts are separated by <c>/</c>, and a path may be denied, as a file without
/// the permission is. A path under the <see cref="WorkingDirectory"/> or starting with <c>./</c> names
/// the entry of its relative path (#2720). The root <c>/</c> and the folders above the working directory
/// exist as on Linux for a user who may not write there: nothing is made, opened for writing or moved
/// directly in them (#3801).
/// </summary>
/// <param name="arguments">The command-line arguments.</param>
/// <param name="environment">The environment variables that are set.</param>
/// <param name="platform">The platform, one of <see cref="IrHostOperations.Platforms"/>.</param>
public sealed class FixedHost(IReadOnlyList<string> arguments, IReadOnlyDictionary<string, string> environment, string platform = "linux") : IIrHost {

  private readonly StringBuilder _output = new();
  private readonly StringBuilder _error = new();

  /// <inheritdoc />
  public IReadOnlyList<string> Arguments { get; } = arguments;

  /// <inheritdoc />
  public string Platform { get; } = platform;

  /// <summary>The full path of the program; <c>/fixed/program</c> unless a test gives one.</summary>
  public string Program { get; init; } = "/fixed/program";
  private long _wallClock = 1767323045250000000;
  private long _monotonicClock;
  private readonly List<long> _slept = [];

  /// <summary>The wall clock, which a sleep advances; 2026-01-02T03:04:05.25Z unless a test gives another.</summary>
  public long WallClock { get => this._wallClock; init => this._wallClock = value; }

  /// <summary>The monotonic clock, which a sleep advances; zero unless a test gives another.</summary>
  public long MonotonicClock { get => this._monotonicClock; init => this._monotonicClock = value; }

  private System.Random? _random;

  /// <summary>The seed of the random numbers (#2574), so that a run draws the same ones; 0 unless a test gives another.</summary>
  public int RandomSeed { get; init; }

  /// <inheritdoc />
  public double Random() => (this._random ??= new System.Random(this.RandomSeed)).NextDouble();

  /// <inheritdoc />
  public byte[] SecureRandomBytes(int count) => System.Security.Cryptography.RandomNumberGenerator.GetBytes(count);

  /// <summary>
  /// The zone: from each instant on, in nanoseconds since 1970-01-01T00:00Z, the type in force - its
  /// offset in seconds east of UTC, its DST flag and its abbreviation - sorted by the instant; before the
  /// first and where none is given, UTC (#2077).
  /// </summary>
  public IReadOnlyList<IrZoneType> Zone { get; init; } = [];

  /// <summary>The nanoseconds of each sleep, in order.</summary>
  public IReadOnlyList<long> Slept => this._slept;

  /// <inheritdoc />
  public long LocalOffset(long utcNanoseconds) => this.TypeAt(utcNanoseconds).Offset;

  /// <inheritdoc />
  public bool LocalIsDst(long utcNanoseconds) => this.TypeAt(utcNanoseconds).IsDst;

  /// <inheritdoc />
  public string LocalAbbreviation(long utcNanoseconds) => this.TypeAt(utcNanoseconds).Abbreviation;

  /// <summary>The type of the zone in force at an instant: that of the last transition at or before it, else UTC.</summary>
  private IrZoneType TypeAt(long utcNanoseconds) {
    var type = new IrZoneType(long.MinValue, 0);
    foreach (var transition in this.Zone) {
      if (transition.From > utcNanoseconds)
        break;

      type = transition;
    }

    return type;
  }

  /// <inheritdoc />
  public void Sleep(long nanoseconds) {
    var slept = Math.Max(0, nanoseconds);
    this._slept.Add(slept);
    this._wallClock += slept;
    this._monotonicClock += slept;
  }

  /// <summary>What was written to standard output.</summary>
  public string Output => this._output.ToString();

  /// <summary>What was written to standard error.</summary>
  public string Error => this._error.ToString();

  /// <summary>The text standard input holds, read as UTF-8; empty unless a test gives one.</summary>
  public string StandardInput { get; init; } = "";

  /// <summary>The bytes standard input holds, which stand for <see cref="StandardInput"/> where a test gives them (#3997).</summary>
  public byte[]? StandardInputBytes { get; init; }

  private MemoryFile? _input;

  /// <inheritdoc />
  public IIrHostFile Input() => this._input ??= new MemoryFile([.. this.StandardInputBytes ?? Encoding.UTF8.GetBytes(this.StandardInput)]);

  private readonly List<byte> _outputBytes = [];
  private readonly List<byte> _errorBytes = [];

  /// <summary>The bytes written to standard output: UTF-8 of the text, or the bytes of the module's encoding (#3997).</summary>
  public byte[] OutputBytes => [.. this._outputBytes];

  /// <summary>The bytes written to standard error, as <see cref="OutputBytes"/> are.</summary>
  public byte[] ErrorBytes => [.. this._errorBytes];

  /// <inheritdoc />
  public void Write(IrHostStream stream, string text) => this.Write(stream, text, Encoding.UTF8.GetBytes(text));

  /// <inheritdoc />
  public void Write(IrHostStream stream, string text, byte[] bytes) {
    (stream == IrHostStream.Output ? this._output : this._error).Append(text);
    (stream == IrHostStream.Output ? this._outputBytes : this._errorBytes).AddRange(bytes);
  }

  /// <inheritdoc />
  public string? Environment(string name) => environment.TryGetValue(name, out var value) ? value : null;

  private readonly Dictionary<string, List<byte>> _files = new(StringComparer.Ordinal);
  private readonly HashSet<string> _directories = new(StringComparer.Ordinal) { "." };
  private readonly HashSet<string> _denied = new(StringComparer.Ordinal);

  /// <summary>The files of the directory, each with its bytes.</summary>
  public IReadOnlyDictionary<string, byte[]> Files {
    get {
      var files = new SortedDictionary<string, byte[]>(StringComparer.Ordinal);
      foreach (var (path, content) in this._files)
        files[path] = [.. content];

      return files;
    }
  }

  /// <summary>Adds a directory, whose parent must exist.</summary>
  /// <param name="path">The path.</param>
  public void AddDirectory(string path) => this._directories.Add(this.Relative(path));

  /// <summary>Denies a path, which can no longer be opened or removed.</summary>
  /// <param name="path">The path.</param>
  public void Deny(string path) => this._denied.Add(this.Relative(path));

  /// <inheritdoc />
  public IIrHostFile Open(string path, IrHostMode mode) {
    path = this.Relative(path);
    this.Check(path);
    if (mode == IrHostMode.Read && !this._files.ContainsKey(path))
      throw Failure(IrIoErrorKind.NotFound, path);

    this.CheckWritable(path);

    if (mode == IrHostMode.Exclusive && this._files.ContainsKey(path))
      throw Failure(IrIoErrorKind.AlreadyExists, path);

    if (mode != IrHostMode.Append || !this._files.ContainsKey(path))
      this._files[path] = mode == IrHostMode.Read ? this._files[path] : [];

    return new MemoryFile(this._files[path]);
  }

  /// <inheritdoc />
  public bool Exists(string path) {
    path = this.Relative(path);
    return this._files.ContainsKey(path) || this.IsDirectoryAt(path);
  }

  /// <inheritdoc />
  public void Remove(string path) {
    path = this.Relative(path);
    this.Check(path);
    if (!this._files.Remove(path))
      throw Failure(IrIoErrorKind.NotFound, path);
  }

  /// <inheritdoc />
  public void MakeDirectory(string path) {
    path = this.Relative(path);
    this.CheckParents(path);
    if (this.Exists(path))
      throw Failure(IrIoErrorKind.AlreadyExists, path);

    this.CheckWritable(path);
    if (this._denied.Contains(path))
      throw Failure(IrIoErrorKind.PermissionDenied, path);

    this._directories.Add(path);
  }

  /// <inheritdoc />
  public void RemoveDirectory(string path) {
    path = this.Relative(path);
    this.Directory(path);
    if (this.Entries(path).Any())
      throw Failure(IrIoErrorKind.DirectoryNotEmpty, path);

    if (this._denied.Contains(path))
      throw Failure(IrIoErrorKind.PermissionDenied, path);

    this._directories.Remove(path);
  }

  /// <inheritdoc />
  public IReadOnlyList<string> List(string path) {
    path = this.Relative(path);
    this.Directory(path);
    return [.. this.Entries(path).Select(entry => entry[(entry.LastIndexOf('/') + 1)..]).Order(StringComparer.Ordinal)];
  }

  /// <inheritdoc />
  public long Size(string path) {
    path = this.Relative(path);
    this.Check(path);
    return this._files.TryGetValue(path, out var content) ? content.Count : throw Failure(IrIoErrorKind.NotFound, path);
  }

  private readonly Dictionary<string, long> _modified = new(StringComparer.Ordinal);

  /// <inheritdoc />
  public bool IsDirectory(string path) => this.IsDirectoryAt(this.Relative(path));

  /// <summary>Sets when a file or a directory last changed, which is the wall clock at its creation unless a test sets it.</summary>
  /// <param name="path">The path.</param>
  /// <param name="nanoseconds">The time, in nanoseconds since 1970-01-01T00:00Z.</param>
  public void Touch(string path, long nanoseconds) => this._modified[this.Relative(path)] = nanoseconds;

  /// <inheritdoc />
  public long Modified(string path) {
    path = this.Relative(path);
    return this.Exists(path) ? this._modified.GetValueOrDefault(path, this._wallClock) : throw Failure(IrIoErrorKind.NotFound, path);
  }

  /// <inheritdoc />
  public void Rename(string from, string to) {
    (from, to) = (this.Relative(from), this.Relative(to));
    this.CheckParents(from);
    this.CheckParents(to);
    if (!this.Exists(from))
      throw Failure(IrIoErrorKind.NotFound, from);

    if (this._denied.Contains(from) || this._denied.Contains(to) || this.IsAbove(from))
      throw Failure(IrIoErrorKind.PermissionDenied, from);

    if (!this.IsAbove(to))
      this.CheckWritable(to);

    if (this._files.ContainsKey(from) && this.IsDirectoryAt(to))
      throw Failure(IrIoErrorKind.IsADirectory, to);

    if (this._files.Remove(from, out var content)) {
      this._files[to] = content;
      return;
    }

    if (this._files.ContainsKey(to))
      throw Failure(IrIoErrorKind.NotADirectory, to);

    if (this.IsDirectoryAt(to) && this.Entries(to).Any())
      throw Failure(IrIoErrorKind.DirectoryNotEmpty, to);

    // A directory moves with everything below it.
    var prefix = from + "/";
    foreach (var file in this._files.Keys.Where(key => key.StartsWith(prefix, StringComparison.Ordinal)).ToList()) {
      this._files.Remove(file, out var moved);
      this._files[to + file[from.Length..]] = moved!;
    }

    foreach (var directory in this._directories.Where(key => key == from || key.StartsWith(prefix, StringComparison.Ordinal)).ToList()) {
      this._directories.Remove(directory);
      this._directories.Add(to + directory[from.Length..]);
    }
  }

  /// <summary>The working directory; <c>/fixed</c> unless a test gives another. The in-memory directory's paths are relative to it.</summary>
  public string WorkingDirectory { get; init; } = "/fixed";

  /// <summary>The path of the in-memory directory a path names: one under the working directory, or starting with <c>./</c>, relative.</summary>
  private string Relative(string path) {
    if (path == this.WorkingDirectory)
      return ".";

    var given = path;
    if (path.StartsWith(this.WorkingDirectory + "/", StringComparison.Ordinal))
      path = path[(this.WorkingDirectory.Length + 1)..];

    while (path.StartsWith("./", StringComparison.Ordinal))
      path = path[2..];

    return path.Length == 0 && given.Length > 0 ? "." : path;
  }

  /// <summary>Whether a path is the root or a folder above the working directory (#3801).</summary>
  private bool IsAbove(string path)
    => path.StartsWith('/') && path != this.WorkingDirectory && this.WorkingDirectory.StartsWith(path == "/" ? path : path + "/", StringComparison.Ordinal);

  /// <summary>Whether a path <see cref="Relative"/> gave names a directory.</summary>
  private bool IsDirectoryAt(string path) => this._directories.Contains(path) || this.IsAbove(path);

  /// <summary>The path of the directory a path is in, or <see langword="null"/> for a name in the working directory.</summary>
  private static string? Parent(string path) => path.LastIndexOf('/') switch { < 0 => null, 0 => "/", var end => path[..end] };

  /// <summary>Fails for a path that nothing exists at directly in the root or a folder above the working directory, where the user may not write.</summary>
  private void CheckWritable(string path) {
    if (Parent(path) is { } parent && this.IsAbove(parent) && !this.Exists(path))
      throw Failure(IrIoErrorKind.PermissionDenied, path);
  }

  /// <summary>Fails for a path that names no directory: a file, or nothing.</summary>
  private void Directory(string path) {
    this.CheckParents(path);
    if (this._files.ContainsKey(path))
      throw Failure(IrIoErrorKind.NotADirectory, path);

    if (!this.IsDirectoryAt(path))
      throw Failure(IrIoErrorKind.NotFound, path);
  }

  /// <summary>The files and directories directly in a directory, by their paths; those of <c>.</c> have no <c>/</c>.</summary>
  private IEnumerable<string> Entries(string path) {
    var prefix = path switch { "." => "", "/" => path, _ => path + "/" };
    var entries = this._files.Keys.Concat(this._directories).Where(entry => entry != "." && entry.StartsWith(prefix, StringComparison.Ordinal) && entry.IndexOf('/', prefix.Length) < 0 && entry.Length > prefix.Length);
    // A folder above the working directory holds the next one on the way to it.
    return this.IsAbove(path) ? entries.Append(prefix + this.WorkingDirectory[prefix.Length..].Split('/')[0]).Distinct() : entries;
  }

  /// <summary>Fails for a path whose directory is missing or a file, that names a directory, or that is denied.</summary>
  private void Check(string path) {
    this.CheckParents(path);
    if (this.IsDirectoryAt(path))
      throw Failure(IrIoErrorKind.IsADirectory, path);

    if (this._denied.Contains(path))
      throw Failure(IrIoErrorKind.PermissionDenied, path);
  }

  /// <summary>Fails for a path a directory of which is missing or a file.</summary>
  private void CheckParents(string path) {
    for (var end = path.IndexOf('/'); end >= 0; end = path.IndexOf('/', end + 1)) {
      var directory = end == 0 ? "/" : path[..end];
      if (this._files.ContainsKey(directory))
        throw Failure(IrIoErrorKind.NotADirectory, path);

      if (!this.IsDirectoryAt(directory))
        throw Failure(IrIoErrorKind.NotFound, path);
    }
  }

  /// <summary>The failure of a path, with the message Linux gives it.</summary>
  private static IrIoException Failure(IrIoErrorKind kind, string path) => new(kind, path, kind switch {
    IrIoErrorKind.NotFound => "No such file or directory",
    IrIoErrorKind.AlreadyExists => "File exists",
    IrIoErrorKind.IsADirectory => "Is a directory",
    IrIoErrorKind.NotADirectory => "Not a directory",
    IrIoErrorKind.DirectoryNotEmpty => "Directory not empty",
    _ => "Permission denied"
  });

  /// <summary>A file of the directory: its bytes, read from the start and written at the end.</summary>
  private sealed class MemoryFile(List<byte> content) : IIrHostFile {

    private int _position;

    public bool WasEmpty { get; } = content.Count == 0;

    public byte[] Read() {
      var rest = content.GetRange(this._position, content.Count - this._position).ToArray();
      this._position = content.Count;
      return rest;
    }

    public void Write(byte[] bytes) => content.AddRange(bytes);

    public void Close() {
    }

  }

}

/// <summary>
/// Thrown by the interpreter for <see cref="IrHostOp.Exit"/>: no exception of the IR, so no catch of the
/// program stops it and no finally block runs. The caller of the module catches it.
/// </summary>
/// <param name="status">The exit status.</param>
public sealed class IrExitException(int status) : Exception($"The program exited with the status {status}.") {

  /// <summary>The exit status.</summary>
  public int Status { get; } = status;

}
