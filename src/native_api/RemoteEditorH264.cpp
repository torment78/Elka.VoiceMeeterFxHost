#include "RemoteEditorH264.h"
#include <mfapi.h>
#include <mfidl.h>
#include <mferror.h>
#include <mftransform.h>
#include <strmif.h>
#include <codecapi.h>
#include <winrt/base.h>
#include <algorithm>
#include <memory>

namespace
{
using winrt::check_hresult;
using winrt::com_ptr;

struct MediaFoundation
{
    MediaFoundation() { check_hresult(MFStartup(MF_VERSION)); }
    ~MediaFoundation() { MFShutdown(); }
};

struct Devices
{
    IMFActivate** data = nullptr;
    UINT32 count = 0;
    Devices()
    {
        MFT_REGISTER_TYPE_INFO in { MFMediaType_Video, MFVideoFormat_NV12 };
        MFT_REGISTER_TYPE_INFO out { MFMediaType_Video, MFVideoFormat_H264 };
        check_hresult(MFTEnumEx(MFT_CATEGORY_VIDEO_ENCODER, MFT_ENUM_FLAG_HARDWARE | MFT_ENUM_FLAG_SORTANDFILTER,
            &in, &out, &data, &count));
    }
    ~Devices()
    {
        for (UINT32 i = 0; i < count; ++i) data[i]->Release();
        CoTaskMemFree(data);
    }
};

// Use the GPU video processor for RGB -> NV12. Stage only the resulting client
// pixels, so the MFT can run on a different adapter from the captured window.
struct Converter
{
    com_ptr<ID3D11VideoContext> video;
    com_ptr<ID3D11VideoProcessor> processor;
    com_ptr<ID3D11VideoProcessorInputView> input;
    com_ptr<ID3D11VideoProcessorOutputView> output;
    com_ptr<ID3D11Texture2D> rgb, yuv, staging;

    void init(ID3D11Device* device, ID3D11DeviceContext* context, UINT w, UINT h, UINT cw, UINT ch, UINT fps)
    {
        com_ptr<ID3D11VideoDevice> vd;
        check_hresult(device->QueryInterface(IID_PPV_ARGS(vd.put())));
        check_hresult(context->QueryInterface(IID_PPV_ARGS(video.put())));
        D3D11_VIDEO_PROCESSOR_CONTENT_DESC content {};
        content.InputFrameFormat = D3D11_VIDEO_FRAME_FORMAT_PROGRESSIVE;
        content.InputFrameRate = content.OutputFrameRate = { fps, 1 };
        content.InputWidth = w;
        content.InputHeight = h;
        content.OutputWidth = cw;
        content.OutputHeight = ch;
        content.Usage = D3D11_VIDEO_USAGE_PLAYBACK_NORMAL;
        com_ptr<ID3D11VideoProcessorEnumerator> spec;
        check_hresult(vd->CreateVideoProcessorEnumerator(&content, spec.put()));
        check_hresult(vd->CreateVideoProcessor(spec.get(), 0, processor.put()));
        video->VideoProcessorSetStreamFrameFormat(processor.get(), 0, D3D11_VIDEO_FRAME_FORMAT_PROGRESSIVE);
        video->VideoProcessorSetStreamAutoProcessingMode(processor.get(), 0, FALSE);
        D3D11_VIDEO_PROCESSOR_COLOR_SPACE desktop {}, videoRange {};
        desktop.Nominal_Range = D3D11_VIDEO_PROCESSOR_NOMINAL_RANGE_0_255;
        videoRange.Nominal_Range = D3D11_VIDEO_PROCESSOR_NOMINAL_RANGE_16_235;
        video->VideoProcessorSetStreamColorSpace(processor.get(), 0, &desktop);
        video->VideoProcessorSetOutputColorSpace(processor.get(), &videoRange);
        D3D11_TEXTURE2D_DESC desc {};
        desc.MipLevels = desc.ArraySize = desc.SampleDesc.Count = 1;
        desc.Width = w;
        desc.Height = h;
        desc.Format = DXGI_FORMAT_B8G8R8A8_UNORM;
        desc.BindFlags = D3D11_BIND_RENDER_TARGET;
        check_hresult(device->CreateTexture2D(&desc, nullptr, rgb.put()));
        D3D11_VIDEO_PROCESSOR_INPUT_VIEW_DESC iv {};
        iv.ViewDimension = D3D11_VPIV_DIMENSION_TEXTURE2D;
        check_hresult(vd->CreateVideoProcessorInputView(rgb.get(), spec.get(), &iv, input.put()));
        desc.Width = cw;
        desc.Height = ch;
        desc.Format = DXGI_FORMAT_NV12;
        check_hresult(device->CreateTexture2D(&desc, nullptr, yuv.put()));
        D3D11_VIDEO_PROCESSOR_OUTPUT_VIEW_DESC ov {};
        ov.ViewDimension = D3D11_VPOV_DIMENSION_TEXTURE2D;
        check_hresult(vd->CreateVideoProcessorOutputView(yuv.get(), spec.get(), &ov, output.put()));
        desc.BindFlags = 0;
        desc.Usage = D3D11_USAGE_STAGING;
        desc.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
        check_hresult(device->CreateTexture2D(&desc, nullptr, staging.put()));
    }

    com_ptr<IMFSample> convert(ID3D11DeviceContext* ctx, ID3D11Texture2D* source, const D3D11_BOX& crop, UINT cw, UINT ch)
    {
        ctx->CopySubresourceRegion(rgb.get(), 0, 0, 0, 0, source, 0, &crop);
        D3D11_VIDEO_PROCESSOR_STREAM stream {};
        stream.Enable = TRUE;
        stream.pInputSurface = input.get();
        check_hresult(video->VideoProcessorBlt(processor.get(), output.get(), 0, 1, &stream));
        ctx->CopyResource(staging.get(), yuv.get());
        const auto length = cw * ch * 3 / 2;
        com_ptr<IMFMediaBuffer> buffer;
        check_hresult(MFCreateMemoryBuffer(length, buffer.put()));
        BYTE* dest = nullptr;
        check_hresult(buffer->Lock(&dest, nullptr, nullptr));
        D3D11_MAPPED_SUBRESOURCE map {};
        const auto result = ctx->Map(staging.get(), 0, D3D11_MAP_READ, 0, &map);
        if (SUCCEEDED(result))
        {
            for (UINT y = 0; y < ch * 3 / 2; ++y)
                std::memcpy(dest + y * cw, static_cast<const BYTE*>(map.pData) + y * map.RowPitch, cw);
            ctx->Unmap(staging.get(), 0);
        }
        buffer->Unlock();
        check_hresult(result);
        check_hresult(buffer->SetCurrentLength(length));
        com_ptr<IMFSample> sample;
        check_hresult(MFCreateSample(sample.put()));
        check_hresult(sample->AddBuffer(buffer.get()));
        return sample;
    }
};

struct Encoder final : elka::RemoteEditorH264
{
    MediaFoundation platform;
    com_ptr<IMFActivate> device;
    com_ptr<IMFTransform> mft;
    com_ptr<IMFMediaEventGenerator> events;
    Converter converter;
    MFT_OUTPUT_STREAM_INFO info {};
    UINT width = 0, height = 0, cw = 0, ch = 0, fps;
    LONGLONG time = 0;
    int requests = 0;

    explicit Encoder(UINT rate) : fps(rate) {}
    ~Encoder() override { stop(); }

    void stop()
    {
        if (mft) mft->ProcessMessage(MFT_MESSAGE_COMMAND_FLUSH, 0);
        events = nullptr;
        mft = nullptr;
        if (device) device->ShutdownObject();
        device = nullptr;
        converter = {};
        requests = 0;
        time = 0;
    }

    com_ptr<IMFMediaType> type(const GUID& subtype)
    {
        com_ptr<IMFMediaType> mt;
        check_hresult(MFCreateMediaType(mt.put()));
        check_hresult(mt->SetGUID(MF_MT_MAJOR_TYPE, MFMediaType_Video));
        check_hresult(mt->SetGUID(MF_MT_SUBTYPE, subtype));
        check_hresult(mt->SetUINT32(MF_MT_INTERLACE_MODE, MFVideoInterlace_Progressive));
        check_hresult(MFSetAttributeSize(mt.get(), MF_MT_FRAME_SIZE, cw, ch));
        check_hresult(MFSetAttributeRatio(mt.get(), MF_MT_FRAME_RATE, fps, 1));
        check_hresult(MFSetAttributeRatio(mt.get(), MF_MT_PIXEL_ASPECT_RATIO, 1, 1));
        return mt;
    }

    void start(UINT w, UINT h)
    {
        stop();
        width = w;
        height = h;
        cw = (w + 15u) & ~15u;
        ch = (h + 15u) & ~15u;
        Devices available;
        HRESULT failure = MF_E_TOPO_CODEC_NOT_FOUND;
        for (UINT32 i = 0; i < available.count; ++i)
        {
            try
            {
                device.copy_from(available.data[i]);
                check_hresult(device->ActivateObject(IID_PPV_ARGS(mft.put())));
                com_ptr<IMFAttributes> attributes;
                check_hresult(mft->GetAttributes(attributes.put()));
                check_hresult(attributes->SetUINT32(MF_TRANSFORM_ASYNC_UNLOCK, TRUE));
                attributes->SetUINT32(MF_LOW_LATENCY, TRUE);
                events = mft.as<IMFMediaEventGenerator>();
                if (auto api = mft.try_as<ICodecAPI>())
                {
                    VARIANT option {};
                    option.vt = VT_BOOL;
                    option.boolVal = VARIANT_TRUE;
                    api->SetValue(&CODECAPI_AVLowLatencyMode, &option);
                    option.vt = VT_UI4;
                    option.ulVal = 0;
                    api->SetValue(&CODECAPI_AVEncMPVDefaultBPictureCount, &option);
                    option.ulVal = fps * 2;
                    api->SetValue(&CODECAPI_AVEncMPVGOPSize, &option);
                }
                auto out = type(MFVideoFormat_H264);
                const UINT bitrate = std::clamp(cw * ch * (60u + fps) / 30u, 600000u, 10000000u);
                check_hresult(out->SetUINT32(MF_MT_AVG_BITRATE, bitrate));
                check_hresult(out->SetUINT32(MF_MT_MPEG2_PROFILE, eAVEncH264VProfile_Base));
                check_hresult(mft->SetOutputType(0, out.get(), 0));
                auto in = type(MFVideoFormat_NV12);
                check_hresult(in->SetUINT32(MF_MT_DEFAULT_STRIDE, cw));
                check_hresult(mft->SetInputType(0, in.get(), 0));
                check_hresult(mft->GetOutputStreamInfo(0, &info));
                check_hresult(mft->ProcessMessage(MFT_MESSAGE_NOTIFY_BEGIN_STREAMING, 0));
                check_hresult(mft->ProcessMessage(MFT_MESSAGE_NOTIFY_START_OF_STREAM, 0));
                return;
            }
            // One adapter may reject a format that a second adapter supports.
            // C++/WinRT translates E_OUTOFMEMORY to std::bad_alloc.
            catch (const winrt::hresult_error& e) { failure = e.code(); }
            catch (const std::bad_alloc&) { failure = E_OUTOFMEMORY; }
            stop();
        }
        check_hresult(failure);
    }

    // Hardware MFTs are asynchronous. Never queue a second picture while the
    // first is outstanding, even when a driver asks for several at startup.
    void waitFor(MediaEventType wanted)
    {
        const auto deadline = GetTickCount64() + 600;
        while (GetTickCount64() < deadline)
        {
            com_ptr<IMFMediaEvent> event;
            const auto status = events->GetEvent(MF_EVENT_FLAG_NO_WAIT, event.put());
            if (status == MF_E_NO_EVENTS_AVAILABLE) { Sleep(1); continue; }
            check_hresult(status);
            MediaEventType kind {};
            HRESULT result {};
            check_hresult(event->GetStatus(&result));
            check_hresult(result);
            check_hresult(event->GetType(&kind));
            if (kind == METransformNeedInput) ++requests;
            if (kind == wanted) return;
        }
        check_hresult(HRESULT_FROM_WIN32(ERROR_TIMEOUT));
    }

    int encode(ID3D11Device* gpu, ID3D11DeviceContext* ctx, ID3D11Texture2D* source,
               const D3D11_BOX& crop, unsigned char* bytes, int capacity) override
    {
        const auto w = crop.right - crop.left, h = crop.bottom - crop.top;
        if (w != width || h != height) start(w, h);
        if (!converter.video) converter.init(gpu, ctx, w, h, cw, ch, fps);
        auto sample = converter.convert(ctx, source, crop, cw, ch);
        const auto duration = 10000000 / fps;
        check_hresult(sample->SetSampleTime(time));
        check_hresult(sample->SetSampleDuration(duration));
        if (!requests) waitFor(METransformNeedInput);
        --requests;
        check_hresult(mft->ProcessInput(0, sample.get(), 0));
        waitFor(METransformHaveOutput);
        MFT_OUTPUT_DATA_BUFFER data {};
        com_ptr<IMFSample> out;
        if (!(info.dwFlags & (MFT_OUTPUT_STREAM_PROVIDES_SAMPLES | MFT_OUTPUT_STREAM_CAN_PROVIDE_SAMPLES)))
        {
            com_ptr<IMFMediaBuffer> memory;
            check_hresult(MFCreateAlignedMemoryBuffer(info.cbSize, info.cbAlignment ? info.cbAlignment - 1 : 0, memory.put()));
            check_hresult(MFCreateSample(out.put()));
            check_hresult(out->AddBuffer(memory.get()));
            data.pSample = out.get();
        }
        DWORD status = 0;
        const auto result = mft->ProcessOutput(0, 1, &data, &status);
        if (data.pEvents) data.pEvents->Release();
        if (!out) out.attach(data.pSample);
        check_hresult(result);
        if (!out) return -1;
        com_ptr<IMFMediaBuffer> buffer;
        check_hresult(out->ConvertToContiguousBuffer(buffer.put()));
        BYTE* src = nullptr;
        DWORD length = 0;
        check_hresult(buffer->Lock(&src, nullptr, &length));
        if (length <= static_cast<DWORD>(capacity)) std::memcpy(bytes, src, length);
        buffer->Unlock();
        if (!length || length > static_cast<DWORD>(capacity)) return -1;
        time += duration;
        return static_cast<int>(length);
    }
};
}

extern "C" __declspec(dllexport) HRESULT __cdecl ElkaFx_OpenEditorH264(int width, int height, int fps,
    elka::RemoteEditorH264** target, wchar_t* name, UINT32 chars) noexcept
{
    if (!target || width <= 0 || width > 4096 || height <= 0 || height > 4096 ||
        width * height > 8847360 || fps < 1 || fps > 60) return E_INVALIDARG;
    *target = nullptr;
    // Optional Windows media components: a missing codec must not disable JPEG or the host.
    static const auto library = LoadLibraryExW(L"mfplat.dll", nullptr, LOAD_LIBRARY_SEARCH_SYSTEM32);
    if (!library) return HRESULT_FROM_WIN32(ERROR_MOD_NOT_FOUND);
    try
    {
        winrt::init_apartment(winrt::apartment_type::multi_threaded);
        struct Uninitialize { ~Uninitialize() { winrt::uninit_apartment(); } } uninitialize;
        auto encoder = std::make_unique<Encoder>(fps);
        encoder->start(width, height);
        if (name && chars) encoder->device->GetString(MFT_FRIENDLY_NAME_Attribute, name, chars, nullptr);
        *target = encoder.release();
        return S_OK;
    }
    catch (const winrt::hresult_error& e) { return e.code(); }
    catch (...) { return E_FAIL; }
}

extern "C" __declspec(dllexport) void __cdecl ElkaFx_CloseEditorH264(elka::RemoteEditorH264* encoder) noexcept
{
    delete encoder;
}
