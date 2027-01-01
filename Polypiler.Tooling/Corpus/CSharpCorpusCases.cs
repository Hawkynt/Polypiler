using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Text;
using Polypiler.Core.Verification.Generators;

namespace Polypiler.Tooling.Corpus;

/// <summary>A call every program makes.</summary>
/// <param name="Method">The method.</param>
/// <param name="Arguments">Its arguments as the case file writes them: hexadecimal bytes, <c>-</c> for none, and decimal numbers.</param>
/// <param name="Vector">The published value the call has, or <see langword="null"/> for a generated input.</param>
public sealed record CSharpCorpusCase(string Method, IReadOnlyList<string> Arguments, CSharpCorpusVector? Vector) {

  /// <summary>
  /// The published value as a driver writes it, <see cref="CSharpCorpusDriver.Thrown"/> for an input the
  /// method has to reject, or <see langword="null"/> for a generated input.
  /// </summary>
  public string? Published { get; init; }

  /// <summary>The line of the case file.</summary>
  public string Line => string.Join(' ', [this.Method, .. this.Arguments]);

  /// <summary>The call as a message names it, a long argument cut.</summary>
  public string Shown => $"{this.Method}({string.Join(", ", this.Arguments.Select(Short))})";

  /// <summary>An argument or a result, a long one cut.</summary>
  internal static string Short(string text) => text.Length <= 40 ? text : $"{text[..32]}… {text.Length / 2} bytes";

}

/// <summary>What an encoder of the original made of a span (#2944).</summary>
/// <param name="Data">The stream, hexadecimal bytes or <c>-</c> for none.</param>
/// <param name="Length">How many bytes it encodes.</param>
public sealed record CSharpCorpusStream(string Data, int Length) {

  /// <summary>The listed values the encoder was given with the span, by the parameter (#3858): a decoder gets the same.</summary>
  public IReadOnlyDictionary<string, string> Values { get; init; } = new Dictionary<string, string>();

}

/// <summary>
/// The inputs of an entry (#2886): the published ones, then generated ones that are the same on every
/// run and machine - byte sequences around the lengths where block, word and modulus loops change
/// course, sequences with repetitions, and the edges of every integer type. A decoder gets streams of its
/// encoder instead (#2944), and damaged ones where it may reject them. A parameter whose values the entry
/// lists takes only those, each of them with every other input (#3858).
/// </summary>
public static class CSharpCorpusCases {

  /// <summary>How many values of an integer type wider than a byte a method is given.</summary>
  public const int Patterns = 64;

  private const ulong Seed = 2886;

  /// <summary>5552 is the longest run Adler-32 may add up before its sums need the modulus.</summary>
  private static readonly int[] _lengths = [0, 1, 2, 3, 4, 7, 8, 9, 15, 16, 17, 31, 32, 33, 63, 64, 65, 255, 256, 257, 1024, 5551, 5552, 5553, 65536];

  /// <summary>The lengths of the sequences of <c>0xFF</c>, which make every sum as large as it gets.</summary>
  private static readonly int[] _full = [1, 256, 5552, 5553, 65536];

  /// <summary>The lengths of the sequences made of few values and of copies of what came before, where a compressor finds matches.</summary>
  private static readonly int[] _repeating = [16, 64, 256, 1024, 5553, 65536];

  /// <summary>The lengths of the texts a folder gets.</summary>
  private static readonly int[] _text = [5, 80, 1000, 65535, 65536];

  /// <summary>The longest input whose stream is also damaged.</summary>
  private const int LongestDamaged = 1024;

  /// <summary>The cases of the methods of an entry, a method's published values first.</summary>
  /// <param name="entry">The entry.</param>
  /// <param name="methods">The signatures of its methods, in the order of the entry.</param>
  /// <param name="streams">What the encoder of each method that decodes made of <see cref="Spans"/>, by the method.</param>
  /// <exception cref="CorpusException">A published value does not fit its method (<c>PLY0026</c>).</exception>
  public static IReadOnlyList<CSharpCorpusCase> Of(CSharpCorpusEntry entry, IReadOnlyList<CSharpCorpusSignature> methods, IReadOnlyDictionary<string, IReadOnlyList<CSharpCorpusStream>>? streams = null) {
    ArgumentNullException.ThrowIfNull(entry);
    ArgumentNullException.ThrowIfNull(methods);
    var cases = new List<CSharpCorpusCase>();
    foreach (var (method, signature) in entry.Methods.Zip(methods)) {
      cases.AddRange(method.Vectors.Select(vector => Published(entry, method, signature, vector)));
      var listed = Listed(entry, method, signature);
      if (streams is not null && streams.TryGetValue(method.Name, out var made)) {
        cases.AddRange(listed.SelectMany(values => made.Where(stream => stream.Values.All(value => values[value.Key] == value.Value))
          .SelectMany(stream => Decoded(stream, method.Throws, entry.IsFolder)).Select(arguments => Case(signature, values, arguments))).DistinctBy(checking => checking.Line));
        continue;
      }

      var generated = signature.Parameters.Select((type, index) => (Type: type, Index: index)).Where(parameter => !IsListed(method, signature, parameter.Index)).Select(parameter => parameter.Type == CSharpCorpusSource.Span ? Spans(entry.IsFolder, Seed + (ulong)parameter.Index) : Values(parameter.Type, Seed + (ulong)parameter.Index)).ToList();
      foreach (var values in listed)
        for (var index = 0; index < generated.Select(list => list.Count).DefaultIfEmpty(1).Max(); ++index)
          cases.Add(Case(signature, values, [.. generated.Select(list => list[index % list.Count])]));
    }

    return cases;
  }

  /// <summary>Whether an entry lists the values of a parameter.</summary>
  internal static bool IsListed(CSharpCorpusMethod method, CSharpCorpusSignature signature, int index) => method.Values is { } values && index < signature.Names.Count && values.ContainsKey(signature.Names[index]);

  /// <summary>Every combination of the listed values of a method, by the parameter and as the case file writes them; the one without any where none is listed.</summary>
  /// <exception cref="CorpusException">A value does not fit its parameter, or there is no such parameter (<c>PLY0026</c>).</exception>
  internal static IReadOnlyList<IReadOnlyDictionary<string, string>> Listed(CSharpCorpusEntry entry, CSharpCorpusMethod method, CSharpCorpusSignature signature) {
    CorpusException Problem(string reason) => CSharpCorpusList.Problem($"entry '{entry.Id}': {signature.Name} {reason}");

    List<Dictionary<string, string>> combinations = [[]];
    foreach (var (name, texts) in method.Values ?? new Dictionary<string, IReadOnlyList<string>>()) {
      if (signature.Names.ToList().IndexOf(name) is var index && index < 0)
        throw Problem($"has no parameter '{name}'");
      if (texts.Count == 0)
        throw Problem($"lists no value for '{name}'");
      var values = texts.Select(text => Argument(signature.Parameters[index], text) ?? throw Problem($"lists '{text}' for '{name}', which is no {signature.Parameters[index]}")).ToList();
      combinations = [.. combinations.SelectMany(_ => values, (combination, value) => new Dictionary<string, string>(combination) { [name] = value })];
    }

    return combinations;
  }

  /// <summary>A call that takes the listed values where there are any and the others in their order; what is left over is dropped.</summary>
  private static CSharpCorpusCase Case(CSharpCorpusSignature signature, IReadOnlyDictionary<string, string> listed, IReadOnlyList<string> others) {
    var next = 0;
    return new(signature.Name, [.. signature.Parameters.Select((_, index) => index < signature.Names.Count && listed.TryGetValue(signature.Names[index], out var value) ? value : others[next++])], null);
  }

  /// <summary>The generated spans, as the case file writes them: also the inputs of an encoder. Those of a folder have text besides, and one byte less than 64 KiB (#4572).</summary>
  /// <param name="folder">Whether they are for a folder.</param>
  /// <param name="seed">The seed of the random ones.</param>
  public static IReadOnlyList<string> Spans(bool folder = false, ulong seed = Seed) {
    var spans = Values(CSharpCorpusSource.Span, seed);
    if (!folder)
      return spans;

    var random = new SeededRandom(seed + 1);
    return [.. spans, Bytes([.. Enumerable.Range(0, 65535).Select(_ => (byte)random.NextBits(8))]), .. _text.Select(length => Bytes(Text(random, length)))];
  }

  /// <summary>Lines of words, some of them more frequent than others.</summary>
  private static byte[] Text(SeededRandom random, int length) {
    string[] words = ["the", "a", "of", "stream", "window", "and", "match", "is", "longer", "than", "its", "distance", "literal", "byte", "copies", "before"];
    var text = new StringBuilder(length + 16);
    while (text.Length < length)
      text.Append(words[Math.Min(random.NextBelow(words.Length), random.NextBelow(words.Length))]).Append(random.NextBelow(12) == 0 ? ".\n" : " ");
    return Encoding.ASCII.GetBytes(text.ToString(0, length));
  }

  /// <summary>
  /// The arguments a decoder gets for a stream: the stream and its length and, where it may reject them,
  /// the stream without its last byte, with other upper bits in its first - which in many formats say
  /// what follows - and with three wrong lengths. Those of a folder are also cut in half and changed in the middle (#4572).
  /// </summary>
  private static IEnumerable<string[]> Decoded(CSharpCorpusStream stream, bool damaged, bool folder) {
    string Length(int length) => length.ToString(CultureInfo.InvariantCulture);

    yield return [stream.Data, Length(stream.Length)];
    if (!damaged || stream.Length is 0 or > LongestDamaged || stream.Data == "-")
      yield break;

    var data = Convert.FromHexString(stream.Data);
    yield return [Bytes(data[..^1]), Length(stream.Length)];
    yield return [Bytes([(byte)(data[0] ^ 0xE0), .. data[1..]]), Length(stream.Length)];
    yield return [stream.Data, Length(stream.Length - 1)];
    yield return [stream.Data, Length(stream.Length + 1)];
    yield return [stream.Data, Length(-1)];
    if (!folder)
      yield break;

    var middle = data.Length / 2;
    yield return [Bytes(data[..middle]), Length(stream.Length)];
    yield return [Bytes([.. data[..middle], (byte)(data[middle] ^ 0x55), .. data[(middle + 1)..]]), Length(stream.Length)];
  }

  /// <summary>A number as the entry list writes it: decimal, or hexadecimal after <c>0x</c>; <see langword="null"/> for anything else.</summary>
  /// <param name="text">The text.</param>
  public static BigInteger? Number(string text) {
    ArgumentNullException.ThrowIfNull(text);
    return text.StartsWith("0x", StringComparison.Ordinal)
      ? BigInteger.TryParse("0" + text[2..], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var hexadecimal) && text.Length > 2 ? hexadecimal : null
      : BigInteger.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number) ? number : null;
  }

  private static CSharpCorpusCase Published(CSharpCorpusEntry entry, CSharpCorpusMethod method, CSharpCorpusSignature signature, CSharpCorpusVector vector) {
    CorpusException Problem(string reason) => CSharpCorpusList.Problem($"entry '{entry.Id}': a vector of {signature.Name} {reason}");

    if (vector.Arguments.Count != signature.Parameters.Count)
      throw Problem($"has {vector.Arguments.Count} arguments, the method takes {signature.Parameters.Count}");
    if (vector.Expected == CSharpCorpusVector.Throws && !method.Throws)
      throw Problem("expects 'throws' of a method that is not listed with 'throws: true'");
    var published = vector.Expected == CSharpCorpusVector.Throws ? CSharpCorpusDriver.Thrown
      : signature.Returns == CSharpCorpusSource.Bytes ? Hexadecimal(vector.Expected) ?? throw Problem($"expects '{vector.Expected}', which is neither bytes nor 'throws'")
      : Number(vector.Expected)?.ToString(CultureInfo.InvariantCulture) ?? throw Problem($"expects '{vector.Expected}', which is no number");

    var arguments = signature.Parameters.Zip(vector.Arguments, (type, text) => Argument(type, text) ?? throw Problem($"gives '{text}' for {type}")).ToList();
    return new(signature.Name, arguments, vector) { Published = published };
  }

  private static string? Argument(string type, string text) {
    if (type == CSharpCorpusSource.Span)
      return Hexadecimal(text);

    var (bits, signed) = CSharpCorpusSource.Integers[type];
    var limit = BigInteger.One << (signed ? bits - 1 : bits);
    return Number(text) is { } number && number < limit && number >= (signed ? -limit : 0) ? number.ToString(CultureInfo.InvariantCulture) : null;
  }

  private static List<string> Values(string type, ulong seed) {
    if (type == CSharpCorpusSource.Span) {
      var random = new SeededRandom(seed);
      return [
        .. _lengths.Select(length => Bytes([.. Enumerable.Range(0, length).Select(_ => (byte)random.NextBits(8))])),
        .. _full.Select(length => Bytes([.. Enumerable.Repeat(byte.MaxValue, length)])),
        .. _repeating.Select(length => Bytes(Repeating(random, length)))
      ];
    }

    var (bits, signed) = CSharpCorpusSource.Integers[type];
    var patterns = bits == 8 ? Enumerable.Range(0, 256).Select(value => (ulong)value) : BitPatterns.Sequence(bits, seed).Take(Patterns);
    return [.. patterns.Select(pattern => signed ? BitPatterns.AsSigned(pattern, bits).ToString(CultureInfo.InvariantCulture) : pattern.ToString(CultureInfo.InvariantCulture))];
  }

  /// <summary>Runs of up to 16 literals of 16 values, and copies of 3 to 1026 bytes from anywhere before; a copy may overlap what it writes.</summary>
  private static byte[] Repeating(SeededRandom random, int length) {
    var data = new List<byte>(length);
    while (data.Count < length) {
      for (var literals = random.NextBelow(16); literals >= 0; --literals)
        data.Add((byte)(0x40 | random.NextBits(4)));

      var distance = 1 + random.NextBelow(data.Count);
      for (var count = 3 + random.NextBelow(random.NextBits(3) == 0 ? 1024 : 16); count > 0; --count)
        data.Add(data[^distance]);
    }

    return [.. data.Take(length)];
  }

  private static string? Hexadecimal(string text) => text.Length % 2 != 0 || !text.All(char.IsAsciiHexDigit) ? null : Bytes(Convert.FromHexString(text));

  private static string Bytes(byte[] data) => data.Length == 0 ? "-" : Convert.ToHexStringLower(data);

}
