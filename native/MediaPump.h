#pragma once
#include "RecorderAudio.h"
#include "RecorderWave.h"
#include "EchoCanceller.h"
#include <deque>
#include <condition_variable>
#include <cstring>

namespace recorder_audio {

// Only the writer thread calls WriteSample during MP4 recording. Capture is
// independent of the sink and both tracks use the same pause-adjusted clock.
class MediaPump {
    IMFSinkWriter* sink_{};
    winrt::handle retry_;
    DWORD video_{}, audio_{};
    WaveWriter microphone_, system_;
    std::atomic<Frame> origin_{};
    Input mic_, loopback_;
    std::wstring micId_, loopbackId_;
    MixGain gain_;
    EchoCanceller echo_;
    struct EchoMode { Frame frame; bool enabled; };
    std::deque<EchoMode> modes_;
    bool suppress_{}, requestedEcho_{};
    UINT32 micGeneration_{}, systemGeneration_{};

    // Changes follow the recording timeline, even if the sink is 60 ms behind.
    void UpdateEcho(bool enabled)
    {
        const auto micId = mic_.Generation(), systemId = loopback_.Generation();
        if (requestedEcho_ == enabled && micGeneration_ == micId && systemGeneration_ == systemId) return;
        requestedEcho_ = enabled;
        micGeneration_ = micId;
        systemGeneration_ = systemId;
        std::scoped_lock guard(lock_);
        const auto frame = SamplePosition(Elapsed());
        if (!modes_.empty() && modes_.back().frame == frame) modes_.pop_back();
        modes_.push_back({frame, enabled});
    }

    void RemoveEcho(Stereo* mic, const Stereo* loop, unsigned count)
    {
        for (unsigned i = 0; i < count; i += Quantum) {
            bool reset = false;
            {
                std::scoped_lock guard(lock_);
                while (!modes_.empty() && modes_.front().frame <= written_ + i) {
                    suppress_ = modes_.front().enabled;
                    modes_.pop_front();
                    reset = true;
                }
            }
            if (reset) echo_.Reset();
            if (suppress_) echo_.Process(mic + i, loop + i, std::min(Quantum, count - i));
        }
    }
    Frame written_{};
    std::mutex lock_;
    std::condition_variable wake_;
    std::thread writer_;
    HRESULT error_ = S_OK;
    LONGLONG start_{}, pause_{}, stop_{}, lastPts_ = -1;
    bool abort_{};
    winrt::com_ptr<IMFSample> pending_;

    LONGLONG Elapsed() const noexcept
    {
        if (!start_) return 0;
        if (stop_) return stop_;
        const auto now = pause_ ? pause_ : static_cast<LONGLONG>(ClockTicks());
        return now - start_;
    }

    void WriteAudio(Frame until, bool flush)
    {
        constexpr unsigned chunk = Quantum * 2;
        std::array<Stereo, chunk> mic, loop, mix;
        while (written_ < until) {
            const auto n = static_cast<unsigned>(std::min<Frame>(chunk, until - written_));
            if (!flush && n < chunk) return;
            mic_.Read(written_, mic.data(), n);
            loopback_.Read(written_, loop.data(), n);
            RemoveEcho(mic.data(), loop.data(), n);
            const DWORD bytes = n * BlockAlign;
            microphone_.Append(mic.data(), bytes);
            system_.Append(loop.data(), bytes);
            for (unsigned i = 0; i < n; ++i) mix[i] = gain_.Mix(loop[i], mic[i]);

            winrt::com_ptr<IMFMediaBuffer> buffer;
            winrt::check_hresult(MFCreateMemoryBuffer(bytes, buffer.put()));
            BYTE* output{};
            winrt::check_hresult(buffer->Lock(&output, nullptr, nullptr));
            std::memcpy(output, mix.data(), bytes);
            winrt::check_hresult(buffer->Unlock());
            winrt::check_hresult(buffer->SetCurrentLength(bytes));
            winrt::com_ptr<IMFSample> sample;
            winrt::check_hresult(MFCreateSample(sample.put()));
            winrt::check_hresult(sample->AddBuffer(buffer.get()));
            const auto start = written_ * TicksPerSecond / Rate;
            const auto end = (written_ + n) * TicksPerSecond / Rate;
            winrt::check_hresult(sample->SetSampleTime(start));
            winrt::check_hresult(sample->SetSampleDuration(end - start));
            winrt::check_hresult(sink_->WriteSample(audio_, sample.get()));
            written_ += n;
        }
    }

    // Limit uncompressed video waiting inside the async encoder as well as
    // our own queue. Always keep moving audio while waiting for a video slot.
    void WriteVideo(IMFSample* sample)
    {
        DWORD bytes{};
        winrt::check_hresult(sample->GetTotalLength(&bytes));
        MF_SINK_WRITER_STATISTICS stats{};
        stats.cb = sizeof(stats);
        const auto limit = std::max<DWORD>(bytes * 3, 12 * 1024 * 1024);
        const auto deadline = GetTickCount64() + 100;
        while (SUCCEEDED(sink_->GetStatistics(video_, &stats)) &&
               stats.dwByteCountQueued >= limit && GetTickCount64() < deadline) {
            std::unique_lock guard(lock_);
            if (abort_) return;
            auto target = SamplePosition(Elapsed());
            guard.unlock();
            WriteAudio(target - Rate * 60 / 1000, false);
            if (!retry_) retry_.attach(CreateWaitableTimerExW(nullptr, nullptr,
                CREATE_WAITABLE_TIMER_HIGH_RESOLUTION, TIMER_MODIFY_STATE | SYNCHRONIZE));
            LARGE_INTEGER due{};
            due.QuadPart = -10000;
            if (retry_ && SetWaitableTimer(retry_.get(), &due, 0, nullptr, nullptr, FALSE))
                WaitForSingleObject(retry_.get(), 10);
            else Sleep(1);
        }
        winrt::check_hresult(sink_->WriteSample(video_, sample));
    }

    void WriteLoop()
    {
        for (;;) {
            std::unique_lock guard(lock_);
            wake_.wait_for(guard, std::chrono::milliseconds(10), [this] {
                return abort_ || stop_ || pending_;
            });
            if (abort_) return;
            auto video = std::move(pending_);
            const bool ending = stop_ != 0;
            const auto now = Elapsed();
            guard.unlock();
            wake_.notify_one();

            if (video) WriteVideo(video.get());
            // Keep 60 ms in reserve for WASAPI delivery and the resampler tail.
            const auto target = SamplePosition(now);
            WriteAudio(ending ? target : target - Rate * 60 / 1000, ending);
            if (ending) return;
        }
    }

    void Run() noexcept
    {
        const HRESULT init = CoInitializeEx(nullptr, COINIT_MULTITHREADED);
        try {
            winrt::check_hresult(init);
            WriteLoop();
        } catch (...) {
            std::scoped_lock guard(lock_);
            error_ = winrt::to_hresult();
            wake_.notify_all();
        }
        if (SUCCEEDED(init)) CoUninitialize();
    }

public:
    ~MediaPump() { Close(); }

    void Open(IMFSinkWriter* sink, DWORD video, DWORD audio, const wchar_t* mic, const wchar_t* system)
    {
        sink_ = sink;
        video_ = video;
        audio_ = audio;
        microphone_.Open(mic);
        system_.Open(system);
        writer_ = std::thread([this] { Run(); });
    }

    void SetDevices(const wchar_t* mic, const wchar_t* system)
    {
        micId_ = mic ? mic : L"";
        loopbackId_ = system ? system : L"";
    }

    bool cancelEcho = true;

    UINT32 Update(UINT32 requested, bool paused, UINT32& micPeak, UINT32& systemPeak)
    {
        micPeak = systemPeak = 0;
        if (!writer_.joinable()) return 0;
        {
            std::scoped_lock guard(lock_);
            if (paused && !pause_) pause_ = ClockTicks();
            if (!paused && pause_) {
                if (start_) {
                    start_ += static_cast<LONGLONG>(ClockTicks()) - pause_;
                    origin_ = SamplePosition(start_);
                }
                pause_ = 0;
            }
        }
        mic_.Configure(!paused && (requested & Mic), eCapture, micId_, origin_);
        loopback_.Configure(!paused && (requested & System), eRender, loopbackId_, origin_);
        UpdateEcho(cancelEcho && !paused && mic_.Active() && loopback_.Active());
        micPeak = mic_.Peak();
        systemPeak = loopback_.Peak();
        return (mic_.Active() ? Mic : 0u) | (loopback_.Active() ? System : 0u);
    }

    LONGLONG Duration()
    {
        std::scoped_lock guard(lock_);
        return Elapsed();
    }

    void Fail(HRESULT hr) noexcept
    {
        std::scoped_lock guard(lock_);
        error_ = hr;
        wake_.notify_all();
    }

    LONGLONG Timestamp()
    {
        std::scoped_lock guard(lock_);
        winrt::check_hresult(error_);
        if (!start_) {
            start_ = ClockTicks();
            origin_ = SamplePosition(start_);
            return lastPts_ = 0;
        }
        lastPts_ = std::max(lastPts_ + 1, Elapsed());
        return lastPts_;
    }

    void Submit(winrt::com_ptr<IMFSample> sample)
    {
        std::unique_lock guard(lock_);
        wake_.wait(guard, [this] { return !pending_ || FAILED(error_); });
        winrt::check_hresult(error_);
        pending_ = std::move(sample);
        guard.unlock();
        wake_.notify_one();
    }

    void Finish()
    {
        if (!writer_.joinable()) return;
        LONGLONG end;
        {
            std::scoped_lock guard(lock_);
            end = std::max(Elapsed(), lastPts_ + 1);
            if (!pause_) pause_ = ClockTicks();
        }
        mic_.Stop();
        loopback_.Stop();
        {
            std::scoped_lock guard(lock_);
            stop_ = std::max<LONGLONG>(end, 1);
        }
        wake_.notify_one();
        writer_.join();
        winrt::check_hresult(error_);
        microphone_.Finish();
        system_.Finish();
    }

    void Close() noexcept
    {
        if (!writer_.joinable()) return;
        {
            std::scoped_lock guard(lock_);
            abort_ = true;
        }
        wake_.notify_all();
        mic_.Stop();
        loopback_.Stop();
        writer_.join();
    }
};
}
