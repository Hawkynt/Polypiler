; The LLVM IR twin of Structural.cs (#119), written by hand for this repository: the same functions in SSA
; form, a diamond and the loops with phis, so that lli executes them independently of Polypiler. main
; prints one line per case, "<function> <arguments> -> <value>"; Structural.expected.json is that output
; of `lli Structural.ll`. A bool is an i1, a byte an i8; u32 results print with %u, int with %d, long with %lld.

declare i32 @printf(ptr, ...)

define i32 @Pick(i1 %c, i32 %a, i32 %b) {
entry:
  br i1 %c, label %left, label %right
left:
  br label %join
right:
  br label %join
join:
  %r = phi i32 [ %a, %left ], [ %b, %right ]
  ret i32 %r
}

define i32 @Select(i1 %c, i32 %a, i32 %b) {
entry:
  %r = select i1 %c, i32 %a, i32 %b
  ret i32 %r
}

define i32 @Switch(i8 %b) {
entry:
  switch i8 %b, label %other [ i8 0, label %zero
                               i8 7, label %seven
                               i8 255, label %last ]
zero:
  ret i32 1
seven:
  ret i32 2
last:
  ret i32 3
other:
  ret i32 4
}

define i32 @Count(i32 %n) {
entry:
  %done = icmp eq i32 %n, 0
  br i1 %done, label %base, label %step
base:
  ret i32 0
step:
  %state = and i32 %n, 3
  %m = sub i32 %n, 1
  switch i32 %state, label %three [ i32 0, label %s0
                                    i32 1, label %s1
                                    i32 2, label %s2 ]
s0:
  br label %join
s1:
  br label %join
s2:
  br label %join
three:
  br label %join
join:
  %weight = phi i32 [ 3, %s0 ], [ 1, %s1 ], [ 2, %s2 ], [ 5, %three ]
  %inner = call i32 @Count(i32 %m)
  %r = add i32 %weight, %inner
  ret i32 %r
}

define i32 @Swap(i32 %rounds) {
entry:
  br label %head
head:
  ; the phis of one block read the values of the edge taken before any of them is written
  %x = phi i32 [ 1, %entry ], [ %y, %body ]
  %y = phi i32 [ 2, %entry ], [ %x, %body ]
  %i = phi i32 [ 0, %entry ], [ %next, %body ]
  %more = icmp slt i32 %i, %rounds
  br i1 %more, label %body, label %exit
body:
  %next = add i32 %i, 1
  br label %head
exit:
  ret i32 %x
}

define i32 @Outer(i1 %c) {
entry:
  %picked = call i32 @Pick(i1 %c, i32 10, i32 20)
  %not = xor i1 %c, true
  %selected = call i32 @Select(i1 %not, i32 1, i32 2)
  %r = add i32 %picked, %selected
  ret i32 %r
}

define i64 @Loop(i64 %n) {
entry:
  br label %head
head:
  %s = phi i64 [ 0, %entry ], [ %sum, %body ]
  %i = phi i64 [ 0, %entry ], [ %next, %body ]
  %more = icmp slt i64 %i, %n
  br i1 %more, label %body, label %exit
body:
  %square = mul i64 %i, %i
  %sum = add i64 %s, %square
  %next = add i64 %i, 1
  br label %head
exit:
  ret i64 %s
}

@f0 = private constant [23 x i8] c"Pick true 10 20 -> %u\0A\00"
@f1 = private constant [24 x i8] c"Pick false 10 20 -> %u\0A\00"
@f2 = private constant [30 x i8] c"Pick true 0 4294967295 -> %u\0A\00"
@f3 = private constant [25 x i8] c"Select true 10 20 -> %u\0A\00"
@f4 = private constant [26 x i8] c"Select false 10 20 -> %u\0A\00"
@f5 = private constant [33 x i8] c"Select false 0 4294967295 -> %u\0A\00"
@f6 = private constant [16 x i8] c"Switch 0 -> %d\0A\00"
@f7 = private constant [16 x i8] c"Switch 1 -> %d\0A\00"
@f8 = private constant [16 x i8] c"Switch 7 -> %d\0A\00"
@f9 = private constant [18 x i8] c"Switch 254 -> %d\0A\00"
@f10 = private constant [18 x i8] c"Switch 255 -> %d\0A\00"
@f11 = private constant [15 x i8] c"Count 0 -> %u\0A\00"
@f12 = private constant [15 x i8] c"Count 1 -> %u\0A\00"
@f13 = private constant [15 x i8] c"Count 2 -> %u\0A\00"
@f14 = private constant [15 x i8] c"Count 3 -> %u\0A\00"
@f15 = private constant [15 x i8] c"Count 4 -> %u\0A\00"
@f16 = private constant [16 x i8] c"Count 10 -> %u\0A\00"
@f17 = private constant [17 x i8] c"Count 100 -> %u\0A\00"
@f18 = private constant [14 x i8] c"Swap 0 -> %d\0A\00"
@f19 = private constant [14 x i8] c"Swap 1 -> %d\0A\00"
@f20 = private constant [14 x i8] c"Swap 2 -> %d\0A\00"
@f21 = private constant [14 x i8] c"Swap 3 -> %d\0A\00"
@f22 = private constant [18 x i8] c"Outer true -> %u\0A\00"
@f23 = private constant [19 x i8] c"Outer false -> %u\0A\00"
@f24 = private constant [16 x i8] c"Loop 0 -> %lld\0A\00"
@f25 = private constant [16 x i8] c"Loop 1 -> %lld\0A\00"
@f26 = private constant [17 x i8] c"Loop 10 -> %lld\0A\00"
@f27 = private constant [19 x i8] c"Loop 1000 -> %lld\0A\00"

define i32 @main() {
entry:
  %r0 = call i32 @Pick(i1 1, i32 10, i32 20)
  %p0 = call i32 (ptr, ...) @printf(ptr @f0, i32 %r0)
  %r1 = call i32 @Pick(i1 0, i32 10, i32 20)
  %p1 = call i32 (ptr, ...) @printf(ptr @f1, i32 %r1)
  %r2 = call i32 @Pick(i1 1, i32 0, i32 4294967295)
  %p2 = call i32 (ptr, ...) @printf(ptr @f2, i32 %r2)
  %r3 = call i32 @Select(i1 1, i32 10, i32 20)
  %p3 = call i32 (ptr, ...) @printf(ptr @f3, i32 %r3)
  %r4 = call i32 @Select(i1 0, i32 10, i32 20)
  %p4 = call i32 (ptr, ...) @printf(ptr @f4, i32 %r4)
  %r5 = call i32 @Select(i1 0, i32 0, i32 4294967295)
  %p5 = call i32 (ptr, ...) @printf(ptr @f5, i32 %r5)
  %r6 = call i32 @Switch(i8 0)
  %p6 = call i32 (ptr, ...) @printf(ptr @f6, i32 %r6)
  %r7 = call i32 @Switch(i8 1)
  %p7 = call i32 (ptr, ...) @printf(ptr @f7, i32 %r7)
  %r8 = call i32 @Switch(i8 7)
  %p8 = call i32 (ptr, ...) @printf(ptr @f8, i32 %r8)
  %r9 = call i32 @Switch(i8 254)
  %p9 = call i32 (ptr, ...) @printf(ptr @f9, i32 %r9)
  %r10 = call i32 @Switch(i8 255)
  %p10 = call i32 (ptr, ...) @printf(ptr @f10, i32 %r10)
  %r11 = call i32 @Count(i32 0)
  %p11 = call i32 (ptr, ...) @printf(ptr @f11, i32 %r11)
  %r12 = call i32 @Count(i32 1)
  %p12 = call i32 (ptr, ...) @printf(ptr @f12, i32 %r12)
  %r13 = call i32 @Count(i32 2)
  %p13 = call i32 (ptr, ...) @printf(ptr @f13, i32 %r13)
  %r14 = call i32 @Count(i32 3)
  %p14 = call i32 (ptr, ...) @printf(ptr @f14, i32 %r14)
  %r15 = call i32 @Count(i32 4)
  %p15 = call i32 (ptr, ...) @printf(ptr @f15, i32 %r15)
  %r16 = call i32 @Count(i32 10)
  %p16 = call i32 (ptr, ...) @printf(ptr @f16, i32 %r16)
  %r17 = call i32 @Count(i32 100)
  %p17 = call i32 (ptr, ...) @printf(ptr @f17, i32 %r17)
  %r18 = call i32 @Swap(i32 0)
  %p18 = call i32 (ptr, ...) @printf(ptr @f18, i32 %r18)
  %r19 = call i32 @Swap(i32 1)
  %p19 = call i32 (ptr, ...) @printf(ptr @f19, i32 %r19)
  %r20 = call i32 @Swap(i32 2)
  %p20 = call i32 (ptr, ...) @printf(ptr @f20, i32 %r20)
  %r21 = call i32 @Swap(i32 3)
  %p21 = call i32 (ptr, ...) @printf(ptr @f21, i32 %r21)
  %r22 = call i32 @Outer(i1 1)
  %p22 = call i32 (ptr, ...) @printf(ptr @f22, i32 %r22)
  %r23 = call i32 @Outer(i1 0)
  %p23 = call i32 (ptr, ...) @printf(ptr @f23, i32 %r23)
  %r24 = call i64 @Loop(i64 0)
  %p24 = call i32 (ptr, ...) @printf(ptr @f24, i64 %r24)
  %r25 = call i64 @Loop(i64 1)
  %p25 = call i32 (ptr, ...) @printf(ptr @f25, i64 %r25)
  %r26 = call i64 @Loop(i64 10)
  %p26 = call i32 (ptr, ...) @printf(ptr @f26, i64 %r26)
  %r27 = call i64 @Loop(i64 1000)
  %p27 = call i32 (ptr, ...) @printf(ptr @f27, i64 %r27)
  ret i32 0
}
