// SPDX-License-Identifier: MIT
namespace Polypiler.Core.Backends.CSharp;

/// <summary>
/// The helpers of the streams of the IR (#378, #2745), which C# writes as a <c>System.IO.Stream</c> of
/// bytes. Below .NET Standard 2.1 a view is a <c>global::System.ArraySegment&lt;byte&gt;</c>, which a stream
/// reads into and writes from by its array, offset and count; the position is set through the property,
/// which throws <c>ArgumentOutOfRangeException</c> for a negative one as the IR traps. They are written in
/// C# 2 against the base library of .NET Framework 2.0, except <see cref="ReadExactSpan"/>, which only a
/// profile with spans calls.
/// </summary>
public static class CSharpStreamHelpers {

  private const string Stream = "global::System.IO.Stream stream";
  private const string Segment = "global::System.ArraySegment<byte> view";
  private const string Ended = "throw new global::System.InvalidOperationException(\"The stream ended before the view was filled.\");";

  /// <summary><c>StreamRead</c> into a segment: at most as many bytes as it has, and how many.</summary>
  public static CSharpHelper ReadSegment { get; } = new("StreamReadSegment", "long", Stream + ", " + Segment, [
    "return stream.Read(view.Array, view.Offset, view.Count);"
  ]);

  /// <summary><c>StreamReadExact</c> into a segment: reads until it is full, and throws where the data ends first.</summary>
  public static CSharpHelper ReadExactSegment { get; } = new("StreamReadExactSegment", "void", Stream + ", " + Segment, [
    "int filled = 0;",
    "while (filled < view.Count) {",
    "  int count = stream.Read(view.Array, view.Offset + filled, view.Count - filled);",
    "  if (count == 0) {",
    "    " + Ended,
    "  }",
    "  filled += count;",
    "}"
  ]);

  /// <summary><c>StreamReadExact</c> into a span: reads until it is full, and throws where the data ends first.</summary>
  public static CSharpHelper ReadExactSpan { get; } = new("StreamReadExactSpan", "void", Stream + ", global::System.Span<byte> view", [
    "while (view.Length > 0) {",
    "  int count = stream.Read(view);",
    "  if (count == 0) {",
    "    " + Ended,
    "  }",
    "  view = view.Slice(count);",
    "}"
  ]);

  /// <summary><c>StreamWrite</c> of a segment: every byte of it.</summary>
  public static CSharpHelper WriteSegment { get; } = new("StreamWriteSegment", "void", Stream + ", " + Segment, [
    "stream.Write(view.Array, view.Offset, view.Count);"
  ]);

  /// <summary><c>StreamSeek</c>: the position set, which a <c>FileStream</c> and a <c>MemoryStream</c> refuse below 0.</summary>
  public static CSharpHelper Seek { get; } = new("StreamSeek", "void", Stream + ", long position", [
    "stream.Position = position;"
  ]);

}
