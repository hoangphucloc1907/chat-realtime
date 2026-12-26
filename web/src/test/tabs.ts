/** The WebSocket of a tab, in the hands of the test. */
export class FakeSocket {
  static all: FakeSocket[] = [];
  sent: { type: string }[] = [];
  isClosed = false;
  onopen: (() => void) | null = null;
  onmessage: ((event: { data: string }) => void) | null = null;
  onclose: ((event: { code: number }) => void) | null = null;
  constructor(
    readonly url: string,
    readonly protocol: string,
  ) {
    FakeSocket.all.push(this);
  }
  send(text: string) {
    this.sent.push(JSON.parse(text) as { type: string });
  }
  close() {
    this.isClosed = true;
  }
  say(type: string, data: object = {}) {
    this.onmessage?.({
      data: JSON.stringify({ v: 1, type, ts: '2026-12-26T00:00:00Z', data }),
    });
  }
}
