import { useLocation, useNavigate, type Location, type To } from 'react-router';

/**
 * What is open beside the conversation, or on a smaller screen in its place (design.md §3). It is in the address, so that
 * the way back of a phone closes it, and only one thing is open at a time. The conversation stays as it is, with everything
 * that is being written there.
 */
export type PanelName =
  | 'notifications'
  /** About the open conversation; `mute` with the choice for how long. */
  | 'details'
  | 'mute';
const names: readonly string[] = ['notifications', 'details', 'mute'] satisfies PanelName[];

const PARAMETER = 'panel';
/** On the entry of the history that a click here has made, so that closing goes back instead of adding another one. */
const OPENED = { isPanelOpened: true };

export function usePanel() {
  const { pathname, search, state } = useLocation() as Omit<Location, 'state'> & {
    state: Partial<typeof OPENED> | null;
  };
  const navigate = useNavigate();
  const asked = new URLSearchParams(search).get(PARAMETER);
  const open = asked !== null && names.includes(asked) ? (asked as PanelName) : null;

  return {
    open,
    /** For a link that opens it. */
    linkTo: (
      name: PanelName,
    ): { to: To; state: Partial<typeof OPENED> | null; replace: boolean } => ({
      to: { pathname, search: `?${PARAMETER}=${name}` },
      // In the place of another one the entry stays what it was.
      state: open === null ? OPENED : state,
      replace: open !== null,
    }),
    close: () => {
      const isOurs = state?.isPanelOpened === true;
      void (isOurs ? navigate(-1) : navigate(pathname, { replace: true }));
    },
  };
}
