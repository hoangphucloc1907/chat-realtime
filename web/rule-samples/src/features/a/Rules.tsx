// Deliberate violations; see scripts/check-rule-samples.mjs.
import 'dexie'; // expect: no-restricted-imports
import { useState } from 'react';
import { other } from '../b/other'; // expect: chatcore/import-boundaries
import { target } from '../../app/target'; // expect: chatcore/import-boundaries

export function RawHtml({ html }: { html: string }) {
  document.body.innerHTML = html; // expect: no-restricted-syntax, react-hooks/immutability
  return <div dangerouslySetInnerHTML={{ __html: html }} />; // expect: no-restricted-syntax
}

export function Hooks({ on }: { on: boolean }) {
  if (on) {
    useState(other + target); // expect: react-hooks/rules-of-hooks
  }
  return <p>{Math.random()}</p>; // expect: react-hooks/purity
}

export function Picture() {
  return <img src="/a.png" />; // expect: jsx-a11y-x/alt-text
}

export async function load() {
  await fetch('/v1/me'); // expect: no-restricted-globals
  return new WebSocket('/ws'); // expect: no-restricted-globals
}
