import { useSyncExternalStore } from 'react';
import { session } from '../api/session';

/** Who is signed in, the same in every tab. */
export const useSession = () => useSyncExternalStore(session.subscribe, session.current);
