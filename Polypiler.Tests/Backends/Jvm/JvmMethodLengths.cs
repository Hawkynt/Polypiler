using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Polypiler.Core.Backends.Jvm;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Backends.Jvm;

/// <summary>The methods of an emitted class as the JDK lists them, on every JDK from 9 on.</summary>
internal static partial class JvmMethodLengths {

  [GeneratedRegex(@"([\w$]+)\([^)]*\)[^\n]*;\s+descriptor: (\S+)\s+Code:\s+((?:\d+: [^\n]*\s*)+)")]
  private static partial Regex Method();

  [GeneratedRegex(@"^\s*(\d+): ", RegexOptions.Multiline)]
  private static partial Regex Offset();

  /// <summary>Name and descriptor of each method of the module's class, with the bytes of its code.</summary>
  /// <param name="module">A module whose methods end in an instruction of one byte, such as a return, and hold no switch.</param>
  public static Dictionary<string, int> Of(IrModule module) {
    var listing = JvmTestRunner.RunHarness(JvmEmitter.Emit(module, null, new JvmEmitOptions { PackageFormat = JvmPackageFormat.Class }), $$"""
      public class Harness {
        public static void main(String[] args) {
          java.util.spi.ToolProvider.findFirst("javap").get().run(System.out, System.err, "-p", "-s", "-c", "-cp", System.getProperty("java.class.path"), "{{module.Name}}");
        }
      }
      """);
    return Method().Matches(listing).ToDictionary(
      method => (method.Groups[1].Value == module.Name ? "<init>" : method.Groups[1].Value) + method.Groups[2].Value,
      method => int.Parse(Offset().Matches(method.Groups[3].Value)[^1].Groups[1].Value, CultureInfo.InvariantCulture) + 1);
  }

}
