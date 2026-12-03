// C interface over the echo canceller (AEC3) of the WebRTC audio processing module.
// Both streams are mono and arrive in frames of exactly 10 ms.
#include <modules/audio_processing/include/audio_processing.h>

#define UOQUITOQUI_EXPORT extern "C" __attribute__((visibility("default")))

namespace
{
struct EchoCanceller
{
    rtc::scoped_refptr<webrtc::AudioProcessing> processing;
    webrtc::StreamConfig capture;
    webrtc::StreamConfig render;
};
}

UOQUITOQUI_EXPORT void* UoquitoquiEchoCancellerCreate(int captureSampleRate, int renderSampleRate)
{
    rtc::scoped_refptr<webrtc::AudioProcessing> processing = webrtc::AudioProcessingBuilder().Create();
    if (processing == nullptr) return nullptr;

    webrtc::AudioProcessing::Config config;
    config.echo_canceller.enabled = true;
    config.echo_canceller.mobile_mode = false;
    config.high_pass_filter.enabled = true;
    processing->ApplyConfig(config);

    return new EchoCanceller{processing, webrtc::StreamConfig(captureSampleRate, 1), webrtc::StreamConfig(renderSampleRate, 1)};
}

UOQUITOQUI_EXPORT void UoquitoquiEchoCancellerDestroy(void* handle)
{
    delete static_cast<EchoCanceller*>(handle);
}

// What the loudspeaker is about to play. Returns 0 on success.
UOQUITOQUI_EXPORT int UoquitoquiEchoCancellerRender(void* handle, float* frame)
{
    EchoCanceller* canceller = static_cast<EchoCanceller*>(handle);
    float* const channels[] = {frame};
    return canceller->processing->ProcessReverseStream(channels, canceller->render, canceller->render, channels);
}

// What the microphone captured, cleaned in place. Returns 0 on success.
UOQUITOQUI_EXPORT int UoquitoquiEchoCancellerCapture(void* handle, float* frame)
{
    EchoCanceller* canceller = static_cast<EchoCanceller*>(handle);
    float* const channels[] = {frame};
    return canceller->processing->ProcessStream(channels, canceller->capture, canceller->capture, channels);
}
