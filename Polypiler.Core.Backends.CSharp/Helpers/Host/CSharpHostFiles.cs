// SPDX-License-Identifier: MIT
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.CSharp;

/// <summary>
/// The classes a generated class nests for the host files (#1760, ADR 0010), written in C# 2 against the
/// base library of .NET Framework 2.0: <see cref="HostFile"/>, an open file of either kind, and
/// <see cref="IoError"/>, the host-neutral error. They follow the IR's statement of the files
/// (<c>Polypiler.Core.IR.IrFileText</c>), which follows Python's <c>open()</c>: the encoding and the
/// newline handling are given, never the locale's; a path is checked before it is opened, so that a
/// directory and a file in the place of a directory are told apart on every platform.
/// </summary>
public static class CSharpHostFiles {

  /// <summary>The name of <see cref="HostFile"/>.</summary>
  public const string HostFileName = "HostFile";

  /// <summary>The name of <see cref="IoError"/>.</summary>
  public const string IoErrorName = "IoError";

  /// <summary>The name of <see cref="HostStreams"/>.</summary>
  public const string HostStreamsName = "HostStreams";

  /// <summary>The name of <see cref="HostClock"/>.</summary>
  public const string HostClockName = "HostClock";

  /// <summary>
  /// The clock of the host (#2067, #2068) in nanoseconds: the wall clock from <c>DateTime.UtcNow</c>
  /// in ticks of 100 ns since 0001-01-01, less the ticks of 1970-01-01; the offset of the local zone at
  /// an instant as <c>ToLocalTime</c> gives it, the instant held to the range of <c>DateTime</c>; the
  /// monotonic clock from <c>Stopwatch</c>, scaled to nanoseconds in whole seconds and remainder so that
  /// no product overflows; and a sleep of at least the count, rounded up to whole ticks, in pieces that
  /// <c>Thread.Sleep</c> takes. C# 2 against .NET Framework 2.0, as every profile has it.
  /// </summary>
  public const string HostClock = """
    public static class HostClock {

      private const long Epoch = 621355968000000000L;

      public static long Wall() {
        return (global::System.DateTime.UtcNow.Ticks - Epoch) * 100L;
      }

      public static long Offset(long nanoseconds) {
        long ticks = nanoseconds / 100L;
        if (ticks < -Epoch)
          ticks = -Epoch;

        if (ticks > global::System.DateTime.MaxValue.Ticks - Epoch)
          ticks = global::System.DateTime.MaxValue.Ticks - Epoch;

        global::System.DateTime utc = new global::System.DateTime(Epoch + ticks, global::System.DateTimeKind.Utc);
        return (long)(utc.ToLocalTime() - utc).TotalSeconds;
      }

      public static long Monotonic() {
        long ticks = global::System.Diagnostics.Stopwatch.GetTimestamp();
        long frequency = global::System.Diagnostics.Stopwatch.Frequency;
        return ticks / frequency * 1000000000L + ticks % frequency * 1000000000L / frequency;
      }

      public static void Sleep(long nanoseconds) {
        long ticks = nanoseconds / 100L + (nanoseconds % 100L > 0L ? 1L : 0L);
        while (ticks > 0L) {
          long piece = ticks < 20000000000L ? ticks : 20000000000L;
          global::System.Threading.Thread.Sleep(new global::System.TimeSpan(piece));
          ticks -= piece;
        }
      }

    }
    """;

  /// <summary>
  /// The standard output and error of the host process (#1740), written in UTF-8 without a mark on every
  /// platform, as node writes them and as the text of the files is written: <c>Console.Out</c> takes the
  /// console's code page on Windows, which a redirected stream keeps. Each write is flushed, so that
  /// the two streams and any write of <c>Console</c> keep their order.
  /// </summary>
  public const string HostStreams = """
    public static class HostStreams {

      private static readonly global::System.IO.StreamWriter output = Open(global::System.Console.OpenStandardOutput());

      private static readonly global::System.IO.StreamWriter error = Open(global::System.Console.OpenStandardError());

      public static void Out(string text) {
        output.Write(text);
      }

      public static void Err(string text) {
        error.Write(text);
      }

      private static global::System.IO.StreamWriter Open(global::System.IO.Stream stream) {
        global::System.IO.StreamWriter writer = new global::System.IO.StreamWriter(stream, new global::System.Text.UTF8Encoding(false));
        writer.AutoFlush = true;
        return writer;
      }

    }
    """;

  /// <summary>
  /// The host-neutral error of the IR: an <c>IOException</c> with the kind, the number of its
  /// <see cref="IrIoErrorKind"/>, and the path, with the three constructors every library class has.
  /// </summary>
  public const string IoError = """
    public sealed class IoError : global::System.IO.IOException {

      public readonly int Kind;

      public readonly string Path;

      public IoError() : base("I/O error occurred.") {
      }

      public IoError(string message) : base(message) {
      }

      public IoError(string message, global::System.Exception innerException) : base(message, innerException) {
      }

      public IoError(string message, int kind) : base(message) {
        this.Kind = kind;
      }

      public IoError(int kind, string path, string message) : base(message) {
        this.Kind = kind;
        this.Path = path;
      }

    }
    """;

  /// <summary>
  /// An open file: opened by mode (0 read, 1 write, 2 append, 3 exclusive), binary or with an encoding
  /// (0 UTF-8, 1 UTF-8 with a mark, 2 Latin-1, 3 ASCII, 4 UTF-16) and a newline handling (0 universal,
  /// 1 untranslated, 2 <c>\n</c>, 3 <c>\r\n</c>, 4 <c>\r</c>). A text file is decoded whole at its first
  /// read. A read or write of a closed file throws <c>InvalidOperationException</c>, one the mode does
  /// not allow <c>NotSupportedException</c>; every failure of the host is an <c>IoError</c>.
  /// <c>Input</c> is standard input, read as UTF-8 with its line ends untranslated (#1844).
  /// </summary>
  public static readonly string HostFile = $$"""
    public sealed class HostFile {

      private readonly global::System.IO.Stream stream;

      private readonly bool reading;

      private readonly int encoding;

      private readonly int newline;

      private bool closed;

      private bool atStart;

      private string text;

      private byte[] bytes;

      private int position;

      private HostFile(global::System.IO.Stream stream, bool reading, int encoding, int newline, bool atStart) {
        this.stream = stream;
        this.reading = reading;
        this.encoding = encoding;
        this.newline = newline;
        this.atStart = atStart;
      }

      public static HostFile Open(string path, int mode, int encoding, int newline) {
        Check(path);
        if (mode == 3 && Exists(path))
          throw new IoError({{(int)IrIoErrorKind.AlreadyExists}}, path, "File exists");

        global::System.IO.FileMode opening = mode == 0 ? global::System.IO.FileMode.Open : mode == 1 ? global::System.IO.FileMode.Create : mode == 2 ? global::System.IO.FileMode.Append : global::System.IO.FileMode.CreateNew;
        global::System.IO.FileStream stream;
        try {
          stream = new global::System.IO.FileStream(path, opening, mode == 0 ? global::System.IO.FileAccess.Read : global::System.IO.FileAccess.Write, global::System.IO.FileShare.ReadWrite);
        } catch (global::System.IO.FileNotFoundException exception) {
          throw new IoError({{(int)IrIoErrorKind.NotFound}}, path, exception.Message);
        } catch (global::System.IO.DirectoryNotFoundException exception) {
          throw new IoError({{(int)IrIoErrorKind.NotFound}}, path, exception.Message);
        } catch (global::System.UnauthorizedAccessException exception) {
          throw new IoError({{(int)IrIoErrorKind.PermissionDenied}}, path, exception.Message);
        } catch (global::System.IO.IOException exception) {
          throw new IoError(mode == 3 && Exists(path) ? 3 : 0, path, exception.Message);
        }

        return new HostFile(stream, mode == 0, encoding, newline, mode != 2 || stream.Length == 0);
      }

      public static HostFile Input() {
        return new HostFile(global::System.Console.OpenStandardInput(), true, 0, 1, true);
      }

      public static bool Exists(string path) {
        return global::System.IO.File.Exists(path) || global::System.IO.Directory.Exists(path);
      }

      public static void Remove(string path) {
        Check(path);
        if (!global::System.IO.File.Exists(path))
          throw new IoError({{(int)IrIoErrorKind.NotFound}}, path, "No such file or directory");

        try {
          global::System.IO.File.Delete(path);
        } catch (global::System.UnauthorizedAccessException exception) {
          throw new IoError({{(int)IrIoErrorKind.PermissionDenied}}, path, exception.Message);
        } catch (global::System.IO.IOException exception) {
          throw new IoError({{(int)IrIoErrorKind.Other}}, path, exception.Message);
        }
      }

      public static void MakeDirectory(string path) {
        Parents(path);
        if (Exists(path))
          throw new IoError({{(int)IrIoErrorKind.AlreadyExists}}, path, "File exists");

        string parent = global::System.IO.Path.GetDirectoryName(path);
        if (parent != null && parent.Length > 0 && !global::System.IO.Directory.Exists(parent))
          throw new IoError({{(int)IrIoErrorKind.NotFound}}, path, "No such file or directory");

        try {
          global::System.IO.Directory.CreateDirectory(path);
        } catch (global::System.UnauthorizedAccessException exception) {
          throw new IoError({{(int)IrIoErrorKind.PermissionDenied}}, path, exception.Message);
        } catch (global::System.IO.IOException exception) {
          throw new IoError({{(int)IrIoErrorKind.Other}}, path, exception.Message);
        }
      }

      public static void RemoveDirectory(string path) {
        Directory(path);
        if (global::System.IO.Directory.GetFileSystemEntries(path).Length > 0)
          throw new IoError({{(int)IrIoErrorKind.DirectoryNotEmpty}}, path, "Directory not empty");

        try {
          global::System.IO.Directory.Delete(path);
        } catch (global::System.UnauthorizedAccessException exception) {
          throw new IoError({{(int)IrIoErrorKind.PermissionDenied}}, path, exception.Message);
        } catch (global::System.IO.IOException exception) {
          throw new IoError({{(int)IrIoErrorKind.Other}}, path, exception.Message);
        }
      }

      public static global::System.Collections.Generic.List<string> List(string path) {
        Directory(path);
        string[] entries;
        try {
          entries = global::System.IO.Directory.GetFileSystemEntries(path);
        } catch (global::System.UnauthorizedAccessException exception) {
          throw new IoError({{(int)IrIoErrorKind.PermissionDenied}}, path, exception.Message);
        }

        for (int index = 0; index < entries.Length; ++index)
          entries[index] = global::System.IO.Path.GetFileName(entries[index]);
        global::System.Array.Sort(entries, global::System.StringComparer.Ordinal);
        return new global::System.Collections.Generic.List<string>(entries);
      }

      public static double Size(string path) {
        Check(path);
        if (!global::System.IO.File.Exists(path))
          throw new IoError({{(int)IrIoErrorKind.NotFound}}, path, "No such file or directory");

        return new global::System.IO.FileInfo(path).Length;
      }

      private static void Directory(string path) {
        Parents(path);
        if (global::System.IO.File.Exists(path))
          throw new IoError({{(int)IrIoErrorKind.NotADirectory}}, path, "Not a directory");

        if (!global::System.IO.Directory.Exists(path))
          throw new IoError({{(int)IrIoErrorKind.NotFound}}, path, "No such file or directory");
      }

      private static void Parents(string path) {
        for (int index = 0; index < path.Length; ++index)
          if ((path[index] == 47 || path[index] == 92) && index > 0 && global::System.IO.File.Exists(path.Substring(0, index)))
            throw new IoError({{(int)IrIoErrorKind.NotADirectory}}, path, "Not a directory");
      }

      private static void Check(string path) {
        Parents(path);
        if (global::System.IO.Directory.Exists(path))
          throw new IoError({{(int)IrIoErrorKind.IsADirectory}}, path, "Is a directory");
      }

      public string ReadText(bool line) {
        this.Usable(false);
        if (this.text == null) {
          this.text = this.Decode(this.Rest());
          if (this.newline == 0)
            this.text = this.text.Replace("\r\n", "\n").Replace("\r", "\n");
        }

        int end = line ? this.LineEnd() : this.text.Length;
        string read = this.text.Substring(this.position, end - this.position);
        this.position = end;
        return read;
      }

      public byte[] ReadBytes(bool line) {
        this.Usable(false);
        if (this.bytes == null)
          this.bytes = this.Rest();

        int end = this.position;
        while (end < this.bytes.Length && (!line || end == this.position || this.bytes[end - 1] != 10))
          ++end;

        byte[] read = new byte[end - this.position];
        global::System.Array.Copy(this.bytes, this.position, read, 0, read.Length);
        this.position = end;
        return read;
      }

      public void WriteText(string value) {
        this.Usable(true);
        string written = this.newline == 0 ? value.Replace("\n", global::System.Environment.NewLine) : this.newline == 3 ? value.Replace("\n", "\r\n") : this.newline == 4 ? value.Replace("\n", "\r") : value;
        this.Put(this.Encode(written));
        this.atStart = false;
      }

      public void WriteBytes(byte[] value) {
        this.Usable(true);
        this.Put(value);
      }

      public void Close() {
        if (!this.closed)
          this.stream.Close();

        this.closed = true;
      }

      private void Usable(bool writing) {
        if (this.closed)
          throw new global::System.InvalidOperationException("Cannot access a closed file.");

        if (writing == this.reading)
          throw new global::System.NotSupportedException(writing ? "Stream does not support writing." : "Stream does not support reading.");
      }

      private void Put(byte[] value) {
        this.stream.Write(value, 0, value.Length);
        this.stream.Flush();
      }

      private byte[] Rest() {
        global::System.IO.MemoryStream rest = new global::System.IO.MemoryStream();
        byte[] buffer = new byte[4096];
        int count;
        while ((count = this.stream.Read(buffer, 0, buffer.Length)) > 0)
          rest.Write(buffer, 0, count);

        return rest.ToArray();
      }

      private int LineEnd() {
        for (int index = this.position; index < this.text.Length; ++index) {
          bool feed = index + 1 < this.text.Length && this.text[index + 1] == 10;
          if (this.text[index] == 10 && this.newline <= 2)
            return index + 1;

          if (this.text[index] == 13 && (this.newline == 1 || this.newline == 4))
            return index + (this.newline == 1 && feed ? 2 : 1);

          if (this.text[index] == 13 && this.newline == 3 && feed)
            return index + 2;
        }

        return this.text.Length;
      }

      private string Decode(byte[] value) {
        try {
          if (this.encoding == 2 || this.encoding == 3) {
            char[] chars = new char[value.Length];
            for (int index = 0; index < value.Length; ++index) {
              if (this.encoding == 3 && value[index] >= 128)
                throw new IoError({{(int)IrIoErrorKind.InvalidData}}, null, "'ascii' codec can't decode byte in position " + index);

              chars[index] = (char)value[index];
            }

            return new string(chars);
          }

          if (this.encoding == 4) {
            if (value.Length % 2 != 0)
              throw new IoError({{(int)IrIoErrorKind.InvalidData}}, null, "'utf-16' codec can't decode the last byte: truncated data");

            if (value.Length == 0)
              return "";

            bool bigEndian = value[0] == 0xFE && value[1] == 0xFF;
            if (!bigEndian && !(value[0] == 0xFF && value[1] == 0xFE))
              throw new IoError({{(int)IrIoErrorKind.InvalidData}}, null, "'utf-16' codec can't decode bytes in position 0-1: Stream does not start with BOM");

            return new global::System.Text.UnicodeEncoding(bigEndian, false, true).GetString(value, 2, value.Length - 2);
          }

          int skip = this.encoding == 1 && value.Length >= 3 && value[0] == 0xEF && value[1] == 0xBB && value[2] == 0xBF ? 3 : 0;
          return new global::System.Text.UTF8Encoding(false, true).GetString(value, skip, value.Length - skip);
        } catch (global::System.Text.DecoderFallbackException exception) {
          throw new IoError({{(int)IrIoErrorKind.InvalidData}}, null, exception.Message);
        }
      }

      private byte[] Encode(string value) {
        try {
          if (this.encoding == 2 || this.encoding == 3) {
            byte[] narrow = new byte[value.Length];
            for (int index = 0; index < value.Length; ++index) {
              if (value[index] > (this.encoding == 2 ? 255 : 127))
                throw new IoError({{(int)IrIoErrorKind.InvalidData}}, null, "codec can't encode character in position " + index);

              narrow[index] = (byte)value[index];
            }

            return narrow;
          }

          byte[] encoded = this.encoding == 4 ? new global::System.Text.UnicodeEncoding(false, false, true).GetBytes(value) : new global::System.Text.UTF8Encoding(false, true).GetBytes(value);
          byte[] mark = !this.atStart || this.encoding == 0 ? new byte[0] : this.encoding == 1 ? new byte[] { 0xEF, 0xBB, 0xBF } : new byte[] { 0xFF, 0xFE };
          byte[] marked = new byte[mark.Length + encoded.Length];
          mark.CopyTo(marked, 0);
          encoded.CopyTo(marked, mark.Length);
          return marked;
        } catch (global::System.Text.EncoderFallbackException exception) {
          throw new IoError({{(int)IrIoErrorKind.InvalidData}}, null, exception.Message);
        }
      }

    }
    """;

}
