@EndToEnd @Layer.native
Feature: Toolchain runner for C++

  Scenario: One exported function is executed on a list of input images
    Given the fixture "rotl32.cpp" whose source declares "std::uint32_t rotl32(std::uint32_t x, std::uint8_t n)"
    And the signature "(x: u32 in, n: u8 in) -> u32"
    When ExecuteFunction is called for the export "rotl32" with the input images "0100008001", "7856341208" and "7856341200" in standard cpp20
    Then the outcomes are the images "03000000" and "12785634" and the trap "invalid-shift" with the native name "UndefinedBehaviour"
    And the first two outcomes are identical on gcc and clang in both configurations
    And the driver was started once per compiler and configuration, because the trapping call is the last

  Scenario: A vector file is compared and all vectors pass
    Given the fixture "adler32.cpp" whose source declares "std::uint32_t adler32(std::span<const std::uint8_t> data)"
    And the vector file "adler32.vectors.json" with the signature "(data: seq<u8> in) -> u32" and the input images "00000000", "0100000061" and "0900000057696b697065646961" expecting "01000000", "62006200" and "9803e611"
    When RunVectors is called
    Then the report lists 3 vectors, 3 passed and 0 mismatches

  Scenario: An uncaught exception is a trap line, not a crash
    Given the fixture "throws.cpp" whose source declares "int at(const std::vector<int>& v, std::uint64_t i)"
    And the signature "(v: seq<i32> in, i: u64 in) -> i32"
    When ExecuteFunction is called for the export "at" with the input images "030000000100000002000000030000000200000000000000" and "030000000100000002000000030000000300000000000000" in standard cpp20
    Then the driver prints exactly the lines "03000000" and "!bounds std::out_of_range"
    And the second outcome has the trap class "bounds" and the native name "std::out_of_range"

  Scenario: The signedness of char is taken from the options
    Given the fixture "char_sign.cpp" whose source declares "int widen(char c)"
    When Derive is called and ExecuteFunction is run with the input image "ff", once with CharSigned true and once with CharSigned false
    Then the derived signatures are "(c: i8 in) -> i32" and "(c: u8 in) -> i32"
    And the outcomes are the images "ffffffff" and "ff000000"

  Scenario: A source that does not compile is reported with the shared and the C++ code
    Given the fixture "syntax_error.cpp" whose source declares "std::uint32_t add(std::uint32_t a, std::uint32_t b)"
    When it is compiled in standard cpp20
    Then the outcome is BuildFailed with the diagnostics PLY0030 and PLY1491 for gcc and for clang
    And no executable is produced

  Scenario: A heap overflow is caught by the address sanitizer
    Given the fixture "heap_overflow.cpp" whose source declares "int peek(int i)"
    And the signature "(i: i32 in) -> i32"
    When ExecuteFunction is called for the export "peek" with the input images "03000000" and "04000000" in standard cpp20
    Then the outcomes are the image "28000000" and the trap "bounds" with the native name "MemoryError"

  Scenario: A request that does not fit the declaration is refused before compiling
    Given the fixture "rotl32.cpp" whose source declares "std::uint32_t rotl32(std::uint32_t x, std::uint8_t n)"
    When ExecuteFunction is called for the export "rotl32" with the signature "(x: u32 in, n: u8 in) -> u32" and the input image "010000800102"
    Then the operation fails with diagnostic PLY1495
    And calling it with the signature "(x: u64 in, n: u8 in) -> u32" fails with diagnostic PLY1498
    And no compiler is started in either case
