using System;

// Wire format of the signaling protocol. The source of truth is packages/protocol/src/index.ts.
// Outgoing signals use one class per shape because JsonUtility always writes every field and
// the server rejects a signal that carries both a description and a candidate.
namespace Uoquitoqui.Voice
{
    internal static class MessageType
    {
        public const string Join = "join";
        public const string Leave = "leave";
        public const string Signal = "signal";
        public const string Ping = "ping";
        public const string Pong = "pong";
        public const string Joined = "joined";
        public const string MemberJoined = "member.joined";
        public const string MemberUpdated = "member.updated";
        public const string MemberLeft = "member.left";
        public const string Error = "error";
    }

    [Serializable]
    internal sealed class MemberDto
    {
        public string peerId;
        public string nickname;
        public bool connected;
    }

    [Serializable]
    internal sealed class IceServerDto
    {
        public string[] urls;
        public string username;
        public string credential;
    }

    [Serializable]
    internal sealed class AudioDto
    {
        public bool dtx;
        public int ptime;
    }

    [Serializable]
    internal sealed class DescriptionDto
    {
        public string type;
        public string sdp;
    }

    [Serializable]
    internal sealed class CandidateDto
    {
        public string candidate;
        public string sdpMid;
        public int sdpMLineIndex;
    }

    [Serializable]
    internal sealed class IncomingSignalDto
    {
        public int generation;
        public DescriptionDto description;
        public CandidateDto candidate;
    }

    /// <summary>Every server message, flattened: fields that a message lacks keep their default.</summary>
    [Serializable]
    internal sealed class ServerMessage
    {
        public string type;
        public string peerId;
        public string epoch;
        public bool resumed;
        public int resumeGraceMs;
        public IceServerDto[] iceServers;
        public string iceTransportPolicy;
        public AudioDto audio;
        public MemberDto[] members;
        public MemberDto member;
        public string from;
        public IncomingSignalDto data;
        public string code;
    }

    [Serializable]
    internal sealed class BareMessage
    {
        public string type;
    }

    [Serializable]
    internal sealed class JoinMessage
    {
        public string type = MessageType.Join;
        public string room;
        public string nickname;
        public string token;
    }

    [Serializable]
    internal sealed class DescriptionSignal
    {
        [Serializable]
        public sealed class Data
        {
            public int generation;
            public DescriptionDto description;
        }

        public string type = MessageType.Signal;
        public string to;
        public Data data;
    }

    [Serializable]
    internal sealed class CandidateSignal
    {
        [Serializable]
        public sealed class Data
        {
            public int generation;
            public CandidateDto candidate;
        }

        public string type = MessageType.Signal;
        public string to;
        public Data data;
    }
}
