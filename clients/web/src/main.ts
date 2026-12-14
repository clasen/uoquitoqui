import { limits, type Member } from "@uoquitoqui/protocol";
import { Devices } from "./devices";
import { Mesh, type PeerStatus } from "./mesh";
import { Signaling, type SignalingStatus } from "./signaling";
import { resumeSpeakingDetection, watchSpeaking } from "./speaking";

const NICKNAME_KEY = "uoquitoqui.nickname";
const SELF = "self";

function element<T extends HTMLElement>(id: string): T {
  const found = document.getElementById(id);
  if (!found) throw new Error(`missing element #${id}`);
  return found as T;
}

const view = {
  lobby: element<HTMLElement>("lobby"),
  lobbyForm: element<HTMLFormElement>("lobby-form"),
  roomInput: element<HTMLInputElement>("room-input"),
  randomRoom: element<HTMLButtonElement>("random-room"),
  lobbyError: element<HTMLElement>("lobby-error"),
  room: element<HTMLElement>("room"),
  roomName: element<HTMLElement>("room-name"),
  status: element<HTMLElement>("signaling-status"),
  members: element<HTMLUListElement>("members"),
  nickname: element<HTMLInputElement>("nickname"),
  mute: element<HTMLButtonElement>("mute"),
  input: element<HTMLSelectElement>("input-device"),
  output: element<HTMLSelectElement>("output-device"),
  outputField: element<HTMLElement>("output-field"),
  leave: element<HTMLButtonElement>("leave"),
};

type Session = {
  room: string;
  devices: Devices;
  mesh: Mesh;
  signaling: Signaling;
  members: Map<string, Member>;
  statuses: Map<string, PeerStatus>;
  speaking: Set<string>;
  stopSpeaking: Map<string, () => void>;
};

let session: Session | null = null;
let opening: Devices | null = null;

const STATUS_LABELS: Record<SignalingStatus, string> = {
  connecting: "Conectando",
  open: "Conectado",
  reconnecting: "Reconectando",
};

const PEER_LABELS: Record<PeerStatus, string> = {
  connecting: "conectando",
  connected: "",
  reconnecting: "reconectando",
};

const ERROR_LABELS: Record<string, string> = {
  room_full: "La sala está llena",
  NotAllowedError: "Hace falta permiso para usar el micrófono",
  NotFoundError: "No se encontró ningún micrófono",
};

function randomId(length: number): string {
  const bytes = crypto.getRandomValues(new Uint8Array(length));
  return Array.from(bytes, (byte) => (byte % 36).toString(36)).join("");
}

function loadNickname(): string {
  const stored = localStorage.getItem(NICKNAME_KEY);
  if (stored) return stored;
  const generated = `invitado-${randomId(4)}`;
  localStorage.setItem(NICKNAME_KEY, generated);
  return generated;
}

function roomFromHash(): string | null {
  try {
    const room = decodeURIComponent(location.hash.slice(1));
    return limits.roomIdPattern.test(room) ? room : null;
  } catch (error) {
    if (error instanceof URIError) return null;
    throw error;
  }
}

function renderMembers(current: Session): void {
  const rows = [
    { id: SELF, nickname: `${view.nickname.value} (vos)`, note: current.devices.muted ? "silenciado" : "" },
    ...[...current.members.values()].map((member) => ({
      id: member.peerId,
      nickname: member.nickname,
      note: member.connected ? PEER_LABELS[current.statuses.get(member.peerId) ?? "connecting"] : "reconectando",
    })),
  ];
  view.members.replaceChildren(
    ...rows.map((row) => {
      const item = document.createElement("li");
      item.classList.toggle("speaking", current.speaking.has(row.id));
      const name = document.createElement("span");
      name.textContent = row.nickname;
      const note = document.createElement("span");
      note.className = "note";
      note.textContent = row.note;
      item.append(name, note);
      return item;
    }),
  );
}

function fillSelect(select: HTMLSelectElement, devices: MediaDeviceInfo[], selected: string): void {
  const options = [new Option("Predeterminado del sistema", "")];
  for (const device of devices) {
    if (device.deviceId === "" || device.deviceId === "default") continue;
    options.push(new Option(device.label || device.deviceId, device.deviceId));
  }
  select.replaceChildren(...options);
  select.value = options.some((option) => option.value === selected) ? selected : "";
}

async function renderDevices(current: Session): Promise<void> {
  const { inputs, outputs } = await current.devices.list();
  if (session !== current) return;
  fillSelect(view.input, inputs, current.devices.inputId);
  fillSelect(view.output, outputs, current.devices.outputId);
  // The chosen output was unplugged: fall back to the system default.
  if (view.output.value !== current.devices.outputId) {
    current.devices.selectOutput(view.output.value);
    current.mesh.setSink(view.output.value);
  }
}

function trackSpeaking(current: Session, id: string, stream: MediaStream): void {
  current.stopSpeaking.get(id)?.();
  current.stopSpeaking.set(
    id,
    watchSpeaking(stream, (speaking) => {
      if (speaking) current.speaking.add(id);
      else current.speaking.delete(id);
      renderMembers(current);
    }),
  );
}

function forgetMember(current: Session, peerId: string): void {
  current.members.delete(peerId);
  current.statuses.delete(peerId);
  current.speaking.delete(peerId);
  current.stopSpeaking.get(peerId)?.();
  current.stopSpeaking.delete(peerId);
}

async function enter(room: string): Promise<void> {
  view.lobbyError.textContent = "";
  const members = new Map<string, Member>();
  const statuses = new Map<string, PeerStatus>();

  const devices = new Devices(
    (track, stream) => {
      if (session?.devices !== devices) return;
      session.mesh.setTrack(track);
      trackSpeaking(session, SELF, stream);
      void renderDevices(session);
    },
    () => session?.devices === devices && void renderDevices(session),
  );

  opening = devices;
  let track: MediaStreamTrack | null;
  try {
    track = await devices.open();
  } catch (error) {
    if (opening !== devices) return;
    devices.close();
    const name = error instanceof DOMException ? error.name : "";
    view.lobbyError.textContent = ERROR_LABELS[name] ?? "No se pudo abrir el micrófono";
    showLobby();
    return;
  } finally {
    if (opening === devices) opening = null;
  }
  // The hash changed while the permission prompt was open: that navigation owns the page now.
  if (!track || session || roomFromHash() !== room) {
    devices.close();
    return;
  }

  const mesh = new Mesh({
    track,
    sinkId: devices.outputId,
    send: (to, data) => signaling.signal(to, data),
    onStatus: (peerId, status) => {
      statuses.set(peerId, status);
      if (session) renderMembers(session);
    },
    onStream: (peerId, stream) => session && trackSpeaking(session, peerId, stream),
  });

  const signaling = new Signaling(
    { room, nickname: view.nickname.value, token: crypto.randomUUID() },
    {
      onStatus: (status) => {
        view.status.textContent = STATUS_LABELS[status];
        view.status.dataset.status = status;
      },
      onJoined: (message, socketChanged) => {
        if (!session) return;
        const present = new Set(message.members.map((member) => member.peerId));
        for (const peerId of [...members.keys()]) {
          if (!present.has(peerId)) forgetMember(session, peerId);
        }
        for (const member of message.members) members.set(member.peerId, member);
        mesh.handleJoined(message, socketChanged);
        renderMembers(session);
      },
      onMessage: (message) => {
        if (!session) return;
        switch (message.type) {
          case "member.joined":
            members.set(message.member.peerId, message.member);
            mesh.add(message.member.peerId);
            break;
          case "member.updated": {
            const before = members.get(message.member.peerId);
            members.set(message.member.peerId, message.member);
            if (before && !before.connected && message.member.connected) {
              mesh.memberReconnected(message.member.peerId);
            }
            break;
          }
          case "member.left":
            forgetMember(session, message.peerId);
            mesh.remove(message.peerId);
            break;
          case "signal":
            void mesh.handleSignal(message.from, message.data);
            return;
          case "error":
            if (message.code === "room_full") {
              leave();
              view.lobbyError.textContent = ERROR_LABELS.room_full ?? "";
            } else {
              console.error(`signaling error: ${message.code}`);
            }
            return;
        }
        renderMembers(session);
      },
    },
  );

  session = { room, devices, mesh, signaling, members, statuses, speaking: new Set(), stopSpeaking: new Map() };
  view.roomName.textContent = room;
  view.outputField.hidden = !devices.outputSelectable;
  view.mute.textContent = "Silenciar";
  view.lobby.hidden = true;
  view.room.hidden = false;
  trackSpeaking(session, SELF, new MediaStream([track]));
  renderMembers(session);
  void renderDevices(session);
  signaling.start();
}

function showLobby(): void {
  view.room.hidden = true;
  view.lobby.hidden = false;
  if (location.hash) history.replaceState(null, "", location.pathname);
}

function closeSession(): void {
  opening?.close();
  opening = null;
  const current = session;
  if (!current) return;
  session = null;
  current.signaling.stop();
  current.mesh.close();
  current.devices.close();
  for (const stop of current.stopSpeaking.values()) stop();
}

function leave(): void {
  closeSession();
  showLobby();
}

function route(): void {
  const room = roomFromHash();
  if (session && session.room === room) return;
  closeSession();
  if (room) void enter(room);
  else showLobby();
}

view.nickname.value = loadNickname();
view.nickname.maxLength = limits.nicknameMaxLength;

view.lobbyForm.addEventListener("submit", (event) => {
  event.preventDefault();
  const room = view.roomInput.value.trim();
  if (limits.roomIdPattern.test(room)) location.hash = room;
  else view.lobbyError.textContent = "Usá solo letras, números, guiones y guiones bajos";
});

view.randomRoom.addEventListener("click", () => {
  location.hash = randomId(10);
});

view.nickname.addEventListener("change", () => {
  const nickname = view.nickname.value.trim();
  if (nickname === "") {
    view.nickname.value = loadNickname();
    return;
  }
  view.nickname.value = nickname;
  localStorage.setItem(NICKNAME_KEY, nickname);
  if (!session) return;
  session.signaling.setNickname(nickname);
  renderMembers(session);
});

view.mute.addEventListener("click", () => {
  if (!session) return;
  session.devices.setMuted(!session.devices.muted);
  view.mute.textContent = session.devices.muted ? "Activar micrófono" : "Silenciar";
  renderMembers(session);
});

view.input.addEventListener("change", () => {
  session?.devices.selectInput(view.input.value).catch((error) => console.error("input switch failed", error));
});

view.output.addEventListener("change", () => {
  if (!session) return;
  session.devices.selectOutput(view.output.value);
  session.mesh.setSink(view.output.value);
});

view.leave.addEventListener("click", leave);

document.addEventListener("click", () => {
  resumeSpeakingDetection();
  session?.mesh.resumeAudio();
});

window.addEventListener("hashchange", route);
// Closing the tab is an explicit exit; a page kept in the back/forward cache is not.
window.addEventListener("pagehide", (event) => {
  if (!event.persisted) session?.signaling.stop();
});

route();
