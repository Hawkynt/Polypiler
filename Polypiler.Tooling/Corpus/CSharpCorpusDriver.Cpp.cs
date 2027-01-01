using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Polypiler.Tooling.Cipher;

namespace Polypiler.Tooling.Corpus;

public static partial class CSharpCorpusDriver {

  /// <summary>
  /// Builds the driver and the translation beside it, then runs the program. The sanitizers end it at a
  /// read outside an array and at undefined behaviour, which would otherwise give any result.
  /// </summary>
  private const string CppScript = """LC_ALL=C g++ -std=c++20 -O1 -w -fmax-errors=1 -fsanitize=address,undefined -fno-sanitize-recover=all -o "$1/driver" "$1/main.cpp" && exec "$1/driver" "$2" "$3";""";

  private static IReadOnlyList<string> WriteCpp(string folder, CSharpCorpusSource source) {
    var files = Directory.EnumerateFiles(Path.Combine(folder, Sources)).Order(StringComparer.Ordinal).ToList();
    var headers = files.Where(file => file.EndsWith(".hpp", StringComparison.Ordinal)).Select(File.ReadAllText);
    var units = files.Select(file => Path.GetFileName(file)).Where(file => file.EndsWith(".cpp", StringComparison.Ordinal)).ToList();
    WriteText(folder, "main.cpp", Cpp(source, [.. headers.SelectMany(CppFunctions)], units));
    return ["sh", "-c", CppScript, "sh", folder, Path.Combine(folder, Cases), Path.Combine(folder, Results)];
  }

  /// <summary>The functions a translated header declares, each with its namespace: <c>::pairs::encode</c>.</summary>
  /// <param name="header">The text of the header.</param>
  public static IReadOnlyList<string> CppFunctions(string header) {
    var scope = CppNamespace().Match(header) is { Success: true } space ? $"::{space.Groups[1].Value}::" : "::";
    return [.. CppFunction().Matches(header).Select(function => scope + function.Groups[1].Value)];
  }

  /// <summary>
  /// The C++ program (#3333). A span is a <c>std::span</c> over a vector; an array a function returns is a
  /// vector or, where it may be another's, a <c>std::shared_ptr</c> of one (#4552). A <c>std::exception</c>
  /// is a rejection, but for the bad use of an empty optional, variant, function or cast, which says that
  /// the program is wrong. Every result is written at once: a signal or a sanitizer ends the program.
  /// </summary>
  /// <param name="source">The class and its methods.</param>
  /// <param name="functions">The functions of the translation, as <see cref="CppFunctions"/> names them. A method
  /// is the one of its name without underscores and in any case; the compiler reports a method that has none.</param>
  /// <param name="units">The names of the translated source files, which the program includes.</param>
  public static string Cpp(CSharpCorpusSource source, IReadOnlyList<string> functions, IReadOnlyList<string> units) {
    ArgumentNullException.ThrowIfNull(source);
    ArgumentNullException.ThrowIfNull(functions);
    ArgumentNullException.ThrowIfNull(units);
    static string Key(string name) => name[(name.LastIndexOf(':') + 1)..].Replace("_", "", StringComparison.Ordinal);
    var calls = Calls(source, method => functions.FirstOrDefault(function => Key(function).Equals(Key(method), StringComparison.OrdinalIgnoreCase)) ?? "::" + method, CppArgument,
      (returns, call) => returns == CSharpCorpusSource.Bytes ? $"hexadecimal({call})" : $"std::to_string({call})", "");
    return $$"""
      {{string.Join('\n', units.Select(unit => $"#include \"{Sources}/{unit}\""))}}
      #include <cstddef>
      #include <cstdint>
      #include <exception>
      #include <fstream>
      #include <functional>
      #include <iostream>
      #include <memory>
      #include <optional>
      #include <span>
      #include <sstream>
      #include <string>
      #include <typeinfo>
      #include <variant>
      #include <vector>

      namespace corpus_driver {

      std::vector<std::uint8_t> bytes(const std::string& text) {
        std::vector<std::uint8_t> data;
        if (text != "-")
          for (std::size_t at = 0; at < text.size(); at += 2)
            data.push_back(static_cast<std::uint8_t>(std::stoi(text.substr(at, 2), nullptr, 16)));
        return data;
      }

      std::string hexadecimal(std::span<const std::uint8_t> data) {
        std::string text;
        for (const auto value : data) {
          text += "0123456789abcdef"[value >> 4];
          text += "0123456789abcdef"[value & 15];
        }
        return text.empty() ? "-" : text;
      }

      std::string hexadecimal(const std::shared_ptr<std::vector<std::uint8_t>>& data) {
        return data ? hexadecimal(std::span<const std::uint8_t>(*data)) : "? null";
      }

      std::string failure(const std::exception& error) {
        const bool wrong = dynamic_cast<const std::bad_optional_access*>(&error) || dynamic_cast<const std::bad_variant_access*>(&error)
          || dynamic_cast<const std::bad_function_call*>(&error) || dynamic_cast<const std::bad_cast*>(&error);
        std::istringstream words(error.what());
        std::string text = wrong ? "?" : "!";
        for (std::string word; words >> word;)
          text += " " + word;
        return text;
      }

      std::string call(const std::vector<std::string>& part) {
        try {
      {{string.Join('\n', calls.Select(call => $"    if (part[0] == \"{call.Name}\")\n      return {call.Text};"))}}
        } catch (const std::exception& error) {
          return failure(error);
        }
        return "? no method " + part[0];
      }

      } // namespace corpus_driver

      int main(int, char** arguments) {
        std::ifstream cases(arguments[1]);
        std::ofstream results(arguments[2]);
        for (std::string line; std::getline(cases, line);) {
          std::istringstream words(line);
          std::vector<std::string> part;
          for (std::string word; words >> word;)
            part.push_back(word);
          results << corpus_driver::call(part) << std::endl;
        }
        results.close();
        return cases.eof() && results ? 0 : 1;
      }

      """.ReplaceLineEndings("\n");
  }

  /// <summary>An argument as the C++ type of its width and sign.</summary>
  private static string CppArgument(string parameter, string argument) {
    if (parameter == CSharpCorpusSource.Span)
      return $"bytes({argument})";

    var (bits, signed) = CSharpCorpusSource.Integers[parameter];
    return $"static_cast<std::{(signed ? "" : "u")}int{bits}_t>(std::{(signed ? "stoll" : "stoull")}({argument}))";
  }

  [GeneratedRegex(@"^namespace (\w+(?:::\w+)*) \{", RegexOptions.Multiline)]
  private static partial Regex CppNamespace();

  /// <summary>A declaration at the start of a line: a type, a name and its parameters.</summary>
  [GeneratedRegex(@"^[A-Za-z_][^\n(){};=]*[ >&*]([A-Za-z_]\w*)\([^\n{}]*\);", RegexOptions.Multiline)]
  private static partial Regex CppFunction();

}
