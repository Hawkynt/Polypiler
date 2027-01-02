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

  /// <summary>The name of <see cref="HostRandom"/>.</summary>
  public const string HostRandomName = "HostRandom";

  /// <summary>
  /// The random numbers of the host (#2574): one <c>System.Random</c> seeded from the clock, drawn under the monitor of the source as threads may
  /// share it, <c>NextDouble</c> in [0, 1) as <c>Math.random</c> gives. C# 2 against .NET Framework 2.0, as every profile has it.
  /// </summary>
  public const string HostRandom = """
    public static class HostRandom {

      private static readonly global::System.Random source = new global::System.Random();

      public static double Next() {
        global::System.Threading.Monitor.Enter(source);
        try {
          return source.NextDouble();
        } finally {
          global::System.Threading.Monitor.Exit(source);
        }
      }

    }
    """;

  /// <summary>The name of <see cref="HostSecureRandom"/>.</summary>
  public const string HostSecureRandomName = "HostSecureRandom";

  /// <summary>
  /// The secure random bytes of the host (#2687): a new array filled by <c>RandomNumberGenerator</c>, whose <c>Create</c> and
  /// <c>GetBytes</c> every profile has; a negative count throws the <c>OverflowException</c> of the array. C# 2 against .NET Framework 2.0.
  /// </summary>
  public const string HostSecureRandom = """
    public static class HostSecureRandom {

      public static byte[] Bytes(int count) {
        byte[] bytes = new byte[count];
        global::System.Security.Cryptography.RandomNumberGenerator.Create().GetBytes(bytes);
        return bytes;
      }

    }
    """;

  /// <summary>The name of <see cref="HostDigest"/>.</summary>
  public const string HostDigestName = "HostDigest";

  /// <summary>
  /// The update of a digest (#2993): a range outside the array throws the <c>IndexOutOfRangeException</c> of the IR's
  /// trap, where <c>IncrementalHash.AppendData</c> would throw an <c>ArgumentOutOfRangeException</c>; the range is then
  /// appended. C# 2, as the other nested classes; the profiles from .NET Framework 4.8 on have <c>IncrementalHash</c>.
  /// </summary>
  public const string HostDigest = """
    public static class HostDigest {

      public static void Update(global::System.Security.Cryptography.IncrementalHash digest, byte[] bytes, int offset, int length) {
        if (offset < 0 || length < 0 || offset > bytes.Length - length)
          throw new global::System.IndexOutOfRangeException();

        digest.AppendData(bytes, offset, length);
      }

    }
    """;

  /// <summary>
  /// The clock of the host (#2067, #2068) in nanoseconds: the wall clock from <c>DateTime.UtcNow</c>
  /// in ticks of 100 ns since 0001-01-01, less the ticks of 1970-01-01; the offset of the local zone at
  /// an instant as <c>ToLocalTime</c> gives it, the instant held to the range of <c>DateTime</c>; the
  /// monotonic clock from <c>Stopwatch</c>, scaled to nanoseconds in whole seconds and remainder so that
  /// no product overflows; and a sleep of at least the count, rounded up to whole ticks, in pieces that
  /// <c>Thread.Sleep</c> takes. The DST flag and the abbreviation of the zone type at an instant (#2077)
  /// are glibc's on Linux and macOS: the type record of the zone file <c>TZ</c> names, or of
  /// <c>/etc/localtime</c>, read as RFC 8536 lays out version 1 to 4 files, past the last transition
  /// the rule of its footer, and a <c>TZ</c> that names no file read as that rule, as glibc's
  /// <c>__tzfile_compute</c> and <c>__tz_compute</c> do; on Windows they are those of <c>TimeZone</c>,
  /// whose names are the long ones, as CPython's on Windows are. C# 2 against .NET Framework 2.0, as
  /// every profile has it.
  /// </summary>
  public const string HostClock = """
    public static class HostClock {

      private const long Epoch = 621355968000000000L;

      public static long Wall() {
        return (global::System.DateTime.UtcNow.Ticks - Epoch) * 100L;
      }

      public static long Offset(long nanoseconds) {
        global::System.DateTime utc = Utc(nanoseconds);
        return (long)(utc.ToLocalTime() - utc).TotalSeconds;
      }

      public static bool IsDst(long nanoseconds) {
        if (Zone.OnUnix())
          return Zone.Dst(Zone.TypeAt(Seconds(nanoseconds)));

        return global::System.TimeZoneInfo.Local.IsDaylightSavingTime(Utc(nanoseconds));
      }

      public static string Abbreviation(long nanoseconds) {
        if (Zone.OnUnix())
          return Zone.Name(Zone.TypeAt(Seconds(nanoseconds)));

        global::System.TimeZoneInfo zone = global::System.TimeZoneInfo.Local;
        return zone.IsDaylightSavingTime(Utc(nanoseconds)) ? zone.DaylightName : zone.StandardName;
      }

      private static global::System.DateTime Utc(long nanoseconds) {
        long ticks = nanoseconds / 100L;
        if (ticks < -Epoch)
          ticks = -Epoch;

        if (ticks > global::System.DateTime.MaxValue.Ticks - Epoch)
          ticks = global::System.DateTime.MaxValue.Ticks - Epoch;

        return new global::System.DateTime(Epoch + ticks, global::System.DateTimeKind.Utc);
      }

      private static long Seconds(long nanoseconds) {
        return nanoseconds / 1000000000L - (nanoseconds % 1000000000L < 0L ? 1L : 0L);
      }

      private static class Zone {

        private static bool loaded;
        private static long[] times = new long[0];
        private static int[] kinds = new int[0];
        private static long[] offsets = new long[] { 0L };
        private static bool[] dsts = new bool[] { false };
        private static string[] names = new string[] { "UTC" };
        private static bool rule;
        private static string standardName = "UTC";
        private static string daylightName = "UTC";
        private static long standardOffset;
        private static long daylightOffset;
        private static bool daylight;
        private static int[] start = new int[5];
        private static int[] end = new int[5];

        public static bool OnUnix() {
          int platform = (int)global::System.Environment.OSVersion.Platform;
          return platform == 4 || platform == 6 || platform == 128;
        }

        public static bool Dst(int type) {
          return type < 0 ? type == -2 : dsts[type];
        }

        public static string Name(int type) {
          return type < 0 ? (type == -2 ? daylightName : standardName) : names[type];
        }

        public static int TypeAt(long t) {
          global::System.Threading.Monitor.Enter(typeof(Zone));
          try {
            if (!loaded) {
              Load();
              loaded = true;
            }
          } finally {
            global::System.Threading.Monitor.Exit(typeof(Zone));
          }

          if (times.Length == 0 || t < times[0]) {
            if (times.Length == 0 && rule)
              return Rule(t);

            for (int i = 0; i < dsts.Length; i++)
              if (!dsts[i])
                return i;

            return 0;
          }

          if (t >= times[times.Length - 1] && rule)
            return Rule(t);

          int low = 0;
          int high = times.Length - 1;
          while (low < high) {
            int middle = low + (high - low + 1) / 2;
            if (times[middle] <= t)
              low = middle;
            else
              high = middle - 1;
          }

          return kinds[low];
        }

        private static int Rule(long t) {
          if (!daylight)
            return -1;

          int year = new global::System.DateTime(1970, 1, 1).AddSeconds((double)t).Year;
          long begins = Change(start, year, standardOffset);
          long ends = Change(end, year, daylightOffset);
          bool dst = begins > ends ? t < ends || t >= begins : t >= begins && t < ends;
          return dst ? -2 : -1;
        }

        private static long Change(int[] date, int year, long offset) {
          long first = (long)(new global::System.DateTime(year, 1, 1) - new global::System.DateTime(1970, 1, 1)).TotalDays;
          bool leap = global::System.DateTime.IsLeapYear(year);
          long day;
          if (date[0] == 0)
            day = date[1] - 1 + (leap && date[1] >= 60 ? 1 : 0);
          else if (date[0] == 1)
            day = date[1];
          else {
            int month = date[1];
            int week = date[2];
            int weekday = date[3];
            long monthStart = (long)(new global::System.DateTime(year, month, 1) - new global::System.DateTime(year, 1, 1)).TotalDays;
            int firstWeekday = (int)new global::System.DateTime(year, month, 1).DayOfWeek;
            long d = (weekday - firstWeekday + 7) % 7 + (week - 1) * 7L;
            while (d >= global::System.DateTime.DaysInMonth(year, month))
              d -= 7;

            day = monthStart + d;
          }

          return (first + day) * 86400L + date[4] - offset;
        }

        private static void Load() {
          string tz = global::System.Environment.GetEnvironmentVariable("TZ");
          string path = "/etc/localtime";
          if (tz != null) {
            if (tz.StartsWith(":"))
              tz = tz.Substring(1);

            if (tz.Length == 0)
              return;

            if (tz.StartsWith("/"))
              path = tz;
            else {
              string directory = global::System.Environment.GetEnvironmentVariable("TZDIR");
              path = (directory == null || directory.Length == 0 ? "/usr/share/zoneinfo" : directory) + "/" + tz;
            }
          }

          byte[] data = null;
          try {
            if (global::System.IO.File.Exists(path))
              data = global::System.IO.File.ReadAllBytes(path);
          } catch (global::System.Exception) {
            data = null;
          }

          if (data != null && data.Length >= 44 && data[0] == 84 && data[1] == 90 && data[2] == 105 && data[3] == 102) {
            File(data);
            return;
          }

          if (tz != null)
            rule = Footer(tz);
        }

        private static long Number(byte[] data, int at, int size) {
          long value = (sbyte)data[at];
          for (int i = 1; i < size; i++)
            value = (value << 8) | data[at + i];

          return value;
        }

        private static void File(byte[] data) {
          int at = 0;
          int size = 4;
          if (data[4] >= 50) {
            at = 44 + Block(data, 0, 4);
            size = 8;
          }

          int utc = (int)Number(data, at + 20, 4);
          int standard = (int)Number(data, at + 24, 4);
          int leaps = (int)Number(data, at + 28, 4);
          int count = (int)Number(data, at + 32, 4);
          int types = (int)Number(data, at + 36, 4);
          int chars = (int)Number(data, at + 40, 4);
          int position = at + 44;
          times = new long[count];
          kinds = new int[count];
          for (int i = 0; i < count; i++)
            times[i] = Number(data, position + i * size, size);

          position += count * size;
          for (int i = 0; i < count; i++)
            kinds[i] = data[position + i];

          position += count;
          offsets = new long[types];
          dsts = new bool[types];
          names = new string[types];
          int[] indexes = new int[types];
          for (int i = 0; i < types; i++) {
            offsets[i] = Number(data, position + i * 6, 4);
            dsts[i] = data[position + i * 6 + 4] != 0;
            indexes[i] = data[position + i * 6 + 5];
          }

          position += types * 6;
          for (int i = 0; i < types; i++) {
            int stop = position + indexes[i];
            while (stop < position + chars && data[stop] != 0)
              stop++;

            names[i] = global::System.Text.Encoding.ASCII.GetString(data, position + indexes[i], stop - position - indexes[i]);
          }

          position += chars + leaps * (size + 4) + standard + utc;
          if (size == 8 && position < data.Length && data[position] == 10) {
            int stop = position + 1;
            while (stop < data.Length && data[stop] != 10)
              stop++;

            rule = Footer(global::System.Text.Encoding.ASCII.GetString(data, position + 1, stop - position - 1));
          }
        }

        private static int Block(byte[] data, int at, int size) {
          int utc = (int)Number(data, at + 20, 4);
          int standard = (int)Number(data, at + 24, 4);
          int leaps = (int)Number(data, at + 28, 4);
          int count = (int)Number(data, at + 32, 4);
          int types = (int)Number(data, at + 36, 4);
          int chars = (int)Number(data, at + 40, 4);
          return count * size + count + types * 6 + chars + leaps * (size + 4) + standard + utc;
        }

        private static bool Footer(string text) {
          int at = 0;
          string first = Abbreviation(text, ref at);
          long offset;
          if (first == null || !Offset(text, ref at, out offset))
            return false;

          standardName = first;
          daylightName = first;
          standardOffset = -offset;
          daylight = false;
          if (at == text.Length)
            return true;

          string second = Abbreviation(text, ref at);
          if (second == null)
            return false;

          daylightName = second;
          daylightOffset = standardOffset + 3600L;
          if (at < text.Length && !Is(text, at, ",")) {
            if (!Offset(text, ref at, out offset))
              return false;

            daylightOffset = -offset;
          }

          start = new int[] { 2, 3, 2, 0, 7200 };
          end = new int[] { 2, 11, 1, 0, 7200 };
          if (at < text.Length) {
            at++;
            int[] parsed = Date(text, ref at);
            if (parsed == null || at >= text.Length || !Is(text, at, ","))
              return false;

            start = parsed;
            at++;
            parsed = Date(text, ref at);
            if (parsed == null || at != text.Length)
              return false;

            end = parsed;
          }

          daylight = true;
          return true;
        }

        private static bool Is(string text, int at, string character) {
          return at < text.Length && string.CompareOrdinal(text, at, character, 0, 1) == 0;
        }

        private static int Digit(char character) {
          return (int)char.GetNumericValue(character);
        }

        private static string Abbreviation(string text, ref int at) {
          int from = at;
          if (at < text.Length && Is(text, at, "<")) {
            int close = text.IndexOf(">", at, global::System.StringComparison.Ordinal);
            if (close < 0)
              return null;

            at = close + 1;
            return text.Substring(from + 1, close - from - 1);
          }

          while (at < text.Length && char.IsLetter(text[at]))
            at++;

          return at - from >= 3 ? text.Substring(from, at - from) : null;
        }

        private static bool Offset(string text, ref int at, out long seconds) {
          int sign = 1;
          seconds = 0L;
          if (at < text.Length && (Is(text, at, "+") || Is(text, at, "-"))) {
            sign = Is(text, at, "-") ? -1 : 1;
            at++;
          }

          long[] parts = new long[3];
          for (int part = 0; part < 3; part++) {
            if (part > 0) {
              if (at >= text.Length || !Is(text, at, ":"))
                break;

              at++;
            }

            int from = at;
            while (at < text.Length && char.IsDigit(text[at]))
              parts[part] = parts[part] * 10L + Digit(text[at++]);

            if (at == from)
              return false;
          }

          seconds = sign * (parts[0] * 3600L + parts[1] * 60L + parts[2]);
          return true;
        }

        private static int[] Date(string text, ref int at) {
          int[] date = new int[5];
          if (at < text.Length && Is(text, at, "M")) {
            at++;
            date[0] = 2;
            for (int part = 1; part <= 3; part++) {
              if (part > 1) {
                if (at >= text.Length || !Is(text, at, "."))
                  return null;

                at++;
              }

              int from = at;
              while (at < text.Length && char.IsDigit(text[at]))
                date[part] = date[part] * 10 + Digit(text[at++]);

              if (at == from)
                return null;
            }
          } else {
            date[0] = 1;
            if (at < text.Length && Is(text, at, "J")) {
              date[0] = 0;
              at++;
            }

            int from = at;
            while (at < text.Length && char.IsDigit(text[at]))
              date[1] = date[1] * 10 + Digit(text[at++]);

            if (at == from)
              return null;
          }

          date[4] = 7200;
          if (at < text.Length && Is(text, at, "/")) {
            at++;
            long seconds;
            if (!Offset(text, ref at, out seconds))
              return null;

            date[4] = (int)seconds;
          }

          return date;
        }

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
  /// <see cref="HostClock"/> as a profile writes it: one without <c>TimeZoneInfo</c>, .NET Framework 2.0,
  /// takes the flag and the names on Windows from <c>TimeZone</c>, which the later frameworks mark obsolete.
  /// </summary>
  /// <param name="timeZoneInfo">Whether the profile has <c>TimeZoneInfo</c>.</param>
  /// <returns>The text of the class.</returns>
  public static string Clock(bool timeZoneInfo) => timeZoneInfo ? HostClock : HostClock
    .Replace("global::System.TimeZoneInfo.Local.IsDaylightSavingTime(Utc(nanoseconds))", "global::System.TimeZone.CurrentTimeZone.IsDaylightSavingTime(Utc(nanoseconds).ToLocalTime())", System.StringComparison.Ordinal)
    .Replace("global::System.TimeZoneInfo zone = global::System.TimeZoneInfo.Local;", "global::System.TimeZone zone = global::System.TimeZone.CurrentTimeZone;", System.StringComparison.Ordinal)
    .Replace("zone.IsDaylightSavingTime(Utc(nanoseconds))", "zone.IsDaylightSavingTime(Utc(nanoseconds).ToLocalTime())", System.StringComparison.Ordinal);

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
  /// The standard output and error of a module whose standard streams are a byte per character
  /// (<see cref="IrTextEncoding.Latin1"/>, #3977): each character below 256 is the byte of its code, written
  /// to the stream and flushed; a character above it writes nothing and is the <c>IoError</c> of invalid data.
  /// </summary>
  public static readonly string HostByteStreams = $$"""
    public static class HostStreams {

      private static readonly global::System.IO.Stream output = global::System.Console.OpenStandardOutput();

      private static readonly global::System.IO.Stream error = global::System.Console.OpenStandardError();

      public static void Out(string text) {
        Write(output, text);
      }

      public static void Err(string text) {
        Write(error, text);
      }

      private static void Write(global::System.IO.Stream stream, string text) {
        byte[] narrow = new byte[text.Length];
        for (int index = 0; index < text.Length; ++index) {
          if (text[index] > 255)
            throw new IoError({{(int)IrIoErrorKind.InvalidData}}, null, "codec can't encode character in position " + index);

          narrow[index] = (byte)text[index];
        }

        stream.Write(narrow, 0, narrow.Length);
        stream.Flush();
      }

    }
    """;

  /// <summary>The standard output and error as a module's standard streams ask for them: <see cref="HostByteStreams"/> for a byte per character, <see cref="HostStreams"/> otherwise.</summary>
  /// <param name="encoding">The encoding of the module's standard streams (<see cref="IrModule.StandardStreams"/>).</param>
  /// <returns>The text of the class.</returns>
  public static string Streams(IrTextEncoding encoding) => encoding == IrTextEncoding.Latin1 ? HostByteStreams : HostStreams;

  /// <summary><see cref="HostFile"/> whose standard input is read in the encoding of the module's standard streams: UTF-8 as it always is, or a byte per character.</summary>
  /// <param name="encoding">The encoding of the module's standard streams (<see cref="IrModule.StandardStreams"/>).</param>
  /// <returns>The text of the class.</returns>
  public static string File(IrTextEncoding encoding) => encoding == IrTextEncoding.Latin1
    ? HostFile.Replace("OpenStandardInput(), true, 0, 1, true)", $"OpenStandardInput(), true, {(int)IrTextEncoding.Latin1}, 1, true)", System.StringComparison.Ordinal)
    : HostFile;

  /// <summary>
  /// The host-neutral error of the IR: an <c>IOException</c> with the kind, the number of its
  /// <see cref="IrIoErrorKind"/>, and the path, with the three constructors every library class has.
  /// </summary>
  public const string IoError = """
    public class IoError : global::System.IO.IOException {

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
  /// <c>Input</c> is standard input, read as UTF-8 with its line ends untranslated (#1844), or a byte per character where the module asks for it (<see cref="File"/>, #3977).
  /// <c>StreamOpen</c> and <c>StreamCreate</c> open a file to read and create one to write as the
  /// <c>FileStream</c> itself (#2745), checked and failing as <c>Open</c> does.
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
        global::System.IO.FileStream stream = Opened(path, mode);
        return new HostFile(stream, mode == 0, encoding, newline, mode != 2 || stream.Length == 0);
      }

      public static global::System.IO.Stream StreamOpen(string path) {
        return Opened(path, 0);
      }

      public static global::System.IO.Stream StreamCreate(string path) {
        return Opened(path, 1);
      }

      private static global::System.IO.FileStream Opened(string path, int mode) {
        Check(path);
        if (mode == 3 && Exists(path))
          throw new IoError({{(int)IrIoErrorKind.AlreadyExists}}, path, "File exists");

        global::System.IO.FileMode opening = mode == 0 ? global::System.IO.FileMode.Open : mode == 1 ? global::System.IO.FileMode.Create : mode == 2 ? global::System.IO.FileMode.Append : global::System.IO.FileMode.CreateNew;
        try {
          return new global::System.IO.FileStream(path, opening, mode == 0 ? global::System.IO.FileAccess.Read : global::System.IO.FileAccess.Write, global::System.IO.FileShare.ReadWrite);
        } catch (global::System.IO.FileNotFoundException exception) {
          throw new IoError({{(int)IrIoErrorKind.NotFound}}, path, exception.Message);
        } catch (global::System.IO.DirectoryNotFoundException exception) {
          throw new IoError({{(int)IrIoErrorKind.NotFound}}, path, exception.Message);
        } catch (global::System.UnauthorizedAccessException exception) {
          throw new IoError({{(int)IrIoErrorKind.PermissionDenied}}, path, exception.Message);
        } catch (global::System.IO.IOException exception) {
          throw new IoError(mode == 3 && Exists(path) ? 3 : 0, path, exception.Message);
        }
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

      public static bool IsDirectory(string path) {
        return global::System.IO.Directory.Exists(path);
      }

      public static long Modified(string path) {
        global::System.DateTime changed;
        if (global::System.IO.File.Exists(path))
          changed = global::System.IO.File.GetLastWriteTimeUtc(path);
        else if (global::System.IO.Directory.Exists(path))
          changed = global::System.IO.Directory.GetLastWriteTimeUtc(path);
        else
          throw new IoError({{(int)IrIoErrorKind.NotFound}}, path, "No such file or directory");

        return (changed.Ticks - 621355968000000000L) * 100L;
      }

      public static void Rename(string from, string to) {
        Parents(from);
        Parents(to);
        if (!Exists(from))
          throw new IoError({{(int)IrIoErrorKind.NotFound}}, from, "No such file or directory");

        try {
          if (global::System.IO.Directory.Exists(from)) {
            if (global::System.IO.File.Exists(to))
              throw new IoError({{(int)IrIoErrorKind.NotADirectory}}, to, "Not a directory");

            if (global::System.IO.Directory.Exists(to)) {
              if (global::System.IO.Directory.GetFileSystemEntries(to).Length > 0)
                throw new IoError({{(int)IrIoErrorKind.DirectoryNotEmpty}}, to, "Directory not empty");

              global::System.IO.Directory.Delete(to);
            }

            global::System.IO.Directory.Move(from, to);
            return;
          }

          if (global::System.IO.Directory.Exists(to))
            throw new IoError({{(int)IrIoErrorKind.IsADirectory}}, to, "Is a directory");

          if (global::System.IO.File.Exists(to))
            global::System.IO.File.Delete(to);

          global::System.IO.File.Move(from, to);
        } catch (global::System.IO.DirectoryNotFoundException exception) {
          throw new IoError({{(int)IrIoErrorKind.NotFound}}, to, exception.Message);
        } catch (global::System.UnauthorizedAccessException exception) {
          throw new IoError({{(int)IrIoErrorKind.PermissionDenied}}, from, exception.Message);
        } catch (IoError) {
          throw;
        } catch (global::System.IO.IOException exception) {
          throw new IoError({{(int)IrIoErrorKind.Other}}, from, exception.Message);
        }
      }

      public static string WorkingDirectory() {
        return global::System.IO.Directory.GetCurrentDirectory();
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
