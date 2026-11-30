import { config } from "./config";

let context: AudioContext | null = null;

/** Browsers may keep the context suspended until a user gesture. */
export function resumeSpeakingDetection(): void {
  if (context?.state === "suspended") void context.resume();
}

/** Reports when the stream crosses the speaking threshold. Returns a stop function. */
export function watchSpeaking(stream: MediaStream, onChange: (speaking: boolean) => void): () => void {
  context ??= new AudioContext();
  const source = context.createMediaStreamSource(stream);
  const analyser = context.createAnalyser();
  analyser.fftSize = 512;
  source.connect(analyser);
  const samples = new Float32Array(analyser.fftSize);
  let speaking = false;

  const timer = setInterval(() => {
    analyser.getFloatTimeDomainData(samples);
    let sum = 0;
    for (const sample of samples) sum += sample * sample;
    const next = Math.sqrt(sum / samples.length) > config.voice.speakingThreshold;
    if (next !== speaking) {
      speaking = next;
      onChange(speaking);
    }
  }, config.voice.levelIntervalMs);

  return () => {
    clearInterval(timer);
    source.disconnect();
  };
}
