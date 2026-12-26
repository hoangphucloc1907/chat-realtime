import { requestTicket } from '../api/realtime';

/** The part of a server frame that every type has; `data` belongs to the type (realtime-protocol §3). */
export interface ServerFrame {
  type: string;
  data: Record<string, unknown>;
}

/** After these the server does not want this client back: another tab has taken over, or the version is too old. */
const FINAL = new Set([4002, 4009]);
/** realtime-protocol §8: without an answer to this many pings the connection is dead. */
const MISSED_PONGS = 2;
const DEFAULT_HEARTBEAT = 25_000;
/** What the gateway can be set to (Gateway__HeartbeatSeconds). Anything else would send pings without a pause. */
const SHORTEST_HEARTBEAT = 1_000;
const LONGEST_HEARTBEAT = 3_600_000;

interface SocketOptions {
  isActive: () => boolean;
  onFrame: (frame: ServerFrame) => void;
  /** From now on every new message arrives; what came before has to be read. */
  onOpen: () => void;
  /** The session has ended (4003). */
  onSessionEnd: () => void;
}

/**
 * The WebSocket of this tab (realtime-protocol §2). connect() tries once; whoever calls it decides when to try again
 * (backoff and draining come with STORY-0404). Everything also works without it.
 */
export function createSocket({ isActive, onFrame, onOpen, onSessionEnd }: SocketOptions) {
  let socket: WebSocket | null = null;
  let isConnecting = false;
  let isOpen = false;
  let isFinal = false;
  let heartbeat: ReturnType<typeof setInterval> | undefined;
  let unanswered = 0;

  async function connect() {
    if (socket !== null || isConnecting || isFinal || !isActive()) return;
    isConnecting = true;
    const { data } = await requestTicket();
    isConnecting = false;
    if (data === null || !isActive()) return;
    try {
      attach(new WebSocket(`${data.url}?ticket=${encodeURIComponent(data.ticket)}`, 'chatcore.v1'));
    } catch {
      // The address is no address, or the browser does not allow it.
    }
  }

  function attach(opened: WebSocket) {
    socket = opened;
    const send = (type: string, data: object) => {
      opened.send(JSON.stringify({ v: 1, type, id: crypto.randomUUID(), data }));
    };
    opened.onopen = () => {
      send('hello', { client: { name: 'web', version: '0.0.0' }, capabilities: [] });
    };
    opened.onmessage = ({ data }: MessageEvent<unknown>) => {
      const frame = read(data);
      if (frame === null || socket !== opened) return;
      unanswered = 0;
      if (frame.type !== 'hello_ok') {
        onFrame(frame);
        return;
      }
      isOpen = true;
      const asked = Number(frame.data.heartbeat_interval_ms);
      const interval =
        asked >= SHORTEST_HEARTBEAT && asked <= LONGEST_HEARTBEAT ? asked : DEFAULT_HEARTBEAT;
      heartbeat = setInterval(() => {
        if (unanswered >= MISSED_PONGS) {
          detach();
          opened.close();
          return;
        }
        unanswered++;
        send('ping', {});
      }, interval);
      onOpen();
    };
    opened.onclose = ({ code }) => {
      if (socket !== opened) return;
      detach();
      if (FINAL.has(code)) isFinal = true;
      if (code === 4003) onSessionEnd();
    };
  }

  function detach() {
    clearInterval(heartbeat);
    socket = null;
    isOpen = false;
    unanswered = 0;
  }

  return {
    connect,
    isOpen: () => isOpen,
    close() {
      const opened = socket;
      detach();
      opened?.close(1000);
    },
  };
}

/** Null for something that is no frame. */
function read(text: unknown): ServerFrame | null {
  try {
    const frame = JSON.parse(String(text)) as Partial<ServerFrame> | null;
    return typeof frame?.type === 'string'
      ? { type: frame.type, data: typeof frame.data === 'object' ? frame.data : {} }
      : null;
  } catch {
    return null;
  }
}
