/**
 * What the server sends in a push, encrypted for this browser (message-flows F10). The words are finished there, in the
 * language of the person and by their settings, so nothing that must not be shown ever arrives.
 */
export interface PushPayload {
  title: string;
  body: string;
  /** Another one with the same tag takes its place. */
  tag: string;
}
