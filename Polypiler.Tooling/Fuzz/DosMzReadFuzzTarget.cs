using System;
using Polypiler.Core.BinaryFormats;
using Polypiler.Core.BinaryFormats.Dos;
using Polypiler.Core.Verification.Fuzzing;

namespace Polypiler.Tooling.Fuzz;

/// <summary>Exercises the DOS MZ typed reader and binary codec and reports escaping exceptions as findings.</summary>
public sealed class DosMzReadFuzzTarget : IFuzzTarget {

  private static readonly BinaryManifest _manifest = BinaryManifest.Parse("""
    {
      "schemaVersion": 1,
      "image": {
        "path": "fuzz.exe",
        "sha256": "0000000000000000000000000000000000000000000000000000000000000000"
      },
      "container": "mz",
      "isa": "i8086",
      "mode": "real16",
      "loadAddress": "0x1100",
      "entries": [
        { "name": "start", "address": "0x1100", "abi": "dos () -> u8" }
      ]
    }
    """, "fuzz.json", ".").Value!;

  /// <inheritdoc/>
  public string Id => "dos-mz-read";

  /// <inheritdoc/>
  public void Execute(ReadOnlySpan<byte> input) {
    var bytes = input.ToArray();
    _ = MzReader.Read(bytes, "fuzz.exe");
    _ = new MzCodec().Read(bytes, _manifest, "fuzz.exe");
  }

}
