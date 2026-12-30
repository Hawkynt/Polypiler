/* The C surface every prototype exports to the Rust adapter: one interpolator over ncnn. */
#ifndef PLY_NCNN_H
#define PLY_NCNN_H
#ifdef __cplusplus
extern "C" {
#endif
#define PLY_EXPORT __attribute__((visibility("default")))
typedef struct ply_ncnn_interpolator ply_ncnn_interpolator;
/* 1 when ncnn found a Vulkan device it can use. */
PLY_EXPORT int ply_ncnn_gpu_ready(void);
/* RIFE from <dir>/flownet.param and .bin; null when it does not load. */
PLY_EXPORT ply_ncnn_interpolator* ply_ncnn_open_rife(const char* dir, int gpu);
/* The in-between of two RGBA frames (w x h) at [time] as RGB bytes into [rgb]; 0 on success. */
PLY_EXPORT int ply_ncnn_between(ply_ncnn_interpolator* it, const unsigned char* first, const unsigned char* second, int w, int h,
                     float time, unsigned char* rgb);
PLY_EXPORT void ply_ncnn_close(ply_ncnn_interpolator* it);
#ifdef __cplusplus
}
#endif
#endif
