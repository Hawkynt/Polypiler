using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Polypiler.Core.Verification.Images;

namespace Polypiler.Core.Verification.Runners;

/// <summary>
/// Generates <c>polypiler_driver.cpp</c>, the program that calls one C++ function on input images
/// (#412). It includes the sources, so that a function of internal linkage is reachable, and is the
/// only translation unit of a build; a <c>main</c> of the sources is renamed and still runs when the
/// program is started without <see cref="DriverSwitch"/>. With the switch it reads one input image
/// per line of the file named next, in hexadecimal, skipping as many lines as the third argument
/// says; decodes the arguments by the signature into the declared types (little-endian, as
/// <see cref="ImageCodec"/> writes them); calls the function directly inside <c>try</c>; and prints
/// one line per call, flushed: the output image (the result, then every <c>inout</c> and <c>out</c>
/// argument after the call) or the trap line of <see cref="CppTrapTable.Exceptions"/>. Before the
/// first call it prints <see cref="ReadyLine"/> on standard error: a driver that dies without it died
/// before any call. A line it cannot read ends it with <see cref="ProtocolExitCode"/>.
/// </summary>
public static partial class CppDriverGenerator {

  /// <summary>The file name of the driver.</summary>
  public const string FileName = "polypiler_driver.cpp";

  /// <summary>The first argument that makes the program the driver.</summary>
  public const string DriverSwitch = "--polypiler-driver";

  /// <summary>What the driver prints on standard error once it is about to read its first line.</summary>
  public const string ReadyLine = "polypiler-driver: ready";

  /// <summary>The exit code of a driver that cannot read an input line, or an argument that does not decode.</summary>
  public const int ProtocolExitCode = 97;

  /// <summary>Whether a source defines <c>main</c>.</summary>
  /// <param name="source">The source.</param>
  /// <returns>Whether it does.</returns>
  public static bool DefinesMain(string source) => MainDefinition().IsMatch(source ?? throw new ArgumentNullException(nameof(source)));

  /// <summary>The source of the driver.</summary>
  /// <param name="sources">The sources' names relative to the unit, in the order they are included.</param>
  /// <param name="declaration">The export's declaration.</param>
  /// <param name="signature">The images it takes and gives; it fits the declaration (<see cref="CppSignatureReader.Check"/>).</param>
  /// <param name="hasMain">Whether a source defines <c>main</c>.</param>
  /// <returns>The source.</returns>
  /// <exception cref="CppSignatureException">The signature does not fit the declaration.</exception>
  public static string Generate(IEnumerable<string> sources, CppDeclaration declaration, CallSignature signature, bool hasMain) {
    ArgumentNullException.ThrowIfNull(sources);
    ArgumentNullException.ThrowIfNull(declaration);
    ArgumentNullException.ThrowIfNull(signature);
    CppSignatureReader.Check(signature, declaration);
    var text = new StringBuilder("#define main polypiler_source_main\n");
    foreach (var source in sources)
      text.Append("#include \"").Append(source).Append("\"\n");

    text.Append("#undef main\n").Append(Support);
    text.Append("static bool polypiler_call(polypiler_reader& r, std::string& out) {\n");
    var arguments = new List<string>();
    for (var index = 0; index < declaration.Parameters.Count; ++index) {
      var type = declaration.Parameters[index].Type;
      var mode = signature.Parameters[index].Mode;
      var name = "a" + index.ToString(CultureInfo.InvariantCulture);
      text.Append("  ").Append(Declare(type, mode, name)).Append('\n');
      arguments.Add(name);
    }

    text.Append("  if (!r.ok || r.at != r.n) return false;\n");
    var call = $"::{declaration.Export}({string.Join(", ", arguments)})";
    text.Append("  try {\n");
    if (declaration.Result is { } result) {
      text.Append("    const auto result = ").Append(call).Append(";\n");
      text.Append("    ").Append(Write(result, "result")).Append('\n');
    } else {
      text.Append("    ").Append(call).Append(";\n");
    }

    for (var index = 0; index < declaration.Parameters.Count; ++index)
      if (signature.Parameters[index].Mode != ParameterMode.In)
        text.Append("    ").Append(Write(declaration.Parameters[index].Type, Held(declaration.Parameters[index].Type, arguments[index]))).Append('\n');

    text.Append("    polypiler_hex(out);\n");
    foreach (var row in CppTrapTable.Exceptions)
      foreach (var type in row.Types)
        text.Append("  } catch (const ").Append(type).Append("& e) {\n    out = polypiler_trap(\"").Append(new TrapClass(row.Trap)).Append("\", e);\n");

    text.Append("  } catch (const std::exception& e) {\n    out = polypiler_trap(nullptr, e);\n");
    text.Append("  } catch (...) {\n    out = \"!other:").Append(CppTrapTable.UnknownException).Append(' ').Append(CppTrapTable.UnknownException).Append("\";\n  }\n");
    text.Append("  return true;\n}\n\n");
    text.Append(Main.Replace("$PROTOCOL$", ProtocolExitCode.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
      .Replace("$SWITCH$", DriverSwitch, StringComparison.Ordinal)
      .Replace("$READY$", ReadyLine, StringComparison.Ordinal)
      .Replace("$SOURCE_MAIN$", hasMain ? "return polypiler_run_main(&polypiler_source_main, argc, argv);" : "std::fputs(\"the unit has no main\\n\", stderr);\n  return $PROTOCOL$;", StringComparison.Ordinal)
      .Replace("$PROTOCOL$", ProtocolExitCode.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal));
    return text.ToString();
  }

  /// <summary>The declaration of an argument: decoded from the reader, or value-initialized for <c>out</c>; a span or a view gets a store it looks at.</summary>
  private static string Declare(CppType type, ParameterMode mode, string name) {
    var read = mode == ParameterMode.Out;
    return type.Shape switch {
      CppShape.Span => $"std::vector<{type.Element}> {name}_store{(read ? "{}" : $" = polypiler_read_vector<{type.Element}>(r)")}; {type.Value} {name}({name}_store);",
      CppShape.StringView => $"std::string {name}_store{(read ? "{}" : " = polypiler_read_string(r)")}; std::string_view {name}({name}_store);",
      CppShape.Scalar => $"{type.Value} {name}{(read ? "{}" : $" = polypiler_read_scalar<{type.Value}>(r)")};",
      CppShape.Vector => $"{type.Value} {name}{(read ? "{}" : $" = polypiler_read_vector<{type.Element}>(r)")};",
      CppShape.Array => $"{type.Value} {name}{(read ? "{}" : $" = polypiler_read_array<{type.Element}, {type.Count.ToString(CultureInfo.InvariantCulture)}>(r)")};",
      _ => $"{type.Value} {name}{(read ? "{}" : " = polypiler_read_string(r)")};"
    };
  }

  /// <summary>What holds an argument's value after the call: the store of a span or a view, else the argument.</summary>
  private static string Held(CppType type, string name) => type.Shape is CppShape.Span or CppShape.StringView ? name + "_store" : name;

  private static string Write(CppType type, string value) => type.Shape switch {
    CppShape.Scalar => $"polypiler_write_scalar(out, {value});",
    CppShape.String or CppShape.StringView => $"polypiler_write_string(out, {value});",
    _ => $"polypiler_write_sequence(out, {value});"
  };

  private const string Support = """
    #include <cstdint>
    #include <cstdio>
    #include <cstdlib>
    #include <cstring>
    #include <array>
    #include <exception>
    #include <fstream>
    #include <stdexcept>
    #include <string>
    #include <string_view>
    #include <type_traits>
    #include <typeinfo>
    #include <vector>
    #if __cplusplus >= 202002L && __has_include(<span>)
    #include <span>
    #endif
    #if __has_include(<cxxabi.h>)
    #include <cxxabi.h>
    #define POLYPILER_DEMANGLE 1
    #endif

    struct polypiler_reader {
      std::vector<unsigned char> bytes;
      std::size_t n = 0, at = 0;
      bool ok = true;
      bool take(void* target, std::size_t count) {
        if (!ok || n - at < count) { ok = false; return false; }
        if (count != 0) std::memcpy(target, bytes.data() + at, count);
        at += count;
        return true;
      }
    };

    template <class T> inline T polypiler_read_scalar(polypiler_reader& r) {
      T value{};
      if constexpr (std::is_same_v<T, bool>) {
        unsigned char raw = 0;
        r.take(&raw, 1);
        if (raw > 1) r.ok = false;
        value = raw == 1;
      } else {
        r.take(&value, sizeof(T));
      }
      return value;
    }

    inline std::uint32_t polypiler_read_count(polypiler_reader& r, std::size_t width) {
      std::uint32_t count = 0;
      r.take(&count, 4);
      if (r.ok && (std::uint64_t)count * width > r.n - r.at) r.ok = false;
      return r.ok ? count : 0;
    }

    template <class T> inline std::vector<T> polypiler_read_vector(polypiler_reader& r) {
      std::vector<T> values;
      const std::uint32_t count = polypiler_read_count(r, std::is_same_v<T, bool> ? 1 : sizeof(T));
      for (std::uint32_t i = 0; i < count && r.ok; ++i) values.push_back(polypiler_read_scalar<T>(r));
      return values;
    }

    template <class T, std::size_t N> inline std::array<T, N> polypiler_read_array(polypiler_reader& r) {
      std::array<T, N> values{};
      const std::uint32_t count = polypiler_read_count(r, std::is_same_v<T, bool> ? 1 : sizeof(T));
      if (count != N) r.ok = false;
      for (std::size_t i = 0; i < N && r.ok; ++i) values[i] = polypiler_read_scalar<T>(r);
      return values;
    }

    inline std::string polypiler_read_string(polypiler_reader& r) {
      const std::uint32_t count = polypiler_read_count(r, 1);
      std::string value(count, '\0');
      if (count != 0) r.take(value.data(), count);
      return value;
    }

    inline std::string polypiler_image;

    template <class T> inline void polypiler_write_scalar(std::string&, const T& value) {
      if constexpr (std::is_same_v<T, bool>) {
        polypiler_image.push_back(value ? '\1' : '\0');
      } else {
        char raw[sizeof(T)];
        std::memcpy(raw, &value, sizeof(T));
        polypiler_image.append(raw, sizeof(T));
      }
    }

    inline void polypiler_write_count(std::size_t count) {
      const std::uint32_t value = (std::uint32_t)count;
      char raw[4];
      std::memcpy(raw, &value, 4);
      polypiler_image.append(raw, 4);
    }

    template <class S> inline void polypiler_write_sequence(std::string& out, const S& values) {
      polypiler_write_count(values.size());
      for (const auto& value : values) polypiler_write_scalar(out, value);
    }

    inline void polypiler_write_string(std::string&, std::string_view value) {
      polypiler_write_count(value.size());
      polypiler_image.append(value.data(), value.size());
    }

    inline void polypiler_hex(std::string& out) {
      static const char digits[] = "0123456789abcdef";
      out.clear();
      for (unsigned char b : polypiler_image) { out.push_back(digits[b >> 4]); out.push_back(digits[b & 15]); }
    }

    inline std::string polypiler_name(const std::type_info& type) {
    #ifdef POLYPILER_DEMANGLE
      int status = 0;
      char* demangled = abi::__cxa_demangle(type.name(), nullptr, nullptr, &status);
      std::string name = status == 0 && demangled != nullptr ? demangled : type.name();
      std::free(demangled);
    #else
      std::string name = type.name();
      for (const char* prefix : {"class ", "struct "})
        if (name.rfind(prefix, 0) == 0) name.erase(0, std::strlen(prefix));
    #endif
      std::string compact;
      for (char c : name) if (c != ' ') compact.push_back(c);
      return compact;
    }

    inline std::string polypiler_trap(const char* trap, const std::exception& e) {
      const std::string name = polypiler_name(typeid(e));
      return trap != nullptr ? std::string("!") + trap + " " + name : "!other:" + name + " " + name;
    }

    template <class F> inline int polypiler_run_main(F main, int argc, char** argv) {
      if constexpr (std::is_invocable_v<F, int, char**>) return main(argc, argv);
      else return main();
    }


    """;

  private const string Main = """
    inline int polypiler_digit(char c) {
      if (c >= '0' && c <= '9') return c - '0';
      if (c >= 'a' && c <= 'f') return c - 'a' + 10;
      return -1;
    }

    int main(int argc, char** argv) {
      if (argc < 2 || std::strcmp(argv[1], "$SWITCH$") != 0) {
        $SOURCE_MAIN$
      }
      if (argc < 3) return $PROTOCOL$;
      std::ifstream input(argv[2], std::ios::binary);
      const long skip = argc > 3 ? std::atol(argv[3]) : 0;
      std::fputs("$READY$\n", stderr);
      std::fflush(stderr);
      std::string line;
      for (long index = 0; std::getline(input, line); ++index) {
        if (index < skip) continue;
        if (!line.empty() && line.back() == '\r') line.pop_back();
        if (line.size() % 2 != 0) return $PROTOCOL$;
        polypiler_reader r;
        for (std::size_t i = 0; i < line.size(); i += 2) {
          const int high = polypiler_digit(line[i]), low = polypiler_digit(line[i + 1]);
          if (high < 0 || low < 0) return $PROTOCOL$;
          r.bytes.push_back((unsigned char)(high << 4 | low));
        }
        r.n = r.bytes.size();
        polypiler_image.clear();
        std::string out;
        if (!polypiler_call(r, out)) return $PROTOCOL$;
        std::fputs(out.c_str(), stdout);
        std::fputc('\n', stdout);
        std::fflush(stdout);
      }
      return 0;
    }

    """;

  [GeneratedRegex(@"\bint\s+main\s*\(", RegexOptions.CultureInvariant)]
  private static partial Regex MainDefinition();

}
