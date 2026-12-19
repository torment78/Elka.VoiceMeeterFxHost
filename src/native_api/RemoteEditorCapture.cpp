#include <windows.h>
#include <dwmapi.h>
#include <d3d11.h>
#include <windows.graphics.capture.interop.h>
#include <windows.graphics.directx.direct3d11.interop.h>
#include <winrt/Windows.Foundation.h>
#include <winrt/Windows.Graphics.Capture.h>
#include <winrt/Windows.Graphics.DirectX.Direct3D11.h>
#include <algorithm>
#include <memory>
#include "RemoteEditorH264.h"

// Dedicated remote stream thread only. Never capture a monitor, a desktop DC,
// window titles, external dialogs, or the surface underneath the editor.
namespace
{
using namespace winrt;
using namespace winrt::Windows::Graphics::Capture;
using namespace winrt::Windows::Graphics::DirectX;
using namespace winrt::Windows::Graphics::DirectX::Direct3D11;
using Size = winrt::Windows::Graphics::SizeInt32;
constexpr auto format = DirectXPixelFormat::B8G8R8A8UIntNormalized;

struct Capture
{
    HWND window;
    DWORD process;
    HANDLE identity;
    com_ptr<::ID3D11Device> device;
    com_ptr<::ID3D11DeviceContext> context;
    com_ptr<::ID3D11Texture2D> staging;
    IDirect3DDevice graphics { nullptr };
    GraphicsCaptureItem item { nullptr };
    Direct3D11CaptureFramePool pool { nullptr };
    GraphicsCaptureSession session { nullptr };
    Size size {};
    int width = 0, height = 0;

    Capture(HWND w, DWORD pid, HANDLE token) : window(w), process(pid), identity(token) {}

    bool valid() const
    {
        DWORD owner = 0;
        return identity && GetWindowThreadProcessId(window, &owner) && owner == process &&
            GetPropW(window, L"ElkaFxHost.PluginEditor") == identity && IsWindowVisible(window);
    }

    void start()
    {
        auto factory = get_activation_factory<GraphicsCaptureItem, IGraphicsCaptureItemInterop>();
        check_hresult(factory->CreateForWindow(window, guid_of<GraphicsCaptureItem>(), put_abi(item)));
        size = item.Size();
        check_hresult(D3D11CreateDevice(nullptr, D3D_DRIVER_TYPE_HARDWARE, nullptr, D3D11_CREATE_DEVICE_BGRA_SUPPORT,
            nullptr, 0, D3D11_SDK_VERSION, device.put(), nullptr, context.put()));
        auto dxgi = device.as<IDXGIDevice>();
        check_hresult(CreateDirect3D11DeviceFromDXGIDevice(dxgi.get(), reinterpret_cast<IInspectable**>(put_abi(graphics))));
        pool = Direct3D11CaptureFramePool::CreateFreeThreaded(graphics, format, 2, size);
        session = pool.CreateCaptureSession(item);
        try { session.IsCursorCaptureEnabled(false); } catch (const hresult_error&) {}
        session.StartCapture();
    }

    int read(unsigned char* bytes, int capacity, elka::RemoteEditorH264* encoder = nullptr)
    {
        if (!valid()) return -1;
        if (IsIconic(window)) return -2;
        auto frame = pool.TryGetNextFrame();
        if (!frame) return 0;
        // Prefer the latest surface when a slow send left both pool slots full.
        if (auto newer = pool.TryGetNextFrame()) frame = std::move(newer);
        const auto actual = frame.ContentSize();
        if (actual.Width <= 0 || actual.Height <= 0) return 0;
        if (size.Width != actual.Width || size.Height != actual.Height)
        {
            frame.Close();
            size = actual;
            pool.Recreate(graphics, format, 2, size);
            return 0;
        }
        RECT outer {}, client {};
        POINT origin {};
        if (!GetClientRect(window, &client) || !ClientToScreen(window, &origin) ||
            FAILED(DwmGetWindowAttribute(window, DWMWA_EXTENDED_FRAME_BOUNDS, &outer, sizeof(outer)))) return 0;
        const int x = origin.x - outer.left, y = origin.y - outer.top;
        if (x < 0 || y < 0 || client.right <= 0 || client.bottom <= 0 ||
            x + client.right > size.Width || y + client.bottom > size.Height) return 0;
        if (client.right > 4096 || client.bottom > 4096 || client.right * client.bottom > 8847360 ||
            (!encoder && client.right * client.bottom * 4 > capacity)) return -3;
        auto access = frame.Surface().as<::Windows::Graphics::DirectX::Direct3D11::IDirect3DDxgiInterfaceAccess>();
        com_ptr<::ID3D11Texture2D> source;
        check_hresult(access->GetInterface(__uuidof(::ID3D11Texture2D), source.put_void()));
        const D3D11_BOX crop { UINT(x), UINT(y), 0, UINT(x + client.right), UINT(y + client.bottom), 1 };
        if (encoder)
        {
            width = client.right;
            height = client.bottom;
            return encoder->encode(device.get(), context.get(), source.get(), crop, bytes, capacity);
        }
        if (!staging || width != client.right || height != client.bottom)
        {
            D3D11_TEXTURE2D_DESC desc {};
            desc.Width = width = client.right;
            desc.Height = height = client.bottom;
            desc.MipLevels = desc.ArraySize = desc.SampleDesc.Count = 1;
            desc.Format = DXGI_FORMAT_B8G8R8A8_UNORM;
            desc.Usage = D3D11_USAGE_STAGING;
            desc.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
            staging = nullptr;
            check_hresult(device->CreateTexture2D(&desc, nullptr, staging.put()));
        }
        context->CopySubresourceRegion(staging.get(), 0, 0, 0, 0, source.get(), 0, &crop);
        D3D11_MAPPED_SUBRESOURCE mapped {};
        check_hresult(context->Map(staging.get(), 0, D3D11_MAP_READ, 0, &mapped));
        for (int row = 0; row < height; ++row)
            std::memcpy(bytes + row * width * 4, static_cast<const unsigned char*>(mapped.pData) + row * mapped.RowPitch, width * 4);
        context->Unmap(staging.get(), 0);
        return 1;
    }

    ~Capture()
    {
        try { if (session) session.Close(); if (pool) pool.Close(); } catch (...) {}
    }
};
}

extern "C" __declspec(dllexport) int __cdecl ElkaFx_CaptureSupported() noexcept
{
    try { return GraphicsCaptureSession::IsSupported() ? 1 : 0; }
    catch (...) { return 0; }
}

extern "C" __declspec(dllexport) Capture* __cdecl ElkaFx_OpenEditorCapture(HWND window, DWORD pid, HANDLE token) noexcept
{
    try
    {
        auto c = std::make_unique<Capture>(window, pid, token);
        if (!c->valid()) return nullptr;
        c->start();
        return c.release();
    }
    catch (...) { return nullptr; }
}

extern "C" __declspec(dllexport) int __cdecl ElkaFx_ReadEditorFrame(Capture* c, unsigned char* bytes, int capacity, int* w, int* h) noexcept
{
    try
    {
        const auto status = c->read(bytes, capacity);
        *w = c->width;
        *h = c->height;
        return status;
    }
    catch (...) { return -1; }
}

extern "C" __declspec(dllexport) void __cdecl ElkaFx_CloseEditorCapture(Capture* c) noexcept { delete c; }

extern "C" __declspec(dllexport) int __cdecl ElkaFx_ReadEditorH264(Capture* c, elka::RemoteEditorH264* encoder,
    unsigned char* bytes, int capacity, int* w, int* h) noexcept
{
    if (!c || !encoder || !bytes || capacity <= 0 || !w || !h) return -1;
    try
    {
        const auto status = c->read(bytes, capacity, encoder);
        *w = c->width;
        *h = c->height;
        return status;
    }
    catch (const winrt::hresult_error& e) { return e.code().value; }
    catch (...) { return -1; }
}
