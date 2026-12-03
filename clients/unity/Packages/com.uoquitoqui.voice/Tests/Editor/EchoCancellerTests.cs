using System;
using NUnit.Framework;
using UnityEngine;

namespace Uoquitoqui.Voice.Tests
{
    public sealed class EchoCancellerTests
    {
        private const int SampleRate = 48000;
        private const int Channels = 2;
        private const int Seconds = 6;
        /// <summary>The device plays and records in blocks of different sizes.</summary>
        private const int RenderBlock = 1024;
        private const int CaptureBlock = 800;
        private const float MinGainDb = 10;
        private const float MaxGainDb = 30;

        [SetUp]
        public void RequireNativeLibrary()
        {
            if (Application.platform != RuntimePlatform.OSXEditor) Assert.Ignore("The echo canceller library is built for the macOS Editor only");
        }

        [Test]
        public void RemovesTheEchoOfWhatWasPlayed()
        {
            var played = Noise(0.3f, seed: 1);
            var echo = Delayed(played, seconds: 0.06f, gain: 0.5f);

            var cleaned = Run(played, echo, automaticGain: false);

            Assert.Less(Level(cleaned, fromSecond: 4), Level(echo, fromSecond: 4) / 10);
        }

        [Test]
        public void KeepsTheVoiceWhileNothingIsPlayed()
        {
            var silence = new float[SampleRate * Seconds];
            var voice = Noise(0.1f, seed: 2);

            var cleaned = Run(silence, voice, automaticGain: false);

            Assert.That(Level(cleaned, fromSecond: 4), Is.EqualTo(Level(voice, fromSecond: 4)).Within(20).Percent);
        }

        [Test]
        public void AutomaticGainNeverGoesBelowItsMinimum()
        {
            var silence = new float[SampleRate * Seconds];
            var voice = Noise(0.01f, seed: 4);

            var raised = Run(silence, voice, automaticGain: true);

            Assert.Greater(Level(raised, fromSecond: 4), Level(voice, fromSecond: 4) * DecibelsToRatio(MinGainDb - 1));
        }

        [Test]
        public void KeepsWorkingWhenNothingFeedsTheReference()
        {
            var voice = Noise(0.1f, seed: 3);
            using (var canceller = new EchoCanceller(SampleRate, SampleRate, false, MinGainDb, MaxGainDb))
            {
                var produced = 0;
                for (var at = 0; at + CaptureBlock <= voice.Length; at += CaptureBlock)
                {
                    produced += canceller.Process(new ReadOnlySpan<float>(voice, at, CaptureBlock)).Length;
                }

                Assert.Greater(produced, voice.Length - SampleRate / 2);
            }
        }

        /// <summary>Plays and records in real-time order, like a device whose output runs ahead of its microphone.</summary>
        private static float[] Run(float[] played, float[] recorded, bool automaticGain)
        {
            var cleaned = new float[recorded.Length];
            var cleanedCount = 0;
            var block = new float[RenderBlock * Channels];
            using (var canceller = new EchoCanceller(SampleRate, SampleRate, automaticGain, MinGainDb, MaxGainDb))
            {
                var rendered = 0;
                for (var at = 0; at + CaptureBlock <= recorded.Length; at += CaptureBlock)
                {
                    while (rendered < at + CaptureBlock && rendered + RenderBlock <= played.Length)
                    {
                        for (var i = 0; i < RenderBlock; i++)
                        {
                            for (var channel = 0; channel < Channels; channel++) block[i * Channels + channel] = played[rendered + i];
                        }
                        canceller.WriteRender(block, Channels);
                        rendered += RenderBlock;
                    }

                    var output = canceller.Process(new ReadOnlySpan<float>(recorded, at, CaptureBlock));
                    output.CopyTo(new Span<float>(cleaned, cleanedCount, output.Length));
                    cleanedCount += output.Length;
                }
            }
            Array.Resize(ref cleaned, cleanedCount);
            return cleaned;
        }

        private static float[] Noise(float amplitude, int seed)
        {
            var random = new System.Random(seed);
            var samples = new float[SampleRate * Seconds];
            for (var i = 0; i < samples.Length; i++) samples[i] = amplitude * (float)(random.NextDouble() * 2 - 1);
            return samples;
        }

        private static float DecibelsToRatio(float decibels) => Mathf.Pow(10, decibels / 20);

        private static float[] Delayed(float[] source, float seconds, float gain)
        {
            var delay = (int)(seconds * SampleRate);
            var samples = new float[source.Length];
            for (var i = delay; i < samples.Length; i++) samples[i] = gain * source[i - delay];
            return samples;
        }

        private static float Level(float[] samples, int fromSecond)
        {
            var sum = 0.0;
            var start = fromSecond * SampleRate;
            for (var i = start; i < samples.Length; i++) sum += samples[i] * samples[i];
            return (float)Math.Sqrt(sum / (samples.Length - start));
        }
    }
}
