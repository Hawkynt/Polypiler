using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Polypiler.Prototype.Testing;
using YamlDotNet.RepresentationModel;

namespace Polypiler.Tests.Types.Support;

/// <summary>One row of a type table of BitBench's ReadMe.md: the name, the bits, the signedness, the format and the names languages give the type.</summary>
/// <param name="Name">The name in the Type column.</param>
/// <param name="Bits">The Bits column.</param>
/// <param name="Signed">The Signed column.</param>
/// <param name="Format">The Format column.</param>
/// <param name="Aliases">The names of the language columns, by namespace of <c>spec/types/aliases.yaml</c>.</param>
public sealed record BitBenchRow(string Name, int Bits, bool Signed, string Format, IReadOnlyList<(string Namespace, string Name)> Aliases);

/// <summary>An entry of <c>spec/types/families.yaml</c>.</summary>
/// <param name="Name">What the family is.</param>
/// <param name="Family">The <c>TypeFamily</c> its types belong to.</param>
/// <param name="Resolves">The spellings that must resolve once it is available.</param>
/// <param name="Issue">The issue that delivers it.</param>
/// <param name="Available">Whether it is available.</param>
public sealed record FamilyEntry(string Name, string Family, IReadOnlyList<string> Resolves, int Issue, bool Available);

/// <summary>
/// The oracles of the type registry (#133): the "Integer Types" table of BitBench's pinned ReadMe.md,
/// written independently of Polypiler, and the family index <c>spec/types/families.yaml</c>.
/// </summary>
public static class TypeOracles {

  /// <summary>The hash of the pinned ReadMe.md, as THIRD-PARTY-NOTICE.BitBench.txt records it.</summary>
  public const string ReadMeSha256 = "826c2342c1f1144d55e26f5703060454317e0102f34486c9233e96da930ca843";

  /// <summary>The namespace of each language column of BitBench's integer table.</summary>
  private static readonly Dictionary<string, string> _columns = new(StringComparer.Ordinal) {
    ["C/C++"] = "c", ["C#"] = "csharp", ["Java"] = "java", ["Rust"] = "rust", ["Go"] = "go", ["Pascal"] = "pascal"
  };

  /// <summary>The pinned ReadMe.md.</summary>
  public static string ReadMePath => Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "types", "bitbench", "ReadMe.md");

  /// <summary>The SHA-256 of the pinned ReadMe.md's bytes, lower-case hexadecimal.</summary>
  public static string ReadMeHash() => Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(ReadMePath)));

  /// <summary>The rows of a table of the ReadMe: the lines of the table under the heading <c>### &lt;table&gt;</c>.</summary>
  /// <param name="table">The heading, such as <c>Integer Types</c>.</param>
  /// <returns>The rows, in table order.</returns>
  public static IReadOnlyList<BitBenchRow> Table(string table) {
    var lines = File.ReadAllLines(ReadMePath, Encoding.UTF8);
    var start = Array.IndexOf(lines, "### " + table);
    if (start < 0)
      throw new InvalidDataException($"ReadMe.md has no table '{table}'");

    var rows = lines.Skip(start + 1).SkipWhile(line => !line.StartsWith('|')).TakeWhile(line => line.StartsWith('|')).Select(Cells).ToList();
    var header = rows[0];
    return [.. rows.Skip(2).Select(cells => new BitBenchRow(
      cells[header.IndexOf("Type")],
      int.Parse(cells[header.IndexOf("Bits")], CultureInfo.InvariantCulture),
      cells[header.IndexOf("Signed")] == "Yes",
      cells[header.IndexOf("Format")],
      [.. _columns.Where(column => header.Contains(column.Key)).SelectMany(column => Names(cells[header.IndexOf(column.Key)]).Select(name => (column.Value, name)))]))];
  }

  /// <summary>The entries of <c>spec/types/families.yaml</c>, in file order.</summary>
  public static IReadOnlyList<FamilyEntry> Families() {
    var stream = new YamlStream();
    using (var reader = new StreamReader(Path.Combine(PrototypeFixture.RepositoryRoot, "spec", "types", "families.yaml")))
      stream.Load(reader);

    var root = (YamlMappingNode)stream.Documents[0].RootNode;
    return [.. ((YamlSequenceNode)root["families"]).Cast<YamlMappingNode>().Select(entry => new FamilyEntry(
      Scalar(entry["name"]),
      Scalar(entry["family"]),
      [.. ((YamlSequenceNode)entry["resolves"]).Select(Scalar)],
      int.Parse(Scalar(entry["issue"]), CultureInfo.InvariantCulture),
      Scalar(entry["status"]) switch {
        "available" => true,
        "pending" => false,
        var other => throw new InvalidDataException($"'{Scalar(entry["name"])}' has status '{other}'")
      }))];
  }

  /// <summary>The family entry whose types a BitBench format is: two's complement and unsigned are the binary integers, Gray code and Zigzag the encoded integers.</summary>
  /// <param name="format">The Format column.</param>
  /// <returns>The entry.</returns>
  public static FamilyEntry FamilyOf(string format) => Families().Single(entry => entry.Name == format switch {
    "2's complement" or "Unsigned" => "binary integers",
    "Gray code" or "Zigzag" => "ZigZag and Gray encoded integers",
    _ => throw new InvalidDataException($"no family for the format '{format}'")
  });

  private static List<string> Cells(string line) => [.. line.Trim().Trim('|').Split('|').Select(cell => cell.Trim())];

  /// <summary>The names of a language cell: each in back quotes, a note after it such as "(protobuf)" not counted; none for "-".</summary>
  private static IEnumerable<string> Names(string cell)
    => cell == "-" ? [] : cell.Split(',').Select(part => part.Trim()).Where(part => part.StartsWith('`')).Select(part => part[1..part.IndexOf('`', 1)]);

  private static string Scalar(YamlNode node) => ((YamlScalarNode)node).Value!;

}
