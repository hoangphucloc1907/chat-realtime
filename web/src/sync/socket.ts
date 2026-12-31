import { requestTicket } from '../api/realtime';
import type { Problem } from '../api/problem';
import { pauseBefore } from './core/retry';
import { PRESENCE } from './presence';

/** Without it the gateway sends nothing about what the others have received and read (realtime-protocol §4). */
export const RECEIPTS = 'receipts.v1';

/** The part of a server frame that every type has; `data` belongs to the type (realtime-protocol §3). */
export interface ServerFrame {
  type: string;
  data: Record<string, unknown>;
  /** When the server made it. */
  ts?: string | undefined;
}

/** What the gateway closes with (realtime-protocol §13). */
const REPLACED = 4002; // Another tab has taken over.
const TICKET_REFUSED = 4001;
const SESSION_ENDED = 4003;
const OUTDATED = 4009;
const TOO_MANY_FRAMES = 4029;
/** §13: the least time to stay away after that. */
const PENALTY_SECONDS = 30;

/** realtime-protocol §8: without an answer to this many pings the connection is dead. */
const MISSED_PONGS = 2;
const DEFAULT_HEARTBEAT = 25_000;
/** What the gateway can be set to (Gateway__HeartbeatSeconds). Anything else would send pings without a pause. */
const SHORTEST_HEARTBEAT = 1_000;
const LONGEST_HEARTBEAT = 3_600_000;
/** ASSUMPTION: a little longer than the gateway waits for `hello` (10 s). A proxy may never answer the handshake. */
const HANDSHAKE_TIMEOUT = 12_000;
/** realtime-protocol §9: a connection that lasted this long was a good one, so the next pauses begin small again. */
const STABLE = 60_000;

interface SocketOptions {
  isActive: () => boolean;
  /** Whether somebody looks at the page. */
  isSeen: () => boolean;
  onFrame: (frame: ServerFrame) => void;
  /** From now on every new message arrives; what came before has to be read. `data` is that of `hello_ok`. */
  onOpen: (data: ServerFrame['data']) => void;
  /** The connection that was open has ended, for whatever reason. */
  onEnd: () => void;
  /** The server says that the session has ended (4003). */
  onSessionEnd: () => void;
  /** The server no longer speaks with this version (4009). */
  onOutdated: () => void;
}

/**
 * The WebSocket of this tab (realtime-protocol §2, §9). After connect() it keeps itself connected: after every end it
 * waits for a random time that grows with every failure, so that the clients of a gateway that died do not all come back
 * at once (FM-01). Everything also works without it, only later.
 */
export function createSocket(options: SocketOptions) {
  const { isActive, isSeen, onFrame, onOpen, onEnd, onSessionEnd, onOutdated } = options;
  let socket: WebSocket | null = null;
  let isWanted = false;
  let isConnecting = false;
  let isOpen = false;
  let offered: unknown[] = [];
  let isFinal = false;
  let failures = 0;
  /** The server does not want to see this client before. */
  let notBefore = 0;
  let wasTicketRefused = false;
  let unanswered = 0;
  let heartbeat: ReturnType<typeof setInterval> | undefined;
  let deadline: ReturnType<typeof setTimeout> | undefined;
  let retry: ReturnType<typeof setTimeout> | undefined;

  /** Connects, and again whenever the connection ends. At once also when it is waiting for the next attempt. */
  async function connect() {
    isWanted = true;
    clearTimeout(retry);
    retry = undefined;
    if (socket !== null || isConnecting || isFinal || !isActive()) return;
    isConnecting = true;
    const { data, problem } = await requestTicket();
    isConnecting = false;
    if (!canGoOn()) return;
    if (data === null) {
      connectLater(problem);
      return;
    }
    try {
      attach(new WebSocket(`${data.url}?ticket=${encodeURIComponent(data.ticket)}`, 'chatcore.v1'));
    } catch {
      connectLater(); // The address is no address, or the browser does not allow it.
    }
  }

  const canGoOn = () => isWanted && isActive();

  function connectLater(problem: Problem = { code: 'network' }) {
    if (isFinal || !canGoOn()) return;
    failures++;
    notBefore = Date.now() + (problem.retryAfterSeconds ?? 0) * 1_000;
    clearTimeout(retry);
    // A tab in the background waits until somebody looks at it: a device has one connection, and coming back now would take
    // it from the tab that is being read (4002). One connection for all of them comes with STORY-0405.
    retry = setTimeout(
      () => {
        if (isSeen()) void connect();
      },
      pauseBefore(failures, problem, Math.random()),
    );
  }

  function send(type: string, data: object) {
    socket?.send(JSON.stringify({ v: 1, type, id: crypto.randomUUID(), data }));
  }

  function attach(opened: WebSocket) {
    socket = opened;
    const giveUp = () => {
      detach();
      opened.close();
      connectLater();
    };
    deadline = setTimeout(giveUp, HANDSHAKE_TIMEOUT);
    opened.onopen = () => {
      send('hello', {
        client: { name: 'web', version: __APP_VERSION__ },
        capabilities: [RECEIPTS, PRESENCE],
      });
    };
    opened.onmessage = ({ data }: MessageEvent<unknown>) => {
      const frame = read(data);
      if (frame === null || socket !== opened) return;
      unanswered = 0;
      if (frame.type !== 'hello_ok') {
        onFrame(frame);
        return;
      }
      if (isOpen) return;
      isOpen = true;
      const { capabilities } = frame.data;
      offered = Array.isArray(capabilities) ? capabilities : [];
      wasTicketRefused = false;
      clearTimeout(deadline);
      deadline = setTimeout(() => (failures = 0), STABLE);
      const asked = Number(frame.data.heartbeat_interval_ms);
      const interval =
        asked >= SHORTEST_HEARTBEAT && asked <= LONGEST_HEARTBEAT ? asked : DEFAULT_HEARTBEAT;
      heartbeat = setInterval(() => {
        if (unanswered >= MISSED_PONGS) {
          giveUp();
          return;
        }
        unanswered++;
        send('ping', {});
      }, interval);
      onOpen(frame.data);
    };
    opened.onclose = ({ code }) => {
      if (socket !== opened) return;
      detach();
      if (code === REPLACED || code === OUTDATED) isFinal = true;
      if (code === OUTDATED) onOutdated();
      if (code === SESSION_ENDED) onSessionEnd();
      if (code === TICKET_REFUSED && !wasTicketRefused) {
        // It was too old, for example because the computer was asleep. A new one helps; if not, it is something else.
        wasTicketRefused = true;
        void connect();
        return;
      }
      connectLater(
        code === TOO_MANY_FRAMES
          ? { code: 'rate_limited', retryAfterSeconds: PENALTY_SECONDS }
          : undefined,
      );
    };
  }

  function detach() {
    clearInterval(heartbeat);
    clearTimeout(deadline);
    socket = null;
    unanswered = 0;
    const wasOpen = isOpen;
    isOpen = false;
    if (wasOpen) onEnd();
  }

  return {
    connect,
    /** There may be a network again, or somebody looks at the page: an attempt that waits comes now. */
    hurry() {
      if (retry !== undefined && Date.now() >= notBefore) void connect();
    },
    isOpen: () => isOpen,
    /** Whether the gateway of the open connection knows this capability. */
    offers: (capability: string) => isOpen && offered.includes(capability),
    send,
    close() {
      isWanted = false;
      clearTimeout(retry);
      retry = undefined;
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
      ? { type: frame.type, data: typeof frame.data === 'object' ? frame.data : {}, ts: frame.ts }
      : null;
  } catch {
    return null;
  }
}
