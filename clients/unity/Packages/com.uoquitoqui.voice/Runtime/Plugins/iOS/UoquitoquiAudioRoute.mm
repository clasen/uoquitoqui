#import <AVFoundation/AVFoundation.h>

// Routes voice output to the loudspeaker, or to the receiver / connected headset.
// A connected wired or Bluetooth headset always takes precedence over both.
// The voice chat mode is the one the echo cancellation of UoquitoquiVoiceCapture runs in.
extern "C" void UoquitoquiSetSpeakerphone(bool enabled)
{
    AVAudioSession* session = [AVAudioSession sharedInstance];
    AVAudioSessionCategoryOptions options = AVAudioSessionCategoryOptionAllowBluetooth;
    if (enabled) options |= AVAudioSessionCategoryOptionDefaultToSpeaker;

    NSError* error = nil;
    if (![session setCategory:AVAudioSessionCategoryPlayAndRecord mode:AVAudioSessionModeVoiceChat options:options error:&error])
    {
        NSLog(@"[uoquitoqui] setCategory failed: %@", error);
        return;
    }
    AVAudioSessionPortOverride port = enabled ? AVAudioSessionPortOverrideSpeaker : AVAudioSessionPortOverrideNone;
    if (![session overrideOutputAudioPort:port error:&error])
    {
        NSLog(@"[uoquitoqui] overrideOutputAudioPort failed: %@", error);
    }
}
