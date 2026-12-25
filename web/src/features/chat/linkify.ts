/** A part of a message: plain text, or the address of a link. */
export interface TextPart {
  text: string;
  href?: string;
}

/**
 * Only addresses that are written out with http or https (FR-040). An address ends at a space, at quotation marks or
 * brackets that no address contains, and at every character that is invisible or controls the direction of the text.
 */
const ADDRESS =
  /\bhttps?:\/\/(?:(?!,https?:\/\/)[^\s<>"“”‘’«»`{}|\\^\p{C}\p{Z}\p{Default_Ignorable_Code_Point}])+/giu;
/** At the end of an address: part of the sentence, not of the address. */
const TRAILING = '.,!?:;\'"…';
/** Also, when the same one stands before the address, as in *https://example.com*. */
const EMPHASIS = '*~';
/** Invisible characters that change what a reader sees. Directly after an address they make all of it suspicious. */
const DISGUISE = /^(?![\t\n\r])[\p{Bidi_Control}\p{Default_Ignorable_Code_Point}\p{Cc}]/u;

/** Without the punctuation that follows, and without closing brackets that were opened before the address. */
function trimEnd(text: string, before: string): string {
  const isExtra = (last: string) =>
    TRAILING.includes(last) || (last === before && EMPHASIS.includes(last));
  const extra = { ')': 0, ']': 0 };
  for (const character of text) {
    if (character === ')') extra[')']++;
    else if (character === '(') extra[')']--;
    else if (character === ']') extra[']']++;
    else if (character === '[') extra[']']--;
  }
  let end = text.length;
  for (; end > 0; end--) {
    const last = text.charAt(end - 1);
    if ((last === ')' || last === ']') && extra[last] > 0) extra[last]--;
    else if (!isExtra(last)) break;
  }
  return text.slice(0, end);
}

/**
 * The host as it is written, up to the path. Only plain letters: "раypal.example" with Cyrillic letters and
 * "bank.example⁄login.evil.example" with a character that looks like a slash would show another host than they open. Nor
 * is there room for a user name: https://bank.example@evil.example opens evil.example.
 */
const HOST = /^https?:\/\/(?:[a-z\d](?:[a-z\d.-]*[a-z\d])?\.?|\[[\da-f:.]+\])(?::\d+)?(?=[/?#]|$)/i;

/** Null when it is no address that may be opened. */
function toHref(text: string): string | null {
  if (!HOST.test(text)) return null;
  try {
    return new URL(text).href;
  } catch {
    return null; // Such as a port that does not exist.
  }
}

/** Splits a text into plain parts and links. Together the parts are the text, unchanged. */
export function linkify(text: string): TextPart[] {
  const parts: TextPart[] = [];
  let end = 0;
  for (const { 0: found, index } of text.matchAll(ADDRESS)) {
    const isDisguised = DISGUISE.test(text.slice(index + found.length));
    const address = trimEnd(found, text.charAt(index - 1));
    const href = isDisguised ? null : toHref(address);
    if (href === null) continue;
    if (index > end) parts.push({ text: text.slice(end, index) });
    parts.push({ text: address, href });
    end = index + address.length;
  }
  if (end < text.length || parts.length === 0) parts.push({ text: text.slice(end) });
  return parts;
}
