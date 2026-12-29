#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <d3d11.h>
#include <dxgi1_2.h>
#include <mfapi.h>
#include <mfidl.h>
#include <mferror.h>
#include <webp/encode.h>
#include <webp/mux.h>
#include <mfreadwrite.h>
#include <windows.graphics.capture.interop.h>
#include <windows.graphics.directx.direct3d11.interop.h>
#include <winrt/Windows.Foundation.h>
#include <winrt/Windows.Graphics.Capture.h>
#include <winrt/Windows.Graphics.DirectX.Direct3D11.h>

#include "RecorderAudio.h"
#include "MediaPump.h"
#include <codecapi.h>

#include <initguid.h>
#include <functiondiscoverykeys_devpkey.h>

#include <algorithm>
#include <chrono>
#include <cstdint>
#include <cstring>
#include <memory>

using namespace winrt::Windows::Graphics::Capture;
using namespace winrt::Windows::Graphics::DirectX;
using namespace winrt::Windows::Graphics::DirectX::Direct3D11;

namespace {
struct Capture {
    winrt::com_ptr<ID3D11DeviceContext> context;
    winrt::com_ptr<ID3D11Texture2D> staging;
    Direct3D11CaptureFramePool pool{nullptr};
    GraphicsCaptureSession session{nullptr};
    D3D11_BOX box{};
    winrt::com_ptr<IDXGIOutputDuplication> duplication;
    DXGI_MODE_ROTATION rotation = DXGI_MODE_ROTATION_IDENTITY;
    RECT region{};
    HDC desktop{};
    HDC memory{};
    HBITMAP bitmap{};
    HGDIOBJ originalBitmap{};
    void* bitmapPixels{};
    UINT32 api{};
    bool pointerSeparate{};
    int width{};
    int height{};

    ~Capture() noexcept
    {
        if (originalBitmap) SelectObject(memory, originalBitmap);
        if (bitmap) DeleteObject(bitmap);
        if (memory) DeleteDC(memory);
        if (desktop) ReleaseDC(nullptr, desktop);
        if (session) {
            try { session.Close(); } catch (...) {}
        }
        if (pool) {
            try { pool.Close(); } catch (...) {}
        }
    }

    void Open(const RECT& bounds, UINT32 captureApi)
    {
        api = captureApi;
        region = bounds;
        if (api == 0 && !GraphicsCaptureSession::IsSupported()) {
            winrt::throw_hresult(HRESULT_FROM_WIN32(ERROR_NOT_SUPPORTED));
        }

        const HMONITOR monitor = MonitorFromRect(&bounds, MONITOR_DEFAULTTONULL);
        MONITORINFO info{};
        info.cbSize = sizeof(info);
        if (!monitor || !GetMonitorInfoW(monitor, &info)) {
            winrt::throw_hresult(E_INVALIDARG);
        }

        const RECT& area = info.rcMonitor;
        if (bounds.left < area.left || bounds.top < area.top ||
            bounds.right > area.right || bounds.bottom > area.bottom) {
            winrt::throw_hresult(E_INVALIDARG);
        }

        width = bounds.right - bounds.left;
        height = bounds.bottom - bounds.top;
        box = {static_cast<UINT>(bounds.left - area.left), static_cast<UINT>(bounds.top - area.top), 0,
            static_cast<UINT>(bounds.right - area.left), static_cast<UINT>(bounds.bottom - area.top), 1};

        if (api == 2) {
            OpenDib();
            return;
        }

        winrt::com_ptr<ID3D11Device> device;
        if (api == 1) {
            OpenDuplication(monitor, area, device);
            OpenStaging(device.get());
            OpenDib();
            return;
        }

        winrt::check_hresult(D3D11CreateDevice(nullptr, D3D_DRIVER_TYPE_HARDWARE, nullptr,
            D3D11_CREATE_DEVICE_BGRA_SUPPORT, nullptr, 0, D3D11_SDK_VERSION,
            device.put(), nullptr, context.put()));
        OpenStaging(device.get());

        winrt::com_ptr<::IInspectable> inspectable;
        winrt::check_hresult(CreateDirect3D11DeviceFromDXGIDevice(
            device.as<IDXGIDevice>().get(), inspectable.put()));
        const auto d3d = inspectable.as<IDirect3DDevice>();
        const auto factory = winrt::get_activation_factory<GraphicsCaptureItem, IGraphicsCaptureItemInterop>();
        GraphicsCaptureItem item{nullptr};
        winrt::check_hresult(factory->CreateForMonitor(monitor, winrt::guid_of<GraphicsCaptureItem>(),
            winrt::put_abi(item)));

        pool = Direct3D11CaptureFramePool::CreateFreeThreaded(d3d,
            DirectXPixelFormat::B8G8R8A8UIntNormalized, 2, item.Size());
        session = pool.CreateCaptureSession(item);
        if (const auto borderControl = session.try_as<IGraphicsCaptureSession3>()) {
            try {
                const auto request = GraphicsCaptureAccess::RequestAccessAsync(GraphicsCaptureAccessKind::Borderless);
                // Do not hold up recording or shutdown indefinitely while Windows handles consent.
                request.wait_for(std::chrono::seconds(1));
            } catch (const winrt::hresult_error&) {
                // Continue if the consent request is unavailable for this process.
            }
            try {
                // Windows only honors this preference when the system allows borderless capture.
                borderControl.IsBorderRequired(false);
            } catch (const winrt::hresult_error&) {
                // The default border stays available if the setting is unsupported.
            }
        }
        session.StartCapture();
    }

    void OpenStaging(ID3D11Device* device)
    {
        D3D11_TEXTURE2D_DESC desc{};
        desc.Width = box.right - box.left;
        desc.Height = box.bottom - box.top;
        desc.ArraySize = desc.MipLevels = desc.SampleDesc.Count = 1;
        desc.Format = DXGI_FORMAT_B8G8R8A8_UNORM;
        desc.Usage = D3D11_USAGE_STAGING;
        desc.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
        winrt::check_hresult(device->CreateTexture2D(&desc, nullptr, staging.put()));
    }

    void OpenDib()
    {
        desktop = GetDC(nullptr);
        if (!desktop) winrt::throw_last_error();
        memory = CreateCompatibleDC(desktop);
        if (!memory) winrt::throw_last_error();
        BITMAPINFO info{};
        info.bmiHeader.biSize = sizeof(BITMAPINFOHEADER);
        info.bmiHeader.biWidth = width;
        info.bmiHeader.biHeight = -height;
        info.bmiHeader.biPlanes = 1;
        info.bmiHeader.biBitCount = 32;
        bitmap = CreateDIBSection(desktop, &info, DIB_RGB_COLORS, &bitmapPixels, nullptr, 0);
        if (!bitmap) winrt::throw_last_error();
        originalBitmap = SelectObject(memory, bitmap);
        if (!originalBitmap) winrt::throw_last_error();
    }

    void OpenDuplication(HMONITOR monitor, const RECT& area, winrt::com_ptr<ID3D11Device>& device)
    {
        winrt::com_ptr<IDXGIFactory1> factory;
        winrt::check_hresult(CreateDXGIFactory1(__uuidof(IDXGIFactory1), factory.put_void()));
        for (UINT a = 0; ; ++a) {
            winrt::com_ptr<IDXGIAdapter1> adapter;
            const auto adapterResult = factory->EnumAdapters1(a, adapter.put());
            if (adapterResult == DXGI_ERROR_NOT_FOUND) break;
            winrt::check_hresult(adapterResult);
            for (UINT i = 0; ; ++i) {
                winrt::com_ptr<IDXGIOutput> output;
                const auto outputResult = adapter->EnumOutputs(i, output.put());
                if (outputResult == DXGI_ERROR_NOT_FOUND) break;
                winrt::check_hresult(outputResult);
                DXGI_OUTPUT_DESC desc{};
                winrt::check_hresult(output->GetDesc(&desc));
                if (desc.Monitor != monitor) continue;
                winrt::check_hresult(D3D11CreateDevice(adapter.get(), D3D_DRIVER_TYPE_UNKNOWN, nullptr,
                    D3D11_CREATE_DEVICE_BGRA_SUPPORT, nullptr, 0, D3D11_SDK_VERSION,
                    device.put(), nullptr, context.put()));
                winrt::check_hresult(output.as<IDXGIOutput1>()->DuplicateOutput(device.get(), duplication.put()));
                rotation = desc.Rotation;
                const auto w = static_cast<UINT>(area.right - area.left);
                const auto h = static_cast<UINT>(area.bottom - area.top);
                const auto b = box;
                switch (rotation) {
                case DXGI_MODE_ROTATION_ROTATE90: box = {b.top, w - b.right, 0, b.bottom, w - b.left, 1}; break;
                case DXGI_MODE_ROTATION_ROTATE180: box = {w - b.right, h - b.bottom, 0, w - b.left, h - b.top, 1}; break;
                case DXGI_MODE_ROTATION_ROTATE270: box = {h - b.bottom, b.left, 0, h - b.top, b.right, 1}; break;
                default: break;
                }
                return;
            }
        }
        winrt::throw_hresult(DXGI_ERROR_NOT_FOUND);
    }

    void DrawPointer()
    {
        CURSORINFO cursor{sizeof(CURSORINFO)};
        if (!GetCursorInfo(&cursor) || cursor.flags != CURSOR_SHOWING) return;
        ICONINFO info{};
        if (!GetIconInfo(cursor.hCursor, &info)) return;
        DrawIconEx(memory, cursor.ptScreenPos.x - region.left - static_cast<int>(info.xHotspot),
            cursor.ptScreenPos.y - region.top - static_cast<int>(info.yHotspot), cursor.hCursor, 0, 0, 0, nullptr, DI_NORMAL);
        if (info.hbmMask) DeleteObject(info.hbmMask);
        if (info.hbmColor) DeleteObject(info.hbmColor);
    }

    HRESULT CopyLatest(std::uint8_t* pixels)
    {
        const auto length = static_cast<size_t>(width) * height * 4;
        if (api == 2) {
            winrt::check_bool(BitBlt(memory, 0, 0, width, height, desktop, region.left, region.top, SRCCOPY | CAPTUREBLT));
            DrawPointer();
            GdiFlush();
            std::memcpy(pixels, bitmapPixels, length);
            return S_OK;
        }
        if (duplication) {
            DXGI_OUTDUPL_FRAME_INFO frameInfo{};
            winrt::com_ptr<IDXGIResource> resource;
            const auto result = duplication->AcquireNextFrame(0, &frameInfo, resource.put());
            if (result == DXGI_ERROR_WAIT_TIMEOUT) return S_FALSE;
            winrt::check_hresult(result);
            struct FrameLock {
                IDXGIOutputDuplication* owner;
                ~FrameLock() { owner->ReleaseFrame(); }
            } frameLock{duplication.get()};
            auto texture = resource.as<ID3D11Texture2D>();
            winrt::check_hresult(CopyTexture(texture.get(), pixels));
            if (frameInfo.LastMouseUpdateTime.QuadPart) pointerSeparate = frameInfo.PointerPosition.Visible != FALSE;
            if (pointerSeparate) {
                std::memcpy(bitmapPixels, pixels, length);
                DrawPointer();
                GdiFlush();
                std::memcpy(pixels, bitmapPixels, length);
            }
            return S_OK;
        }

        auto frame = pool.TryGetNextFrame();
        if (!frame) {
            return S_FALSE;
        }
        // The pool contains at most two frames. Prefer the last one after a pause.
        if (auto newer = pool.TryGetNextFrame()) {
            frame = std::move(newer);
        }

        const auto size = frame.ContentSize();
        if (box.right > static_cast<UINT>(size.Width) || box.bottom > static_cast<UINT>(size.Height)) {
            return HRESULT_FROM_WIN32(ERROR_RETRY);
        }
        auto access = frame.Surface().as<::Windows::Graphics::DirectX::Direct3D11::IDirect3DDxgiInterfaceAccess>();
        winrt::com_ptr<ID3D11Texture2D> texture;
        winrt::check_hresult(access->GetInterface(__uuidof(ID3D11Texture2D), texture.put_void()));
        return CopyTexture(texture.get(), pixels);
    }

    HRESULT CopyTexture(ID3D11Texture2D* texture, std::uint8_t* pixels)
    {
        D3D11_TEXTURE2D_DESC textureDesc{};
        texture->GetDesc(&textureDesc);
        if (box.right > textureDesc.Width || box.bottom > textureDesc.Height) {
            return HRESULT_FROM_WIN32(ERROR_RETRY);
        }

        context->CopySubresourceRegion(staging.get(), 0, 0, 0, 0, texture, 0, &box);
        D3D11_MAPPED_SUBRESOURCE mapped{};
        winrt::check_hresult(context->Map(staging.get(), 0, D3D11_MAP_READ, 0, &mapped));
        const auto* source = static_cast<const std::uint8_t*>(mapped.pData);
        const size_t rowBytes = static_cast<size_t>(width) * 4;
        if (rotation == DXGI_MODE_ROTATION_IDENTITY || rotation == DXGI_MODE_ROTATION_UNSPECIFIED) {
            for (int row = 0; row < height; ++row)
                std::memcpy(pixels + row * rowBytes, source + row * mapped.RowPitch, rowBytes);
        } else {
            for (int y = 0; y < height; ++y) {
                for (int x = 0; x < width; ++x) {
                    int sx, sy;
                    switch (rotation) {
                    case DXGI_MODE_ROTATION_ROTATE90: sx = y; sy = width - x - 1; break;
                    case DXGI_MODE_ROTATION_ROTATE270: sx = height - y - 1; sy = x; break;
                    default: sx = width - x - 1; sy = height - y - 1; break;
                    }
                    std::memcpy(pixels + y * rowBytes + x * 4, source + sy * mapped.RowPitch + sx * 4, 4);
                }
            }
        }
        context->Unmap(staging.get(), 0);
        return S_OK;
    }
};

constexpr LONGLONG UnitsPerSecond = 10'000'000;

struct VideoWriter {
    winrt::com_ptr<IMFSinkWriter> sink;
    DWORD stream{};
    DWORD audioStream{};
    recorder_audio::MediaPump pump;
    winrt::handle timer{CreateWaitableTimerExW(nullptr, nullptr, CREATE_WAITABLE_TIMER_HIGH_RESOLUTION,
        TIMER_MODIFY_STATE | SYNCHRONIZE)};
    std::vector<UINT32> sourceColumns, sourceRows;
    bool writeAudio{};
    UINT32 sourceWidth{};
    UINT32 sourceHeight{};
    UINT32 width{};
    UINT32 height{};
    UINT32 fps{};
    LONGLONG frameIndex{};
    bool started{};

    ~VideoWriter()
    {
        pump.Close();
        sink = nullptr;
        if (started) {
            MFShutdown();
        }
    }

    void Open(const wchar_t* path, UINT32 selectionWidth, UINT32 selectionHeight, UINT32 outputWidth,
        UINT32 outputHeight, UINT32 framesPerSecond, UINT32 encoder, UINT32 quality, UINT32 preset,
        BOOL audio, const wchar_t* microphonePath, const wchar_t* systemAudioPath)
    {
        sourceWidth = selectionWidth;
        sourceHeight = selectionHeight;
        width = (outputWidth + 1) & ~1u;
        height = (outputHeight + 1) & ~1u;
        fps = framesPerSecond;
        writeAudio = audio != FALSE;
        sourceColumns.resize(width);
        sourceRows.resize(height);
        for (UINT32 x = 0; x < width; ++x) sourceColumns[x] = std::min(x, outputWidth - 1) * sourceWidth / outputWidth;
        for (UINT32 y = 0; y < height; ++y) sourceRows[y] = std::min(y, outputHeight - 1) * sourceHeight / outputHeight;

        winrt::check_hresult(MFStartup(MF_VERSION));
        started = true;
        winrt::com_ptr<IMFAttributes> attributes;
        winrt::check_hresult(MFCreateAttributes(attributes.put(), 2));
        winrt::check_hresult(attributes->SetUINT32(MF_READWRITE_ENABLE_HARDWARE_TRANSFORMS, encoder >= 2));
        winrt::check_hresult(MFCreateSinkWriterFromURL(path, nullptr, attributes.get(), sink.put()));

        winrt::com_ptr<IMFMediaType> output;
        winrt::check_hresult(MFCreateMediaType(output.put()));
        SetVideoType(output.get(), (encoder & 1) != 0 ? MFVideoFormat_HEVC : MFVideoFormat_H264);
        constexpr double qualityFactors[]{.65, 1.0, 1.7};
        constexpr double presetFactors[]{1.25, 1.1, 1.0, .9, .8};
        const double targetRate = width * height * (5.0 * fps / 20) * qualityFactors[quality] * presetFactors[preset];
        const auto bitRate = static_cast<UINT32>(std::clamp(targetRate, 350'000.0, 150'000'000.0));
        winrt::check_hresult(output->SetUINT32(MF_MT_AVG_BITRATE, bitRate));
        winrt::check_hresult(sink->AddStream(output.get(), &stream));

        winrt::com_ptr<IMFMediaType> input;
        winrt::check_hresult(MFCreateMediaType(input.put()));
        SetVideoType(input.get(), MFVideoFormat_NV12);
        winrt::check_hresult(input->SetUINT32(MF_MT_DEFAULT_STRIDE, width));
        winrt::check_hresult(input->SetUINT32(MF_MT_YUV_MATRIX, MFVideoTransferMatrix_BT709));
        winrt::check_hresult(input->SetUINT32(MF_MT_VIDEO_NOMINAL_RANGE, MFNominalRange_16_235));
        winrt::com_ptr<IMFAttributes> encoderOptions;
        winrt::check_hresult(MFCreateAttributes(encoderOptions.put(), 1));
        constexpr UINT32 complexity[]{0, 25, 50, 75, 100};
        winrt::check_hresult(encoderOptions->SetUINT32(CODECAPI_AVEncCommonQualityVsSpeed, complexity[preset]));
        if (encoder == 0) {
            // Bound the software H.264 encoder's per-worker reference surfaces.
            winrt::check_hresult(encoderOptions->SetUINT32(CODECAPI_AVEncNumWorkerThreads, fps <= 30 ? 2 : (fps <= 60 ? 4 : 8)));
            winrt::check_hresult(encoderOptions->SetUINT32(CODECAPI_AVLowLatencyMode, TRUE));
        }
        auto hr = sink->SetInputMediaType(stream, input.get(), encoderOptions.get());
        if (FAILED(hr) && encoder == 0) {
            // Older transforms may reject optional latency and concurrency attributes.
            winrt::check_hresult(encoderOptions->DeleteItem(CODECAPI_AVLowLatencyMode));
            winrt::check_hresult(encoderOptions->DeleteItem(CODECAPI_AVEncNumWorkerThreads));
            hr = sink->SetInputMediaType(stream, input.get(), encoderOptions.get());
        }
        winrt::check_hresult(hr);
        if (writeAudio) AddAudio();
        winrt::check_hresult(sink->BeginWriting());
        if (writeAudio) pump.Open(sink.get(), stream, audioStream, microphonePath, systemAudioPath);
    }

    void AddAudio()
    {
        winrt::com_ptr<IMFMediaType> output;
        winrt::check_hresult(MFCreateMediaType(output.put()));
        SetAudioType(output.get(), MFAudioFormat_AAC);
        winrt::check_hresult(output->SetUINT32(MF_MT_AUDIO_AVG_BYTES_PER_SECOND, 24'000));
        winrt::check_hresult(output->SetUINT32(MF_MT_AAC_PAYLOAD_TYPE, 0));
        winrt::check_hresult(output->SetUINT32(MF_MT_AAC_AUDIO_PROFILE_LEVEL_INDICATION, 0x29));
        if (FAILED(sink->AddStream(output.get(), &audioStream))) {
            winrt::check_hresult(output->SetUINT32(MF_MT_AUDIO_AVG_BYTES_PER_SECOND, 16'000));
            winrt::check_hresult(sink->AddStream(output.get(), &audioStream));
        }

        winrt::com_ptr<IMFMediaType> input;
        winrt::check_hresult(MFCreateMediaType(input.put()));
        SetAudioType(input.get(), MFAudioFormat_PCM);
        winrt::check_hresult(input->SetUINT32(MF_MT_AUDIO_BLOCK_ALIGNMENT, recorder_audio::BlockAlign));
        winrt::check_hresult(input->SetUINT32(MF_MT_AUDIO_AVG_BYTES_PER_SECOND, recorder_audio::SampleRate * recorder_audio::BlockAlign));
        winrt::check_hresult(sink->SetInputMediaType(audioStream, input.get(), nullptr));
    }

    static void SetAudioType(IMFMediaType* type, const GUID& subtype)
    {
        winrt::check_hresult(type->SetGUID(MF_MT_MAJOR_TYPE, MFMediaType_Audio));
        winrt::check_hresult(type->SetGUID(MF_MT_SUBTYPE, subtype));
        winrt::check_hresult(type->SetUINT32(MF_MT_AUDIO_NUM_CHANNELS, recorder_audio::Channels));
        winrt::check_hresult(type->SetUINT32(MF_MT_AUDIO_SAMPLES_PER_SECOND, recorder_audio::SampleRate));
        winrt::check_hresult(type->SetUINT32(MF_MT_AUDIO_BITS_PER_SAMPLE, 16));
    }

    void SetVideoType(IMFMediaType* type, const GUID& subtype) const
    {
        winrt::check_hresult(type->SetGUID(MF_MT_MAJOR_TYPE, MFMediaType_Video));
        winrt::check_hresult(type->SetGUID(MF_MT_SUBTYPE, subtype));
        winrt::check_hresult(type->SetUINT32(MF_MT_INTERLACE_MODE, MFVideoInterlace_Progressive));
        winrt::check_hresult(MFSetAttributeSize(type, MF_MT_FRAME_SIZE, width, height));
        winrt::check_hresult(MFSetAttributeRatio(type, MF_MT_FRAME_RATE, fps, 1));
        winrt::check_hresult(MFSetAttributeRatio(type, MF_MT_PIXEL_ASPECT_RATIO, 1, 1));
    }

    // Native resolution is the common case. Read two contiguous pixels per row
    // and avoid four indirect source-coordinate lookups per chroma sample.
    void ConvertNative(const std::uint8_t* source, std::uint8_t* out) const noexcept
    {
        auto* uv = out + width * height;
        for (UINT32 y = 0; y < height; y += 2) {
            const auto* top = source + y * width * 4;
            const auto* bottom = top + width * 4;
            auto* row = out + y * width;
            for (UINT32 x = 0; x < width; x += 2, top += 8, bottom += 8) {
                const auto luma = [](const std::uint8_t* p) {
                    return static_cast<std::uint8_t>(16 + ((47*p[2] + 157*p[1] + 16*p[0] + 128) >> 8));
                };
                row[x] = luma(top);
                row[x+1] = luma(top+4);
                row[x+width] = luma(bottom);
                row[x+width+1] = luma(bottom+4);
                const int r = top[2] + top[6] + bottom[2] + bottom[6];
                const int g = top[1] + top[5] + bottom[1] + bottom[5];
                const int b = top[0] + top[4] + bottom[0] + bottom[4];
                uv[x] = static_cast<std::uint8_t>(128 + ((-26*r - 87*g + 112*b + 512) >> 10));
                uv[x+1] = static_cast<std::uint8_t>(128 + ((112*r - 102*g - 10*b + 512) >> 10));
            }
            uv += width;
        }
    }

    void ConvertToNv12(const std::uint8_t* source, std::uint8_t* out) const noexcept
    {
        if (width == sourceWidth && height == sourceHeight) return ConvertNative(source, out);
        auto* chroma = out + width * height;
        for (UINT32 y = 0; y < height; y += 2) {
            for (UINT32 x = 0; x < width; x += 2) {
                int redSum = 0;
                int greenSum = 0;
                int blueSum = 0;
                for (UINT32 dy = 0; dy < 2; ++dy) {
                    const auto sourceY = sourceRows[y + dy];
                    for (UINT32 dx = 0; dx < 2; ++dx) {
                        const auto sourceX = sourceColumns[x + dx];
                        const auto* pixel = source + (sourceY * sourceWidth + sourceX) * 4;
                        const int blue = pixel[0];
                        const int green = pixel[1];
                        const int red = pixel[2];
                        out[(y + dy) * width + x + dx] =
                            static_cast<std::uint8_t>(16 + ((47 * red + 157 * green + 16 * blue + 128) >> 8));
                        redSum += red;
                        greenSum += green;
                        blueSum += blue;
                    }
                }
                chroma[x] = static_cast<std::uint8_t>(128 + ((-26 * redSum - 87 * greenSum + 112 * blueSum + 512) >> 10));
                chroma[x + 1] = static_cast<std::uint8_t>(128 + ((112 * redSum - 102 * greenSum - 10 * blueSum + 512) >> 10));
            }
            chroma += width;
        }
    }

    void Append(const std::uint8_t* pixels)
    {
        const auto pts = writeAudio ? pump.Timestamp() : frameIndex * UnitsPerSecond / fps;
        const DWORD length = width * height * 3 / 2;
        winrt::com_ptr<IMFMediaBuffer> buffer;
        winrt::check_hresult(MFCreateMemoryBuffer(length, buffer.put()));
        BYTE* output{};
        winrt::check_hresult(buffer->Lock(&output, nullptr, nullptr));
        ConvertToNv12(pixels, output);
        winrt::check_hresult(buffer->Unlock());
        winrt::check_hresult(buffer->SetCurrentLength(length));

        winrt::com_ptr<IMFSample> sample;
        winrt::check_hresult(MFCreateSample(sample.put()));
        winrt::check_hresult(sample->AddBuffer(buffer.get()));
        const auto duration = (frameIndex + 1) * UnitsPerSecond / fps - frameIndex * UnitsPerSecond / fps;
        winrt::check_hresult(sample->SetSampleTime(pts));
        winrt::check_hresult(sample->SetSampleDuration(duration));
        if (writeAudio) pump.Submit(std::move(sample));
        else winrt::check_hresult(sink->WriteSample(stream, sample.get()));
        ++frameIndex;
    }
};

struct WebpWriter {
    WebPAnimEncoder* encoder{};
    WebPConfig config{};
    int width{};
    int height{};
    int elapsed{};

    ~WebpWriter() { if (encoder) WebPAnimEncoderDelete(encoder); }

    bool Open(int imageWidth, int imageHeight, BOOL loop, UINT32 quality)
    {
        width = imageWidth;
        height = imageHeight;
        WebPAnimEncoderOptions options{};
        if (!WebPConfigInit(&config) || !WebPAnimEncoderOptionsInit(&options)) return false;
        constexpr float qualityValues[]{65, 80, 94};
        config.quality = qualityValues[quality];
        config.method = 3;
        options.anim_params.loop_count = loop ? 0 : 1;
        encoder = WebPAnimEncoderNew(width, height, &options);
        return encoder != nullptr;
    }

    bool Add(const std::uint8_t* pixels, int duration)
    {
        WebPPicture picture{};
        if (!WebPPictureInit(&picture)) return false;
        picture.width = width;
        picture.height = height;
        const bool imported = WebPPictureImportBGRX(&picture, pixels, width * 4);
        const bool added = imported && WebPAnimEncoderAdd(encoder, &picture, elapsed, &config);
        WebPPictureFree(&picture);
        if (added) elapsed += duration;
        return added;
    }

    HRESULT Finish(const wchar_t* path)
    {
        if (!WebPAnimEncoderAdd(encoder, nullptr, elapsed, nullptr)) return E_FAIL;
        WebPData data{};
        if (!WebPAnimEncoderAssemble(encoder, &data)) return E_FAIL;
        HRESULT result = E_FAIL;
        const HANDLE file = CreateFileW(path, GENERIC_WRITE, 0, nullptr, CREATE_NEW, FILE_ATTRIBUTE_NORMAL, nullptr);
        if (file != INVALID_HANDLE_VALUE) {
            DWORD written{};
            if (data.size <= MAXDWORD && WriteFile(file, data.bytes, static_cast<DWORD>(data.size), &written, nullptr)
                && written == data.size) result = S_OK;
            CloseHandle(file);
        } else result = HRESULT_FROM_WIN32(GetLastError());
        WebPDataClear(&data);
        return result;
    }
};

struct VideoReader {
    winrt::com_ptr<IMFSourceReader> source;
    UINT32 width{};
    UINT32 height{};
    LONG stride{};
    bool started{};

    ~VideoReader()
    {
        source = nullptr;
        if (started) MFShutdown();
    }

    void Open(const wchar_t* path)
    {
        winrt::check_hresult(MFStartup(MF_VERSION));
        started = true;
        winrt::com_ptr<IMFAttributes> options;
        winrt::check_hresult(MFCreateAttributes(options.put(), 1));
        winrt::check_hresult(options->SetUINT32(MF_SOURCE_READER_ENABLE_VIDEO_PROCESSING, TRUE));
        winrt::check_hresult(MFCreateSourceReaderFromURL(path, options.get(), source.put()));
        winrt::check_hresult(source->SetStreamSelection(static_cast<DWORD>(MF_SOURCE_READER_ALL_STREAMS), FALSE));
        winrt::check_hresult(source->SetStreamSelection(static_cast<DWORD>(MF_SOURCE_READER_FIRST_VIDEO_STREAM), TRUE));

        winrt::com_ptr<IMFMediaType> output;
        winrt::check_hresult(MFCreateMediaType(output.put()));
        winrt::check_hresult(output->SetGUID(MF_MT_MAJOR_TYPE, MFMediaType_Video));
        winrt::check_hresult(output->SetGUID(MF_MT_SUBTYPE, MFVideoFormat_RGB32));
        winrt::check_hresult(source->SetCurrentMediaType(static_cast<DWORD>(MF_SOURCE_READER_FIRST_VIDEO_STREAM), nullptr, output.get()));
        RefreshLayout();
    }

    void RefreshLayout()
    {
        winrt::com_ptr<IMFMediaType> output;
        winrt::check_hresult(source->GetCurrentMediaType(static_cast<DWORD>(MF_SOURCE_READER_FIRST_VIDEO_STREAM), output.put()));
        GUID subtype{};
        winrt::check_hresult(output->GetGUID(MF_MT_SUBTYPE, &subtype));
        if (subtype != MFVideoFormat_RGB32) winrt::throw_hresult(MF_E_INVALIDMEDIATYPE);
        winrt::check_hresult(MFGetAttributeSize(output.get(), MF_MT_FRAME_SIZE, &width, &height));
        UINT32 attribute{};
        if (SUCCEEDED(output->GetUINT32(MF_MT_DEFAULT_STRIDE, &attribute))) stride = static_cast<LONG>(attribute);
        else winrt::check_hresult(MFGetStrideForBitmapInfoHeader(MFVideoFormat_RGB32.Data1, width, &stride));
    }

    HRESULT Read(UINT32 cropWidth, UINT32 cropHeight, std::uint8_t* destination)
    {
        winrt::com_ptr<IMFSample> sample;
        for (;;) {
            DWORD flags{};
            winrt::check_hresult(source->ReadSample(static_cast<DWORD>(MF_SOURCE_READER_FIRST_VIDEO_STREAM), 0,
                nullptr, &flags, nullptr, sample.put()));
            if (flags & MF_SOURCE_READERF_ENDOFSTREAM) return S_FALSE;
            if (flags & MF_SOURCE_READERF_ERROR) return E_FAIL;
            // H.264 can negotiate a padded RGB layout on the first sample, even
            // when the requested crop is unchanged. Use it for this sample too.
            if (flags & MF_SOURCE_READERF_CURRENTMEDIATYPECHANGED) RefreshLayout();
            if (sample) break;
        }
        if (cropWidth > width || cropHeight > height) return E_INVALIDARG;
        winrt::com_ptr<IMFMediaBuffer> buffer;
        winrt::check_hresult(sample->ConvertToContiguousBuffer(buffer.put()));
        if (auto surface = buffer.try_as<IMF2DBuffer>()) {
            BYTE* top{};
            LONG pitch{};
            winrt::check_hresult(surface->Lock2D(&top, &pitch));
            const auto status = Copy(top, pitch, cropWidth, cropHeight, destination);
            surface->Unlock2D();
            return status;
        }

        BYTE* memory{};
        DWORD length{};
        winrt::check_hresult(buffer->Lock(&memory, nullptr, &length));
        HRESULT result = MF_E_BUFFERTOOSMALL;
        if (length >= static_cast<size_t>(std::abs(stride)) * height) {
            const BYTE* top = stride < 0 ? memory + static_cast<size_t>(-stride) * (height - 1) : memory;
            result = Copy(top, stride, cropWidth, cropHeight, destination);
        }
        buffer->Unlock();
        return result;
    }

    static HRESULT Copy(const BYTE* top, LONG pitch, UINT32 width, UINT32 height, std::uint8_t* destination)
    {
        const size_t rowBytes = width * 4;
        if (static_cast<size_t>(std::abs(pitch)) < rowBytes) return MF_E_BUFFERTOOSMALL;
        for (UINT32 row = 0; row < height; ++row) {
            std::memcpy(destination + row * rowBytes, top + static_cast<ptrdiff_t>(row) * pitch, rowBytes);
        }
        return S_OK;
    }
};}

extern "C" {

using AudioDeviceCallback = void (*)(const wchar_t* id, const wchar_t* name);

__declspec(dllexport) HRESULT sr_open_audio_preview(UINT32 source, const wchar_t* id, recorder_audio::Source** result) noexcept
{
    *result = nullptr;
    const auto initialized = CoInitializeEx(nullptr, COINIT_MULTITHREADED);
    if (FAILED(initialized)) return initialized;
    try {
        auto preview = std::make_unique<recorder_audio::Source>();
        preview->Open(source == recorder_audio::Mic ? eCapture : eRender, id ? id : L"");
        *result = preview.release();
        return S_OK;
    } catch (...) {
        CoUninitialize();
        return winrt::to_hresult();
    }
}

__declspec(dllexport) HRESULT sr_sample_audio_preview(recorder_audio::Source* preview, UINT32* peak) noexcept
{
    try {
        preview->Drain();
        *peak = preview->Peak();
        return S_OK;
    } catch (...) {
        return winrt::to_hresult();
    }
}

__declspec(dllexport) void sr_close_audio_preview(recorder_audio::Source* preview) noexcept
{
    delete preview;
    CoUninitialize();
}

__declspec(dllexport) HRESULT sr_list_audio_devices(UINT32 source, AudioDeviceCallback callback) noexcept
{
    if ((source != recorder_audio::Mic && source != recorder_audio::System) || !callback) return E_INVALIDARG;
    const auto initialized = CoInitializeEx(nullptr, COINIT_APARTMENTTHREADED);
    if (FAILED(initialized) && initialized != RPC_E_CHANGED_MODE) return initialized;

    struct Apartment {
        bool owned;
        ~Apartment() { if (owned) CoUninitialize(); }
    } apartment{SUCCEEDED(initialized)};

    try {
        const auto enumerator = winrt::create_instance<IMMDeviceEnumerator>(__uuidof(MMDeviceEnumerator));
        winrt::com_ptr<IMMDeviceCollection> devices;
        const auto flow = source == recorder_audio::Mic ? eCapture : eRender;
        winrt::check_hresult(enumerator->EnumAudioEndpoints(flow, DEVICE_STATE_ACTIVE, devices.put()));
        UINT count{};
        winrt::check_hresult(devices->GetCount(&count));
        for (UINT i = 0; i < count; ++i) {
            winrt::com_ptr<IMMDevice> endpoint;
            if (FAILED(devices->Item(i, endpoint.put()))) continue;
            wchar_t* id{};
            if (FAILED(endpoint->GetId(&id))) continue;
            const std::unique_ptr<wchar_t, decltype(&CoTaskMemFree)> ownedId(id, CoTaskMemFree);
            winrt::com_ptr<IPropertyStore> properties;
            PROPVARIANT value{};
            if (SUCCEEDED(endpoint->OpenPropertyStore(STGM_READ, properties.put())))
                properties->GetValue(PKEY_Device_FriendlyName, &value);
            callback(id, value.vt == VT_LPWSTR && value.pwszVal ? value.pwszVal : id);
            PropVariantClear(&value);
        }
        return S_OK;
    } catch (...) {
        return winrt::to_hresult();
    }
}
__declspec(dllexport) HRESULT sr_open_webp(int width, int height, BOOL loop, UINT32 quality, WebpWriter** result) noexcept
{
    *result = nullptr;
    auto writer = new (std::nothrow) WebpWriter();
    if (!writer) return E_OUTOFMEMORY;
    if (!writer->Open(width, height, loop, quality)) {
        delete writer;
        return E_FAIL;
    }
    *result = writer;
    return S_OK;
}

__declspec(dllexport) HRESULT sr_write_webp(WebpWriter* writer, const std::uint8_t* pixels, int duration) noexcept
{
    return writer->Add(pixels, duration) ? S_OK : E_FAIL;
}

__declspec(dllexport) HRESULT sr_finish_webp(WebpWriter* writer, const wchar_t* path) noexcept
{
    return writer->Finish(path);
}

__declspec(dllexport) void sr_close_webp(WebpWriter* writer) noexcept { delete writer; }


__declspec(dllexport) HRESULT sr_open_reader(const wchar_t* path, VideoReader** result) noexcept
{
    *result = nullptr;
    const auto initialized = CoInitializeEx(nullptr, COINIT_MULTITHREADED);
    if (FAILED(initialized)) return initialized;
    try {
        auto reader = std::make_unique<VideoReader>();
        reader->Open(path);
        *result = reader.release();
        return S_OK;
    } catch (...) {
        CoUninitialize();
        return winrt::to_hresult();
    }
}

__declspec(dllexport) HRESULT sr_read_frame(VideoReader* reader, UINT32 width, UINT32 height, std::uint8_t* pixels) noexcept
{
    try {
        return reader->Read(width, height, pixels);
    } catch (...) {
        return winrt::to_hresult();
    }
}

__declspec(dllexport) void sr_close_reader(VideoReader* reader) noexcept
{
    delete reader;
    CoUninitialize();
}

__declspec(dllexport) HRESULT sr_open_capture(int x, int y, int width, int height, UINT32 api, Capture** result) noexcept
{
    if (!result || width <= 0 || height <= 0 || api > 2) {
        return E_INVALIDARG;
    }
    *result = nullptr;
    const auto initialized = CoInitializeEx(nullptr, COINIT_MULTITHREADED);
    if (FAILED(initialized)) {
        return initialized;
    }
    try {
        auto capture = std::make_unique<Capture>();
        capture->Open(RECT{x, y, x + width, y + height}, api);
        *result = capture.release();
        return S_OK;
    } catch (...) {
        CoUninitialize();
        return winrt::to_hresult();
    }
}

__declspec(dllexport) HRESULT sr_copy_frame(Capture* capture, std::uint8_t* pixels) noexcept
{
    try {
        return capture->CopyLatest(pixels);
    } catch (...) {
        return winrt::to_hresult();
    }
}

__declspec(dllexport) void sr_close_capture(Capture* capture) noexcept
{
    if (capture) {
        delete capture;
        CoUninitialize();
    }
}

__declspec(dllexport) HRESULT sr_open_video(const wchar_t* path, UINT32 width, UINT32 height, UINT32 outputWidth,
    UINT32 outputHeight, UINT32 fps, UINT32 encoder, UINT32 quality, UINT32 preset, BOOL audio,
    const wchar_t* microphone, const wchar_t* systemAudio, VideoWriter** result) noexcept
{
    *result = nullptr;
    if (!path || width < 16 || height < 16 || width > 4096 || height > 4096 ||
        outputWidth < 2 || outputWidth > width || outputHeight < 2 || outputHeight > height ||
        fps == 0 || encoder > 3 || quality > 2 || preset > 4) {
        return E_INVALIDARG;
    }
    try {
        auto writer = std::make_unique<VideoWriter>();
        writer->Open(path, width, height, outputWidth, outputHeight, fps, encoder, quality, preset, audio, microphone, systemAudio);
        *result = writer.release();
        return S_OK;
    } catch (...) {
        return winrt::to_hresult();
    }
}

__declspec(dllexport) void sr_set_echo_cancellation(VideoWriter* writer, BOOL enabled) noexcept
{
    writer->pump.cancelEcho = enabled != FALSE;
}

__declspec(dllexport) HRESULT sr_set_audio_devices(VideoWriter* writer, const wchar_t* microphone,
    const wchar_t* systemSound) noexcept
{
    try {
        writer->pump.SetDevices(microphone, systemSound);
        return S_OK;
    } catch (...) {
        return winrt::to_hresult();
    }
}

__declspec(dllexport) UINT32 sr_update_audio(VideoWriter* writer, UINT32 sources, BOOL paused,
    UINT32* microphonePeak, UINT32* systemPeak) noexcept
{
    try {
        return writer->pump.Update(sources, paused != FALSE, *microphonePeak, *systemPeak);
    } catch (...) {
        writer->pump.Fail(winrt::to_hresult());
        return 0;
    }
}
// Per-session timer. Avoid a process-wide multimedia timer resolution change.
__declspec(dllexport) void sr_wait_frame(VideoWriter* writer, HANDLE cancel, LONGLONG ticks) noexcept
{
    if (ticks <= 0) return;
    LARGE_INTEGER due{};
    due.QuadPart = -ticks;
    if (writer->timer && SetWaitableTimer(writer->timer.get(), &due, 0, nullptr, nullptr, FALSE)) {
        HANDLE events[]{cancel, writer->timer.get()};
        if (WaitForMultipleObjects(2, events, FALSE, INFINITE) != WAIT_FAILED) return;
    }
    WaitForSingleObject(cancel, static_cast<DWORD>((ticks + 9999) / 10000));
}

__declspec(dllexport) LONGLONG sr_elapsed_ticks(VideoWriter* writer) noexcept
{
    return writer->pump.Duration();
}

__declspec(dllexport) HRESULT sr_write_frame(VideoWriter* writer, const std::uint8_t* pixels) noexcept
{
    try {
        writer->Append(pixels);
        return S_OK;
    } catch (...) {
        return winrt::to_hresult();
    }
}

__declspec(dllexport) HRESULT sr_finish_video(VideoWriter* writer) noexcept
{
    try {
        writer->pump.Finish();
        winrt::check_hresult(writer->sink->Finalize());
        return S_OK;
    } catch (...) {
        return winrt::to_hresult();
    }
}

__declspec(dllexport) void sr_close_video(VideoWriter* writer) noexcept
{
    delete writer;
}
}
