namespace Polypiler.Core.Backends.VisualBasic.Net;

/// <summary>
/// The host and the strings it is given (#3315, #3316): a text written in UTF-8, as node writes it, where
/// <c>Console.Out</c> takes the code page of a Windows console; a random number, secure random bytes (#3346); a string of code units,
/// which .NET makes of a <c>Char()</c> alone.
/// </summary>
public static partial class VbNetHelpers {

  /// <summary><c>PlyWrite(stream, text)</c>: the text in UTF-8 without a mark, nothing for <c>Nothing</c>.</summary>
  public const string Write = "PlyWrite";

  /// <summary><c>PlyRandom(source)</c>: the next number of [0, 1), one thread at a time.</summary>
  public const string RandomNumber = "PlyRandom";

  /// <summary><c>PlySecureBytes(source, count)</c>: a new array of random bytes, an <c>OverflowException</c> for a negative count, as an array of that length throws.</summary>
  public const string SecureBytes = "PlySecureBytes";

  /// <summary><c>PlyFromCodeUnits(units)</c>: the string of an array of code units.</summary>
  public const string FromCodeUnits = "PlyFromCodeUnits";

  /// <summary>The key of <c>PlyFromCodeUnits(units, start, count)</c>: the string of a range, an <c>IndexOutOfRangeException</c> outside the array.</summary>
  public const string FromCodeUnitRange = "PlyFromCodeUnits:Range";

  private static VnMethod WriteDeclaration() => new("Private", Write, [new("stream", "System.IO.Stream"), new("text", "String")], null, [
    When(B(N("text"), "Is", N("Nothing")), new VnReturn(null)),
    new VnDim("bytes", "Byte()", Call("System.Text.Encoding.UTF8.GetBytes", N("text"))),
    new VnCallStatement(Of(N("stream"), "Write", N("bytes"), L("0"), Length("bytes")))
  ]);

  private static VnMethod RandomDeclaration() => Function(RandomNumber, "Double", [new("source", "System.Random")],
    new VnCallStatement(Call("System.Threading.Monitor.Enter", N("source"))),
    new VnTry([new VnReturn(Of(N("source"), "NextDouble"))], [], [new VnCallStatement(Call("System.Threading.Monitor.Exit", N("source")))]));

  /// <summary>The source is safe for several threads at once.</summary>
  private static VnMethod SecureBytesDeclaration() => Function(SecureBytes, "Byte()", [new("source", "System.Security.Cryptography.RandomNumberGenerator"), new("count", "Integer")],
    new VnDim("bytes", "Byte()", new VnNewArray("Byte", B(N("count"), "-", L("1")), [])),
    new VnCallStatement(Of(N("source"), "GetBytes", N("bytes"))),
    new VnReturn(N("bytes")));

  /// <summary>The code units copied as bytes, two of each, into the array of characters the string is made of.</summary>
  private static VnMethod FromCodeUnitsDeclaration(bool isRange) {
    VnExpression start = isRange ? B(N("start"), "*", L("2")) : L("0");
    VnExpression count = isRange ? N("count") : Length("units");
    VnStatement[] copy = [
      new VnDim("characters", "Char()", new VnNewArray("Char", B(count, "-", L("1")), [])),
      new VnCallStatement(Call("System.Buffer.BlockCopy", N("units"), start, N("characters"), L("0"), B(count, "*", L("2")))),
      new VnReturn(new VnNew("System.String", [N("characters")]))
    ];
    if (!isRange)
      return Function(FromCodeUnits, "String", [new("units", "UShort()")], copy);

    var outside = B(B(B(N("start"), "<", L("0")), "OrElse", B(count, "<", L("0"))), "OrElse", B(N("start"), ">", B(Length("units"), "-", count)));
    return Function(FromCodeUnits, "String", [new("units", "UShort()"), new("start", "Integer"), new("count", "Integer")],
      [When(outside, new VnThrow(new VnNew("System.IndexOutOfRangeException", []))), .. copy]);
  }

}
