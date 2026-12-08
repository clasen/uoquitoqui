#import <Foundation/Foundation.h>
#import <LiveKitWebRTC/LiveKitWebRTC.h>

#if !__has_feature(objc_arc)
#error UoquitoquiVoiceBridge.mm must be compiled with -fobjc-arc
#endif

// Audio-only WebRTC for the Unity package, driven by IosVoiceBridge.cs from the Unity main
// thread. Nothing here throws to the caller and nothing calls back into Unity: every result and
// every WebRTC callback is queued as an event until UoquitoquiVoicePoll.

static NSString* const kStreamId = @"voice";

static NSString* SignalingStateName(RTC_OBJC_TYPE(RTCSignalingState) state)
{
    switch (state)
    {
        case RTC_OBJC_TYPE(RTCSignalingStateStable): return @"stable";
        case RTC_OBJC_TYPE(RTCSignalingStateHaveLocalOffer): return @"have-local-offer";
        case RTC_OBJC_TYPE(RTCSignalingStateHaveLocalPrAnswer): return @"have-local-pranswer";
        case RTC_OBJC_TYPE(RTCSignalingStateHaveRemoteOffer): return @"have-remote-offer";
        case RTC_OBJC_TYPE(RTCSignalingStateHaveRemotePrAnswer): return @"have-remote-pranswer";
        case RTC_OBJC_TYPE(RTCSignalingStateClosed): return @"closed";
    }
    return nil;
}

static NSString* IceStateName(RTC_OBJC_TYPE(RTCIceConnectionState) state)
{
    switch (state)
    {
        case RTC_OBJC_TYPE(RTCIceConnectionStateNew): return @"new";
        case RTC_OBJC_TYPE(RTCIceConnectionStateChecking): return @"checking";
        case RTC_OBJC_TYPE(RTCIceConnectionStateConnected): return @"connected";
        case RTC_OBJC_TYPE(RTCIceConnectionStateCompleted): return @"completed";
        case RTC_OBJC_TYPE(RTCIceConnectionStateFailed): return @"failed";
        case RTC_OBJC_TYPE(RTCIceConnectionStateDisconnected): return @"disconnected";
        case RTC_OBJC_TYPE(RTCIceConnectionStateClosed): return @"closed";
        case RTC_OBJC_TYPE(RTCIceConnectionStateCount): return nil;
    }
    return nil;
}

static NSString* SdpTypeName(RTC_OBJC_TYPE(RTCSdpType) type)
{
    switch (type)
    {
        case RTC_OBJC_TYPE(RTCSdpTypeOffer): return @"offer";
        case RTC_OBJC_TYPE(RTCSdpTypeAnswer): return @"answer";
        case RTC_OBJC_TYPE(RTCSdpTypePrAnswer): return @"pranswer";
        case RTC_OBJC_TYPE(RTCSdpTypeRollback): return @"rollback";
    }
    return nil;
}

static RTC_OBJC_TYPE(RTCSessionDescription)* MakeDescription(const char* type, const char* sdp)
{
    NSString* name = [NSString stringWithUTF8String:type];
    NSDictionary<NSString*, NSNumber*>* types = @{
        @"offer": @(RTC_OBJC_TYPE(RTCSdpTypeOffer)),
        @"answer": @(RTC_OBJC_TYPE(RTCSdpTypeAnswer)),
        @"pranswer": @(RTC_OBJC_TYPE(RTCSdpTypePrAnswer)),
        @"rollback": @(RTC_OBJC_TYPE(RTCSdpTypeRollback)),
    };
    NSNumber* value = types[name];
    if (value == nil)
    {
        [NSException raise:NSInvalidArgumentException format:@"Unknown SDP type '%@'", name];
    }
    return [[RTC_OBJC_TYPE(RTCSessionDescription) alloc]
        initWithType:(RTC_OBJC_TYPE(RTCSdpType))value.integerValue
                 sdp:[NSString stringWithUTF8String:sdp]];
}

/** The audioLevel of the first audio entry of the given stats type, or 0 when there is none yet. */
static NSNumber* AudioLevel(RTC_OBJC_TYPE(RTCStatisticsReport)* report, NSString* type)
{
    for (RTC_OBJC_TYPE(RTCStatistics)* entry in report.statistics.allValues)
    {
        if (![entry.type isEqualToString:type]) continue;
        if (![entry.values[@"kind"] isEqual:@"audio"]) continue;
        NSObject* level = entry.values[@"audioLevel"];
        if ([level isKindOfClass:[NSNumber class]]) return (NSNumber*)level;
    }
    return @0;
}

@class UoquitoquiVoiceEngine;

/** One peer connection. Its delegate methods run on WebRTC's signaling thread. */
@interface UoquitoquiVoicePeer : NSObject <RTC_OBJC_TYPE(RTCPeerConnectionDelegate)>
@property(nonatomic, readonly) int peerId;
@property(nonatomic, weak, readonly) UoquitoquiVoiceEngine* engine;
@property(nonatomic, strong) RTC_OBJC_TYPE(RTCPeerConnection)* connection;
/** Kept here so that late callbacks never have to ask a connection that may be gone. */
@property(atomic, copy) NSString* signalingState;
- (instancetype)initWithId:(int)peerId engine:(UoquitoquiVoiceEngine*)engine;
- (NSMutableDictionary*)event:(NSString*)kind;
- (void)finish:(int)operation error:(NSError*)error description:(RTC_OBJC_TYPE(RTCSessionDescription)*)description;
@end

@interface UoquitoquiVoiceEngine : NSObject <RTC_OBJC_TYPE(RTCAudioSessionDelegate)>
@property(nonatomic, strong) RTC_OBJC_TYPE(RTCPeerConnectionFactory)* factory;
@property(nonatomic, strong) RTC_OBJC_TYPE(RTCAudioSource)* audioSource;
@property(nonatomic, strong) RTC_OBJC_TYPE(RTCAudioTrack)* localTrack;
@property(nonatomic, strong) NSMutableDictionary<NSNumber*, UoquitoquiVoicePeer*>* peers;
- (void)add:(NSDictionary*)event;
- (void)fail:(NSString*)message;
- (NSArray*)takeEvents;
@end

@implementation UoquitoquiVoiceEngine
{
    NSMutableArray* _events;
    NSLock* _lock;
}

- (instancetype)init
{
    self = [super init];
    if (self)
    {
        _events = [NSMutableArray array];
        _lock = [[NSLock alloc] init];
        _peers = [NSMutableDictionary dictionary];
    }
    return self;
}

- (void)add:(NSDictionary*)event
{
    [_lock lock];
    [_events addObject:event];
    [_lock unlock];
}

/** Tells Unity that voice can no longer be used. */
- (void)fail:(NSString*)message
{
    NSLog(@"[uoquitoqui] %@", message);
    [self add:@{@"kind": @"error", @"error": message}];
}

- (NSArray*)takeEvents
{
    [_lock lock];
    NSArray* taken = _events.count > 0 ? [_events copy] : nil;
    [_events removeAllObjects];
    [_lock unlock];
    return taken;
}

- (void)audioSessionMediaServerTerminated:(RTC_OBJC_TYPE(RTCAudioSession)*)session
{
    [self fail:@"The audio system of the phone stopped"];
}

@end

@implementation UoquitoquiVoicePeer

- (instancetype)initWithId:(int)peerId engine:(UoquitoquiVoiceEngine*)engine
{
    self = [super init];
    if (self)
    {
        _peerId = peerId;
        _engine = engine;
        _signalingState = @"stable";
    }
    return self;
}

- (NSMutableDictionary*)event:(NSString*)kind
{
    return [@{@"kind": kind, @"peer": @(_peerId)} mutableCopy];
}

- (void)finish:(int)operation error:(NSError*)error description:(RTC_OBJC_TYPE(RTCSessionDescription)*)description
{
    NSMutableDictionary* event = [self event:@"operation"];
    event[@"operation"] = @(operation);
    event[@"ok"] = @(error == nil);
    event[@"state"] = self.signalingState;
    if (error != nil) event[@"error"] = error.localizedDescription ?: @"";
    if (error == nil && description != nil)
    {
        event[@"type"] = SdpTypeName(description.type);
        event[@"sdp"] = description.sdp;
    }
    [_engine add:event];
}

- (void)peerConnection:(RTC_OBJC_TYPE(RTCPeerConnection)*)peerConnection
    didChangeSignalingState:(RTC_OBJC_TYPE(RTCSignalingState))stateChanged
{
    NSString* name = SignalingStateName(stateChanged);
    if (name == nil) return;
    self.signalingState = name;
    NSMutableDictionary* event = [self event:@"signaling"];
    event[@"state"] = name;
    [_engine add:event];
}

- (void)peerConnection:(RTC_OBJC_TYPE(RTCPeerConnection)*)peerConnection
    didChangeIceConnectionState:(RTC_OBJC_TYPE(RTCIceConnectionState))newState
{
    NSString* name = IceStateName(newState);
    if (name == nil) return;
    NSMutableDictionary* event = [self event:@"ice"];
    event[@"state"] = name;
    [_engine add:event];
}

- (void)peerConnection:(RTC_OBJC_TYPE(RTCPeerConnection)*)peerConnection
    didGenerateIceCandidate:(RTC_OBJC_TYPE(RTCIceCandidate)*)candidate
{
    NSMutableDictionary* event = [self event:@"candidate"];
    event[@"candidate"] = candidate.sdp;
    event[@"sdpMid"] = candidate.sdpMid ?: @"";
    event[@"sdpMLineIndex"] = @(candidate.sdpMLineIndex);
    [_engine add:event];
}

- (void)peerConnectionShouldNegotiate:(RTC_OBJC_TYPE(RTCPeerConnection)*)peerConnection
{
    [_engine add:[self event:@"negotiation"]];
}

- (void)peerConnection:(RTC_OBJC_TYPE(RTCPeerConnection)*)peerConnection
          didAddStream:(RTC_OBJC_TYPE(RTCMediaStream)*)stream
{
}

- (void)peerConnection:(RTC_OBJC_TYPE(RTCPeerConnection)*)peerConnection
       didRemoveStream:(RTC_OBJC_TYPE(RTCMediaStream)*)stream
{
}

- (void)peerConnection:(RTC_OBJC_TYPE(RTCPeerConnection)*)peerConnection
    didChangeIceGatheringState:(RTC_OBJC_TYPE(RTCIceGatheringState))newState
{
}

- (void)peerConnection:(RTC_OBJC_TYPE(RTCPeerConnection)*)peerConnection
    didRemoveIceCandidates:(NSArray<RTC_OBJC_TYPE(RTCIceCandidate)*>*)candidates
{
}

- (void)peerConnection:(RTC_OBJC_TYPE(RTCPeerConnection)*)peerConnection
    didOpenDataChannel:(RTC_OBJC_TYPE(RTCDataChannel)*)dataChannel
{
}

@end

static UoquitoquiVoiceEngine* gEngine = nil;

static RTC_OBJC_TYPE(RTCMediaConstraints)* NoConstraints()
{
    return [[RTC_OBJC_TYPE(RTCMediaConstraints) alloc] initWithMandatoryConstraints:nil optionalConstraints:nil];
}

static void Fail(const char* step, NSException* exception)
{
    [gEngine fail:[NSString stringWithFormat:@"%s: %@", step, exception.reason ?: exception.name]];
}

static void ClosePeer(UoquitoquiVoicePeer* peer)
{
    @try
    {
        peer.connection.delegate = nil;
        [peer.connection close];
        peer.connection = nil;
    }
    @catch (NSException* exception)
    {
        NSLog(@"[uoquitoqui] closePeer: %@", exception);
    }
}

extern "C" void UoquitoquiVoiceStop()
{
    UoquitoquiVoiceEngine* engine = gEngine;
    if (engine == nil) return;
    gEngine = nil;
    for (UoquitoquiVoicePeer* peer in engine.peers.allValues) ClosePeer(peer);
    [engine.peers removeAllObjects];
    @try
    {
        [[RTC_OBJC_TYPE(RTCAudioSession) sharedInstance] removeDelegate:engine];
    }
    @catch (NSException* exception)
    {
        NSLog(@"[uoquitoqui] stop: %@", exception);
    }
    engine.localTrack = nil;
    engine.audioSource = nil;
    engine.factory = nil;
}

/** Returns NULL once WebRTC is running, or what went wrong; free it with UoquitoquiVoiceFree. */
extern "C" char* UoquitoquiVoiceStart()
{
    @try
    {
        UoquitoquiVoiceStop();
        UoquitoquiVoiceEngine* engine = [[UoquitoquiVoiceEngine alloc] init];
        engine.factory = [[RTC_OBJC_TYPE(RTCPeerConnectionFactory) alloc] init];
        engine.audioSource = [engine.factory audioSourceWithConstraints:NoConstraints()];
        engine.localTrack = [engine.factory audioTrackWithSource:engine.audioSource trackId:kStreamId];
        if (engine.factory == nil || engine.localTrack == nil)
        {
            return strdup("WebRTC could not start");
        }
        [[RTC_OBJC_TYPE(RTCAudioSession) sharedInstance] addDelegate:engine];
        gEngine = engine;
        return NULL;
    }
    @catch (NSException* exception)
    {
        UoquitoquiVoiceStop();
        NSString* message = [NSString stringWithFormat:@"WebRTC could not start: %@", exception.reason ?: exception.name];
        return strdup(message.UTF8String);
    }
}

extern "C" void UoquitoquiVoiceFree(char* text)
{
    free(text);
}

extern "C" void UoquitoquiVoiceSetMuted(bool muted)
{
    @try
    {
        gEngine.localTrack.isEnabled = !muted;
    }
    @catch (NSException* exception)
    {
        Fail("setMuted", exception);
    }
}

extern "C" void UoquitoquiVoiceCreatePeer(int peerId, const char* iceServersJson, bool relayOnly)
{
    @try
    {
        UoquitoquiVoiceEngine* engine = gEngine;
        if (engine == nil) return;

        NSError* error = nil;
        NSDictionary* payload = [NSJSONSerialization
            JSONObjectWithData:[[NSString stringWithUTF8String:iceServersJson] dataUsingEncoding:NSUTF8StringEncoding]
                       options:0
                         error:&error];
        if (payload == nil) [NSException raise:NSInvalidArgumentException format:@"%@", error.localizedDescription];
        NSMutableArray<RTC_OBJC_TYPE(RTCIceServer)*>* servers = [NSMutableArray array];
        for (NSDictionary* entry in payload[@"iceServers"])
        {
            NSString* username = entry[@"username"];
            NSString* credential = entry[@"credential"];
            [servers addObject:[[RTC_OBJC_TYPE(RTCIceServer) alloc]
                                   initWithURLStrings:entry[@"urls"]
                                             username:username.length > 0 ? username : nil
                                           credential:credential.length > 0 ? credential : nil]];
        }

        RTC_OBJC_TYPE(RTCConfiguration)* configuration = [[RTC_OBJC_TYPE(RTCConfiguration) alloc] init];
        configuration.iceServers = servers;
        configuration.sdpSemantics = RTC_OBJC_TYPE(RTCSdpSemanticsUnifiedPlan);
        configuration.iceTransportPolicy =
            relayOnly ? RTC_OBJC_TYPE(RTCIceTransportPolicyRelay) : RTC_OBJC_TYPE(RTCIceTransportPolicyAll);

        UoquitoquiVoicePeer* peer = [[UoquitoquiVoicePeer alloc] initWithId:peerId engine:engine];
        peer.connection = [engine.factory peerConnectionWithConfiguration:configuration
                                                              constraints:NoConstraints()
                                                                 delegate:peer];
        if (peer.connection == nil)
        {
            [NSException raise:NSInternalInconsistencyException format:@"peerConnectionWithConfiguration returned nil"];
        }
        engine.peers[@(peerId)] = peer;
        [peer.connection addTrack:engine.localTrack streamIds:@[kStreamId]];
    }
    @catch (NSException* exception)
    {
        Fail("createPeer", exception);
    }
}

extern "C" void UoquitoquiVoiceCreateOffer(int peerId, int operation)
{
    @try
    {
        UoquitoquiVoicePeer* peer = gEngine.peers[@(peerId)];
        __weak UoquitoquiVoicePeer* reporter = peer;
        [peer.connection offerForConstraints:NoConstraints()
                           completionHandler:^(RTC_OBJC_TYPE(RTCSessionDescription)* description, NSError* error) {
                               [reporter finish:operation error:error description:description];
                           }];
    }
    @catch (NSException* exception)
    {
        Fail("createOffer", exception);
    }
}

extern "C" void UoquitoquiVoiceCreateAnswer(int peerId, int operation)
{
    @try
    {
        UoquitoquiVoicePeer* peer = gEngine.peers[@(peerId)];
        __weak UoquitoquiVoicePeer* reporter = peer;
        [peer.connection answerForConstraints:NoConstraints()
                            completionHandler:^(RTC_OBJC_TYPE(RTCSessionDescription)* description, NSError* error) {
                                [reporter finish:operation error:error description:description];
                            }];
    }
    @catch (NSException* exception)
    {
        Fail("createAnswer", exception);
    }
}

extern "C" void UoquitoquiVoiceSetLocalDescription(int peerId, int operation, const char* type, const char* sdp)
{
    @try
    {
        UoquitoquiVoicePeer* peer = gEngine.peers[@(peerId)];
        __weak UoquitoquiVoicePeer* reporter = peer;
        [peer.connection setLocalDescription:MakeDescription(type, sdp)
                           completionHandler:^(NSError* error) {
                               [reporter finish:operation error:error description:nil];
                           }];
    }
    @catch (NSException* exception)
    {
        Fail("setLocalDescription", exception);
    }
}

extern "C" void UoquitoquiVoiceSetRemoteDescription(int peerId, int operation, const char* type, const char* sdp)
{
    @try
    {
        UoquitoquiVoicePeer* peer = gEngine.peers[@(peerId)];
        __weak UoquitoquiVoicePeer* reporter = peer;
        [peer.connection setRemoteDescription:MakeDescription(type, sdp)
                            completionHandler:^(NSError* error) {
                                [reporter finish:operation error:error description:nil];
                            }];
    }
    @catch (NSException* exception)
    {
        Fail("setRemoteDescription", exception);
    }
}

extern "C" void UoquitoquiVoiceAddIceCandidate(
    int peerId, int operation, const char* candidate, const char* sdpMid, int sdpMLineIndex)
{
    @try
    {
        UoquitoquiVoicePeer* peer = gEngine.peers[@(peerId)];
        __weak UoquitoquiVoicePeer* reporter = peer;
        RTC_OBJC_TYPE(RTCIceCandidate)* parsed =
            [[RTC_OBJC_TYPE(RTCIceCandidate) alloc] initWithSdp:[NSString stringWithUTF8String:candidate]
                                                  sdpMLineIndex:sdpMLineIndex
                                                         sdpMid:[NSString stringWithUTF8String:sdpMid]];
        [peer.connection addIceCandidate:parsed
                       completionHandler:^(NSError* error) {
                           [reporter finish:operation error:error description:nil];
                       }];
    }
    @catch (NSException* exception)
    {
        Fail("addIceCandidate", exception);
    }
}

extern "C" void UoquitoquiVoiceRestartIce(int peerId)
{
    @try
    {
        [gEngine.peers[@(peerId)].connection restartIce];
    }
    @catch (NSException* exception)
    {
        Fail("restartIce", exception);
    }
}

/** Queues a "levels" event with the microphone level sent to the peer and the level received from it. */
extern "C" void UoquitoquiVoiceRequestLevels(int peerId)
{
    @try
    {
        UoquitoquiVoicePeer* peer = gEngine.peers[@(peerId)];
        __weak UoquitoquiVoicePeer* reporter = peer;
        [peer.connection statisticsWithCompletionHandler:^(RTC_OBJC_TYPE(RTCStatisticsReport)* report) {
            UoquitoquiVoicePeer* alive = reporter;
            if (alive == nil) return;
            NSMutableDictionary* event = [alive event:@"levels"];
            event[@"local"] = AudioLevel(report, @"media-source");
            event[@"remote"] = AudioLevel(report, @"inbound-rtp");
            [alive.engine add:event];
        }];
    }
    @catch (NSException* exception)
    {
        Fail("requestLevels", exception);
    }
}

extern "C" void UoquitoquiVoiceClosePeer(int peerId)
{
    UoquitoquiVoicePeer* peer = gEngine.peers[@(peerId)];
    if (peer == nil) return;
    [gEngine.peers removeObjectForKey:@(peerId)];
    ClosePeer(peer);
}

/** Everything reported since the last call as {"events":[...]}, or NULL; free it with UoquitoquiVoiceFree. */
extern "C" char* UoquitoquiVoicePoll()
{
    @try
    {
        NSArray* events = [gEngine takeEvents];
        if (events == nil) return NULL;
        NSData* json = [NSJSONSerialization dataWithJSONObject:@{@"events": events} options:0 error:nil];
        if (json == nil) return NULL;
        NSString* text = [[NSString alloc] initWithData:json encoding:NSUTF8StringEncoding];
        return strdup(text.UTF8String);
    }
    @catch (NSException* exception)
    {
        NSLog(@"[uoquitoqui] poll: %@", exception);
        return NULL;
    }
}
