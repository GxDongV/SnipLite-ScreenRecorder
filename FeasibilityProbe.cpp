#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <audioclient.h>
#include <d3d11.h>
#include <dwmapi.h>
#include <mmdeviceapi.h>
#include <windows.graphics.capture.interop.h>
#include <windows.graphics.directx.direct3d11.interop.h>
#include <winrt/Windows.Foundation.h>
#include <winrt/Windows.Graphics.Capture.h>
#include <winrt/Windows.Graphics.DirectX.Direct3D11.h>

#include <algorithm>
#include <chrono>
#include <cmath>
#include <cstdint>
#include <iostream>
#include <numbers>
#include <stdexcept>
#include <thread>

using namespace std::chrono_literals;
using namespace winrt::Windows::Graphics::Capture;
using namespace winrt::Windows::Graphics::DirectX;
using namespace winrt::Windows::Graphics::DirectX::Direct3D11;

namespace {
constexpr COLORREF Background = RGB(32, 192, 64);
constexpr COLORREF Foreground = RGB(224, 32, 192);
constexpr int WindowWidth = 240;
constexpr int WindowHeight = 112;

LRESULT CALLBACK TestWindowProc(HWND window, UINT message, WPARAM wparam, LPARAM lparam)
{
    if (message == WM_PAINT) {
        PAINTSTRUCT paint{};
        HDC context = BeginPaint(window, &paint);
        RECT bounds{};
        GetClientRect(window, &bounds);
        const COLORREF color = GetWindowLongPtrW(window, GWLP_USERDATA) ? Foreground : Background;
        HBRUSH brush = CreateSolidBrush(color);
        FillRect(context, &bounds, brush);
        DeleteObject(brush);
        EndPaint(window, &paint);
        return 0;
    }
    return DefWindowProcW(window, message, wparam, lparam);
}

struct TestWindow {
    HWND handle{};

    TestWindow(const RECT& monitor, bool foreground)
    {
        handle = CreateWindowExW(WS_EX_TOOLWINDOW | WS_EX_TOPMOST | WS_EX_NOACTIVATE,
            L"SnipLiteRecorderProbe", L"SnipLite capture probe", WS_POPUP,
            monitor.left + 32, monitor.top + 64, WindowWidth, WindowHeight,
            nullptr, nullptr, GetModuleHandleW(nullptr), nullptr);
        if (!handle) {
            winrt::throw_last_error();
        }

        SetWindowLongPtrW(handle, GWLP_USERDATA, foreground);
        ShowWindow(handle, SW_SHOWNOACTIVATE);
        UpdateWindow(handle);
    }

    ~TestWindow() { DestroyWindow(handle); }
};

void WaitForComposition()
{
    winrt::check_hresult(DwmFlush());
    std::this_thread::sleep_for(150ms);
}

std::uint32_t ReadPixel(ID3D11Device* device, ID3D11DeviceContext* context,
    ID3D11Texture2D* source, UINT x, UINT y)
{
    D3D11_TEXTURE2D_DESC desc{};
    source->GetDesc(&desc);
    if (x >= desc.Width || y >= desc.Height) {
        throw std::runtime_error("Test pixel is outside the captured monitor.");
    }

    D3D11_TEXTURE2D_DESC staging{};
    staging.Width = staging.Height = staging.ArraySize = staging.MipLevels = 1;
    staging.Format = desc.Format;
    staging.SampleDesc.Count = 1;
    staging.Usage = D3D11_USAGE_STAGING;
    staging.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
    winrt::com_ptr<ID3D11Texture2D> pixel;
    winrt::check_hresult(device->CreateTexture2D(&staging, nullptr, pixel.put()));

    const D3D11_BOX box{x, y, 0, x + 1, y + 1, 1};
    context->CopySubresourceRegion(pixel.get(), 0, 0, 0, 0, source, 0, &box);

    D3D11_MAPPED_SUBRESOURCE mapped{};
    winrt::check_hresult(context->Map(pixel.get(), 0, D3D11_MAP_READ, 0, &mapped));
    const auto rgb = *static_cast<const std::uint32_t*>(mapped.pData) & 0x00ffffff;
    context->Unmap(pixel.get(), 0);
    return rgb;
}

struct CaptureResult {
    std::uint32_t pixel;
    int width;
    int height;
};

CaptureResult CapturePixel(const GraphicsCaptureItem& item, const IDirect3DDevice& direct3DDevice,
    ID3D11Device* device, ID3D11DeviceContext* context, UINT x, UINT y)
{
    auto pool = Direct3D11CaptureFramePool::CreateFreeThreaded(direct3DDevice,
        DirectXPixelFormat::B8G8R8A8UIntNormalized, 2, item.Size());
    auto session = pool.CreateCaptureSession(item);
    session.IsCursorCaptureEnabled(false);
    session.StartCapture();

    const auto timeout = std::chrono::steady_clock::now() + 3s;
    while (std::chrono::steady_clock::now() < timeout) {
        if (auto frame = pool.TryGetNextFrame()) {
            const auto size = frame.ContentSize();
            auto surface = frame.Surface().as<::Windows::Graphics::DirectX::Direct3D11::IDirect3DDxgiInterfaceAccess>();
            winrt::com_ptr<ID3D11Texture2D> texture;
            winrt::check_hresult(surface->GetInterface(__uuidof(ID3D11Texture2D), texture.put_void()));
            const auto pixel = ReadPixel(device, context, texture.get(), x, y);
            frame.Close();
            session.Close();
            pool.Close();
            return {pixel, size.Width, size.Height};
        }
        std::this_thread::sleep_for(15ms);
    }
    session.Close();
    pool.Close();
    throw std::runtime_error("Windows Graphics Capture returned no frames.");
}

std::uint32_t ToPixel(COLORREF color)
{
    return (static_cast<std::uint32_t>(GetRValue(color)) << 16)
        | (static_cast<std::uint32_t>(GetGValue(color)) << 8)
        | GetBValue(color);
}

bool ProbeGraphics()
{
    if (!GraphicsCaptureSession::IsSupported()) {
        throw std::runtime_error("GraphicsCaptureSession::IsSupported returned false.");
    }

    const auto module = GetModuleHandleW(nullptr);
    const WNDCLASSW windowClass{0, TestWindowProc, 0, 0, module, nullptr,
        nullptr, nullptr, nullptr, L"SnipLiteRecorderProbe"};
    if (!RegisterClassW(&windowClass)) {
        winrt::throw_last_error();
    }

    const auto monitor = MonitorFromPoint(POINT{0, 0}, MONITOR_DEFAULTTOPRIMARY);
    MONITORINFO info{sizeof(info)};
    if (!GetMonitorInfoW(monitor, &info)) {
        winrt::throw_last_error();
    }
    const TestWindow background(info.rcMonitor, false);
    const TestWindow foreground(info.rcMonitor, true);

    winrt::com_ptr<ID3D11Device> device;
    winrt::com_ptr<ID3D11DeviceContext> context;
    winrt::check_hresult(D3D11CreateDevice(nullptr, D3D_DRIVER_TYPE_HARDWARE, nullptr,
        D3D11_CREATE_DEVICE_BGRA_SUPPORT, nullptr, 0, D3D11_SDK_VERSION,
        device.put(), nullptr, context.put()));

    winrt::com_ptr<::IInspectable> inspectable;
    winrt::check_hresult(CreateDirect3D11DeviceFromDXGIDevice(
        device.as<IDXGIDevice>().get(), inspectable.put()));
    const auto direct3DDevice = inspectable.as<IDirect3DDevice>();
    const auto factory = winrt::get_activation_factory<GraphicsCaptureItem, IGraphicsCaptureItemInterop>();
    GraphicsCaptureItem item{nullptr};
    winrt::check_hresult(factory->CreateForMonitor(monitor, winrt::guid_of<GraphicsCaptureItem>(),
        winrt::put_abi(item)));

    constexpr UINT x = 32 + WindowWidth / 2;
    constexpr UINT y = 64 + WindowHeight / 2;
    WaitForComposition();
    const auto before = CapturePixel(item, direct3DDevice, device.get(), context.get(), x, y);

    if (!SetWindowDisplayAffinity(foreground.handle, WDA_EXCLUDEFROMCAPTURE)) {
        winrt::throw_last_error();
    }
    WaitForComposition();
    const auto after = CapturePixel(item, direct3DDevice, device.get(), context.get(), x, y);

    std::cout << "WGC frames: " << before.width << 'x' << before.height
              << ", " << after.width << 'x' << after.height << '\n'
              << "Window pixel before exclusion: 0x" << std::hex << before.pixel
              << " (expected 0x" << ToPixel(Foreground) << ")\n"
              << "Window pixel after exclusion:  0x" << after.pixel
              << " (expected 0x" << ToPixel(Background) << ")\n" << std::dec;
    BOOL foregroundVisible = IsWindowVisible(foreground.handle);
    std::cout << "Excluded test window still visible on desktop: "
              << (foregroundVisible ? "yes" : "no") << '\n';
    return before.pixel == ToPixel(Foreground) && after.pixel == ToPixel(Background) && foregroundVisible;
}

constexpr DWORD SampleRate = 48000;
constexpr double Frequency = 997;
constexpr double AngularStep = 2 * std::numbers::pi * Frequency / SampleRate;

bool ProbeLoopback()
{
    const auto enumerator = winrt::create_instance<IMMDeviceEnumerator>(__uuidof(MMDeviceEnumerator));
    winrt::com_ptr<IMMDevice> endpoint;
    winrt::check_hresult(enumerator->GetDefaultAudioEndpoint(eRender, eConsole, endpoint.put()));

    const WAVEFORMATEX format{WAVE_FORMAT_PCM, 2, SampleRate, SampleRate * 4, 4, 16, 0};
    constexpr DWORD convert = AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM | AUDCLNT_STREAMFLAGS_SRC_DEFAULT_QUALITY;
    constexpr REFERENCE_TIME bufferDuration = 3'000'000;

    winrt::com_ptr<IAudioClient> capture;
    winrt::check_hresult(endpoint->Activate(__uuidof(IAudioClient), CLSCTX_ALL, nullptr, capture.put_void()));
    winrt::check_hresult(capture->Initialize(AUDCLNT_SHAREMODE_SHARED,
        convert | AUDCLNT_STREAMFLAGS_LOOPBACK, bufferDuration, 0, &format, nullptr));
    winrt::com_ptr<IAudioCaptureClient> reader;
    winrt::check_hresult(capture->GetService(__uuidof(IAudioCaptureClient), reader.put_void()));

    winrt::com_ptr<IAudioClient> playback;
    winrt::check_hresult(endpoint->Activate(__uuidof(IAudioClient), CLSCTX_ALL, nullptr, playback.put_void()));
    winrt::check_hresult(playback->Initialize(AUDCLNT_SHAREMODE_SHARED,
        convert, bufferDuration, 0, &format, nullptr));
    winrt::com_ptr<IAudioRenderClient> writer;
    winrt::check_hresult(playback->GetService(__uuidof(IAudioRenderClient), writer.put_void()));

    UINT32 outputFrames{};
    winrt::check_hresult(playback->GetBufferSize(&outputFrames));
    BYTE* renderBuffer{};
    winrt::check_hresult(writer->GetBuffer(outputFrames, &renderBuffer));
    auto* tone = reinterpret_cast<std::int16_t*>(renderBuffer);
    for (UINT32 i = 0; i < outputFrames; ++i) {
        const auto sample = static_cast<std::int16_t>(500 * std::sin(i * AngularStep));
        tone[2 * i] = tone[2 * i + 1] = sample;
    }
    winrt::check_hresult(writer->ReleaseBuffer(outputFrames, 0));

    winrt::check_hresult(capture->Start());
    winrt::check_hresult(playback->Start());

    UINT32 totalFrames = 0;
    unsigned tonePackets = 0;
    double strongestTone = 0;
    const auto timeout = std::chrono::steady_clock::now() + 850ms;
    while (std::chrono::steady_clock::now() < timeout) {
        UINT32 packetSize{};
        winrt::check_hresult(reader->GetNextPacketSize(&packetSize));
        if (packetSize == 0) {
            std::this_thread::sleep_for(10ms);
            continue;
        }

        BYTE* data{};
        UINT32 frames{};
        DWORD flags{};
        winrt::check_hresult(reader->GetBuffer(&data, &frames, &flags, nullptr, nullptr));
        totalFrames += frames;
        if (frames >= 240 && !(flags & AUDCLNT_BUFFERFLAGS_SILENT)) {
            const auto* samples = reinterpret_cast<const std::int16_t*>(data);
            double real = 0;
            double imaginary = 0;
            for (UINT32 i = 0; i < frames; ++i) {
                const auto sample = samples[2 * i];
                real += sample * std::cos(i * AngularStep);
                imaginary += sample * std::sin(i * AngularStep);
            }
            const double amplitude = 2 * std::hypot(real, imaginary) / frames;
            if (amplitude >= 30) {
                ++tonePackets;
                strongestTone = std::max(strongestTone, amplitude);
            }
        }
        winrt::check_hresult(reader->ReleaseBuffer(frames));
    }
    winrt::check_hresult(playback->Stop());
    winrt::check_hresult(capture->Stop());

    std::cout << "Loopback frames: " << totalFrames
              << ", 997 Hz tone packets: " << tonePackets
              << ", peak tone amplitude: " << strongestTone << '\n';
    return tonePackets >= 3;
}

bool RunProbe(const char* label, bool (*probe)())
{
    bool passed = false;
    try {
        passed = probe();
    } catch (const winrt::hresult_error& error) {
        std::cerr << label << " error 0x" << std::hex << static_cast<unsigned>(error.code().value)
                  << std::dec << ": " << winrt::to_string(error.message()) << '\n';
    } catch (const std::exception& error) {
        std::cerr << label << " error: " << error.what() << '\n';
    }
    std::cout << label << ": " << (passed ? "PASS" : "FAIL") << '\n';
    return passed;
}
}

int main()
{
    winrt::init_apartment();
    SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);

    const bool graphics = RunProbe("Windows Graphics Capture and exclusion", ProbeGraphics);
    const bool audio = RunProbe("WASAPI Loopback", ProbeLoopback);
    return graphics && audio ? 0 : 1;
}
