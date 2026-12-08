# VoiceBridge is called by name from C#, and the WebRTC classes from native code.
-keep class com.uoquitoqui.voice.** { *; }
-keep class livekit.org.webrtc.** { *; }
-keep class livekit.org.jni_zero.** { *; }
