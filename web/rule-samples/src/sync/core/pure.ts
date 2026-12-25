import 'dexie'; // expect: no-restricted-imports
import { target } from '../../app/target'; // expect: chatcore/import-boundaries

export const now = Date.now() + target; // expect: no-restricted-globals
export const jitter = Math.random(); // expect: no-restricted-properties
