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
const TRAILING = '.,!?:;\'"*_~…';
/** Invisible characters that change what a reader sees. Directly after an address they make all of it suspicious. */
const DISGUISE = /^(?!\s)[\p{Bidi_Control}\p{Default_Ignorable_Code_Point}\p{Cc}]/u;

/** Without the punctuation that follows, and without closing brackets that were opened before the address. */
function trimEnd(text: string): string {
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
    else if (!TRAILING.includes(last)) break;
  }
  return text.slice(0, end);
}

/** After the browser has read it: letters in Punycode, or an address in brackets. */
const HOST = /^(?:[a-z\d](?:[a-z\d.-]*[a-z\d])?\.?|\[[\da-f:.]+\])$/;

/** Null when it is no address that may be opened. */
function toHref(text: string): string | null {
  try {
    const { protocol, hostname, username, password, href } = new URL(text);
    const isWeb = protocol === 'http:' || protocol === 'https:';
    // https://bank.example@evil.example opens evil.example.
    return isWeb && HOST.test(hostname) && username === '' && password === '' ? href : null;
  } catch {
    return null;
  }
}

/** Splits a text into plain parts and links. Together the parts are the text, unchanged. */
export function linkify(text: string): TextPart[] {
  const parts: TextPart[] = [];
  let end = 0;
  for (const { 0: found, index } of text.matchAll(ADDRESS)) {
    const isDisguised = DISGUISE.test(text.slice(index + found.length));
    const address = trimEnd(found);
    const href = isDisguised ? null : toHref(address);
    if (href === null) continue;
    if (index > end) parts.push({ text: text.slice(end, index) });
    parts.push({ text: address, href });
    end = index + address.length;
  }
  if (end < text.length || parts.length === 0) parts.push({ text: text.slice(end) });
  return parts;
}
