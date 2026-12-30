/* The typedef-name rule: a name a typedef declares is a type until a declaration hides it. */
typedef int T;
T *p;
typedef T *TP, TA[4];
typedef int (*Callback)(T);
TP q;
TA r;
Callback cb;
typedef struct Node { struct Node *next; T value; } Node;
Node head;
void scopes(void) {
  T local = 1;
  T *pointer = &local;
  unsigned T;
  T = 2;
  {
    int x = T * 3;
    (void)x;
  }
  (void)pointer;
}
void parameter(int T) {
  int y = T * 2;
  (void)y;
}
void prototype_scope(T a, T *b);
void enum_constant(void) {
  enum { T = 4 };
  int z = T * 2;
  (void)z;
}
void again(void) {
  T after = sizeof(T);
  (void)after;
}
struct S { T T; int member; };
void label(void) {
T:
  goto T;
}
