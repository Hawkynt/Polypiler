using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Polypiler.Tooling.Cipher;

namespace Polypiler.Tooling.Corpus;

public static partial class CSharpCorpusDriver {

  private static IReadOnlyList<string> WriteGo(string folder, CSharpCorpusSource source) {
    var translation = Path.Combine(folder, Sources);
    var functions = Directory.EnumerateFiles(translation, "*.go").Order(StringComparer.Ordinal).SelectMany(file => GoFunctions(File.ReadAllText(file))).ToList();
    WriteText(folder, "go.mod", GoModule(File.ReadAllText(Path.Combine(translation, "go.mod"))));
    WriteText(folder, "main.go", Go(source, functions));
    return [KatGo.Executable, "run", "-C", folder, ".", Path.Combine(folder, Cases), Path.Combine(folder, Results)];
  }

  /// <summary>
  /// The module of the Go program (#3324). It requires the translated module by the path <c>translation</c>:
  /// by its own, a class named like a package of the standard library, <c>hash</c>, would be ambiguous.
  /// </summary>
  /// <param name="translated">The <c>go.mod</c> of the translation, whose version of Go the program has too.</param>
  public static string GoModule(string translated) => $"""
    module corpus-driver

    go {GoVersion().Match(translated).Groups[1].Value}

    require translation v0.0.0

    replace translation => ./{Sources}

    """.ReplaceLineEndings("\n");

  /// <summary>The functions a file of a Go package exports, methods of its types left out.</summary>
  /// <param name="file">The text of the file, as gofmt prints it.</param>
  public static IReadOnlyList<string> GoFunctions(string file) => [.. GoFunction().Matches(file).Select(function => function.Groups[1].Value)];

  /// <summary>
  /// The Go program. A span is a slice. A panic is a rejection, but for a nil dereference and a failed
  /// type assertion, which say that the program is wrong. Every result is written at once: an error Go
  /// does not recover from ends the program.
  /// </summary>
  /// <param name="source">The class and its methods.</param>
  /// <param name="functions">The exported functions of the translated package. A method is the one of its
  /// name without underscores and in any case; the compiler reports a method that has none.</param>
  public static string Go(CSharpCorpusSource source, IReadOnlyList<string> functions) {
    ArgumentNullException.ThrowIfNull(source);
    ArgumentNullException.ThrowIfNull(functions);
    var calls = Calls(source, method => functions.FirstOrDefault(function => function.Equals(method.Replace("_", "", StringComparison.Ordinal), StringComparison.OrdinalIgnoreCase)) ?? method, GoArgument,
      (returns, call) => returns == CSharpCorpusSource.Bytes ? $"hexadecimal({call})" : $"fmt.Sprint({call})", "translation.");
    return $$"""
      package main

      import (
      	"encoding/hex"
      	"errors"
      	"fmt"
      	"os"
      	"runtime"
      	"strconv"
      	"strings"

      	translation "translation"
      )

      // must ends the program: a case file it cannot read is no rejection.
      func must[T any](value T, err error) T {
      	if err != nil {
      		fmt.Fprintln(os.Stderr, err)
      		os.Exit(1)
      	}
      	return value
      }

      func signed(text string) int64 { return must(strconv.ParseInt(text, 10, 64)) }

      func unsigned(text string) uint64 { return must(strconv.ParseUint(text, 10, 64)) }

      func data(text string) []uint8 {
      	if text == "-" {
      		return []uint8{}
      	}
      	return must(hex.DecodeString(text))
      }

      func hexadecimal(data []uint8) string {
      	if len(data) == 0 {
      		return "-"
      	}
      	return hex.EncodeToString(data)
      }

      func failure(reason any) string {
      	var text string
      	err, isError := reason.(error)
      	switch value := reason.(type) {
      	case error:
      		text = value.Error()
      	case string:
      		text = value
      	default:
      		text = fmt.Sprintf("%T", reason)
      	}
      	sign := "! "
      	var assertion *runtime.TypeAssertionError
      	if isError && (errors.As(err, &assertion) || strings.Contains(text, "nil pointer dereference")) {
      		sign = "? "
      	}
      	return sign + strings.Join(strings.Fields(text), " ")
      }

      func call(part []string) (result string) {
      	defer func() {
      		if reason := recover(); reason != nil {
      			result = failure(reason)
      		}
      	}()
      	switch part[0] {
      {{string.Join('\n', calls.Select(call => $"\tcase \"{call.Name}\":\n\t\treturn {call.Text}"))}}
      	}
      	return "? no method " + part[0]
      }

      func main() {
      	cases := must(os.ReadFile(os.Args[1]))
      	results := must(os.Create(os.Args[2]))
      	for line := range strings.Lines(string(cases)) {
      		must(fmt.Fprintln(results, call(strings.Fields(line))))
      	}
      	if err := results.Close(); err != nil {
      		fmt.Fprintln(os.Stderr, err)
      		os.Exit(1)
      	}
      }

      """.ReplaceLineEndings("\n");
  }

  /// <summary>An argument as the Go type of its width and sign.</summary>
  private static string GoArgument(string parameter, string argument) {
    if (parameter == CSharpCorpusSource.Span)
      return $"data({argument})";

    var (bits, signed) = CSharpCorpusSource.Integers[parameter];
    var number = signed ? $"signed({argument})" : $"unsigned({argument})";
    return bits == 64 ? number : $"{(signed ? "" : "u")}int{bits}({number})";
  }

  [GeneratedRegex(@"^go (\S+)", RegexOptions.Multiline)]
  private static partial Regex GoVersion();

  [GeneratedRegex(@"^func ([A-Z]\w*)[(\[]", RegexOptions.Multiline)]
  private static partial Regex GoFunction();

}
