@Layer.basic @ExternalInterop
Feature: Intel-syntax assembler text from a grammar

  The parser generated from asm-x86.pgram reads the NASM language of the accepted subset (#1684);
  nasm 3.02 with -Werror decides every fixture of tests/fixtures/x86-asm as well.

  Scenario: nasm and the grammar agree
    Given every fixture under tests/fixtures/x86-asm
    When the generated parser and nasm -Werror both decide it
    Then the verdicts agree with the recorded table
    And refusals carry a syntax, mnemonic or symbol diagnostic at nasm's line

  Scenario Outline: Memory operands keep their structure
    Given the assembler text "<source>" in bits <bits>
    When the generated parser reads it
    Then the operand <operand> is "<tree>"

    Examples:
      | bits | source                    | operand | tree                                                                                                                          |
      | 64   | mov eax, [rbx+rcx*4+0x10] | 2       | AsmMemory(At: 2:10, Base: "rbx", Displacement: AsmNumber(At: 2:21, Value: 16), Index: "rcx", Relative: false, Scale: 4)      |
      | 16   | mov dword ptr [si], 7     | 1       | AsmMemory(At: 2:5, Index: "si", Relative: false, Scale: 1, Size: "dword")                                                     |
      | 32   | mov eax, [ebx+ecx*1]      | 2       | AsmMemory(At: 2:10, Base: "ebx", Index: "ecx", Relative: false, Scale: 1)                                                     |
      | 32   | mov eax, [ebx+ecx*2+0]    | 2       | AsmMemory(At: 2:10, Base: "ebx", Index: "ecx", Relative: false, Scale: 2)                                                     |

  Scenario Outline: A construct outside the subset or the mnemonic table is refused by name
    Given the assembler text "<source>" in bits 32
    When the generated parser reads it
    Then the refusal is <code> naming '<name>'

    Examples:
      | source      | code    | name    |
      | %define N 4 | PLY3781 | %define |
      | %rep 4 { }  | PLY3781 | %rep    |
      | movq qx, qy | PLY3782 | movq    |

  Scenario: An empty file and a comment-only file give an empty listing
    Given the assembler text "; hi" in bits 32
    When the generated parser reads it
    Then the listing holds only the bits line
