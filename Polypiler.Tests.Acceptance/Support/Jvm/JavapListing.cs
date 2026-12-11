using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace Polypiler.Tests.Acceptance.Support.Jvm;

/// <summary>One entry of the constant pool as <c>javap -v</c> prints it: <c>#9 = Integer 65521</c>.</summary>
/// <param name="Index">The entry's index.</param>
/// <param name="Kind">The tag, such as <c>Methodref</c>, <c>Class</c> or <c>Utf8</c>.</param>
/// <param name="Value">The value or the referenced indices, such as <c>#2.#3</c>.</param>
/// <param name="Comment">What <c>javap</c> resolves the references to, after <c>//</c>; <see langword="null"/> when it prints none.</param>
public sealed record JavapConstant(int Index, string Kind, string Value, string? Comment);

/// <summary>One instruction of a code listing: <c>&lt;pc&gt;: &lt;mnemonic&gt; &lt;operands&gt;</c>.</summary>
/// <param name="Pc">The offset in the method's code.</param>
/// <param name="Mnemonic">The mnemonic, such as <c>iload</c>.</param>
/// <param name="Operands">The operands as printed, without <c>javap</c>'s comment; empty when there are none.</param>
public sealed record JavapInstruction(int Pc, string Mnemonic, string Operands);

/// <summary>One row of a method's exception table.</summary>
/// <param name="From">The first offset the handler covers.</param>
/// <param name="To">The offset after the last one it covers.</param>
/// <param name="Target">The handler's offset.</param>
/// <param name="Type">The caught class, such as <c>Class java/lang/ArithmeticException</c>, or <c>any</c>.</param>
public sealed record JavapHandler(int From, int To, int Target, string Type);

/// <summary>One method of a listing.</summary>
/// <param name="Name">The method's name; <c>&lt;init&gt;</c> for a constructor and <c>&lt;clinit&gt;</c> for the static initialiser.</param>
/// <param name="Descriptor">The JVM descriptor, such as <c>([B)I</c>.</param>
/// <param name="Flags">The access flags as printed, such as <c>ACC_PUBLIC, ACC_STATIC</c>.</param>
/// <param name="Code">The instructions, empty for an abstract or native method.</param>
/// <param name="ExceptionTable">The exception table's rows.</param>
/// <param name="StackMapEntries">The number of entries of the <c>StackMapTable</c>; <see langword="null"/> when the method has none.</param>
public sealed record JavapMethod(string Name, string Descriptor, string Flags, IReadOnlyList<JavapInstruction> Code, IReadOnlyList<JavapHandler> ExceptionTable, int? StackMapEntries);

/// <summary>
/// The listing <c>javap -v -p -c</c> prints of a class file (#843): an independent decoding of the file
/// the JVM runs, read back into its constant pool, methods, code, exception tables and stack maps.
/// </summary>
/// <param name="ClassName">The class's binary name, such as <c>fixtures.Adler32</c>.</param>
/// <param name="MajorVersion">The class file's major version, 65 for Java SE 21.</param>
/// <param name="ConstantPool">The constant pool in index order.</param>
/// <param name="Methods">The methods in the order of the class file.</param>
public sealed partial record JavapListing(string ClassName, int MajorVersion, IReadOnlyList<JavapConstant> ConstantPool, IReadOnlyList<JavapMethod> Methods) {

  /// <summary>The method of a name, and with overloads of a descriptor.</summary>
  /// <param name="name">The method's name.</param>
  /// <param name="descriptor">Its descriptor; any when <see langword="null"/>.</param>
  /// <exception cref="InvalidOperationException">No method, or more than one, matches.</exception>
  public JavapMethod Method(string name, string? descriptor = null)
    => this.Methods.Single(method => method.Name == name && (descriptor is null || method.Descriptor == descriptor));

  /// <summary>Reads a listing.</summary>
  /// <param name="text">The output of <c>javap -v -p -c</c> of one class.</param>
  /// <exception cref="FormatException">The text has no class header or no major version.</exception>
  public static JavapListing Parse(string text) {
    ArgumentNullException.ThrowIfNull(text);
    var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
    string? className = null;
    int? major = null;
    var pool = new List<JavapConstant>();
    var methods = new List<JavapMethod>();
    var inMembers = false;
    MethodBuilder? current = null;
    var section = Section.None;
    foreach (var line in lines) {
      if (!inMembers) {
        if (className is null && ClassHeader().Match(line) is { Success: true } header) {
          className = header.Groups["name"].Value;
          continue;
        }
        if (MajorLine().Match(line) is { Success: true } version) {
          major = int.Parse(version.Groups["major"].Value, CultureInfo.InvariantCulture);
          continue;
        }
        if (ConstantLine().Match(line) is { Success: true } constant) {
          pool.Add(new(int.Parse(constant.Groups["index"].Value, CultureInfo.InvariantCulture), constant.Groups["kind"].Value, constant.Groups["value"].Value.Trim(),
            constant.Groups["comment"].Success ? constant.Groups["comment"].Value.Trim() : null));
          continue;
        }
        if (line == "{")
          inMembers = true;
        continue;
      }

      if (line == "}")
        break;
      if (MemberHeader().Match(line) is { Success: true } member) {
        current?.AddTo(methods);
        var declaration = member.Groups["declaration"].Value;
        current = declaration.Contains('(', StringComparison.Ordinal) || declaration == "static {}" ? new(MethodName(declaration, className)) : null;
        section = Section.None;
        continue;
      }
      if (current is null)
        continue;

      var trimmed = line.Trim();
      if (trimmed.StartsWith("descriptor: ", StringComparison.Ordinal)) {
        current.Descriptor = trimmed["descriptor: ".Length..];
      } else if (trimmed.StartsWith("flags: ", StringComparison.Ordinal) && section == Section.None) {
        current.Flags = FlagsText().Match(trimmed) is { Success: true } flags ? flags.Groups["flags"].Value.Trim() : trimmed["flags: ".Length..];
      } else if (trimmed == "Code:") {
        section = Section.Code;
      } else if (trimmed == "Exception table:") {
        section = Section.Exceptions;
      } else if (StackMapLine().Match(trimmed) is { Success: true } stackMap) {
        current.StackMapEntries = int.Parse(stackMap.Groups["count"].Value, CultureInfo.InvariantCulture);
        section = Section.Other;
      } else if (AttributeLine().IsMatch(line)) {
        section = Section.Other;
      } else if (section == Section.Code && InstructionLine().Match(line) is { Success: true } instruction) {
        current.Code.Add(new(int.Parse(instruction.Groups["pc"].Value, CultureInfo.InvariantCulture), instruction.Groups["mnemonic"].Value, StripComment(instruction.Groups["operands"].Value)));
      } else if (section == Section.Exceptions && HandlerLine().Match(trimmed) is { Success: true } handler) {
        current.Handlers.Add(new(int.Parse(handler.Groups["from"].Value, CultureInfo.InvariantCulture), int.Parse(handler.Groups["to"].Value, CultureInfo.InvariantCulture),
          int.Parse(handler.Groups["target"].Value, CultureInfo.InvariantCulture), handler.Groups["type"].Value.Trim()));
      }
    }

    current?.AddTo(methods);
    if (className is null || major is null)
      throw new FormatException("the text is no javap -v listing of a class: it has no class header or no major version");

    return new(className, major.Value, pool, methods);
  }

  private enum Section { None, Code, Exceptions, Other }

  private sealed class MethodBuilder(string name) {
    public string Descriptor { get; set; } = "";
    public string Flags { get; set; } = "";
    public List<JavapInstruction> Code { get; } = [];
    public List<JavapHandler> Handlers { get; } = [];
    public int? StackMapEntries { get; set; }
    public void AddTo(List<JavapMethod> methods) => methods.Add(new(name, this.Descriptor, this.Flags, this.Code, this.Handlers, this.StackMapEntries));
  }

  /// <summary>The name of a method from its declaration: the identifier before <c>(</c>; the class's own name is the constructor.</summary>
  private static string MethodName(string declaration, string? className) {
    if (declaration == "static {}")
      return "<clinit>";

    var head = declaration[..declaration.IndexOf('(', StringComparison.Ordinal)];
    var name = head[(head.LastIndexOf(' ') + 1)..];
    return name == className ? "<init>" : name;
  }

  private static string StripComment(string operands) {
    var comment = operands.IndexOf("//", StringComparison.Ordinal);
    return (comment < 0 ? operands : operands[..comment]).Trim();
  }

  [GeneratedRegex(@"^(?:(?:public|private|protected|final|abstract|sealed|non-sealed|static|strictfp)\s+)*(?:class|interface|enum|record|@interface)\s+(?<name>[\w.$]+)", RegexOptions.CultureInvariant)]
  private static partial Regex ClassHeader();

  [GeneratedRegex(@"^\s+major version:\s+(?<major>\d+)\s*$", RegexOptions.CultureInvariant)]
  private static partial Regex MajorLine();

  [GeneratedRegex(@"^\s+#(?<index>\d+) = (?<kind>\w+)\s+(?<value>.*?)(?:\s+//\s(?<comment>.*))?$", RegexOptions.CultureInvariant)]
  private static partial Regex ConstantLine();

  [GeneratedRegex(@"^  (?<declaration>\S.*?);\s*$", RegexOptions.CultureInvariant)]
  private static partial Regex MemberHeader();

  [GeneratedRegex(@"^flags: \(0x[0-9a-f]+\)(?<flags>.*)$", RegexOptions.CultureInvariant)]
  private static partial Regex FlagsText();

  [GeneratedRegex(@"^StackMapTable: number_of_entries = (?<count>\d+)$", RegexOptions.CultureInvariant)]
  private static partial Regex StackMapLine();

  [GeneratedRegex(@"^ {6}[A-Z]\w*(?: \w+)*:", RegexOptions.CultureInvariant)]
  private static partial Regex AttributeLine();

  [GeneratedRegex(@"^\s+(?<pc>\d+): (?<mnemonic>[a-z][a-z0-9_]*)(?<operands>.*)$", RegexOptions.CultureInvariant)]
  private static partial Regex InstructionLine();

  [GeneratedRegex(@"^(?<from>\d+)\s+(?<to>\d+)\s+(?<target>\d+)\s+(?<type>.+)$", RegexOptions.CultureInvariant)]
  private static partial Regex HandlerLine();

}
