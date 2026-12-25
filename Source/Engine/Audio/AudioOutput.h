#pragma once

#include <cstdint>
#include <memory>

class AudioOutput
{
public:
    AudioOutput();
    ~AudioOutput();

    AudioOutput(const AudioOutput&) = delete;
    AudioOutput& operator=(const AudioOutput&) = delete;

    bool Initialize(bool SilentMode, uint32_t SampleRate = 48000);
    void Shutdown();

    bool IsActive() const;
    bool GetStatus(uint32_t* OutSampleRate, uint32_t* OutQueuedFrames) const;
    bool SubmitSamples(const float* InterleavedStereo, uint32_t FrameCount);
    void Clear();

private:
    struct Impl;
    std::unique_ptr<Impl> State;
};
