using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Polypiler.Core.Backends.Perl;
using Polypiler.Core.Backends.Python;
using Polypiler.Core.Backends.Rust.Naming;
using Polypiler.Tooling.Cipher;

namespace Polypiler.Tooling.Corpus;

/// <summary>
/// The program that runs the cases of an entry (#2886): it reads <see cref="Cases"/>, calls the method a
/// line names with the arguments behind it and writes one line per case to <see cref="Results"/>, the
/// result as a decimal number, as hexadecimal bytes with <c>-</c> for none (#2944), or as
/// <see cref="Thrown"/> and the error. An error of an interpreter that says the program is wrong, not its
/// input, is written after <c>?</c>: it is no rejection. The original and every translation get the same
/// case file.
/// </summary>
public static partial class CSharpCorpusDriver {

  /// <summary>The file with a line per case.</summary>
  public const string Cases = "cases.txt";

  /// <summary>The file with a line per result.</summary>
  public const string Results = "results.txt";

  /// <summary>The folder below the driver's the translation is written to.</summary>
  public const string Sources = "src";

  /// <summary>What the line of a call that threw starts with.</summary>
  public const string Thrown = "!";

  private const int RustEdition = 2024;

  /// <summary>Writes the driver of a target around its translation.</summary>
  /// <param name="folder">The target's folder, which holds the translation in <see cref="Sources"/>.</param>
  /// <param name="language">The target language.</param>
  /// <param name="source">The class and its methods.</param>
  /// <returns>The command line that builds and runs it.</returns>
  /// <exception cref="ArgumentException">There is no driver for the language.</exception>
  public static IReadOnlyList<string> Write(string folder, string language, CSharpCorpusSource source) {
    ArgumentNullException.ThrowIfNull(source);
    switch (language) {
      case "csharp":
        return WriteCSharp(folder, source, [Path.Combine(folder, Sources, "**", "*.cs")]);
      case "rust":
        WriteText(folder, "Cargo.toml", RustManifest(File.ReadAllText(Path.Combine(folder, Sources, "Cargo.toml"))));
        WriteText(folder, Path.Combine("driver", "main.rs"), Rust(source));
        return ["cargo", "run", "--offline", "--quiet", "--manifest-path", Path.Combine(folder, "Cargo.toml"), "--", Path.Combine(folder, Cases), Path.Combine(folder, Results)];
      case "python":
        WriteText(folder, "driver.py", Python(source));
        return [KatPython.Executable, "-I", "-X", "utf8", "-B", Path.Combine(folder, "driver.py")];
      case "perl":
        WriteText(folder, "driver.pl", Perl(source));
        return [KatPerl.Executable, Path.Combine(folder, "driver.pl")];
      case "go":
        return WriteGo(folder, source);
      case "cpp":
        return WriteCpp(folder, source);
      case "jvm":
        return WriteJvm(folder, source);
      case "javascript":
        return WriteJavaScript(folder, source);
      default:
        throw new ArgumentException($"no driver for '{language}'", nameof(language));
    }
  }

  /// <summary>Writes the C# program around a class: that of the original files, or that of the translation.</summary>
  /// <param name="folder">The folder of the program.</param>
  /// <param name="source">The class and its methods.</param>
  /// <param name="files">The files compiled with it.</param>
  /// <returns>The command line that builds and runs it.</returns>
  public static IReadOnlyList<string> WriteCSharp(string folder, CSharpCorpusSource source, IReadOnlyList<string> files) {
    ArgumentNullException.ThrowIfNull(source);
    ArgumentNullException.ThrowIfNull(files);
    // The settings of the folders above the program are not its own.
    WriteText(folder, "Directory.Build.props", "<Project />\n");
    WriteText(folder, "Directory.Build.targets", "<Project />\n");
    WriteText(folder, "Driver.csproj", $"""
      <Project Sdk="Microsoft.NET.Sdk">
        <PropertyGroup>
          <OutputType>Exe</OutputType>
          <TargetFramework>net10.0</TargetFramework>
          <LangVersion>14</LangVersion>
          <Nullable>enable</Nullable>
          <ImplicitUsings>enable</ImplicitUsings>
          <AllowUnsafeBlocks>true</AllowUnsafeBlocks>
          <EnableDefaultCompileItems>false</EnableDefaultCompileItems>
          <AssemblyName>corpus-driver</AssemblyName>
        </PropertyGroup>
        <ItemGroup>
          <Compile Include="Program.cs" />
      {string.Join('\n', files.Select(file => $"    <Compile Include=\"{System.Security.SecurityElement.Escape(file)}\" />"))}
        </ItemGroup>
      </Project>

      """);
    WriteText(folder, "Program.cs", CSharp(source));
    return ["dotnet", "run", "--project", Path.Combine(folder, "Driver.csproj"), "-c", "Release", "--", Path.Combine(folder, Cases), Path.Combine(folder, Results)];
  }

  /// <summary>The C# program.</summary>
  public static string CSharp(CSharpCorpusSource source) {
    ArgumentNullException.ThrowIfNull(source);
    var type = $"global::{(source.Namespace.Length == 0 ? "" : source.Namespace + ".")}{source.Type}";
    var calls = Calls(source, method => method, (parameter, argument) => parameter == CSharpCorpusSource.Span ? $"Bytes({argument})" : $"{parameter}.Parse({argument}, CultureInfo.InvariantCulture)",
      (returns, call) => returns == CSharpCorpusSource.Bytes ? $"Hex({call})" : $"{call}.ToString(CultureInfo.InvariantCulture)", type + ".");
    return $$"""
      using System.Globalization;

      using var results = new StreamWriter(args[1]) { NewLine = "\n" };
      foreach (var line in File.ReadLines(args[0])) {
        var part = line.Split(' ');
        try {
          results.WriteLine(Call(part));
        } catch (Exception exception) {
          results.WriteLine($"! {exception.GetType().Name}: {exception.Message.ReplaceLineEndings(" ")}");
        }
      }

      static byte[] Bytes(string text) => text == "-" ? [] : Convert.FromHexString(text);

      static string Hex(byte[] data) => data.Length == 0 ? "-" : Convert.ToHexStringLower(data);

      static string Call(string[] part) => part[0] switch {
      {{string.Join('\n', calls.Select(call => $"  \"{call.Name}\" => {call.Text},"))}}
        _ => throw new MissingMethodException(part[0])
      };

      """;
  }

  /// <summary>The Rust program.</summary>
  public static string Rust(CSharpCorpusSource source) {
    ArgumentNullException.ThrowIfNull(source);
    var module = RustNames.Snake(source.Type, RustEdition);
    var calls = Calls(source, method => RustNames.Snake(method, RustEdition), (parameter, argument) => parameter == CSharpCorpusSource.Span ? $"&bytes({argument})" : $"{argument}.parse().unwrap()",
      (returns, call) => returns == CSharpCorpusSource.Bytes ? $"hex(&{call})" : $"{call}.to_string()", $"translation::{module}::");
    return $$"""
      use std::io::Write;

      fn bytes(text: &str) -> Vec<u8> {
          if text == "-" {
              return Vec::new();
          }
          (0..text.len() / 2).map(|at| u8::from_str_radix(&text[2 * at..2 * at + 2], 16).unwrap()).collect()
      }

      fn hex(data: &[u8]) -> String {
          if data.is_empty() {
              return "-".to_string();
          }
          data.iter().map(|value| format!("{value:02x}")).collect()
      }

      fn call(part: &[&str]) -> String {
          match part[0] {
      {{string.Join('\n', calls.Select(call => $"        \"{call.Name}\" => {call.Text},"))}}
              name => panic!("no method {name}"),
          }
      }

      fn main() {
          let args: Vec<String> = std::env::args().collect();
          let cases = std::fs::read_to_string(&args[1]).unwrap();
          let mut results = std::io::BufWriter::new(std::fs::File::create(&args[2]).unwrap());
          for line in cases.lines() {
              let part: Vec<&str> = line.split(' ').collect();
              let result = std::panic::catch_unwind(|| call(&part)).unwrap_or_else(|_| "! panicked".to_string());
              writeln!(results, "{result}").unwrap();
          }
      }

      """;
  }

  /// <summary>The manifest of the Rust program: its one dependency is the translated crate, whose name the crate's own manifest gives.</summary>
  /// <param name="translated">The <c>Cargo.toml</c> of the translation.</param>
  public static string RustManifest(string translated) => $$"""
    [package]
    name = "corpus-driver"
    version = "0.1.0"
    edition = "{{RustEdition}}"
    publish = false

    [[bin]]
    name = "corpus-driver"
    path = "driver/main.rs"

    [dependencies]
    translation = { path = "{{Sources}}", package = "{{PackageName().Match(translated).Groups[1].Value}}" }

    [workspace]

    """;

  /// <summary>The Python program. A span is a view of the translation where it brings the class <c>_PlyView</c> along, and a list where it needs none.</summary>
  public static string Python(CSharpCorpusSource source) {
    ArgumentNullException.ThrowIfNull(source);
    var calls = Calls(source, method => PythonNaming.Function(method, true), (parameter, argument) => parameter == CSharpCorpusSource.Span ? $"view({argument})" : $"int({argument})",
      (returns, call) => returns == CSharpCorpusSource.Bytes ? $"hexadecimal({call})" : call, "translation.");
    return $$"""
      import importlib
      import os
      import sys

      HERE = os.path.dirname(os.path.abspath(__file__))
      sys.path.insert(0, os.path.join(HERE, "{{Sources}}"))
      translation = importlib.import_module("{{PythonNaming.Module(source.Type)}}")


      def view(text):
          data = [] if text == "-" else list(bytes.fromhex(text))
          return translation._PlyView(data, 0, len(data)) if hasattr(translation, "_PlyView") else data


      def hexadecimal(data):
          return "".join(f"{value:02x}" for value in data) or "-"


      CALLS = {
      {{string.Join('\n', calls.Select(call => $"    \"{call.Name}\": lambda part: {call.Text},"))}}
      }

      with open(os.path.join(HERE, "{{Cases}}"), encoding="utf-8") as cases, open(os.path.join(HERE, "{{Results}}"), "w", encoding="utf-8", newline="\n") as results:
          for line in cases:
              part = line.split()
              try:
                  result = str(CALLS[part[0]](part))
              except Exception as error:
                  wrong = isinstance(error, (NameError, TypeError, AttributeError, RecursionError, MemoryError))
                  result = ("? " if wrong else "! ") + type(error).__name__ + ": " + " ".join(str(error).split())
              results.write(result + "\n")

      """;
  }

  /// <summary>The Perl program. A span is a view as the translation reads it: the array, the first index and the length.</summary>
  public static string Perl(CSharpCorpusSource source) {
    ArgumentNullException.ThrowIfNull(source);
    var package = PerlNaming.Package(source.Type);
    var calls = Calls(source, method => PerlNaming.Function(method, true), (parameter, argument) => parameter == CSharpCorpusSource.Span ? $"view({argument})" : $"0 + {argument}",
      (returns, call) => returns == CSharpCorpusSource.Bytes ? $"hexadecimal({call})" : call, package + "::", "$part[{0}]");
    return $$"""
      use strict;
      use warnings;
      use FindBin ();
      use lib "$FindBin::Bin/{{Sources}}/lib";
      use {{package}} ();

      sub view {
          my ($text) = @_;
          my @data = $text eq '-' ? () : unpack('C*', pack('H*', $text));
          return [\@data, 0, scalar @data];
      }

      sub hexadecimal {
          my ($data) = @_;
          return join('', map { sprintf '%02x', $_ } @{$data}) || '-';
      }

      my %calls = (
      {{string.Join('\n', calls.Select(call => $"    '{call.Name}' => sub {{ my @part = @_; {call.Text} }},"))}}
      );

      open(my $cases, '<', "$FindBin::Bin/{{Cases}}") or die "cannot read the cases: $!\n";
      open(my $results, '>', "$FindBin::Bin/{{Results}}") or die "cannot write the results: $!\n";
      while (my $line = <$cases>) {
          my @part = split ' ', $line;
          my $result = eval { $calls{$part[0]}->(@part) };
          if (!defined $result) {
              my $error = $@ || 'no result';
              $error =~ s/\s+/ /g;
              $result = ($error =~ /^(?:Can't |Not an? \w+ reference|Undefined subroutine)/ ? '? ' : '! ') . $error;
          }
          print {$results} "$result\n";
      }
      close($results) or die "cannot write the results: $!\n";

      """;
  }

  /// <summary>The first error of a program that wrote no result.</summary>
  /// <param name="language">The target language.</param>
  /// <param name="text">What it wrote to standard error and output.</param>
  public static string FirstError(string language, string text) => language switch {
    "rust" => KatRustCrate.FirstError(text),
    "python" => KatPython.FirstError(text),
    "perl" => KatPerl.FirstError(text),
    "go" => KatGo.FirstError(text),
    "cpp" => KatCpp.FirstError(text),
    "jvm" => KatJvm.FirstError(text),
    "javascript" => FirstJavaScriptError(text),
    _ => KatHarness.FirstProblem(text, ": error ")
  };

  /// <summary>Per method, its name and the expression that calls it and makes the text of its result.</summary>
  private static List<(string Name, string Text)> Calls(
      CSharpCorpusSource source, Func<string, string> name, Func<string, string, string> argument, Func<string, string, string> result, string owner, string part = "part[{0}]")
    => [.. source.Methods.Select(method => (method.Name, result(method.Returns,
      $"{owner}{name(method.Name)}({string.Join(", ", method.Parameters.Select((parameter, index) => argument(parameter, part.Replace("{0}", $"{index + 1}", StringComparison.Ordinal))))})")))];

  private static void WriteText(string folder, string name, string text) {
    var file = Path.Combine(folder, name);
    Directory.CreateDirectory(Path.GetDirectoryName(file)!);
    File.WriteAllText(file, text.ReplaceLineEndings("\n"));
  }

  [GeneratedRegex("^name = \"([^\"]+)\"", RegexOptions.Multiline)]
  private static partial Regex PackageName();

}
