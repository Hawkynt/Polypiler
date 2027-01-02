using System;
using System.Diagnostics;
using System.IO;
using NUnit.Framework;
using Polypiler.Cli;

namespace Polypiler.Tests.Backends.Perl;

/// <summary>
/// Views in the Perl output (#2948, #3074, #3111, #3037, #4275): an endian load or store, a step of an
/// element, a pin and a conversion to a read-only view reach the elements the view shows, never its
/// triple of buffer, offset and length. Every expected value was printed by the same source under .NET 10,
/// an exception by the name of its trap.
/// </summary>
[TestFixture]
public sealed class PerlViewAccessTests {

  private const string Source = """
    using System;
    using System.Buffers.Binary;
    public static unsafe class Snippet {
      public static long Load(byte[] data, int at, int kind) {
        ReadOnlySpan<byte> s = data.AsSpan(1);
        return kind switch {
          0 => BinaryPrimitives.ReadUInt16LittleEndian(s[at..]),
          1 => BinaryPrimitives.ReadUInt16BigEndian(s[at..]),
          2 => BinaryPrimitives.ReadInt16LittleEndian(s[at..]),
          3 => BinaryPrimitives.ReadInt16BigEndian(s[at..]),
          4 => BinaryPrimitives.ReadUInt32LittleEndian(s[at..]),
          5 => BinaryPrimitives.ReadUInt32BigEndian(s[at..]),
          6 => BinaryPrimitives.ReadInt32LittleEndian(s[at..]),
          7 => BinaryPrimitives.ReadInt32BigEndian(s[at..]),
          8 => BinaryPrimitives.ReadInt64LittleEndian(s[at..]),
          9 => BinaryPrimitives.ReadInt64BigEndian(s[at..]),
          10 => (long)(BinaryPrimitives.ReadUInt64LittleEndian(s[at..]) >> 1),
          _ => (long)(BinaryPrimitives.ReadUInt64BigEndian(s[at..]) >> 1),
        };
      }
      public static byte[] Store(int at, int kind, long value) {
        var data = new byte[12];
        Span<byte> s = data.AsSpan(1, 10);
        switch (kind) {
          case 0: BinaryPrimitives.WriteUInt16LittleEndian(s[at..], (ushort)value); break;
          case 1: BinaryPrimitives.WriteInt16BigEndian(s[at..], (short)value); break;
          case 2: BinaryPrimitives.WriteUInt32LittleEndian(s[at..], (uint)value); break;
          case 3: BinaryPrimitives.WriteInt32BigEndian(s[at..], (int)value); break;
          case 4: BinaryPrimitives.WriteInt64LittleEndian(s[at..], value); break;
          default: BinaryPrimitives.WriteUInt64BigEndian(s[at..], (ulong)value); break;
        }
        return data;
      }
      public static byte[] Stack(int n) {
        Span<byte> o = stackalloc byte[8];
        BinaryPrimitives.WriteUInt32LittleEndian(o[4..], (uint)n);
        BinaryPrimitives.WriteUInt32LittleEndian(o, (uint)n + 1);
        return o.ToArray();
      }
      private static int Sum(ReadOnlySpan<byte> s) { var r = 0; foreach (var x in s) r = r * 7 + x; return r; }
      public static int Slice(byte[] t, int d) => Sum(t.AsSpan(d));
      public static int Whole(byte[] t) { Span<byte> s = t; return Sum(s); }
      public static bool Eq(byte[] t) { var h = new byte[8]; t.AsSpan().CopyTo(h); return h.AsSpan(0, 4).SequenceEqual(t); }
      private static int At(ReadOnlySpan<uint> x, int i) => (int)x[i];
      public static int Words(int n) { Span<uint> x = stackalloc uint[16]; x[5] = 7; return At(x, n); }
      public static int Post(int key) { Span<int> n = stackalloc int[8]; n.Clear(); var a = new int[4]; a[n[key]++] = 7; return n[key] * 100 + a[0]; }
      public static int Pre(int key) { Span<int> n = stackalloc int[8]; n.Clear(); return ++n[key] * 10 + n[key]; }
      public static int Down(int[] d, int key) { var s = d.AsSpan(1, 2); var x = s[key]--; var y = --s[key]; return x * 100 + y * 10 + d[1]; }
      public static int Pinned(byte[] d, int at) { var s = d.AsSpan(1); fixed (byte* p = s) return p[at]; }
      public static int PinnedAt(byte[] d, int i) { var s = d.AsSpan(1); fixed (byte* p = &s[i]) return p[0]; }
      public static bool PinnedEmpty(byte[] d, int at) { var s = d.AsSpan(at); fixed (byte* p = s) return p == null; }
    }
    """;

  private const string Bytes = "[9, 0x81, 0x02, 0x83, 0x04, 0x85, 0x06, 0x87, 0x08, 0x89, 0x0A]";
  private const string Tag = "[0x88, 0xF0, 0x27, 0x33]";

  private static readonly string[] _profiles = ["perl/5", "perl/5.8", "perl/5.6"];

  private static string _directory = "";

  [OneTimeSetUp]
  public static void TranslateSource() {
    _directory = Path.Combine(Path.GetTempPath(), "polypiler-perl-views-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(_directory);
    var file = Path.Combine(_directory, "Snippet.cs");
    File.WriteAllText(file, Source);
    foreach (var profile in _profiles) {
      using var output = new StringWriter();
      using var error = new StringWriter();
      var exitCode = Program.Run(["translate", file, "--from", "csharp", "--to", "perl", "--profile", profile, "--output", Output(profile)], output, error);
      Assert.That(exitCode, Is.Zero, error.ToString());
    }
  }

  [OneTimeTearDown]
  public static void DeleteOutput() => Directory.Delete(_directory, true);

  [Test]
  public void AnEndianLoad_ReadsTheElementsOfTheView([ValueSource(nameof(_profiles))] string profile)
    => Assert.Multiple(() => {
      Assert.That(Run(profile, $"map {{ my $k = $_; sub {{ Snippet::load({Bytes}, 0, $k) }} }} 0 .. 11"),
        Is.EqualTo("641,33026,641,-32510,75694721,2164425476,75694721,-2130541820,614467042535473793,-9150607437428521208,307233521267736896,4648068318140515204"));
      Assert.That(Run(profile, $"map {{ my $k = $_; sub {{ Snippet::load({Bytes}, 2, $k) }} }} 0 .. 11"),
        Is.EqualTo("1155,33540,1155,-31996,109380739,2198111494,109380739,-2096855802,759147388211627139,-9005927091752367862,379573694105813569,4720408490978591877"));
    });

  [Test]
  public void AnEndianLoad_EndsAtTheLastByteOfTheView([ValueSource(nameof(_profiles))] string profile)
    => Assert.That(Run(profile, $"sub {{ Snippet::load({Bytes}, 8, 1) }}, sub {{ Snippet::load({Bytes}, 9, 1) }}, sub {{ Snippet::load({Bytes}, 7, 4) }}, sub {{ Snippet::load({Bytes}, 11, 1) }}"),
      Is.EqualTo("35082,ArgumentOutOfRange,ArgumentOutOfRange,ArgumentOutOfRange"));

  [Test]
  public void AnEndianStore_WritesTheElementsOfTheView([ValueSource(nameof(_profiles))] string profile)
    => Assert.Multiple(() => {
      Assert.That(Run(profile, "map { my $k = $_; sub { Snippet::store(1, $k, -2) } } 0 .. 5"),
        Is.EqualTo("0.0.254.255.0.0.0.0.0.0.0.0,0.0.255.254.0.0.0.0.0.0.0.0,0.0.254.255.255.255.0.0.0.0.0.0,0.0.255.255.255.254.0.0.0.0.0.0,0.0.254.255.255.255.255.255.255.255.0.0,0.0.255.255.255.255.255.255.255.254.0.0"));
      Assert.That(Run(profile, "map { my $k = $_; sub { Snippet::store(1, $k, 0x01020304 * 4294967296 + 0x05060708) } } 0 .. 5"),
        Is.EqualTo("0.0.8.7.0.0.0.0.0.0.0.0,0.0.7.8.0.0.0.0.0.0.0.0,0.0.8.7.6.5.0.0.0.0.0.0,0.0.5.6.7.8.0.0.0.0.0.0,0.0.8.7.6.5.4.3.2.1.0.0,0.0.1.2.3.4.5.6.7.8.0.0"));
      Assert.That(Run(profile, "sub { Snippet::store(8, 0, 513) }, sub { Snippet::store(9, 0, 513) }, sub { Snippet::stack(5) }"),
        Is.EqualTo("0.0.0.0.0.0.0.0.0.1.2.0,ArgumentOutOfRange,6.0.0.0.5.0.0.0"));
    });

  [Test]
  public void AViewPassedAsAReadOnlyView_IsTheSameView([ValueSource(nameof(_profiles))] string profile)
    => Assert.That(Run(profile, $"sub {{ Snippet::slice({Tag}, 0) }}, sub {{ Snippet::slice({Tag}, 1) }}, sub {{ Snippet::slice({Tag}, 4) }}, sub {{ Snippet::whole({Tag}) }}, sub {{ Snippet::eq_({Tag}) }}, sub {{ Snippet::words(5) }}, sub {{ Snippet::words(4) }}, sub {{ Snippet::words(16) }}"),
      Is.EqualTo("58732,12084,0,58732,1,7,0,IndexOutOfRange"));

  [Test]
  public void AStepOfAnElement_ChangesTheElementOfTheView([ValueSource(nameof(_profiles))] string profile)
    => Assert.That(Run(profile, "sub { Snippet::post(5) }, sub { Snippet::post(0) }, sub { Snippet::pre(7) }, sub { Snippet::pre(1) }, sub { Snippet::pre(8) }, map { my $k = $_; sub { Snippet::down([5, 9, 8, 3], $k) } } 0 .. 2"),
      Is.EqualTo("107,107,11,11,IndexOutOfRange,977,869,IndexOutOfRange"));

  [Test]
  public void APinnedView_PointsAtItsFirstElement([ValueSource(nameof(_profiles))] string profile)
    => Assert.That(Run(profile, $"sub {{ Snippet::pinned({Tag}, 0) }}, sub {{ Snippet::pinned({Tag}, 2) }}, sub {{ Snippet::pinned_empty({Tag}, 4) }}, sub {{ Snippet::pinned_empty({Tag}, 3) }}, map {{ my $k = $_; sub {{ Snippet::pinned_at({Tag}, $k) }} }} 0, 2, 3, -1"),
      Is.EqualTo("240,51,1,0,240,51,IndexOutOfRange,IndexOutOfRange"));

  private static string Output(string profile) => Path.Combine(_directory, profile.Replace('/', '-'));

  /// <summary>What the calls give, an array as its elements between dots, a trap as its name; a warning fails the test.</summary>
  private static string Run(string profile, string calls) {
    var script = Path.Combine(_directory, Guid.NewGuid().ToString("N") + ".pl");
    File.WriteAllText(script, $$"""
      use strict; use warnings; use Snippet;
      print join ',', map { my $r = eval { $_->() }; $@ ? $@ =~ /^(\w+)/ : ref $r ? join('.', @$r) : $r } {{calls}};
      """);
    var start = new ProcessStartInfo(PerlTool.Executable) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
    foreach (var argument in new[] { "-I", Path.Combine(Output(profile), "lib"), script })
      start.ArgumentList.Add(argument);
    using var process = Process.Start(start)!;
    var error = process.StandardError.ReadToEndAsync();
    var text = process.StandardOutput.ReadToEnd();
    process.WaitForExit();
    Assert.That((process.ExitCode, error.Result), Is.EqualTo((0, "")));
    return text;
  }

}
