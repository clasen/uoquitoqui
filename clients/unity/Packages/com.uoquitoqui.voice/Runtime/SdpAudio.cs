using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Uoquitoqui.Voice
{
    /// <summary>
    /// Rewrites the audio sections of a remote description so that this side encodes with the
    /// audio settings of the server: a remote description states what the other side wants to
    /// receive. Mirrors clients/web/src/sdp.ts.
    /// </summary>
    internal static class SdpAudio
    {
        /// <summary>What a sender uses when the description it receives does not ask for anything else.</summary>
        private const int DefaultPtime = 20;

        private static readonly Regex OpusRtpmap = new Regex(@"^a=rtpmap:(\d+) opus/", RegexOptions.IgnoreCase);
        private static readonly Regex UseDtx = new Regex(@"(^|;)\s*usedtx=[^;]*");

        /// <summary>
        /// Default settings return the description unchanged, and so does a description without
        /// audio or without Opus.
        /// </summary>
        public static string Apply(string sdp, bool dtx, int ptime)
        {
            if (string.IsNullOrEmpty(sdp) || (!dtx && ptime == DefaultPtime)) return sdp;

            var newline = sdp.Contains("\r\n") ? "\r\n" : "\n";
            var lines = sdp.Split(new[] { newline }, System.StringSplitOptions.None).ToList();
            var trailing = 0;
            while (lines.Count > 0 && lines[lines.Count - 1].Length == 0)
            {
                lines.RemoveAt(lines.Count - 1);
                trailing++;
            }

            var sections = new List<List<string>> { new List<string>() };
            foreach (var line in lines)
            {
                if (line.StartsWith("m=", System.StringComparison.Ordinal)) sections.Add(new List<string>());
                sections[sections.Count - 1].Add(line);
            }
            foreach (var section in sections)
            {
                if (section.Count == 0 || !section[0].StartsWith("m=audio ", System.StringComparison.Ordinal)) continue;
                if (dtx) EnableDtx(section);
                if (ptime != DefaultPtime) SetPtime(section, ptime);
            }
            return string.Join(newline, sections.SelectMany(section => section).Concat(Enumerable.Repeat("", trailing)));
        }

        private static void EnableDtx(List<string> section)
        {
            var payloadTypes = section
                .Select(line => OpusRtpmap.Match(line))
                .Where(match => match.Success)
                .Select(match => match.Groups[1].Value)
                .ToArray();
            foreach (var payloadType in payloadTypes)
            {
                var prefix = $"a=fmtp:{payloadType} ";
                var index = section.FindIndex(line => line.StartsWith(prefix, System.StringComparison.Ordinal));
                if (index < 0)
                {
                    var rtpmap = section.FindIndex(
                        line => line.StartsWith($"a=rtpmap:{payloadType} ", System.StringComparison.Ordinal));
                    section.Insert(rtpmap + 1, $"{prefix}usedtx=1");
                    continue;
                }
                var parameters = section[index].Substring(prefix.Length);
                section[index] = prefix
                    + (UseDtx.IsMatch(parameters) ? UseDtx.Replace(parameters, "${1}usedtx=1") : $"{parameters};usedtx=1");
            }
        }

        private static void SetPtime(List<string> section, int ptime)
        {
            var line = $"a=ptime:{ptime}";
            var index = section.FindIndex(existing => existing.StartsWith("a=ptime:", System.StringComparison.Ordinal));
            if (index < 0) section.Add(line);
            else section[index] = line;
        }
    }
}
