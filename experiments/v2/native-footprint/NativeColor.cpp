// Separately measured DirectWrite verification using an original, runner-only two-layer COLRv0 fixture.
#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <dwrite_2.h>
#include <wrl/client.h>
#include <cstdint>
#include <algorithm>

namespace {
using Microsoft::WRL::ComPtr;
struct ColorObservation {
    std::uint32_t abi;
    std::int32_t status;
    std::uint32_t colrVersion;
    std::uint32_t cpalPresent;
    std::uint32_t glyph;
    std::uint32_t layers;
    std::uint32_t coralPixels;
    std::uint32_t tealPixels;
};
static_assert(sizeof(ColorObservation) == 32);
constexpr int width = 128;
constexpr int height = 128;
inline BYTE channel(float f) noexcept {
    return static_cast<BYTE>(std::clamp(f, 0.0f, 1.0f) * 255.0f + 0.5f);
}
HRESULT probe(ColorObservation& out, wchar_t const* fontPath) noexcept {
    ComPtr<IDWriteFactory2> factory;
    HRESULT hr = DWriteCreateFactory(DWRITE_FACTORY_TYPE_ISOLATED, __uuidof(IDWriteFactory2),
        reinterpret_cast<IUnknown**>(factory.GetAddressOf()));
    if (FAILED(hr)) return hr;
    ComPtr<IDWriteFontFile> file;
    hr = factory->CreateFontFileReference(fontPath, nullptr, file.GetAddressOf());
    if (FAILED(hr)) return hr;
    BOOL supported{};
    DWRITE_FONT_FILE_TYPE fileType{};
    DWRITE_FONT_FACE_TYPE faceType{};
    UINT32 count{};
    hr = file->Analyze(&supported, &fileType, &faceType, &count);
    if (FAILED(hr)) return hr;
    if (!supported || count != 1 || faceType != DWRITE_FONT_FACE_TYPE_TRUETYPE) return E_UNEXPECTED;
    ComPtr<IDWriteFontFace> face;
    IDWriteFontFile* files[]{file.Get()};
    hr = factory->CreateFontFace(faceType, 1, files, 0, DWRITE_FONT_SIMULATIONS_NONE, face.GetAddressOf());
    if (FAILED(hr)) return hr;

    const void* table{};
    UINT32 size{};
    void* ctx{};
    BOOL exists{};
    hr = face->TryGetFontTable(DWRITE_MAKE_OPENTYPE_TAG('C','O','L','R'), &table, &size, &ctx, &exists);
    if (FAILED(hr)) return hr;
    if (!exists) return S_FALSE; // explicit expected negative case, never a successful color result
    if (table && size >= 2) {
        auto const* data = static_cast<unsigned char const*>(table);
        out.colrVersion = static_cast<std::uint32_t>(data[0])*256u + static_cast<std::uint32_t>(data[1]);
    }
    face->ReleaseFontTable(ctx);
    if (out.colrVersion != 0) return E_UNEXPECTED; // do not confuse v1 with the requested v0 path

    table = nullptr; size = 0; ctx = nullptr; exists = FALSE;
    hr = face->TryGetFontTable(DWRITE_MAKE_OPENTYPE_TAG('C','P','A','L'), &table, &size, &ctx, &exists);
    if (FAILED(hr)) return hr;
    if (exists) {
        if (table && size >= 12) out.cpalPresent = 1;
        face->ReleaseFontTable(ctx);
    }
    if (!out.cpalPresent) return E_UNEXPECTED;

    UINT32 codepoint = 0xe1f0;
    UINT16 glyph{};
    hr = face->GetGlyphIndices(&codepoint, 1, &glyph);
    if (FAILED(hr)) return hr;
    if (!glyph) return E_UNEXPECTED;
    out.glyph = glyph;
    FLOAT advance = 80.0f;
    DWRITE_GLYPH_OFFSET offset{};
    DWRITE_GLYPH_RUN run{face.Get(),88.0f,1,&glyph,&advance,&offset,FALSE,0};
    ComPtr<IDWriteColorGlyphRunEnumerator> translated;
    hr = factory->TranslateColorGlyphRun(14.0f, 100.0f, &run, nullptr, DWRITE_MEASURING_MODE_NATURAL,
        nullptr, 0, translated.GetAddressOf());
    if (FAILED(hr)) return hr;
    if (!translated) return E_UNEXPECTED;

    ComPtr<IDWriteGdiInterop> gdi;
    hr = factory->GetGdiInterop(gdi.GetAddressOf());
    if (FAILED(hr)) return hr;
    ComPtr<IDWriteBitmapRenderTarget> target;
    hr = gdi->CreateBitmapRenderTarget(nullptr, width, height, target.GetAddressOf());
    if (FAILED(hr)) return hr;
    hr = target->SetPixelsPerDip(1.0f);
    if (FAILED(hr)) return hr;
    ComPtr<IDWriteRenderingParams> config;
    hr = factory->CreateRenderingParams(config.GetAddressOf());
    if (FAILED(hr)) return hr;
    HDC dc = target->GetMemoryDC();
    RECT canvas{0,0,width,height};
    if (!dc || !FillRect(dc, &canvas, static_cast<HBRUSH>(GetStockObject(WHITE_BRUSH)))) return E_FAIL;
    for (;;) {
        BOOL more{};
        hr = translated->MoveNext(&more);
        if (FAILED(hr)) return hr;
        if (!more) break;
        DWRITE_COLOR_GLYPH_RUN const* layer{};
        hr = translated->GetCurrentRun(&layer);
        if (FAILED(hr)) return hr;
        if (!layer) return E_UNEXPECTED;
        auto const color = layer->runColor;
        const COLORREF rgb = layer->paletteIndex == 0xffff ? RGB(0,0,0) :
            RGB(channel(color.r), channel(color.g), channel(color.b));
        hr = target->DrawGlyphRun(layer->baselineOriginX, layer->baselineOriginY, DWRITE_MEASURING_MODE_NATURAL,
            &layer->glyphRun, config.Get(), rgb, nullptr);
        if (FAILED(hr)) return hr;
        if (++out.layers > 32) return E_UNEXPECTED;
    }
    GdiFlush();
    for (int y=0; y<height; ++y) for (int x=0; x<width; ++x) {
        auto p = GetPixel(dc, x, y);
        if (p == CLR_INVALID) return E_FAIL;
        const int r = GetRValue(p), g = GetGValue(p), b = GetBValue(p);
        if (r-g > 85 && r-b > 75) ++out.coralPixels;
        if (g-r > 65 && b-r > 60) ++out.tealPixels;
    }
    return S_OK;
}
}
extern "C" __declspec(dllexport) std::int32_t __cdecl melos_spike2_colr(
    ColorObservation* out, std::uint32_t bytes, wchar_t const* fontPath) noexcept {
    if (!out || bytes != sizeof(*out) || !fontPath || !*fontPath) return static_cast<std::int32_t>(E_INVALIDARG);
    *out = ColorObservation{1,0,0xffffffffu,0,0,0,0,0};
    out->status = static_cast<std::int32_t>(probe(*out,fontPath));
    return out->status;
}
