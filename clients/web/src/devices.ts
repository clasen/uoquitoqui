const INPUT_KEY = "uoquitoqui.input";
const OUTPUT_KEY = "uoquitoqui.output";

/** The empty id means "system default" for both inputs and outputs. */
const SYSTEM_DEFAULT = "";

export type DeviceLists = { inputs: MediaDeviceInfo[]; outputs: MediaDeviceInfo[] };

/** Microphone capture plus the persisted choice of input and output device. */
export class Devices {
  readonly outputSelectable = "setSinkId" in HTMLMediaElement.prototype;
  inputId = localStorage.getItem(INPUT_KEY) ?? SYSTEM_DEFAULT;
  outputId = localStorage.getItem(OUTPUT_KEY) ?? SYSTEM_DEFAULT;
  muted = false;
  private stream: MediaStream | null = null;
  private captureId = 0;

  /** `onTrack` fires whenever the live microphone track is replaced. */
  constructor(
    private readonly onTrack: (track: MediaStreamTrack, stream: MediaStream) => void,
    private readonly onListChanged: () => void,
  ) {}

  async open(): Promise<MediaStreamTrack | null> {
    navigator.mediaDevices.addEventListener("devicechange", this.onDeviceChange);
    return this.capture(this.inputId);
  }

  close(): void {
    this.captureId++;
    navigator.mediaDevices?.removeEventListener("devicechange", this.onDeviceChange);
    this.release();
  }

  async list(): Promise<DeviceLists> {
    const devices = await navigator.mediaDevices.enumerateDevices();
    return {
      inputs: devices.filter((device) => device.kind === "audioinput"),
      outputs: devices.filter((device) => device.kind === "audiooutput"),
    };
  }

  async selectInput(deviceId: string): Promise<void> {
    await this.capture(deviceId);
  }

  selectOutput(deviceId: string): void {
    this.outputId = deviceId;
    localStorage.setItem(OUTPUT_KEY, deviceId);
  }

  setMuted(muted: boolean): void {
    this.muted = muted;
    for (const track of this.stream?.getAudioTracks() ?? []) track.enabled = !muted;
  }

  private async capture(deviceId: string): Promise<MediaStreamTrack | null> {
    const id = ++this.captureId;
    const audio = deviceId === SYSTEM_DEFAULT ? true : { deviceId: { exact: deviceId } };
    let stream: MediaStream;
    try {
      stream = await navigator.mediaDevices.getUserMedia({ audio });
    } catch (error) {
      if (id !== this.captureId) return null;
      const deviceGone =
        deviceId !== SYSTEM_DEFAULT &&
        error instanceof DOMException &&
        (error.name === "OverconstrainedError" || error.name === "NotFoundError");
      if (!deviceGone) throw error;
      deviceId = SYSTEM_DEFAULT;
      stream = await navigator.mediaDevices.getUserMedia({ audio: true });
    }

    // getUserMedia cannot be cancelled when a newer selection or a room exit supersedes it.
    if (id !== this.captureId) {
      for (const track of stream.getTracks()) track.stop();
      return null;
    }
    const track = stream.getAudioTracks()[0];
    if (!track) throw new Error("getUserMedia returned a stream without an audio track");
    this.release();
    this.stream = stream;
    track.enabled = !this.muted;
    track.onended = () => void this.recover();
    if (this.inputId !== deviceId) this.storeInput(deviceId);
    this.onTrack(track, stream);
    return track;
  }

  /** The device in use was unplugged: continue on the system default. */
  private async recover(): Promise<void> {
    try {
      await this.selectInput(SYSTEM_DEFAULT);
    } catch (error) {
      console.error("no microphone available", error);
    }
  }

  private release(): void {
    for (const track of this.stream?.getTracks() ?? []) {
      track.onended = null;
      track.stop();
    }
    this.stream = null;
  }

  private storeInput(deviceId: string): void {
    this.inputId = deviceId;
    localStorage.setItem(INPUT_KEY, deviceId);
  }

  private readonly onDeviceChange = () => {
    const live = this.stream?.getAudioTracks().some((track) => track.readyState === "live");
    if (this.stream && !live) void this.recover();
    this.onListChanged();
  };
}
