#ifndef NOMINMAX
#define NOMINMAX
#endif

#include <windows.h>
#include <mmsystem.h>

#include <array>
#include <atomic>
#include <cmath>
#include <cstdint>
#include <cstring>
#include <mutex>
#include <string>
#include <thread>
#include <vector>

#include "Audio/AudioOutput.h"
#include "Logging/EngineLog.h"

namespace
{
    constexpr uint32_t AudioDefaultSampleRate = 48000;
    constexpr uint32_t AudioChannelCount = 2;
    constexpr uint32_t AudioBufferCount = 4;
    constexpr uint32_t AudioBufferFrames = 1024;
    constexpr uint32_t AudioRingCapacityFrames = 16384;
    constexpr DWORD AudioWaitTimeoutMs = 20;
}

struct AudioOutput::Impl
{
    HWAVEOUT DeviceHandle = nullptr;
    HANDLE BufferEvent = nullptr;
    std::array<WAVEHDR, AudioBufferCount> Headers{};
    std::array<bool, AudioBufferCount> HeaderPrepared{};
    std::array<std::array<int16_t, AudioBufferFrames * AudioChannelCount>, AudioBufferCount> PcmBuffers{};

    mutable std::mutex RingMutex;
    std::vector<float> RingBuffer;
    uint32_t RingReadFrame = 0;
    uint32_t RingWriteFrame = 0;
    uint32_t RingCountFrames = 0;
    bool ResetRequested = false;

    std::atomic<uint32_t> SampleRateValue{ AudioDefaultSampleRate };
    std::atomic<bool> Active{ false };
    std::atomic<bool> StopRequested{ false };
    std::thread WorkerThread;

    void FillPcmBuffer(int16_t* OutPcm, uint32_t FrameCount)
    {
        const uint32_t TotalSamples = FrameCount * AudioChannelCount;
        std::array<float, AudioBufferFrames * AudioChannelCount> TempFloat{};
        uint32_t FramesRead = 0;

        {
            std::lock_guard<std::mutex> Lock(RingMutex);
            FramesRead = RingCountFrames < FrameCount ? RingCountFrames : FrameCount;
            if (FramesRead > 0)
            {
                const uint32_t TailFrames = AudioRingCapacityFrames - RingReadFrame;
                const uint32_t FirstChunkFrames = TailFrames < FramesRead ? TailFrames : FramesRead;
                const uint32_t FirstChunkSamples = FirstChunkFrames * AudioChannelCount;
                std::memcpy(
                    TempFloat.data(),
                    RingBuffer.data() + static_cast<size_t>(RingReadFrame) * AudioChannelCount,
                    static_cast<size_t>(FirstChunkSamples) * sizeof(float));

                const uint32_t SecondChunkFrames = FramesRead - FirstChunkFrames;
                if (SecondChunkFrames > 0)
                {
                    std::memcpy(
                        TempFloat.data() + FirstChunkSamples,
                        RingBuffer.data(),
                        static_cast<size_t>(SecondChunkFrames) * AudioChannelCount * sizeof(float));
                }

                RingReadFrame = (RingReadFrame + FramesRead) % AudioRingCapacityFrames;
                RingCountFrames -= FramesRead;
            }
        }

        const uint32_t ReadSamples = FramesRead * AudioChannelCount;
        for (uint32_t SampleIndex = 0; SampleIndex < ReadSamples; ++SampleIndex)
        {
            float Sample = TempFloat[SampleIndex];
            if (!std::isfinite(Sample))
            {
                Sample = 0.0f;
            }
            else if (Sample > 1.0f)
            {
                Sample = 1.0f;
            }
            else if (Sample < -1.0f)
            {
                Sample = -1.0f;
            }

            const long Quantized = std::lround(Sample * 32767.0f);
            if (Quantized > 32767)
            {
                OutPcm[SampleIndex] = 32767;
            }
            else if (Quantized < -32768)
            {
                OutPcm[SampleIndex] = -32768;
            }
            else
            {
                OutPcm[SampleIndex] = static_cast<int16_t>(Quantized);
            }
        }

        if (ReadSamples < TotalSamples)
        {
            std::memset(
                OutPcm + ReadSamples,
                0,
                static_cast<size_t>(TotalSamples - ReadSamples) * sizeof(int16_t));
        }
    }

    void WorkerLoop()
    {
        while (!StopRequested.load(std::memory_order_acquire))
        {
            bool DoReset = false;
            {
                std::lock_guard<std::mutex> Lock(RingMutex);
                if (ResetRequested)
                {
                    ResetRequested = false;
                    DoReset = true;
                }
            }

            if (DoReset)
            {
                waveOutReset(DeviceHandle);
            }

            if (StopRequested.load(std::memory_order_acquire))
            {
                break;
            }

            bool SubmittedAny = false;
            for (uint32_t Index = 0; Index < AudioBufferCount; ++Index)
            {
                if (StopRequested.load(std::memory_order_acquire))
                {
                    break;
                }

                if ((Headers[Index].dwFlags & WHDR_DONE) == 0)
                {
                    continue;
                }

                FillPcmBuffer(PcmBuffers[Index].data(), AudioBufferFrames);
                const MMRESULT WriteResult = waveOutWrite(
                    DeviceHandle,
                    &Headers[Index],
                    sizeof(WAVEHDR));
                if (WriteResult != MMSYSERR_NOERROR)
                {
                    EngineLog::Warning(
                        "Audio",
                        "waveOutWrite failed (error=" + std::to_string(WriteResult) + "); degrading to silent mode");
                    Active.store(false, std::memory_order_release);
                    return;
                }

                SubmittedAny = true;
            }

            if (StopRequested.load(std::memory_order_acquire))
            {
                break;
            }

            if (!SubmittedAny)
            {
                WaitForSingleObject(BufferEvent, AudioWaitTimeoutMs);
            }
        }
    }

    void ReleaseDeviceResources()
    {
        if (DeviceHandle != nullptr)
        {
            waveOutReset(DeviceHandle);
            for (uint32_t Index = 0; Index < AudioBufferCount; ++Index)
            {
                if (HeaderPrepared[Index])
                {
                    waveOutUnprepareHeader(DeviceHandle, &Headers[Index], sizeof(WAVEHDR));
                    HeaderPrepared[Index] = false;
                }
            }
            waveOutClose(DeviceHandle);
            DeviceHandle = nullptr;
        }

        if (BufferEvent != nullptr)
        {
            CloseHandle(BufferEvent);
            BufferEvent = nullptr;
        }
    }
};

AudioOutput::AudioOutput()
    : State(std::make_unique<Impl>())
{
}

AudioOutput::~AudioOutput()
{
    Shutdown();
}

bool AudioOutput::Initialize(bool SilentMode, uint32_t SampleRate)
{
    Shutdown();

    const uint32_t ResolvedSampleRate = SampleRate != 0 ? SampleRate : AudioDefaultSampleRate;
    State->SampleRateValue.store(ResolvedSampleRate, std::memory_order_release);

    if (SilentMode)
    {
        State->Active.store(false, std::memory_order_release);
        return true;
    }

    State->BufferEvent = CreateEventW(nullptr, FALSE, FALSE, nullptr);
    if (State->BufferEvent == nullptr)
    {
        EngineLog::Warning("Audio", "CreateEventW failed; degrading to silent mode");
        State->Active.store(false, std::memory_order_release);
        return true;
    }

    WAVEFORMATEX Format{};
    Format.wFormatTag = WAVE_FORMAT_PCM;
    Format.nChannels = static_cast<WORD>(AudioChannelCount);
    Format.nSamplesPerSec = ResolvedSampleRate;
    Format.wBitsPerSample = 16;
    Format.nBlockAlign = static_cast<WORD>((Format.nChannels * Format.wBitsPerSample) / 8);
    Format.nAvgBytesPerSec = Format.nSamplesPerSec * Format.nBlockAlign;
    Format.cbSize = 0;

    const MMRESULT OpenResult = waveOutOpen(
        &State->DeviceHandle,
        WAVE_MAPPER,
        &Format,
        reinterpret_cast<DWORD_PTR>(State->BufferEvent),
        0,
        CALLBACK_EVENT);
    if (OpenResult != MMSYSERR_NOERROR)
    {
        EngineLog::Warning(
            "Audio",
            "waveOutOpen failed (error=" + std::to_string(OpenResult) + "); degrading to silent mode");
        State->ReleaseDeviceResources();
        State->Active.store(false, std::memory_order_release);
        return true;
    }

    for (uint32_t Index = 0; Index < AudioBufferCount; ++Index)
    {
        State->PcmBuffers[Index].fill(0);
        std::memset(&State->Headers[Index], 0, sizeof(WAVEHDR));
        State->Headers[Index].lpData = reinterpret_cast<LPSTR>(State->PcmBuffers[Index].data());
        State->Headers[Index].dwBufferLength = static_cast<DWORD>(
            AudioBufferFrames * AudioChannelCount * sizeof(int16_t));

        const MMRESULT PrepareResult = waveOutPrepareHeader(
            State->DeviceHandle,
            &State->Headers[Index],
            sizeof(WAVEHDR));
        if (PrepareResult != MMSYSERR_NOERROR)
        {
            EngineLog::Warning(
                "Audio",
                "waveOutPrepareHeader failed (error=" + std::to_string(PrepareResult) + "); degrading to silent mode");
            State->ReleaseDeviceResources();
            State->Active.store(false, std::memory_order_release);
            return true;
        }

        State->HeaderPrepared[Index] = true;
    }

    {
        std::lock_guard<std::mutex> Lock(State->RingMutex);
        State->RingBuffer.assign(
            static_cast<size_t>(AudioRingCapacityFrames) * AudioChannelCount,
            0.0f);
        State->RingReadFrame = 0;
        State->RingWriteFrame = 0;
        State->RingCountFrames = 0;
        State->ResetRequested = false;
    }

    for (uint32_t Index = 0; Index < AudioBufferCount; ++Index)
    {
        const MMRESULT WriteResult = waveOutWrite(
            State->DeviceHandle,
            &State->Headers[Index],
            sizeof(WAVEHDR));
        if (WriteResult != MMSYSERR_NOERROR)
        {
            EngineLog::Warning(
                "Audio",
                "Initial waveOutWrite failed (error=" + std::to_string(WriteResult) + "); degrading to silent mode");
            State->ReleaseDeviceResources();
            State->Active.store(false, std::memory_order_release);
            return true;
        }
    }

    State->StopRequested.store(false, std::memory_order_release);
    State->Active.store(true, std::memory_order_release);
    State->WorkerThread = std::thread([this]()
    {
        State->WorkerLoop();
    });
    return true;
}

void AudioOutput::Shutdown()
{
    if (!State)
    {
        return;
    }

    State->Active.store(false, std::memory_order_release);
    State->StopRequested.store(true, std::memory_order_release);

    if (State->BufferEvent != nullptr)
    {
        SetEvent(State->BufferEvent);
    }

    if (State->WorkerThread.joinable())
    {
        State->WorkerThread.join();
    }

    State->ReleaseDeviceResources();

    {
        std::lock_guard<std::mutex> Lock(State->RingMutex);
        State->RingReadFrame = 0;
        State->RingWriteFrame = 0;
        State->RingCountFrames = 0;
        State->ResetRequested = false;
    }
}

bool AudioOutput::IsActive() const
{
    return State && State->Active.load(std::memory_order_acquire);
}

bool AudioOutput::GetStatus(uint32_t* OutSampleRate, uint32_t* OutQueuedFrames) const
{
    if (!State)
    {
        if (OutSampleRate != nullptr)
        {
            *OutSampleRate = AudioDefaultSampleRate;
        }
        if (OutQueuedFrames != nullptr)
        {
            *OutQueuedFrames = 0;
        }
        return false;
    }

    if (OutSampleRate != nullptr)
    {
        *OutSampleRate = State->SampleRateValue.load(std::memory_order_acquire);
    }

    if (!State->Active.load(std::memory_order_acquire))
    {
        if (OutQueuedFrames != nullptr)
        {
            *OutQueuedFrames = 0;
        }
        return false;
    }

    if (OutQueuedFrames != nullptr)
    {
        std::lock_guard<std::mutex> Lock(State->RingMutex);
        *OutQueuedFrames = State->RingCountFrames;
    }

    return true;
}

bool AudioOutput::SubmitSamples(const float* InterleavedStereo, uint32_t FrameCount)
{
    if (!State || !State->Active.load(std::memory_order_acquire))
    {
        return false;
    }

    if (FrameCount == 0)
    {
        return true;
    }

    if (InterleavedStereo == nullptr)
    {
        return false;
    }

    std::lock_guard<std::mutex> Lock(State->RingMutex);
    const uint32_t FreeFrames = AudioRingCapacityFrames - State->RingCountFrames;
    const uint32_t FramesToWrite = FrameCount < FreeFrames ? FrameCount : FreeFrames;
    if (FramesToWrite == 0)
    {
        return false;
    }

    const uint32_t TailFrames = AudioRingCapacityFrames - State->RingWriteFrame;
    const uint32_t FirstChunkFrames = TailFrames < FramesToWrite ? TailFrames : FramesToWrite;
    const uint32_t FirstChunkSamples = FirstChunkFrames * AudioChannelCount;
    std::memcpy(
        State->RingBuffer.data() + static_cast<size_t>(State->RingWriteFrame) * AudioChannelCount,
        InterleavedStereo,
        static_cast<size_t>(FirstChunkSamples) * sizeof(float));

    const uint32_t SecondChunkFrames = FramesToWrite - FirstChunkFrames;
    if (SecondChunkFrames > 0)
    {
        std::memcpy(
            State->RingBuffer.data(),
            InterleavedStereo + FirstChunkSamples,
            static_cast<size_t>(SecondChunkFrames) * AudioChannelCount * sizeof(float));
    }

    State->RingWriteFrame = (State->RingWriteFrame + FramesToWrite) % AudioRingCapacityFrames;
    State->RingCountFrames += FramesToWrite;
    return true;
}

void AudioOutput::Clear()
{
    if (!State)
    {
        return;
    }

    {
        std::lock_guard<std::mutex> Lock(State->RingMutex);
        State->RingReadFrame = 0;
        State->RingWriteFrame = 0;
        State->RingCountFrames = 0;
        if (State->Active.load(std::memory_order_acquire))
        {
            State->ResetRequested = true;
        }
    }

    if (State->BufferEvent != nullptr)
    {
        SetEvent(State->BufferEvent);
    }
}
