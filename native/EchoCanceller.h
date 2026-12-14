#pragma once
#include "AudioTimeline.h"
#include <speex/speex_echo.h>

namespace recorder_audio {

// Owned only by the writer. The loopback samples are read-only and both
// channels remain independent, including when the speaker signal is panned.
class EchoCanceller {
    static constexpr unsigned Tail = Rate * 160 / 1000;
    using State = std::unique_ptr<SpeexEchoState, decltype(&speex_echo_state_destroy)>;
    State state_{nullptr, speex_echo_state_destroy};
    unsigned tail_{};

    bool Start()
    {
        state_.reset(speex_echo_state_init_mc(Quantum, Tail, 2, 2));
        int rate = Rate;
        if (state_ && speex_echo_ctl(state_.get(), SPEEX_ECHO_SET_SAMPLING_RATE, &rate) != 0)
            state_.reset();
        return !!state_;
    }

    void Block(Stereo* mic, const Stereo* ref, unsigned count)
    {
        std::array<spx_int16_t, Quantum * 2> recorded{}, played{}, cleaned{};
        bool playback = false, audible = false;
        for (unsigned i = 0; i < count; ++i) {
            recorded[2*i] = mic[i].left;
            recorded[2*i+1] = mic[i].right;
            played[2*i] = ref[i].left;
            played[2*i+1] = ref[i].right;
            playback |= ref[i].left != 0 || ref[i].right != 0;
            audible |= mic[i].left != 0 || mic[i].right != 0;
        }
        if (playback) tail_ = Tail;
        else if (!tail_) return;
        else tail_ -= std::min(tail_, count);

        if (!state_ && !Start()) return;
        speex_echo_cancellation(state_.get(), recorded.data(), played.data(), cleaned.data());
        // Missing/muted input must never inject an inverted playback signal.
        if (!audible) return;
        for (unsigned i = 0; i < count; ++i)
            mic[i] = {cleaned[2*i], cleaned[2*i+1]};
    }

public:
    void Reset()
    {
        state_.reset();
        tail_ = 0;
    }

    void Process(Stereo* mic, const Stereo* ref, unsigned count)
    {
        for (unsigned i = 0; i < count; i += Quantum)
            Block(mic + i, ref + i, std::min(Quantum, count - i));
    }
};
}
