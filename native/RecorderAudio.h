#pragma once

#include <audioclient.h>
#include <mmdeviceapi.h>
#include <algorithm>
#include <array>
#include <cstdint>
#include <limits>
#include <vector>
#include <string>

namespace recorder_audio {

constexpr UINT32 SampleRate = 48000;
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
    static constexpr size_t Capacity = SampleRate / 2;

    struct Sample {
        std::int64_t position = -1;
        std::int16_t left{};
        std::int16_t right{};
    };

public:
    void Open(EDataFlow flow, const std::wstring& id, bool bufferSamples = true)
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
        winrt::check_hresult(client_->Initialize(AUDCLNT_SHAREMODE_SHARED, flags, 2'000'000, 0, &format, nullptr));
        winrt::check_hresult(client_->GetService(__uuidof(IAudioCaptureClient), reader_.put_void()));
        if (bufferSamples) samples_.resize(Capacity);
        winrt::check_hresult(client_->Start());
    }

    void Close() noexcept
    {
        if (client_) client_->Stop();
        reader_ = nullptr;
        client_ = nullptr;
        samples_.clear();
        peak_ = 0;
        peakTime_ = 0;
    }

    ~Source() { Close(); }

    UINT32 Peak() const noexcept { return peak_; }

    void Drain()
    {
        int peak = 0;
        for (unsigned packet = 0; packet < 64; ++packet) {
            UINT32 available{};
            winrt::check_hresult(reader_->GetNextPacketSize(&available));
            if (!available) break;

            BYTE* bytes{};
            UINT32 frames{};
            DWORD flags{};
            UINT64 time{};
            winrt::check_hresult(reader_->GetBuffer(&bytes, &frames, &flags, nullptr, &time));
            if (frames > 0) {
                const auto first = (flags & AUDCLNT_BUFFERFLAGS_TIMESTAMP_ERROR) || !time
                    ? SamplePosition(ClockTicks()) - frames : SamplePosition(time);
                const bool silent = (flags & AUDCLNT_BUFFERFLAGS_SILENT) || bytes == nullptr;
                const auto* pcm = reinterpret_cast<const std::int16_t*>(bytes);
                for (UINT32 i = 0; i < frames; ++i) {
                    const auto position = first + i;
                    const auto entry = silent ? Sample{position, 0, 0}
                        : Sample{position, pcm[i * Channels], pcm[i * Channels + 1]};
                    if (!samples_.empty()) samples_[static_cast<size_t>(position) % Capacity] = entry;
                    peak = std::max({peak, std::abs(static_cast<int>(entry.left)), std::abs(static_cast<int>(entry.right))});
                }
                winrt::check_hresult(reader_->ReleaseBuffer(frames));
            }
        }

        const auto now = ClockTicks();
        if (peak >= static_cast<int>(peak_) || now - peakTime_ >= TicksPerSecond / 8) {
            peak_ = static_cast<UINT32>(peak);
            peakTime_ = now;
        }
    }

    void Mix(std::int64_t first, UINT32 frames, std::int32_t* result) const noexcept
    {
        for (UINT32 i = 0; i < frames; ++i) {
            const auto position = first + i;
            const auto& entry = samples_[static_cast<size_t>(position) % Capacity];
            if (entry.position != position) continue;
            result[i * Channels] += entry.left;
            result[i * Channels + 1] += entry.right;
        }
    }

private:
    winrt::com_ptr<IAudioClient> client_;
    winrt::com_ptr<IAudioCaptureClient> reader_;
    std::vector<Sample> samples_;
    UINT32 peak_{};
    std::uint64_t peakTime_{};
};

class Mixer {
public:
    void SetDevices(const wchar_t* microphone, const wchar_t* systemSound)
    {
        std::array<std::wstring, 2> devices{microphone ? microphone : L"", systemSound ? systemSound : L""};
        for (size_t i = 0; i < devices_.size(); ++i) {
            if (devices_[i] == devices[i]) continue;
            devices_[i].swap(devices[i]);
            const UINT32 mask = 1u << i;
            if (active_ & mask) sources_[i].Close();
            active_ &= ~mask;
            requested_ &= ~mask;
        }
    }

    void SetSources(UINT32 requested) noexcept
    {
        const auto changed = requested_ ^ requested;
        requested_ = requested;
        for (size_t i = 0; i < sources_.size(); ++i) {
            const UINT32 mask = 1u << i;
            if (!(changed & mask)) continue;
            if (!(requested & mask)) {
                sources_[i].Close();
                active_ &= ~mask;
            }
            else {
                try {
                    sources_[i].Open(i == 0 ? eCapture : eRender, devices_[i]);
                    active_ |= mask;
                }
                catch (...) { sources_[i].Close(); }
            }
        }
    }

    UINT32 Active() const noexcept { return active_; }
    UINT32 Peak(size_t index) const noexcept { return sources_[index].Peak(); }

    void Drain() noexcept
    {
        for (size_t i = 0; i < sources_.size(); ++i) {
            const UINT32 mask = 1u << i;
            if (!(active_ & mask)) continue;
            try { sources_[i].Drain(); }
            catch (...) {
                sources_[i].Close();
                active_ &= ~mask;
            }
        }
    }

    void ResetClock() noexcept { next_ = 0; }

    void Write(UINT32 frames, std::int16_t* pcm, UINT32 channels = Mic | System, bool advance = true)
    {
        // Leave one video frame for WASAPI to deliver the samples that precede it.
        const auto latest = SamplePosition(ClockTicks()) - SampleRate / 20;
        if (!next_ || latest - next_ > SampleRate / 4) next_ = latest - frames;
        mixed_.resize(frames * Channels);
        std::fill(mixed_.begin(), mixed_.end(), 0);
        for (size_t i = 0; i < sources_.size(); ++i) {
            if ((active_ & channels) & (1u << i)) sources_[i].Mix(next_, frames, mixed_.data());
        }
        if (advance) next_ += frames;

        constexpr int low = std::numeric_limits<std::int16_t>::min();
        constexpr int high = std::numeric_limits<std::int16_t>::max();
        for (size_t i = 0; i < mixed_.size(); ++i) {
            pcm[i] = static_cast<std::int16_t>(std::clamp(mixed_[i], low, high));
        }
    }

private:
    std::array<Source, 2> sources_;
    std::array<std::wstring, 2> devices_;
    std::vector<std::int32_t> mixed_;
    UINT32 requested_{};
    UINT32 active_{};
    std::int64_t next_{};
};

}
