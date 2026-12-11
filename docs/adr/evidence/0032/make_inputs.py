"""Writes the prototype's inputs: a synthetic network shaped like RIFE 4.x as rife-ncnn-vulkan runs it
(inputs in0, in1, in2 = the time plane; output out0; a rife.Warp custom layer per frame) with weights
from a fixed linear congruential generator, and a synthetic frame pair (PPM). No upstream weights or
frames are used: their clearance is pending (#285)."""
import struct, sys, os
root = sys.argv[1]
state = 12345
def rnd():
    global state
    state = (state * 1103515245 + 12345) & 0x7fffffff
    return state / 0x7fffffff * 2 - 1
def conv(out_c, in_c, k, scale):
    w = [rnd() * scale for _ in range(out_c * in_c * k * k)]
    b = [rnd() * scale for _ in range(out_c)]
    return w, b
c1w, c1b = conv(8, 7, 3, 0.3)
c2w, c2b = conv(5, 8, 3, 0.4)
layers = [
 ("Input", "in0", [], ["in0"], ""),
 ("Input", "in1", [], ["in1"], ""),
 ("Input", "in2", [], ["in2"], ""),
 ("Split", "sp0", ["in0"], ["in0_a", "in0_b"], ""),
 ("Split", "sp1", ["in1"], ["in1_a", "in1_b"], ""),
 ("Concat", "cat", ["in0_a", "in1_a", "in2"], ["cat0"], "0=0"),
 ("Convolution", "conv1", ["cat0"], ["c1"], f"0=8 1=3 4=1 5=1 6={len(c1w)} 9=1"),
 ("Convolution", "conv2", ["c1"], ["fm"], f"0=5 1=3 4=1 5=1 6={len(c2w)}"),
 ("Slice", "sl0", ["fm"], ["flow4", "mask"], "-23300=2,4,-233"),
 ("Slice", "sl1", ["flow4"], ["f0", "f1"], "-23300=2,2,-233"),
 ("rife.Warp", "warp0", ["in0_b", "f0"], ["w0"], ""),
 ("rife.Warp", "warp1", ["in1_b", "f1"], ["w1"], ""),
 ("Sigmoid", "sig", ["mask"], ["m"], ""),
 ("Split", "spm", ["m"], ["m_a", "m_b", "m_c"], ""),
 ("Concat", "cat3", ["m_a", "m_b", "m_c"], ["m3"], "0=0"),
 ("Split", "spw1", ["w1"], ["w1_a", "w1_b"], ""),
 ("BinaryOp", "sub", ["w0", "w1_a"], ["d"], "0=1"),
 ("BinaryOp", "mul", ["d", "m3"], ["dm"], "0=2"),
 ("BinaryOp", "add", ["dm", "w1_b"], ["out0"], "0=0"),
]
blobs = set()
for l in layers: blobs.update(l[3])
with open(os.path.join(root, "model", "flownet.param"), "w", newline="\n") as f:
    f.write("7767517\n%d %d\n" % (len(layers), len(blobs)))
    for t, n, b, o, p in layers:
        f.write(" ".join([t.ljust(16), n.ljust(8), str(len(b)), str(len(o))] + b + o + ([p] if p else [])) + "\n")
with open(os.path.join(root, "model", "flownet.bin"), "wb") as f:
    for w, b in ((c1w, c1b), (c2w, c2b)):
        f.write(struct.pack("<I", 0)); f.write(struct.pack("<%df" % len(w), *w)); f.write(struct.pack("<%df" % len(b), *b))
W, H = 200, 120
def frame(shift):
    px = bytearray()
    for y in range(H):
        for x in range(W):
            dx, dy = x - (70 + shift), y - 60
            inside = dx * dx + dy * dy < 30 * 30
            r = 230 if inside else (x * 255 // W)
            g = 40 if inside else (y * 255 // H)
            b = 60 if inside else ((x + y) * 3) % 256
            px += bytes((r, g, b))
    return bytes(px)
for i, s in ((0, 0), (1, 12)):
    with open(os.path.join(root, "frames", f"frame{i}.ppm"), "wb") as f:
        f.write(b"P6\n%d %d\n255\n" % (W, H)); f.write(frame(s))
