Original PE and COFF fixture inputs (LGPL-3.0-or-later).
Clang compiles the C sources during acceptance. LLVM's linker produces the
images and llvm-readobj reports their tables. The corrupt files are handmade.
The first names a PE signature beyond EOF. The second sets SizeOfBlock to zero
in its base relocation directory.

9345b0d5c6289ed699c8a4592c9c666d6d124bb751e59cc3a2bdf88535ef2e91  src/calls.c
b72134aacbf73bb63d08b1a7646b755a72623907c033af9c888fd2cb383a4f71  src/exports.def
c5c563ab3f612832822820985da500d50579c9922ce0558c0180bee241070501  src/imports.c
28136cf823ec50a1c138721d13234347c7690333d3939898834e38b9bf4d970b  src/kernel32-x64.def
04d6ee8903fe4fb1644128c144f00fd032ce72ece8fe0756890ed77b4b803831  src/kernel32-x86.def
c885dec6853cb94e5fe50e189b34caa91fd834128f1cb91fda5fb77309eac443  src/leaf.c
3b1eed839b04f84d98c44169451546195d75920fd051bebd7b1ad63d51279177  src/ordinal-x64.def
4939998c3d319600156f54bbfad8d5a4f1e6fbfd8eb53d5ce85f789957ce48a9  src/ordinal-x86.def
c636ac9da865489a4c222faf5c03238c186ac83cea8bd090573980126056707a  corrupt/out-of-file-signature.exe
0efaed147c9e2157099b3e32d3c4b672b74253027d551e6a5daf55993bb56385  corrupt/zero-size-base-relocation.exe
