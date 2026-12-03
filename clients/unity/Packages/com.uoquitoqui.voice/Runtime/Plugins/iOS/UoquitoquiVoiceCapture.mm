#import <AudioToolbox/AudioToolbox.h>
#import <Foundation/Foundation.h>
#include <atomic>
#include <cstring>
#include <vector>

// Microphone capture through the Voice Processing I/O unit, which cancels the echo of what
// the device is playing. The capture thread fills a ring that the game thread drains.
namespace
{
const AudioUnitElement kOutputBus = 0;
const AudioUnitElement kInputBus = 1;
const int kRingSeconds = 1;

AudioUnit gUnit = nullptr;
std::vector<float> gRing;
std::atomic<uint64_t> gWritten{0};
std::atomic<uint64_t> gRead{0};

OSStatus OnCaptured(void*, AudioUnitRenderActionFlags* flags, const AudioTimeStamp* time, UInt32 bus, UInt32 frames, AudioBufferList*)
{
    // A null mData makes the unit lend its own buffer.
    AudioBufferList captured;
    captured.mNumberBuffers = 1;
    captured.mBuffers[0].mNumberChannels = 1;
    captured.mBuffers[0].mDataByteSize = frames * sizeof(float);
    captured.mBuffers[0].mData = nullptr;
    OSStatus status = AudioUnitRender(gUnit, flags, time, bus, frames, &captured);
    if (status != noErr) return status;

    // When the game thread falls behind, the newest samples are the ones dropped.
    const uint64_t written = gWritten.load(std::memory_order_relaxed);
    const uint64_t space = gRing.size() - (written - gRead.load(std::memory_order_acquire));
    const uint64_t count = frames < space ? frames : space;
    const float* samples = static_cast<const float*>(captured.mBuffers[0].mData);
    for (uint64_t i = 0; i < count; i++) gRing[(written + i) % gRing.size()] = samples[i];
    gWritten.store(written + count, std::memory_order_release);
    return noErr;
}

// Voice plays through Unity; the unit's own output stays silent.
OSStatus OnRender(void*, AudioUnitRenderActionFlags* flags, const AudioTimeStamp*, UInt32, UInt32, AudioBufferList* output)
{
    for (UInt32 i = 0; i < output->mNumberBuffers; i++) memset(output->mBuffers[i].mData, 0, output->mBuffers[i].mDataByteSize);
    *flags |= kAudioUnitRenderAction_OutputIsSilence;
    return noErr;
}

bool Check(OSStatus status, const char* step)
{
    if (status == noErr) return true;
    NSLog(@"[uoquitoqui] %s failed: %d", step, (int)status);
    return false;
}

bool Configure(int sampleRate)
{
    UInt32 enabled = 1;
    if (!Check(AudioUnitSetProperty(gUnit, kAudioOutputUnitProperty_EnableIO, kAudioUnitScope_Input, kInputBus, &enabled, sizeof(enabled)), "enable input")) return false;

    AudioStreamBasicDescription format = {};
    format.mSampleRate = sampleRate;
    format.mFormatID = kAudioFormatLinearPCM;
    format.mFormatFlags = kAudioFormatFlagsNativeFloatPacked;
    format.mChannelsPerFrame = 1;
    format.mBitsPerChannel = 8 * sizeof(float);
    format.mBytesPerFrame = sizeof(float);
    format.mBytesPerPacket = sizeof(float);
    format.mFramesPerPacket = 1;
    if (!Check(AudioUnitSetProperty(gUnit, kAudioUnitProperty_StreamFormat, kAudioUnitScope_Output, kInputBus, &format, sizeof(format)), "set capture format")) return false;
    if (!Check(AudioUnitSetProperty(gUnit, kAudioUnitProperty_StreamFormat, kAudioUnitScope_Input, kOutputBus, &format, sizeof(format)), "set render format")) return false;

    AURenderCallbackStruct capture = {OnCaptured, nullptr};
    if (!Check(AudioUnitSetProperty(gUnit, kAudioOutputUnitProperty_SetInputCallback, kAudioUnitScope_Global, kInputBus, &capture, sizeof(capture)), "set capture callback")) return false;
    AURenderCallbackStruct render = {OnRender, nullptr};
    if (!Check(AudioUnitSetProperty(gUnit, kAudioUnitProperty_SetRenderCallback, kAudioUnitScope_Input, kOutputBus, &render, sizeof(render)), "set render callback")) return false;

    // Unity's output counts as "other audio", which voice processing turns down: keep that minimal.
    if (@available(iOS 17.0, *))
    {
        AUVoiceIOOtherAudioDuckingConfiguration ducking = {};
        ducking.mEnableAdvancedDucking = false;
        ducking.mDuckingLevel = kAUVoiceIOOtherAudioDuckingLevelMin;
        if (!Check(AudioUnitSetProperty(gUnit, kAUVoiceIOProperty_OtherAudioDuckingConfiguration, kAudioUnitScope_Global, kOutputBus, &ducking, sizeof(ducking)), "set ducking")) return false;
    }

    if (!Check(AudioUnitInitialize(gUnit), "initialize")) return false;
    return Check(AudioOutputUnitStart(gUnit), "start");
}
}

extern "C" void UoquitoquiVoiceCaptureStop()
{
    if (gUnit == nullptr) return;
    AudioOutputUnitStop(gUnit);
    AudioUnitUninitialize(gUnit);
    AudioComponentInstanceDispose(gUnit);
    gUnit = nullptr;
}

extern "C" bool UoquitoquiVoiceCaptureStart(int sampleRate)
{
    UoquitoquiVoiceCaptureStop();

    AudioComponentDescription description = {};
    description.componentType = kAudioUnitType_Output;
    description.componentSubType = kAudioUnitSubType_VoiceProcessingIO;
    description.componentManufacturer = kAudioUnitManufacturer_Apple;
    AudioComponent component = AudioComponentFindNext(nullptr, &description);
    if (component == nullptr || !Check(AudioComponentInstanceNew(component, &gUnit), "create voice processing unit"))
    {
        gUnit = nullptr;
        return false;
    }

    gRing.assign(sampleRate * kRingSeconds, 0.0f);
    gWritten.store(0);
    gRead.store(0);
    if (Configure(sampleRate)) return true;

    AudioComponentInstanceDispose(gUnit);
    gUnit = nullptr;
    return false;
}

extern "C" int UoquitoquiVoiceCaptureRead(float* samples, int maxFrames)
{
    if (gUnit == nullptr) return 0;
    const uint64_t read = gRead.load(std::memory_order_relaxed);
    const uint64_t available = gWritten.load(std::memory_order_acquire) - read;
    const uint64_t count = available < (uint64_t)maxFrames ? available : (uint64_t)maxFrames;
    for (uint64_t i = 0; i < count; i++) samples[i] = gRing[(read + i) % gRing.size()];
    gRead.store(read + count, std::memory_order_release);
    return (int)count;
}
