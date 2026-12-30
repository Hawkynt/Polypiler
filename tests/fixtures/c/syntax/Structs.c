/* struct, union and enum: tags, bodies, bit-fields, anonymous members and flexible arrays. */
struct Forward;
struct Forward *forward_pointer;
struct List { int value; struct List *next; };
union Number { int i; float f; unsigned char bytes[4]; };
enum Color { Red, Green = 5, Blue, };
enum Color color = Blue;
enum { Anonymous1, Anonymous2 } anonymous_enum;
struct Bits {
  unsigned a : 3;
  unsigned b : 5;
  int : 0;
  signed int c : 2;
  _Bool d : 1;
};
struct Outer {
  struct Inner { int x; } inner;
  union { int as_int; float as_float; };
  struct { int px, py; };
  _Static_assert(1, "inside a struct");
  int count;
  int data[];
};
struct Inner reuse;
struct { int x; } unnamed_object;
typedef union { long l; double d; } Word;
Word word;
const struct List *const list_head = 0;
int sizes = sizeof(struct List) + sizeof(union Number);
