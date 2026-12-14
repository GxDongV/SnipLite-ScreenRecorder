#pragma once

#include <audioclient.h>
#include <mmdeviceapi.h>
#include <algorithm>
#include <array>
#include <cstdint>
#include <limits>
#include <vector>
#include <string>
#include <thread>
#include "AudioTimeline.h"

namespace recorder_audio {

constexpr UINT32 SampleRate = Rate;
constexpr UINT32 Channels = 2;
constexpr UINT32 BlockAlign = Channels * sizeof(std::int16_t);
constexpr LONGLONG TicksPerSecond = 10'000'000;
constexpr UINT32 Mic = 1;
constexpr UINT32 System = 2;

inline std::int64_t SamplePosition(std::uint64_t ticks) noexcept
{
    return ticks / TicksPerSecond * SampleRate + (ticks % TicksPerSecond) * SampleRate / TicksPerSecond;
}

inline std::uint64_t ClockTicks() noexcept
{
    static const auto frequency = [] {
        LARGE_INTEGER value{};
        QueryPerformanceFrequency(&value);
        return value.QuadPart;
    }();
    LARGE_INTEGER counter{};
    QueryPerformanceCounter(&counter);
    return counter.QuadPart / frequency * TicksPerSecond
        + counter.QuadPart % frequency * TicksPerSecond / frequency;
}

class Source {
public:
    void Open(EDataFlow flow, const std::wstring& id, HANDLE ready = nullptr)
    {
        auto enumerator = winrt::create_instance<IMMDeviceEnumerator>(__uuidof(MMDeviceEnumerator));
        winrt::com_ptr<IMMDevice> endpoint;
        if (id.empty())
            winrt::check_hresult(enumerator->GetDefaultAudioEndpoint(flow, eConsole, endpoint.put()));
        else
            winrt::check_hresult(enumerator->GetDevice(id.c_str(), endpoint.put()));
        winrt::check_hresult(endpoint->Activate(__uuidof(IAudioClient), CLSCTX_ALL, nullptr, client_.put_void()));

        const WAVEFORMATEX format{WAVE_FORMAT_PCM, Channels, SampleRate, SampleRate * BlockAlign, BlockAlign, 16, 0};
        DWORD flags = AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM | AUDCLNT_STREAMFLAGS_SRC_DEFAULT_QUALITY;
        if (flow == eRender) flags |= AUDCLNT_STREAMFLAGS_LOOPBACK;
        if (ready) flags |= AUDCLNT_STREAMFLAGS_EVENTCALLBACK;
        winrt::check_hresult(client_->Initialize(AUDCLNT_SHAREMODE_SHARED, flags, 2'000'000, 0, &format, nullptr));
        if (ready) winrt::check_hresult(client_->SetEventHandle(ready));
        winrt::check_hresult(client_->GetService(__uuidof(IAudioCaptureClient), reader_.put_void()));
        winrt::check_hresult(client_->Start());
    }

    ~Source() { if (client_) client_->Stop(); }
    UINT32 Peak() const noexcept { return peak_; }

    void Drain(Timeline* timeline = nullptr, Frame origin = 0)
    {
        int peak = 0;
        for (unsigned packet = 0; packet < 64; ++packet) {
            UINT32 available{};
            winrt::check_hresult(reader_->GetNextPacketSize(&available));
            if (!available) break;
            BYTE* bytes{};
            UINT32 frames{};
            DWORD flags{};
            UINT64 device{}, time{};
            winrt::check_hresult(reader_->GetBuffer(&bytes, &frames, &flags, &device, &time));
            if (!frames) break;
            const bool valid = !(flags & AUDCLNT_BUFFERFLAGS_TIMESTAMP_ERROR) && time;
            const auto first = valid ? SamplePosition(time) : SamplePosition(ClockTicks()) - frames;
            const auto* pcm = flags & AUDCLNT_BUFFERFLAGS_SILENT ? nullptr : reinterpret_cast<const Stereo*>(bytes);
            if (pcm) {
                for (UINT32 i = 0; i < frames; ++i)
                    peak = std::max({peak, std::abs(int(pcm[i].left)), std::abs(int(pcm[i].right))});
            }
            if (timeline && origin)
                clock_.Submit(*timeline, pcm, frames, first - origin, device, valid,
                              (flags & AUDCLNT_BUFFERFLAGS_DATA_DISCONTINUITY) != 0);
            winrt::check_hresult(reader_->ReleaseBuffer(frames));
        }
        const auto now = ClockTicks();
        if (peak >= static_cast<int>(peak_) || now - peakTime_ >= TicksPerSecond / 8) {
            peak_ = static_cast<UINT32>(peak);
            peakTime_ = now;
        }
    }

private:
    winrt::com_ptr<IAudioClient> client_;
    winrt::com_ptr<IAudioCaptureClient> reader_;
    PacketClock clock_;
    UINT32 peak_{};
    std::uint64_t peakTime_{};
};

inline std::wstring DefaultEndpoint(EDataFlow flow)
{
    auto enumerator = winrt::create_instance<IMMDeviceEnumerator>(__uuidof(MMDeviceEnumerator));
    winrt::com_ptr<IMMDevice> endpoint;
    winrt::check_hresult(enumerator->GetDefaultAudioEndpoint(flow, eConsole, endpoint.put()));
    LPWSTR raw{};
    winrt::check_hresult(endpoint->GetId(&raw));
    std::unique_ptr<wchar_t, decltype(&CoTaskMemFree)> id(raw, CoTaskMemFree);
    return id.get();
}

// COM, GetBuffer and ReleaseBuffer all stay on the owning endpoint thread.
class Input {
    std::thread thread_;
    winrt::handle cancel_;
    std::atomic<UINT32> peak_{};
    std::atomic<bool> active_{};
    std::atomic<UINT32> generation_{};
    Timeline timeline_;
    std::wstring id_;

    void Run(EDataFlow flow, const std::atomic<Frame>& origin) noexcept
    {
        if (FAILED(CoInitializeEx(nullptr, COINIT_MULTITHREADED))) return;
        winrt::handle ready(CreateEventW(nullptr, FALSE, FALSE, nullptr));
        HANDLE signals[]{cancel_.get(), ready.get()};
        bool poll = !ready;
        while (WaitForSingleObject(cancel_.get(), 0) == WAIT_TIMEOUT) {
            try {
                const auto id = id_.empty() ? DefaultEndpoint(flow) : id_;
                Source source;
                try { source.Open(flow, id, poll ? nullptr : ready.get()); }
                catch (...) {
                    if (!poll) { poll = true; continue; }
                    throw;
                }
                ++generation_;
                active_ = true;
                auto checkAt = GetTickCount64() + 1000;
                for (;;) {
                    const auto result = WaitForMultipleObjects(poll ? 1 : 2, signals, FALSE, poll ? 8 : 40);
                    if (result == WAIT_FAILED) winrt::throw_last_error();
                    source.Drain(&timeline_, origin.load());
                    peak_ = source.Peak();
                    if (result == WAIT_OBJECT_0) break;
                    if (id_.empty() && GetTickCount64() >= checkAt) {
                        if (DefaultEndpoint(flow) != id) break;
                        checkAt = GetTickCount64() + 1000;
                    }
                }
            } catch (...) {
                active_ = false;
                peak_ = 0;
                if (WaitForSingleObject(cancel_.get(), 500) != WAIT_TIMEOUT) break;
            }
            active_ = false;
            peak_ = 0;
        }
        CoUninitialize();
    }

public:
    ~Input() { Stop(); }

    void Stop() noexcept
    {
        if (!thread_.joinable()) return;
        SetEvent(cancel_.get());
        thread_.join();
        cancel_.close();
        active_ = false;
        peak_ = 0;
    }

    void Configure(bool on, EDataFlow flow, const std::wstring& id, const std::atomic<Frame>& origin)
    {
        if (!on || id != id_) Stop();
        if (!on || thread_.joinable()) return;
        id_ = id;
        timeline_.Prepare();
        cancel_.attach(CreateEventW(nullptr, TRUE, FALSE, nullptr));
        if (!cancel_) winrt::throw_last_error();
        thread_ = std::thread([this, flow, &origin] { Run(flow, origin); });
    }

    UINT32 Generation() const noexcept { return generation_.load(); }
    bool Active() const noexcept { return active_.load(); }
    UINT32 Peak() const noexcept { return peak_.load(); }
    void Read(Frame first, Stereo* dst, unsigned count)
    {
        if (!timeline_.Read(first, dst, count)) winrt::throw_hresult(HRESULT_FROM_WIN32(ERROR_BUFFER_OVERFLOW));
    }
};
}
