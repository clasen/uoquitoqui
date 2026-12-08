package com.uoquitoqui.voice;

import android.content.Context;
import android.media.MediaRecorder;
import android.util.Log;

import java.util.ArrayList;
import java.util.Collections;
import java.util.HashMap;
import java.util.List;
import java.util.Map;
import java.util.concurrent.ConcurrentLinkedQueue;

import org.json.JSONArray;
import org.json.JSONException;
import org.json.JSONObject;

import livekit.org.webrtc.AudioSource;
import livekit.org.webrtc.AudioTrack;
import livekit.org.webrtc.DataChannel;
import livekit.org.webrtc.IceCandidate;
import livekit.org.webrtc.MediaConstraints;
import livekit.org.webrtc.MediaStream;
import livekit.org.webrtc.PeerConnection;
import livekit.org.webrtc.PeerConnectionFactory;
import livekit.org.webrtc.RTCStats;
import livekit.org.webrtc.RTCStatsReport;
import livekit.org.webrtc.SdpObserver;
import livekit.org.webrtc.SessionDescription;
import livekit.org.webrtc.audio.JavaAudioDeviceModule;

/**
 * Audio-only WebRTC for the Unity package, driven by AndroidVoiceBridge.cs from the Unity main
 * thread. Nothing here throws to the caller and nothing calls back into Unity: every result and
 * every WebRTC callback is queued as a JSON event until poll(). The WebRTC library is loaded by
 * start(), never before.
 */
public final class VoiceBridge {
    private static final String TAG = "uoquitoqui";
    private static final String STREAM_ID = "voice";

    private final ConcurrentLinkedQueue<JSONObject> events = new ConcurrentLinkedQueue<>();
    private final Map<Integer, Peer> peers = new HashMap<>();
    private JavaAudioDeviceModule audioDevice;
    private PeerConnectionFactory factory;
    private AudioSource audioSource;
    private AudioTrack localTrack;

    /** Returns null once WebRTC is running, or what went wrong. */
    public String start(Context context) {
        try {
            Context application = context.getApplicationContext();
            PeerConnectionFactory.initialize(
                    PeerConnectionFactory.InitializationOptions.builder(application).createInitializationOptions());
            // Many phones cancel too little echo on their own, so WebRTC's software canceller
            // and noise suppressor run instead of the device's.
            audioDevice = JavaAudioDeviceModule.builder(application)
                    .setAudioSource(MediaRecorder.AudioSource.VOICE_COMMUNICATION)
                    .setUseHardwareAcousticEchoCanceler(false)
                    .setUseHardwareNoiseSuppressor(false)
                    .setAudioRecordErrorCallback(new RecordErrors())
                    .setAudioTrackErrorCallback(new TrackErrors())
                    .createAudioDeviceModule();
            factory = PeerConnectionFactory.builder().setAudioDeviceModule(audioDevice).createPeerConnectionFactory();
            audioSource = factory.createAudioSource(new MediaConstraints());
            localTrack = factory.createAudioTrack(STREAM_ID, audioSource);
            return null;
        } catch (Throwable error) {
            stop();
            return "WebRTC could not start: " + describe(error);
        }
    }

    public void stop() {
        for (Peer peer : new ArrayList<>(peers.values())) dispose(peer);
        peers.clear();
        try {
            if (localTrack != null) localTrack.dispose();
        } catch (Throwable error) {
            Log.w(TAG, "stop: local track", error);
        }
        try {
            if (audioSource != null) audioSource.dispose();
        } catch (Throwable error) {
            Log.w(TAG, "stop: audio source", error);
        }
        try {
            if (factory != null) factory.dispose();
        } catch (Throwable error) {
            Log.w(TAG, "stop: factory", error);
        }
        try {
            if (audioDevice != null) audioDevice.release();
        } catch (Throwable error) {
            Log.w(TAG, "stop: audio device", error);
        }
        localTrack = null;
        audioSource = null;
        factory = null;
        audioDevice = null;
        events.clear();
    }

    public void setMuted(boolean muted) {
        try {
            if (localTrack != null) localTrack.setEnabled(!muted);
        } catch (Throwable error) {
            fail("setMuted", error);
        }
    }

    public void createPeer(int id, String iceServersJson, boolean relayOnly) {
        try {
            PeerConnection.RTCConfiguration configuration =
                    new PeerConnection.RTCConfiguration(parseIceServers(iceServersJson));
            configuration.sdpSemantics = PeerConnection.SdpSemantics.UNIFIED_PLAN;
            configuration.iceTransportsType =
                    relayOnly ? PeerConnection.IceTransportsType.RELAY : PeerConnection.IceTransportsType.ALL;

            Peer peer = new Peer(id);
            peer.connection = factory.createPeerConnection(configuration, peer);
            if (peer.connection == null) throw new IllegalStateException("createPeerConnection returned null");
            peers.put(id, peer);
            peer.connection.addTrack(localTrack, Collections.singletonList(STREAM_ID));
        } catch (Throwable error) {
            fail("createPeer", error);
        }
    }

    public void createOffer(int id, int operation) {
        try {
            Peer peer = peers.get(id);
            if (peer == null) return;
            peer.connection.createOffer(new Result(peer, operation), new MediaConstraints());
        } catch (Throwable error) {
            fail("createOffer", error);
        }
    }

    public void createAnswer(int id, int operation) {
        try {
            Peer peer = peers.get(id);
            if (peer == null) return;
            peer.connection.createAnswer(new Result(peer, operation), new MediaConstraints());
        } catch (Throwable error) {
            fail("createAnswer", error);
        }
    }

    public void setLocalDescription(int id, int operation, String type, String sdp) {
        try {
            Peer peer = peers.get(id);
            if (peer == null) return;
            peer.connection.setLocalDescription(new Result(peer, operation), description(type, sdp));
        } catch (Throwable error) {
            fail("setLocalDescription", error);
        }
    }

    public void setRemoteDescription(int id, int operation, String type, String sdp) {
        try {
            Peer peer = peers.get(id);
            if (peer == null) return;
            peer.connection.setRemoteDescription(new Result(peer, operation), description(type, sdp));
        } catch (Throwable error) {
            fail("setRemoteDescription", error);
        }
    }

    public void addIceCandidate(int id, int operation, String candidate, String sdpMid, int sdpMLineIndex) {
        try {
            Peer peer = peers.get(id);
            if (peer == null) return;
            boolean added = peer.connection.addIceCandidate(new IceCandidate(sdpMid, sdpMLineIndex, candidate));
            JSONObject event = peer.event("operation").put("operation", operation).put("ok", added);
            if (!added) event.put("error", "The candidate was rejected");
            events.add(event.put("state", peer.signalingState));
        } catch (Throwable error) {
            fail("addIceCandidate", error);
        }
    }

    public void restartIce(int id) {
        try {
            Peer peer = peers.get(id);
            if (peer != null) peer.connection.restartIce();
        } catch (Throwable error) {
            fail("restartIce", error);
        }
    }

    /** Queues a "levels" event with the microphone level sent to the peer and the level received from it. */
    public void requestLevels(int id) {
        try {
            final Peer peer = peers.get(id);
            if (peer == null) return;
            peer.connection.getStats(report -> {
                try {
                    events.add(peer.event("levels")
                            .put("local", audioLevel(report, "media-source"))
                            .put("remote", audioLevel(report, "inbound-rtp")));
                } catch (Throwable error) {
                    Log.w(TAG, "requestLevels", error);
                }
            });
        } catch (Throwable error) {
            fail("requestLevels", error);
        }
    }

    public void closePeer(int id) {
        Peer peer = peers.remove(id);
        if (peer != null) dispose(peer);
    }

    /** Everything reported since the last call as {"events":[...]}, or null when there is nothing. */
    public String poll() {
        try {
            JSONObject event = events.poll();
            if (event == null) return null;
            JSONArray batch = new JSONArray();
            for (; event != null; event = events.poll()) batch.put(event);
            return new JSONObject().put("events", batch).toString();
        } catch (Throwable error) {
            Log.e(TAG, "poll", error);
            return null;
        }
    }

    private static void dispose(Peer peer) {
        try {
            peer.connection.dispose();
        } catch (Throwable error) {
            Log.w(TAG, "closePeer", error);
        }
    }

    /** Tells Unity that voice can no longer be used. */
    private void fail(String step, Throwable error) {
        Log.e(TAG, step, error);
        fail(step + ": " + describe(error));
    }

    private void fail(String message) {
        try {
            events.add(new JSONObject().put("kind", "error").put("error", message));
        } catch (JSONException impossible) {
            Log.e(TAG, message, impossible);
        }
    }

    private static String describe(Throwable error) {
        String message = error.getMessage();
        return message == null ? error.getClass().getSimpleName() : error.getClass().getSimpleName() + ": " + message;
    }

    private static List<PeerConnection.IceServer> parseIceServers(String json) throws JSONException {
        List<PeerConnection.IceServer> servers = new ArrayList<>();
        JSONArray entries = new JSONObject(json).getJSONArray("iceServers");
        for (int i = 0; i < entries.length(); i++) {
            JSONObject entry = entries.getJSONObject(i);
            JSONArray urlEntries = entry.getJSONArray("urls");
            List<String> urls = new ArrayList<>();
            for (int u = 0; u < urlEntries.length(); u++) urls.add(urlEntries.getString(u));
            servers.add(PeerConnection.IceServer.builder(urls)
                    .setUsername(entry.optString("username", ""))
                    .setPassword(entry.optString("credential", ""))
                    .createIceServer());
        }
        return servers;
    }

    private static SessionDescription description(String type, String sdp) {
        switch (type) {
            case "offer": return new SessionDescription(SessionDescription.Type.OFFER, sdp);
            case "answer": return new SessionDescription(SessionDescription.Type.ANSWER, sdp);
            case "pranswer": return new SessionDescription(SessionDescription.Type.PRANSWER, sdp);
            case "rollback": return new SessionDescription(SessionDescription.Type.ROLLBACK, sdp);
            default: throw new IllegalArgumentException("Unknown SDP type '" + type + "'");
        }
    }

    private static String sdpType(SessionDescription.Type type) {
        switch (type) {
            case OFFER: return "offer";
            case ANSWER: return "answer";
            case PRANSWER: return "pranswer";
            case ROLLBACK: return "rollback";
            default: throw new IllegalArgumentException("Unknown SDP type " + type);
        }
    }

    private static String signalingState(PeerConnection.SignalingState state) {
        switch (state) {
            case STABLE: return "stable";
            case HAVE_LOCAL_OFFER: return "have-local-offer";
            case HAVE_LOCAL_PRANSWER: return "have-local-pranswer";
            case HAVE_REMOTE_OFFER: return "have-remote-offer";
            case HAVE_REMOTE_PRANSWER: return "have-remote-pranswer";
            case CLOSED: return "closed";
            default: throw new IllegalArgumentException("Unknown signaling state " + state);
        }
    }

    private static String iceState(PeerConnection.IceConnectionState state) {
        switch (state) {
            case NEW: return "new";
            case CHECKING: return "checking";
            case CONNECTED: return "connected";
            case COMPLETED: return "completed";
            case FAILED: return "failed";
            case DISCONNECTED: return "disconnected";
            case CLOSED: return "closed";
            default: throw new IllegalArgumentException("Unknown ICE state " + state);
        }
    }

    /** The audioLevel of the first audio entry of the given stats type, or 0 when there is none yet. */
    private static double audioLevel(RTCStatsReport report, String type) {
        for (RTCStats stats : report.getStatsMap().values()) {
            if (!type.equals(stats.getType())) continue;
            Map<String, Object> members = stats.getMembers();
            if (!"audio".equals(members.get("kind"))) continue;
            Object level = members.get("audioLevel");
            if (level instanceof Number) return ((Number) level).doubleValue();
        }
        return 0;
    }

    /** One peer connection. Its observer methods run on WebRTC's signaling thread. */
    private final class Peer implements PeerConnection.Observer {
        final int id;
        PeerConnection connection;
        /** Kept here so that late callbacks never have to ask a connection that may be gone. */
        volatile String signalingState = "stable";

        Peer(int id) {
            this.id = id;
        }

        JSONObject event(String kind) throws JSONException {
            return new JSONObject().put("kind", kind).put("peer", id);
        }

        @Override
        public void onSignalingChange(PeerConnection.SignalingState state) {
            try {
                signalingState = signalingState(state);
                events.add(event("signaling").put("state", signalingState));
            } catch (Throwable error) {
                fail("onSignalingChange", error);
            }
        }

        @Override
        public void onIceConnectionChange(PeerConnection.IceConnectionState state) {
            try {
                events.add(event("ice").put("state", iceState(state)));
            } catch (Throwable error) {
                fail("onIceConnectionChange", error);
            }
        }

        @Override
        public void onIceCandidate(IceCandidate candidate) {
            try {
                events.add(event("candidate")
                        .put("candidate", candidate.sdp)
                        .put("sdpMid", candidate.sdpMid)
                        .put("sdpMLineIndex", candidate.sdpMLineIndex));
            } catch (Throwable error) {
                fail("onIceCandidate", error);
            }
        }

        @Override
        public void onRenegotiationNeeded() {
            try {
                events.add(event("negotiation"));
            } catch (Throwable error) {
                fail("onRenegotiationNeeded", error);
            }
        }

        @Override
        public void onIceConnectionReceivingChange(boolean receiving) {
        }

        @Override
        public void onIceGatheringChange(PeerConnection.IceGatheringState state) {
        }

        @Override
        public void onIceCandidatesRemoved(IceCandidate[] candidates) {
        }

        @Override
        public void onAddStream(MediaStream stream) {
        }

        @Override
        public void onRemoveStream(MediaStream stream) {
        }

        @Override
        public void onDataChannel(DataChannel channel) {
        }
    }

    /** Reports how one createOffer, createAnswer or setDescription call ended. */
    private final class Result implements SdpObserver {
        private final Peer peer;
        private final int operation;

        Result(Peer peer, int operation) {
            this.peer = peer;
            this.operation = operation;
        }

        @Override
        public void onCreateSuccess(SessionDescription description) {
            try {
                events.add(done(true).put("type", sdpType(description.type)).put("sdp", description.description));
            } catch (Throwable error) {
                fail("onCreateSuccess", error);
            }
        }

        @Override
        public void onSetSuccess() {
            try {
                events.add(done(true));
            } catch (Throwable error) {
                fail("onSetSuccess", error);
            }
        }

        @Override
        public void onCreateFailure(String error) {
            onFailure(error);
        }

        @Override
        public void onSetFailure(String error) {
            onFailure(error);
        }

        private void onFailure(String message) {
            try {
                events.add(done(false).put("error", message == null ? "" : message));
            } catch (Throwable error) {
                fail("onFailure", error);
            }
        }

        private JSONObject done(boolean ok) throws JSONException {
            return peer.event("operation")
                    .put("operation", operation)
                    .put("ok", ok)
                    .put("state", peer.signalingState);
        }
    }

    private final class RecordErrors implements JavaAudioDeviceModule.AudioRecordErrorCallback {
        @Override
        public void onWebRtcAudioRecordInitError(String message) {
            fail("The microphone could not be opened: " + message);
        }

        @Override
        public void onWebRtcAudioRecordStartError(
                JavaAudioDeviceModule.AudioRecordStartErrorCode code, String message) {
            fail("The microphone could not start: " + message);
        }

        @Override
        public void onWebRtcAudioRecordError(String message) {
            fail("The microphone stopped: " + message);
        }
    }

    private final class TrackErrors implements JavaAudioDeviceModule.AudioTrackErrorCallback {
        @Override
        public void onWebRtcAudioTrackInitError(String message) {
            fail("Voice playback could not be opened: " + message);
        }

        @Override
        public void onWebRtcAudioTrackStartError(
                JavaAudioDeviceModule.AudioTrackStartErrorCode code, String message) {
            fail("Voice playback could not start: " + message);
        }

        @Override
        public void onWebRtcAudioTrackError(String message) {
            fail("Voice playback stopped: " + message);
        }
    }
}
