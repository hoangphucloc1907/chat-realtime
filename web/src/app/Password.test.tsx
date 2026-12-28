import { act, render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, beforeEach, describe, expect, test } from 'vitest';
import { deviceName } from '../api/device';
import { session } from '../api/session';
import { takeTokenFromAddress } from '../features/account/linkToken';
import {
  accepted,
  answerWith,
  DEVICE,
  fieldProblem,
  noContent,
  problem,
  sessionEnded,
  signedIn,
  unauthorized,
} from '../test/server';
import {
  button,
  heading,
  INBOX,
  open as openSignedIn,
  page,
  REFRESH,
  startAsChatUser,
} from '../test/chat';
import { App } from './App';

const FORGOT = '/v1/auth/password/forgot';
const RESET = '/v1/auth/password/reset';
const CHECK = '/v1/auth/password/reset/check';
const CHANGE = 'POST /v1/auth/password/change';
const NEW = 'a new long sentence';
const deviceSet = () => Response.json({ device_id: DEVICE });
const gone = () => problem(410, { code: 'password_reset.invalid_link' });

function open(address: string) {
  history.replaceState(null, '', address);
  takeTokenFromAddress();
  render(<App />);
  return userEvent.setup();
}
const field = (label: string) => screen.getByLabelText<HTMLInputElement>(label);
const textUnder = (label: string) =>
  field(label)
    .getAttribute('aria-describedby')
    ?.split(' ')
    .map((id) => document.getElementById(id)?.textContent)
    .join(' ');

let stop: () => void = () => undefined;
beforeEach(() => {
  localStorage.setItem('chat-core.locale', 'en');
});
afterEach(() => {
  stop();
  stop = () => undefined;
});
async function startSignedOut() {
  answerWith(sessionEnded());
  stop = session.start();
  await session.refresh();
}

describe('asking for a link (FR-005)', () => {
  beforeEach(startSignedOut);

  test('leads from the sign-in page to a message that does not say whether the account exists', async () => {
    const sent = answerWith(accepted());
    const user = open('/sign-in');
    await user.click(screen.getByRole('link', { name: 'Forgot password?' }));
    await heading('Forgotten password');
    await user.type(field('Email'), ' anh@example.com ');
    await user.click(button('Send link'));

    await heading('Open your email to set a new password');
    expect(document.querySelector('main')?.textContent).toContain(
      'If anh@example.com has an account, you will receive a link in a few minutes.',
    );
    expect(sent).toEqual([{ path: FORGOT, body: { email: 'anh@example.com' } }]);
  });

  test('sending again and changing the address', async () => {
    const sent = answerWith(accepted());
    const user = open('/forgot-password');
    await user.type(field('Email'), 'anh@example.com');
    await user.click(button('Send link'));
    await user.click(await screen.findByRole('button', { name: 'Send again' }));
    await screen.findByText(/We received your request/);
    expect(sent.map(({ path }) => path)).toEqual([FORGOT, FORGOT]);
    await user.click(button('Change email address'));
    await heading('Forgotten password');
    expect(field('Email').value).toBe('anh@example.com');
  });

  test('a mistake is shown under the field, and two submits send one request', async () => {
    const sent = answerWith(accepted());
    const user = open('/forgot-password');
    await user.type(field('Email'), 'anh@');
    await user.click(button('Send link'));
    expect(textUnder('Email')).toContain('Enter a full address');
    expect(sent).toHaveLength(0);
    await user.type(field('Email'), 'example.com');
    field('Email').form?.requestSubmit();
    field('Email').form?.requestSubmit();
    await heading('Open your email to set a new password');
    expect(sent).toHaveLength(1);
  });

  test.each([
    [problem(404, { code: 'not_found' }), 'Resetting a password is switched off'],
    [problem(429, { code: 'rate_limited', retry_after_seconds: 90 }), 'Wait 2 minutes'],
    [new TypeError('Failed to fetch'), 'No connection to the server'],
  ])('what went wrong is said (%#)', async (answer, text) => {
    answerWith(answer);
    const user = open('/forgot-password');
    await user.type(field('Email'), 'anh@example.com');
    await user.click(button('Send link'));
    expect((await screen.findByRole('alert')).textContent).toContain(text);
  });
});

describe('the page behind the link (FR-005, OQ-037)', () => {
  beforeEach(startSignedOut);

  // First: the page remembers a link until it is closed.
  test('without a link it says what is missing', async () => {
    open('/reset-password');
    await heading('Open the link in your email again');
    expect(document.querySelector('main')?.textContent).toContain('link for a new password');
  });

  test('takes the token out of the address and stores it nowhere', async () => {
    answerWith(noContent());
    open('/reset-password#token=secret-token');
    await heading('Set a new password');
    expect(location.href).not.toContain('secret-token');
    const kept = JSON.stringify([
      history.state,
      Object.entries(localStorage),
      Object.entries(sessionStorage),
    ]);
    expect(kept).not.toContain('secret-token');
  });

  test('sets the password with the device, then the user signs in', async () => {
    const other = '0193b0e4-7c1a-7d32-9f0e-2a5b1c3d4e99';
    localStorage.setItem('chat-core.device', other);
    const sent = answerWith(noContent(), deviceSet());
    const user = open('/reset-password#token=t1');
    await user.type(await screen.findByLabelText('New password'), NEW);
    await user.click(button('Set new password'));

    await heading('Sign in');
    screen.getByText('Your new password is set. Sign in with it.');
    expect(sent).toEqual([
      { path: CHECK, body: { token: 't1' } },
      {
        path: RESET,
        body: { token: 't1', new_password: NEW, device: { name: deviceName(), id: other } },
      },
    ]);
    // The one that the server knows now, so that the sign-in counts as from a known device.
    expect(localStorage.getItem('chat-core.device')).toBe(DEVICE);
  });

  test('a used or expired link is reported when it is opened, and gives another one', async () => {
    const sent = answerWith(gone(), accepted());
    const user = open('/reset-password#token=t1');
    await heading('This link no longer works');
    expect(screen.queryByLabelText('New password')).toBeNull();
    await user.type(field('Email'), 'anh@example.com');
    await user.click(button('Send link'));
    await heading('Open your email to set a new password');
    expect(sent.map(({ path }) => path)).toEqual([CHECK, FORGOT]);
  });

  test.each([
    ['no answer', new TypeError('Failed to fetch')],
    ['too many checks', problem(429, { code: 'rate_limited' })],
  ])('when the check does not work the form is there: %s', async (_, answer) => {
    answerWith(answer);
    open('/reset-password#token=t1');
    await screen.findByLabelText('New password');
  });

  test('the link of a registration does not open here', async () => {
    answerWith(gone());
    history.replaceState(null, '', '/verify-email#token=t1');
    takeTokenFromAddress();
    open('/reset-password');
    await heading('Open the link in your email again');
  });

  test('a password that is refused is shown under the field and stays', async () => {
    const sent = answerWith(noContent(), problem(422, { code: 'password.breached' }), deviceSet());
    const user = open('/reset-password#token=t1');
    await user.type(await screen.findByLabelText('New password'), 'short');
    await user.click(button('Set new password'));
    expect(textUnder('New password')).toContain('Use at least 12 characters.');
    expect(sent).toHaveLength(1);
    await user.clear(field('New password'));
    await user.type(field('New password'), 'password1234');
    await user.click(button('Set new password'));
    await waitFor(() => {
      expect(textUnder('New password')).toContain('This password appears in a known data leak.');
    });
    expect(field('New password').value).toBe('password1234');
    await user.click(button('Set new password'));
    await heading('Sign in');
  });

  test('after a lost answer a used link says that the password may be changed', async () => {
    answerWith(noContent(), new TypeError('Failed to fetch'), gone());
    const user = open('/reset-password#token=t1');
    await user.type(await screen.findByLabelText('New password'), NEW);
    await user.click(button('Set new password'));
    expect((await screen.findByRole('alert')).textContent).toContain('No connection');
    await user.click(button('Set new password'));
    await heading('Your password may have been changed');
  });

  test('two submits send one request', async () => {
    const sent = answerWith(noContent(), deviceSet());
    const user = open('/reset-password#token=t1');
    await user.type(await screen.findByLabelText('New password'), NEW);
    field('New password').form?.requestSubmit();
    field('New password').form?.requestSubmit();
    await heading('Sign in');
    expect(sent.filter(({ path }) => path === RESET)).toHaveLength(1);
  });
});

describe('while signed in', () => {
  startAsChatUser();

  test('a reset in a browser that is signed in ends that session here, too', async () => {
    let hasEnded = false;
    const routes = {
      [INBOX]: () => page([]),
      [`POST ${CHECK}`]: () => noContent(),
      [`POST ${RESET}`]: () => {
        hasEnded = true;
        return deviceSet();
      },
      [REFRESH]: () => (hasEnded ? sessionEnded() : signedIn()),
    };
    const { user, sent } = await openSignedIn('/', routes);
    await screen.findByRole('button', { name: 'Sign out' });
    act(() => {
      history.pushState(null, '', '/reset-password#token=t1');
      dispatchEvent(new PopStateEvent('popstate'));
      takeTokenFromAddress();
    });
    await user.type(await screen.findByLabelText('New password'), NEW);
    await user.click(button('Set new password'));
    await heading('Sign in');
    screen.getByText('Your new password is set. Sign in with it.');
    await waitFor(() => {
      expect(session.current().status).toBe('signedOut');
    });
    expect(sent.some(({ route }) => route === REFRESH)).toBe(true);
  });
});

describe('changing the password (FR-009)', () => {
  startAsChatUser();
  const start = async (answer: () => Response | Promise<Response>, more = {}) => {
    const routes = { [INBOX]: () => page([]), [CHANGE]: answer, ...more };
    const opened = await openSignedIn('/', routes);
    await opened.user.click(await screen.findByRole('link', { name: 'Change password' }));
    await heading('Change password');
    return opened;
  };
  const fill = async (user: ReturnType<typeof userEvent.setup>, current = 'the old sentence') => {
    await user.type(field('Current password'), current);
    await user.type(field('New password'), NEW);
    await user.click(button('Change password'));
  };

  test('signs the other devices out unless asked not to, and says so', async () => {
    const { user, sent } = await start(noContent);
    await fill(user);
    await screen.findByText('Password changed. Your other devices have been signed out.');
    expect(field('Current password').value).toBe('');
    expect(field('New password').value).toBe('');

    await user.click(field('Sign out my other devices'));
    // user-event does not notice that a form was emptied.
    await user.clear(field('Current password'));
    await user.clear(field('New password'));
    await fill(user, NEW);
    await screen.findByText('Password changed.');

    // The next change signs them out again, as the box says.
    const box = field('Sign out my other devices');
    expect(box.checked).toBe(true);
    await user.clear(field('Current password'));
    await user.clear(field('New password'));
    await fill(user, NEW);
    await screen.findByText('Password changed. Your other devices have been signed out.');
    await user.click(box);
    expect(box.checked).toBe(false);
    expect(sent.filter(({ route }) => route === CHANGE).map(({ body }) => body)).toEqual([
      { current_password: 'the old sentence', new_password: NEW, revoke_other_sessions: true },
      { current_password: NEW, new_password: NEW, revoke_other_sessions: false },
      { current_password: NEW, new_password: NEW, revoke_other_sessions: true },
    ]);
  });

  test('a wrong current password is said under its field, without a refresh or a second attempt', async () => {
    const { user, sent } = await start(() => problem(401, { code: 'auth.invalid_credentials' }));
    await fill(user);
    await waitFor(() => {
      expect(textUnder('Current password')).toContain('The current password is wrong.');
    });
    expect(document.activeElement).toBe(field('Current password'));
    expect(field('New password').getAttribute('aria-invalid')).toBeNull();
    expect(field('New password').value).toBe(NEW);
    expect(sent.filter(({ route }) => route === CHANGE)).toHaveLength(1);
    expect(sent.filter(({ route }) => route === REFRESH)).toHaveLength(0);
  });

  test('an access token that has expired is replaced', async () => {
    let attempts = 0;
    const { user, sent } = await start(() => (attempts++ === 0 ? unauthorized() : noContent()), {
      [REFRESH]: async () => {
        const token = (await signedIn().json()) as object;
        return Response.json({ ...token, access_token: 'second' });
      },
    });
    await fill(user);
    await screen.findByText(/^Password changed/);
    expect(sent.filter(({ route }) => route === REFRESH)).toHaveLength(1);
  });

  test('after a lost answer a wrong current password says that it may have changed already', async () => {
    let attempts = 0;
    const { user } = await start(() => {
      if (attempts++ === 0) throw new TypeError('Failed to fetch');
      return problem(401, { code: 'auth.invalid_credentials' });
    });
    await fill(user);
    await screen.findByText(/No connection to the server/);
    await user.click(button('Change password'));
    await waitFor(() => {
      expect(textUnder('Current password')).toContain('may have been changed already');
    });
  });

  test.each([
    [problem(422, { code: 'password.breached' }), 'New password', 'known data leak'],
    [fieldProblem('/new_password', 'invalid_format'), 'New password', 'cannot be used'],
    [fieldProblem('/current_password', 'too_long'), 'Current password', 'is wrong'],
  ])('an error belongs to its field (%#)', async (answer, label, text) => {
    const { user } = await start(() => answer);
    await fill(user);
    await waitFor(() => {
      expect(textUnder(label)).toContain(text);
    });
  });

  test('both fields are checked before a request, and two submits send one', async () => {
    const { user, sent } = await start(noContent);
    await user.click(button('Change password'));
    expect(textUnder('Current password')).toContain('Enter your current password.');
    expect(textUnder('New password')).toContain('Enter a password.');
    await user.type(field('Current password'), 'x');
    await user.type(field('New password'), NEW);
    field('New password').form?.requestSubmit();
    field('New password').form?.requestSubmit();
    await screen.findByText(/^Password changed/);
    expect(sent.filter(({ route }) => route === CHANGE)).toHaveLength(1);
  });

  test('each password has its own button that shows it, and Back leaves', async () => {
    const { user } = await start(noContent);
    const [first] = screen.getAllByRole('button', { name: 'Show password' });
    if (first) await user.click(first);
    expect(field('Current password').type).toBe('text');
    expect(field('New password').type).toBe('password');
    await user.click(button('Go back'));
    await waitFor(() => {
      expect(location.pathname).toBe('/');
    });
  });
});

test('without a session the page for the password leads to sign-in', async () => {
  await startSignedOut();
  open('/password');
  await heading('Sign in');
});
