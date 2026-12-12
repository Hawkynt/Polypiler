// SPDX-License-Identifier: LGPL-3.0-or-later
namespace Polypiler.Fixtures.Catalog;

/// <summary>Fletcher-16 over bytes: two running sums modulo 255, the second in the high byte.</summary>
public static class Fletcher {

  /// <summary>The checksum of the bytes.</summary>
  public static ushort Fletcher16(byte[] bytes) {
    var low = 0;
    var high = 0;
    foreach (var value in bytes) {
      low = (low + value) % 255;
      high = (high + low) % 255;
    }

    return (ushort)((high << 8) | low);
  }

}
