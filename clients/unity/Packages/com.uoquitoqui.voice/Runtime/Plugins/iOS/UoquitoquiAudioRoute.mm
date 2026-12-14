#import <AVFoundation/AVFoundation.h>
#import <LiveKitWebRTC/LiveKitWebRTC.h>

static bool UsingReceiver(RTC_OBJC_TYPE(RTCAudioSession)* session)
{
    NSArray<AVAudioSessionPortDescription*>* outputs = session.currentRoute.outputs;
    return outputs.count == 1 && [outputs.firstObject.portType isEqualToString:AVAudioSessionPortBuiltInReceiver];
}

// Routes voice output to the loudspeaker, or to the receiver / connected headset.
// A connected wired or Bluetooth headset always takes precedence over both.
// The session is configured through WebRTC, which owns it during a call.
extern "C" void UoquitoquiSetSpeakerphone(bool enabled)
{
    AVAudioSessionCategoryOptions options = AVAudioSessionCategoryOptionAllowBluetooth;

    RTC_OBJC_TYPE(RTCAudioSessionConfiguration)* configuration =
        [RTC_OBJC_TYPE(RTCAudioSessionConfiguration) webRTCConfiguration];
    configuration.category = AVAudioSessionCategoryPlayAndRecord;
    configuration.mode = AVAudioSessionModeVoiceChat;
    configuration.categoryOptions = options;
    [RTC_OBJC_TYPE(RTCAudioSessionConfiguration) setWebRTCConfiguration:configuration];

    RTC_OBJC_TYPE(RTCAudioSession)* session = [RTC_OBJC_TYPE(RTCAudioSession) sharedInstance];
    [session lockForConfiguration];
    @try
    {
        NSError* error = nil;
        if (![session setCategory:AVAudioSessionCategoryPlayAndRecord
                             mode:AVAudioSessionModeVoiceChat
                          options:options
                            error:&error])
        {
            NSLog(@"[uoquitoqui] setCategory failed: %@", error);
            return;
        }
        if (enabled && !UsingReceiver(session)) return;
        AVAudioSessionPortOverride port = enabled ? AVAudioSessionPortOverrideSpeaker : AVAudioSessionPortOverrideNone;
        if (![session overrideOutputAudioPort:port error:&error])
        {
            NSLog(@"[uoquitoqui] overrideOutputAudioPort failed: %@", error);
        }
    }
    @catch (NSException* exception)
    {
        NSLog(@"[uoquitoqui] setSpeakerphone: %@", exception);
    }
    @finally
    {
        [session unlockForConfiguration];
    }
}

// iOS clears a speaker override when the audio route changes, including headset removal.
extern "C" void UoquitoquiSyncSpeakerphone()
{
    if (UsingReceiver([RTC_OBJC_TYPE(RTCAudioSession) sharedInstance])) UoquitoquiSetSpeakerphone(true);
}
