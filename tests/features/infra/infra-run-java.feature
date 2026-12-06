@Layer.jvm
Feature: Java toolchain runner

  Scenario Outline: A fixture is compiled under a profile, executed and matches its vectors
    Given the fixture "Adler32Fixture.java" with the export "Adler32Fixture.adler32" taking byte[] and returning int
    And the vector file "adler32.vectors.json" with the inputs "", "abc" and "Wikipedia" as `bytes` images
    When RunVectors compiles it with javac at level <level> and executes it on the JVM
    Then the comparison report lists 3 vectors, 3 equal, 0 mismatches
    And the actual output images are 01000000, 27014d02 and 9803e611

    Examples:
      | level |
      | 17    |
      | 21    |

  Scenario: One static method is executed on a list of argument tuples
    Given the compiled class of "public final class M { public static int div(int a, int b) { return a / b; } }"
    When ExecuteFunction runs "M.div" on the tuples (-7, 2), (-2147483648, -1) and (1, 0)
    Then it returns 3 outcomes in call order
    And the outcomes are fdffffff, 00000080 and the trap line "!divide-by-zero ArithmeticException"

  Scenario: Floating-point results keep their bits
    Given the compiled class of "public final class M { public static float add(float a, float b) { return a + b; } }"
    When ExecuteFunction runs "M.add" on the tuple (0.1f, 0.2f)
    Then the image is 9a99993e

  Scenario: A wrong expectation is reported as a mismatch
    Given the fixture and the vector file "mismatch.vectors.json" expecting 9903e611 for "Wikipedia"
    When RunVectors runs at level 21
    Then it fails with PLY0051 and the case detail PLY2094 naming expected 300286873 and actual 300286872

  Scenario: A language feature above the profile fails at compile time
    Given the fixture "PatternSwitch.java" using a type pattern in a switch
    When Compile runs at level 17
    Then it fails with PLY0030 and PLY2091 carrying "compiler.err.feature.not.supported.in.source.plural"
    And Compile at level 21 succeeds

  Scenario: An endless fixture hits the time limit
    Given the fixture "Spin.java" with the static method "spin()" whose body is "for (;;) {}"
    When ExecuteFunction runs "Spin.spin" on the tuple ()
    Then it fails with the time-limit diagnostic PLY0031 of the sandbox
    And no result is marked verified

  Scenario: JUnit failures are failures
    Given the project "tests" with two passing and one failing JUnit 5 test
    When RunTests runs at level 21
    Then the test report lists 2 passed and 1 failed test with the failing test's display name
