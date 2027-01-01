// Option 1: a C shim over MediaDroid's own C++ surface (networks.h), compiled from the pinned files.
#include "../ply_ncnn.h"
#include "mediadroid/networks.h"
#include "mediadroid/shaders.h"
#include <cstdlib>
#include <fstream>
#include <sstream>
struct ply_ncnn_interpolator { std::unique_ptr<mediadroyd::Interpolator> net; };
extern "C" int ply_ncnn_gpu_ready(void) { return mediadroyd::gpuReady() ? 1 : 0; }
extern "C" ply_ncnn_interpolator* ply_ncnn_open_rife(const char* dir, int gpu) {
    if (const char* warp = std::getenv("PLY_WARP_SHADER")) {
        std::ifstream in(warp); std::stringstream text; text << in.rdbuf(); mediadroyd::shaders["warp"] = text.str();
    }
    auto net = mediadroyd::openRife(mediadroyd::fileLoader(dir), gpu != 0);
    if (!net) return nullptr;
    return new ply_ncnn_interpolator{std::move(net)};
}
extern "C" int ply_ncnn_between(ply_ncnn_interpolator* it, const unsigned char* a, const unsigned char* b, int w, int h,
                                float t, unsigned char* rgb) {
    return it ? it->net->between(a, b, w, h, t, rgb) : -1;
}
extern "C" void ply_ncnn_close(ply_ncnn_interpolator* it) { delete it; }
