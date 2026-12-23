#pragma once

#include <cmath>
#include <cstring>

namespace dc {

// Sutun-oncelikli (column-major, OpenGL/Metal) 4x4 donusum matrisi.
// Statik dugumlerde 0 carpim; 2D dugumlerde 6 carpimli multiply2D hizli yolu;
// 3D kart flip (rotateX/rotateY) gerektiginde tam 4x4 multiply.
struct Mat4 {
    float m[16] = {
        1, 0, 0, 0,
        0, 1, 0, 0,
        0, 0, 1, 0,
        0, 0, 0, 1
    };

    static Mat4 identity() { return Mat4{}; }

    // 2D afin carpim (yalniz 6 float carpimi; z=0 ve rotX=rotY=0 iken).
    static void multiply2D(const Mat4& a, const Mat4& b, Mat4& out) {
        out.m[0]  = a.m[0] * b.m[0] + a.m[4] * b.m[1];
        out.m[1]  = a.m[1] * b.m[0] + a.m[5] * b.m[1];
        out.m[2]  = 0.f;
        out.m[3]  = 0.f;

        out.m[4]  = a.m[0] * b.m[4] + a.m[4] * b.m[5];
        out.m[5]  = a.m[1] * b.m[4] + a.m[5] * b.m[5];
        out.m[6]  = 0.f;
        out.m[7]  = 0.f;

        out.m[8]  = 0.f;
        out.m[9]  = 0.f;
        out.m[10] = 1.f;
        out.m[11] = 0.f;

        out.m[12] = a.m[0] * b.m[12] + a.m[4] * b.m[13] + a.m[12];
        out.m[13] = a.m[1] * b.m[12] + a.m[5] * b.m[13] + a.m[13];
        out.m[14] = a.m[14] + b.m[14];
        out.m[15] = 1.f;
    }

    // Tam 4x4 carpim (3D rotasyon / perspektif).
    static void multiply(const Mat4& a, const Mat4& b, Mat4& out) {
        Mat4 r{};
        for (int col = 0; col < 4; col++) {
            const float b0 = b.m[col * 4 + 0];
            const float b1 = b.m[col * 4 + 1];
            const float b2 = b.m[col * 4 + 2];
            const float b3 = b.m[col * 4 + 3];
            r.m[col * 4 + 0] = a.m[0] * b0 + a.m[4] * b1 + a.m[8]  * b2 + a.m[12] * b3;
            r.m[col * 4 + 1] = a.m[1] * b0 + a.m[5] * b1 + a.m[9]  * b2 + a.m[13] * b3;
            r.m[col * 4 + 2] = a.m[2] * b0 + a.m[6] * b1 + a.m[10] * b2 + a.m[14] * b3;
            r.m[col * 4 + 3] = a.m[3] * b0 + a.m[7] * b1 + a.m[11] * b2 + a.m[15] * b3;
        }
        out = r;
    }

    // Element lokal kutusu [0..w, 0..h] icinde bir alt-quad'i (x,y,w,h) dunya matrisine carpar.
    // Model = parentWorld * Translate(x,y) * Scale(w,h) (yalniz 6 carpim, 2D ve 3D'de gecerli).
    static void subQuad(const Mat4& parentWorld, float x, float y, float w, float h, Mat4& out) {
        out.m[0]  = parentWorld.m[0] * w;
        out.m[1]  = parentWorld.m[1] * w;
        out.m[2]  = parentWorld.m[2] * w;
        out.m[3]  = parentWorld.m[3] * w;

        out.m[4]  = parentWorld.m[4] * h;
        out.m[5]  = parentWorld.m[5] * h;
        out.m[6]  = parentWorld.m[6] * h;
        out.m[7]  = parentWorld.m[7] * h;

        out.m[8]  = parentWorld.m[8];
        out.m[9]  = parentWorld.m[9];
        out.m[10] = parentWorld.m[10];
        out.m[11] = parentWorld.m[11];

        out.m[12] = parentWorld.m[0] * x + parentWorld.m[4] * y + parentWorld.m[12];
        out.m[13] = parentWorld.m[1] * x + parentWorld.m[5] * y + parentWorld.m[13];
        out.m[14] = parentWorld.m[2] * x + parentWorld.m[6] * y + parentWorld.m[14];
        out.m[15] = parentWorld.m[3] * x + parentWorld.m[7] * y + parentWorld.m[15];
    }

    // Sol-ust (0,0), y-asagi ekran ortografik projeksiyonu (NDC: x [-1..1], y [1..-1]).
    static Mat4 orthoTopLeft(float w, float h) {
        Mat4 r{};
        std::memset(r.m, 0, sizeof(r.m));
        r.m[0]  = (w > 0.f) ? (2.f / w) : 0.f;
        r.m[5]  = (h > 0.f) ? (-2.f / h) : 0.f;
        r.m[10] = -1.f;
        r.m[12] = -1.f;
        r.m[13] = 1.f;
        r.m[15] = 1.f;
        return r;
    }

    void transformPoint2D(float x, float y, float& outX, float& outY) const {
        outX = m[0] * x + m[4] * y + m[12];
        outY = m[1] * x + m[5] * y + m[13];
    }

    // 2D afin ters matris (hit-test icin; tekil matriste false doner).
    bool inversePoint2D(float wx, float wy, float& outLx, float& outLy) const {
        float a = m[0], b = m[4], c = m[1], d = m[5];
        float det = a * d - b * c;
        if (std::fabs(det) < 1e-8f) return false;
        float invDet = 1.f / det;
        float dx = wx - m[12];
        float dy = wy - m[13];
        outLx = (d * dx - b * dy) * invDet;
        outLy = (-c * dx + a * dy) * invDet;
        return true;
    }
};

} // namespace dc
