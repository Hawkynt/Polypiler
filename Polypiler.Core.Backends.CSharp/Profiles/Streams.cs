using System.Collections.Generic;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.CSharp;

/// <summary>
/// The rows of the streams of the IR (#378, #2745): <c>System.IO.Stream</c> and its <c>Read</c>, <c>Write</c>,
/// <c>Position</c>, <c>Length</c>, <c>Flush</c> and <c>Close</c>, which .NET Framework 2.0 has. A view is read
/// into and written from as a span from .NET Standard 2.1 on, through a helper of
/// <see cref="CSharpStreamHelpers"/> as a segment before it. No profile lacks a stream of bytes; a stream of
/// another type and one over a view have no form (<c>docs/reference/streams.md</c>).
/// </summary>
internal static class CSharpStreamRows {

  private static readonly IrTypeKind[] _any = [];

  /// <summary>Every row of the streams: the type, one row per operation, and the helpers.</summary>
  public static IEnumerable<CSharpCapability> All => [
    CSharpCapability.OfApi("System.IO.Stream", CSharpProfile.Net20),
    Row("Stream.Read", IrIntrinsicOp.StreamRead, "Read"),
    Row("Stream.Read until the view is full", IrIntrinsicOp.StreamReadExact, "Read"),
    Row("Stream.Write", IrIntrinsicOp.StreamWrite, "Write"),
    Row("Stream.Position set", IrIntrinsicOp.StreamSeek, "Position"),
    Row("Stream.Position", IrIntrinsicOp.StreamPos, "Position"),
    Row("Stream.Length", IrIntrinsicOp.StreamLen, "Length"),
    Row("Stream.Flush", IrIntrinsicOp.StreamFlush, "Flush"),
    Row("Stream.Close", IrIntrinsicOp.StreamClose, "Close"),
    Row("a Stream of fewer capabilities", IrIntrinsicOp.StreamRestrict, "Stream"),
    CSharpCapability.OfApi("Stream.Read into an ArraySegment<byte>", CSharpProfile.Net20, CSharpStreamHelpers.ReadSegment),
    CSharpCapability.OfApi("Stream.Read until an ArraySegment<byte> is full", CSharpProfile.Net20, CSharpStreamHelpers.ReadExactSegment),
    CSharpCapability.OfApi("Stream.Read until a Span<byte> is full", CSharpProfile.NetStandard21, CSharpStreamHelpers.ReadExactSpan),
    CSharpCapability.OfApi("Stream.Write of an ArraySegment<byte>", CSharpProfile.Net20, CSharpStreamHelpers.WriteSegment),
    CSharpCapability.OfApi("Stream.Position set, below 0 refused", CSharpProfile.Net20, CSharpStreamHelpers.Seek)
  ];

  private static CSharpCapability Row(string name, IrIntrinsicOp operation, string member)
    => CSharpCapability.OfOperation(name, CSharpProfile.Net20, operation, _any, new CSharpForm(member));

}
