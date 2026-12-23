// Option 2: a C shim directly over ncnn's public C++ API; the interpolation pipeline (frames in 0..1,
// zero padding to a multiple of 128, the time as a plane, rounding back to bytes) and the rife.Warp
// layer are restated here. No MediaDroid file is compiled. The warp samples as rife-ncnn-vulkan's
// rife.Warp does (MIT, Copyright (c) 2020 nihui), the CPU path only.
#include "../ply_ncnn.h"
#include <algorithm>
#include <cmath>
#include <net.h>
#include <gpu.h>
#include <layer.h>
namespace {
class Warp : public ncnn::Layer {
public:
    Warp() { one_blob_only = false; support_inplace = false; }
    int forward(const std::vector<ncnn::Mat>& in, std::vector<ncnn::Mat>& out, const ncnn::Option& opt) const override {
        const ncnn::Mat& img = in[0];
        const ncnn::Mat& flow = in[1];
        const int w = img.w, h = img.h;
        ncnn::Mat& top = out[0];
        top.create(w, h, img.c);
        if (top.empty()) return -100;
        #pragma omp parallel for num_threads(opt.num_threads)
        for (int q = 0; q < img.c; q++) {
            const ncnn::Mat src = img.channel(q);
            const float* fx = flow.channel(0);
            const float* fy = flow.channel(1);
            float* dst = top.channel(q);
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++) {
                    const int i = y * w + x;
                    const float sx = x + fx[i], sy = y + fy[i];
                    const int fx0 = (int)std::floor(sx), fy0 = (int)std::floor(sy);
                    const int x0 = std::clamp(fx0, 0, w - 1), y0 = std::clamp(fy0, 0, h - 1);
                    const int x1 = std::clamp(fx0 + 1, 0, w - 1), y1 = std::clamp(fy0 + 1, 0, h - 1);
                    const float a = sx - x0, b = sy - y0;
                    const float t0 = src.row(y0)[x0] * (1 - a) + src.row(y0)[x1] * a;
                    const float b0 = src.row(y1)[x0] * (1 - a) + src.row(y1)[x1] * a;
                    dst[i] = t0 * (1 - b) + b0 * b;
                }
        }
        return 0;
    }
};
ncnn::Layer* makeWarp(void*) { return new Warp(); }
int up(int v, int s) { return (v + s - 1) / s * s; }
}
struct ply_ncnn_interpolator { ncnn::Net net; };
extern "C" int ply_ncnn_gpu_ready(void) { ncnn::create_gpu_instance(); return ncnn::get_gpu_count() > 0; }
extern "C" ply_ncnn_interpolator* ply_ncnn_open_rife(const char* dir, int gpu) {
    auto* it = new ply_ncnn_interpolator();
    it->net.opt.use_vulkan_compute = false; // the CPU floor; the GPU path needs the Vulkan warp shader
    (void)gpu;
    it->net.opt.use_fp16_packed = it->net.opt.use_fp16_storage = it->net.opt.use_fp16_arithmetic = false;
    it->net.opt.use_bf16_storage = false;
    it->net.opt.num_threads = 4;
    it->net.register_custom_layer("rife.Warp", makeWarp);
    std::string base = std::string(dir) + "/flownet";
    if (it->net.load_param((base + ".param").c_str()) || it->net.load_model((base + ".bin").c_str())) { delete it; return nullptr; }
    return it;
}
extern "C" int ply_ncnn_between(ply_ncnn_interpolator* it, const unsigned char* a, const unsigned char* b, int w, int h,
                                float t, unsigned char* rgb) {
    const int pw = up(w, 128), ph = up(h, 128);
    const float unit[3] = {1 / 255.f, 1 / 255.f, 1 / 255.f};
    ncnn::Mat in[2];
    const unsigned char* src[2] = {a, b};
    for (int k = 0; k < 2; k++) {
        ncnn::Mat m = ncnn::Mat::from_pixels(src[k], ncnn::Mat::PIXEL_RGBA2RGB, w, h);
        m.substract_mean_normalize(nullptr, unit);
        ncnn::copy_make_border(m, in[k], 0, ph - h, 0, pw - w, ncnn::BORDER_CONSTANT, 0.f);
    }
    ncnn::Mat time(pw, ph, 1);
    time.fill(t);
    ncnn::Extractor ex = it->net.create_extractor();
    ex.input("in0", in[0]); ex.input("in1", in[1]); ex.input("in2", time);
    ncnn::Mat r;
    if (ex.extract("out0", r) != 0) return -2;
    ncnn::Mat cut;
    ncnn::copy_cut_border(r, cut, 0, r.h - h, 0, r.w - w);
    const float half[3] = {-0.5f / 255.f, -0.5f / 255.f, -0.5f / 255.f};
    const float bytes[3] = {255.f, 255.f, 255.f};
    cut.substract_mean_normalize(half, bytes);
    cut.to_pixels(rgb, ncnn::Mat::PIXEL_RGB);
    return 0;
}
extern "C" void ply_ncnn_close(ply_ncnn_interpolator* it) { delete it; }
