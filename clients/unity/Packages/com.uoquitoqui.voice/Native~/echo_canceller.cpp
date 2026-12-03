// C interface over the WebRTC audio processing module: echo canceller (AEC3) and automatic gain.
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

UOQUITOQUI_EXPORT void* UoquitoquiEchoCancellerCreate(
    int captureSampleRate, int renderSampleRate, bool automaticGain, float minGainDb, float maxGainDb)
{
    rtc::scoped_refptr<webrtc::AudioProcessing> processing = webrtc::AudioProcessingBuilder().Create();
    if (processing == nullptr) return nullptr;

    webrtc::AudioProcessing::Config config;
    config.echo_canceller.enabled = true;
    config.echo_canceller.mobile_mode = false;
    config.high_pass_filter.enabled = true;
    // Brings a quiet or distant voice up to a common level, as browsers do. The adaptive gain
    // starts at zero, so the minimum is a fixed gain applied after it; the adaptive target is
    // lowered by the same amount to keep the final level where it was, under the limiter.
    webrtc::AudioProcessing::Config::GainController2& gain = config.gain_controller2;
    gain.enabled = automaticGain;
    gain.adaptive_digital.enabled = automaticGain;
    gain.fixed_digital.gain_db = minGainDb;
    gain.adaptive_digital.headroom_db += minGainDb;
    gain.adaptive_digital.max_gain_db = maxGainDb - minGainDb;
    gain.adaptive_digital.initial_gain_db = 0.0f;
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
