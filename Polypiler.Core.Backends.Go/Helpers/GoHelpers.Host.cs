namespace Polypiler.Core.Backends.Go;

/// <content>
/// The helpers of the process, the clock and random numbers of the host (#3059). Text the process is given may
/// hold any bytes, where every Go string of a package holds valid UTF-8: what is none becomes U+FFFD.
/// </content>
internal static partial class GoHelpers {

  /// <summary>The name of the helper of the arguments after the program, a new list.</summary>
  public const string HostArguments = "plyArguments";

  /// <summary>The name of the helper that writes a string to a standard stream as a byte per character (#3977), which panics above 255.</summary>
  public const string HostWriteBytes = "plyWriteBytes";

  /// <summary>The name of the helper of a variable of the environment, <c>nil</c> where it is not set.</summary>
  public const string HostEnvironment = "plyEnvironment";

  /// <summary>The name of the helper of a variable whose name may be <c>nil</c>, as its value then is; it calls <see cref="HostEnvironment"/>.</summary>
  public const string HostEnvironmentOf = "plyEnvironmentOf";

  /// <summary>The name of the helper of the platform, one of <see cref="IR.IrHostOperations.Platforms"/>.</summary>
  public const string HostPlatform = "plyPlatform";

  /// <summary>The name of the helper of the full path of the program that runs.</summary>
  public const string HostProgram = "plyProgram";

  /// <summary>The name of the helper of a random number in [0, 1) before Go 1.22: 53 bits of the secure source, since the global one of <c>math/rand</c> starts with a fixed seed before Go 1.20.</summary>
  public const string HostRandom = "plyRandom";

  /// <summary>The name of the helper of a new array of secure random bytes, which panics for a negative count.</summary>
  public const string HostSecureBytes = "plySecureBytes";

  /// <summary>The name of the helper of the seconds east of UTC at an instant.</summary>
  public const string HostOffset = "plyLocalOffset";

  /// <summary>The name of the helper of the abbreviation of the zone at an instant.</summary>
  public const string HostAbbreviation = "plyLocalAbbreviation";

  /// <summary>The text of a helper of the host, or <see langword="null"/> for another name.</summary>
  private static string? HostText(string name) => name switch {
    HostArguments => """
      func plyArguments() *[]string {
      	a := make([]string, 0, len(os.Args))
      	for _, s := range os.Args[1:] {
      		a = append(a, strings.ToValidUTF8(s, "\uFFFD"))
      	}
      	return &a
      }
      """,
    HostWriteBytes => """
      func plyWriteBytes(f *os.File, s string) {
      	b := make([]byte, 0, len(s))
      	for _, r := range s {
      		if r > 255 {
      			panic("codec can't encode a character above 255")
      		}
      		b = append(b, byte(r))
      	}
      	f.Write(b)
      }
      """,
    HostEnvironment => """
      func plyEnvironment(name string) *string {
      	s, ok := os.LookupEnv(name)
      	if !ok {
      		return nil
      	}
      	s = strings.ToValidUTF8(s, "\uFFFD")
      	return &s
      }
      """,
    HostEnvironmentOf => Body(name, "name *string", "*string", ["if name == nil {", "\treturn nil", "}", $"return {HostEnvironment}(*name)"]),
    HostPlatform => """
      func plyPlatform() string {
      	switch runtime.GOOS {
      	case "linux", "windows", "darwin":
      		return runtime.GOOS
      	}
      	return "other"
      }
      """,
    HostProgram => """
      func plyProgram() string {
      	path, err := os.Executable()
      	if err != nil {
      		panic(err)
      	}
      	return strings.ToValidUTF8(path, "\uFFFD")
      }
      """,
    HostRandom => """
      func plyRandom() float64 {
      	b := make([]uint8, 8)
      	if _, err := rand.Read(b); err != nil {
      		panic(err)
      	}
      	return float64(binary.LittleEndian.Uint64(b)>>11) / (1 << 53)
      }
      """,
    HostSecureBytes => $$"""
      func plySecureBytes(n int32) []uint8 {
      	if n < 0 {
      		panic("{{Overflow}}")
      	}
      	b := make([]uint8, n)
      	if _, err := rand.Read(b); err != nil {
      		panic(err)
      	}
      	return b
      }
      """,
    HostOffset => """
      func plyLocalOffset(t int64) int64 {
      	_, seconds := time.Unix(0, t).Zone()
      	return int64(seconds)
      }
      """,
    HostAbbreviation => """
      func plyLocalAbbreviation(t int64) string {
      	name, _ := time.Unix(0, t).Zone()
      	return name
      }
      """,
    _ => null
  };

}
