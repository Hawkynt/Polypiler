using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Polypiler.Tooling.Cipher;

namespace Polypiler.Tooling.Corpus;

public static partial class CSharpCorpusDriver {

  private static IReadOnlyList<string> WriteJvm(string folder, CSharpCorpusSource source) {
    // The package of the program is its folder, as the launcher wants it.
    var program = Path.Combine("corpus", "Driver.java");
    WriteText(folder, program, Jvm(source));
    var jar = Directory.EnumerateFiles(Path.Combine(folder, Sources), "*.jar").Single();
    return [KatJvm.Executable(Environment.GetEnvironmentVariable(KatJvm.HomeVariable)), Path.Combine(folder, program), jar, Path.Combine(folder, Cases), Path.Combine(folder, Results)];
  }

  /// <summary>
  /// The Java program (#3116), one file the launcher of the JDK compiles and runs. It has a package of its
  /// own and finds the translated class by its name, that of the jar: the class is in the unnamed package,
  /// where <c>String</c> would hide that of Java. Every class of the jar is loaded and every method looked
  /// up before the first call. What the translation throws is a rejection, but for an error of the JVM, a
  /// null reference and a failed cast, which say that the program is wrong.
  /// </summary>
  /// <param name="source">The class and its methods.</param>
  public static string Jvm(CSharpCorpusSource source) {
    ArgumentNullException.ThrowIfNull(source);
    var calls = source.Methods.Select(method => (method.Name, Text: JvmResult(method.Returns, $"invoke({string.Join(", ", method.Parameters.Select((parameter, index) => JvmArgument(parameter, $"part[{index + 1}]")).Prepend("part[0]"))})")));
    return $$"""
      package corpus;

      import java.io.IOException;
      import java.io.Writer;
      import java.lang.reflect.InvocationTargetException;
      import java.lang.reflect.Method;
      import java.net.URL;
      import java.net.URLClassLoader;
      import java.nio.file.Files;
      import java.nio.file.Path;
      import java.util.HashMap;
      import java.util.HexFormat;
      import java.util.List;
      import java.util.Map;
      import java.util.jar.JarFile;

      public final class Driver {
        private static final Map<String, Method> methods = new HashMap<>();

        public static void main(String[] arguments) throws IOException {
          try {
            load(Path.of(arguments[0]), List.of({{string.Join(", ", source.Methods.Select(method => $"\"{method.Name}\""))}}));
          } catch (Throwable problem) {
            System.err.println("kat: " + line(problem instanceof ExceptionInInitializerError && problem.getCause() != null ? problem.getCause() : problem));
            System.exit(1);
          }

          try (Writer results = Files.newBufferedWriter(Path.of(arguments[2]))) {
            for (String line : Files.readAllLines(Path.of(arguments[1]))) {
              results.write(result(line.split(" ")) + "\n");
              results.flush();
            }
          }
        }

        /** Loads, verifies and initializes every class of the jar and finds the methods. */
        private static void load(Path jar, List<String> names) throws Exception {
          URLClassLoader loader = new URLClassLoader(new URL[] {jar.toUri().toURL()});
          try (JarFile file = new JarFile(jar.toFile())) {
            for (String name : file.stream().map(entry -> entry.getName()).filter(name -> name.endsWith(".class")).sorted().toList())
              Class.forName(name.substring(0, name.length() - ".class".length()).replace('/', '.'), true, loader);
          }

          Class<?> translation = Class.forName(jar.getFileName().toString().replaceFirst("\\.jar$", ""), true, loader);
          for (Method method : translation.getMethods())
            methods.put(method.getName(), method);
          for (String name : names)
            if (!methods.containsKey(name))
              throw new NoSuchMethodException(translation.getName() + "." + name);
        }

        private static String result(String[] part) {
          try {
            return call(part);
          } catch (InvocationTargetException thrown) {
            Throwable cause = thrown.getCause();
            boolean wrong = cause instanceof Error || cause instanceof NullPointerException || cause instanceof ClassCastException;
            return (wrong ? "? " : "! ") + line(cause);
          } catch (ReflectiveOperationException | RuntimeException problem) {
            return "? " + line(problem);
          }
        }

        private static String line(Throwable problem) {
          return String.join(" ", problem.toString().trim().split("\\s+"));
        }

        /** Calls a method of the translation. Bytes go into a view, which is an array, its first index and its length. */
        private static Object invoke(String name, Object... arguments) throws ReflectiveOperationException {
          Method method = methods.get(name);
          for (int index = 0; index < arguments.length; ++index)
            if (arguments[index] instanceof byte[] data)
              arguments[index] = method.getParameterTypes()[index].getConstructor(byte[].class, int.class, int.class).newInstance(data, 0, data.length);
          return method.invoke(null, arguments);
        }

        private static long signed(String text) {
          return Long.parseLong(text);
        }

        private static long unsigned(String text) {
          return Long.parseUnsignedLong(text);
        }

        private static byte[] bytes(String text) {
          return text.equals("-") ? new byte[0] : HexFormat.of().parseHex(text);
        }

        private static String hexadecimal(byte[] data) {
          return data.length == 0 ? "-" : HexFormat.of().formatHex(data);
        }

        private static String call(String[] part) throws ReflectiveOperationException {
          return switch (part[0]) {
      {{string.Join('\n', calls.Select(call => $"      case \"{call.Name}\" -> {call.Text};"))}}
            default -> throw new NoSuchMethodException(part[0]);
          };
        }
      }

      """.ReplaceLineEndings("\n");
  }

  /// <summary>An argument as the JVM type of its width: <c>ushort</c> is <c>char</c>, any other unsigned type the signed one.</summary>
  private static string JvmArgument(string parameter, string argument) => parameter switch {
    CSharpCorpusSource.Span => $"bytes({argument})",
    "byte" => $"(byte)unsigned({argument})",
    "sbyte" => $"(byte)signed({argument})",
    "ushort" => $"(char)unsigned({argument})",
    "short" => $"(short)signed({argument})",
    "uint" => $"(int)unsigned({argument})",
    "int" => $"(int)signed({argument})",
    "ulong" => $"unsigned({argument})",
    _ => $"signed({argument})"
  };

  /// <summary>The text of a result, with the sign C# gives it.</summary>
  private static string JvmResult(string returns, string call) => returns switch {
    CSharpCorpusSource.Bytes => $"hexadecimal((byte[]){call})",
    "byte" => $"Integer.toString(Byte.toUnsignedInt((byte){call}))",
    "sbyte" => $"Integer.toString((byte){call})",
    "ushort" => $"Integer.toString((char){call})",
    "short" => $"Integer.toString((short){call})",
    "uint" => $"Integer.toUnsignedString((int){call})",
    "int" => $"Integer.toString((int){call})",
    "ulong" => $"Long.toUnsignedString((long){call})",
    _ => $"Long.toString((long){call})"
  };

}
