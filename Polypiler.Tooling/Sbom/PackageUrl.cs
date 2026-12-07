using System;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace Polypiler.Tooling.Sbom;

/// <summary>
/// The identifiers an SBOM gives a component: its package URL (purl specification, type <c>github</c>) and
/// the serial number of the whole bill, a name-based UUID (RFC 9562 §5.5, version 5) so that equal
/// inventories get equal serial numbers.
/// </summary>
public static class PackageUrl {

  /// <summary>
  /// The namespace of the serial numbers: the URL namespace of RFC 9562 appendix A, under which the name
  /// is the canonical component listing.
  /// </summary>
  public static readonly Guid SerialNamespace = new("6ba7b811-9dad-11d1-80b4-00c04fd430c8");

  /// <summary>
  /// The purl of a file on GitHub: <c>pkg:github/&lt;owner&gt;/&lt;name&gt;@&lt;commit&gt;#&lt;path&gt;</c>, the
  /// owner and name lower-cased as the <c>github</c> type requires and every segment of the path
  /// percent-encoded.
  /// </summary>
  /// <param name="origin">Where the file came from.</param>
  /// <returns>The purl.</returns>
  public static string Of(ComponentOrigin origin) {
    ArgumentNullException.ThrowIfNull(origin);
    var subpath = string.Join('/', origin.Path.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(Uri.EscapeDataString));
    return $"pkg:github/{origin.Owner.ToLowerInvariant()}/{origin.Name.ToLowerInvariant()}@{origin.Commit}#{subpath}";
  }

  /// <summary>The URL of the repository a file came from.</summary>
  /// <param name="origin">Where the file came from.</param>
  /// <returns><c>https://github.com/&lt;owner&gt;/&lt;name&gt;</c>.</returns>
  public static string Repository(ComponentOrigin origin) {
    ArgumentNullException.ThrowIfNull(origin);
    return $"https://github.com/{origin.Owner}/{origin.Name}";
  }

  /// <summary>A version-5 UUID: the SHA-1 of the namespace and the UTF-8 name, with the version and variant bits set (RFC 9562 §5.5).</summary>
  /// <param name="space">The namespace.</param>
  /// <param name="name">The name.</param>
  /// <returns>The UUID.</returns>
  public static Guid NameBased(Guid space, string name) {
    ArgumentNullException.ThrowIfNull(name);
    var input = space.ToByteArray(bigEndian: true).Concat(Encoding.UTF8.GetBytes(name)).ToArray();
#pragma warning disable CA5350 // RFC 9562 defines version 5 with SHA-1; it names, it does not protect.
    var hash = SHA1.HashData(input);
#pragma warning restore CA5350
    hash[6] = (byte)((hash[6] & 0x0F) | 0x50);
    hash[8] = (byte)((hash[8] & 0x3F) | 0x80);
    return new Guid(hash.AsSpan(0, 16), bigEndian: true);
  }

}
