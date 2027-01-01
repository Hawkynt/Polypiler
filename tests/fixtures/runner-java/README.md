# Java runner fixtures

The fixtures of the Java runner (#713, `Polypiler.Core.Verification/Runners/JavaRunner.cs`). Every
file is written for this repository; nothing is copied.

- `Adler32Fixture.java` with `adler32.vectors.json`: Adler-32 of RFC 1950 on `""`, `"abc"` and
  `"Wikipedia"`. The expected images are written by hand from the RFC's definition (1, 0x024D0127 and
  0x11E60398). `JdkAdler32.java` runs the same vectors on `java.util.zip.Adler32` of the pinned JDK.
  `mismatch.vectors.json` expects 0x11E60399 on purpose.
- `Add.java`, `Div.java`: the exports of the language-independent conformance tests.
- `Wide.java`: one method per row of the signature-derivation table, a record, an enum, an `inout` array
  and a `null` result.
- `Traps.java`: one case per row of the trap table. `Throws.java` throws on odd numbers.
- `BrokenSyntax.java`, `BrokenTypes.java` (`int x = 1L;`), `PatternSwitch.java` (valid at level 21 only):
  compile errors.
- `Spin.java`: never returns. `Exits.java` ends the JVM in its static initialiser, `Chatty.java` prints
  to the protocol channel, `Overloads.java` has two overloads with one parameter.
- `tests/`: a Maven-layout JUnit 5 project with two passing tests and one that fails on purpose.
