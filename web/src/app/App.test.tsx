import { act, render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, beforeEach, describe, expect, test, vi } from 'vitest';
import { session } from '../api/session';
import { takeTokenFromAddress } from '../features/account/verificationToken';
import {
  accepted,
  answerWith,
  fieldProblem,
  linkWorks,
  noContent,
  problem,
  sessionEnded,
  signedIn,
} from '../test/server';
import { App } from './App';

function open(address: string) {
  history.replaceState(null, '', address);
  takeTokenFromAddress();
  render(<App />);
  return userEvent.setup();
}

const button = (name: string | RegExp) => screen.getByRole('button', { name });
const heading = (name: string) => screen.findByRole('heading', { level: 1, name });

let stop: () => void;
beforeEach(async () => {
  localStorage.setItem('chat-core.locale', 'en');
  // Nobody is signed in. The tests about restoring a session start again.
  answerWith(sessionEnded());
  stop = session.start();
  await session.refresh();
});
afterEach(() => {
  stop();
});

describe('registration (FR-001)', () => {
  test('sends the email and the language, then says to open the email', async () => {
    const sent = answerWith(accepted());
    const user = open('/register');

    await user.type(screen.getByLabelText('Email'), ' anh@example.com ');
    await user.click(button('Send verification link'));

    await heading('Open your email to verify it');
    expect(screen.getByText('anh@example.com')).toBeTruthy();
    expect(sent).toEqual([
      { path: '/v1/auth/register', body: { email: 'anh@example.com', locale: 'en' } },
    ]);
  });

  test('submitting twice in a row sends one request', async () => {
    const sent = answerWith(accepted());
    const user = open('/register');
    await user.type(screen.getByLabelText('Email'), 'anh@example.com');

    const form = screen.getByLabelText<HTMLInputElement>('Email').form;
    form?.requestSubmit();
    form?.requestSubmit();

    await heading('Open your email to verify it');
    expect(sent).toHaveLength(1);
  });

  test('an address without @ is refused without a request, and the field gets the focus', async () => {
    const sent = answerWith(accepted());
    const user = open('/register');

    await user.type(screen.getByLabelText('Email'), 'anh');
    await user.click(button('Send verification link'));

    const email = screen.getByLabelText('Email');
    expect(email.getAttribute('aria-invalid')).toBe('true');
    expect(email.getAttribute('aria-describedby')?.split(' ').map(textOf)).toContain(
      'Enter a full address, such as name@example.com.',
    );
    expect(document.activeElement).toBe(email);
    expect(sent).toHaveLength(0);
  });

  test('without a connection it says so, keeps the address and can be sent again', async () => {
    const sent = answerWith(new TypeError('Failed to fetch'), accepted());
    const user = open('/register');
    await user.type(screen.getByLabelText('Email'), 'anh@example.com');
    await user.click(button('Send verification link'));

    expect((await screen.findByRole('alert')).textContent).toContain('No connection to the server');
    expect(screen.getByLabelText<HTMLInputElement>('Email').value).toBe('anh@example.com');

    await user.click(button('Send verification link'));
    await heading('Open your email to verify it');
    expect(sent).toHaveLength(2);
  });

  test.each([
    [problem(429, { code: 'rate_limited', retry_after_seconds: 90 }), 'Wait 2 minutes'],
    [problem(404, { code: 'not_found' }), 'Registration is closed'],
    [fieldProblem('/email', 'invalid_format'), 'Enter a full address'],
    [problem(500, { code: 'some.new_code' }), 'Something went wrong'],
    [new Response('<h1>Bad gateway</h1>', { status: 502 }), 'Something went wrong'],
  ])('errors of the server are translated by code (%#)', async (answer, text) => {
    answerWith(answer);
    const user = open('/register');
    await user.type(screen.getByLabelText('Email'), 'anh@example.com');
    await user.click(button('Send verification link'));

    expect(await screen.findByText(new RegExp(text))).toBeTruthy();
    expect(document.body.textContent).not.toContain('Raw');
  });

  test('the email can be sent again, and the address can be changed', async () => {
    const sent = answerWith(accepted());
    const user = open('/register');
    await user.type(screen.getByLabelText('Email'), 'anh@example.com');
    await user.click(button('Send verification link'));
    await heading('Open your email to verify it');

    await user.click(button('Send again'));
    await waitFor(() => {
      expect(screen.getByRole('status').textContent).toContain('We received your request');
    });
    expect(sent).toHaveLength(2);

    await user.click(button('Change email address'));
    await heading('Create an account');
    expect(screen.getByLabelText<HTMLInputElement>('Email').value).toBe('anh@example.com');
  });
});

describe('the page behind the link (FR-002)', () => {
  async function fill(user: ReturnType<typeof userEvent.setup>) {
    await user.type(await screen.findByLabelText('Password'), 'a long sentence 1');
    await user.type(screen.getByLabelText('Display name'), ' Ngọc Ánh ');
    await user.type(screen.getByLabelText('Username'), 'ngocanh');
    await user.click(button('Start messaging'));
  }

  test('removes the token from the address and stores it nowhere', () => {
    open('/verify-email#token=secret-1');
    expect(location.href).not.toContain('secret-1');
    expect(
      JSON.stringify([history.state, Object.entries(localStorage), Object.entries(sessionStorage)]),
    ).not.toContain('secret-1');
    expect(document.body.innerHTML).not.toContain('secret-1');
  });

  test('completes the account and signs in with the password just set', async () => {
    const sent = answerWith(linkWorks(), noContent(), signedIn());
    const user = open('/verify-email#token=secret-1');
    await fill(user);

    await heading('Conversations');
    screen.getByText('Ngọc Ánh');
    expect(sent.slice(0, 2)).toEqual([
      { path: '/v1/auth/verify-email/check', body: { token: 'secret-1' } },
      {
        path: '/v1/auth/verify-email',
        body: {
          token: 'secret-1',
          password: 'a long sentence 1',
          display_name: 'Ngọc Ánh',
          username: 'ngocanh',
        },
      },
    ]);
    expect(sent[2]).toMatchObject({
      path: '/v1/auth/login',
      body: { email: 'anh@example.com', password: 'a long sentence 1' },
    });
    expect(location.pathname).toBe('/');
  });

  test.each([
    ['the sign-in fails', [linkWorks(), noContent(), problem(503, { code: 'auth.busy' })], 3],
    ['the check of the link failed', [new TypeError('Failed to fetch'), noContent()], 2],
  ])('when %s, the sign-in page says that the account is ready', async (_, answers, requests) => {
    const sent = answerWith(...answers);
    const user = open('/verify-email#token=secret-1');
    await fill(user);

    await heading('Sign in');
    screen.getByText('Your account is ready. Sign in with the password you just set.');
    expect(sent).toHaveLength(requests);
  });

  test.each([
    ['the check of the link failed', [new TypeError('Failed to fetch'), noContent()]],
    [
      'the sign-in fails',
      [linkWorks(), noContent(), noContent(), problem(503, { code: 'auth.busy' })],
    ],
  ])('with another account signed in, and %s, it says so too', async (_, answers) => {
    answerWith(signedIn('Somebody else'));
    await act(() => session.refresh());
    answerWith(...answers, noContent(), signedIn('New account'));
    const user = open('/verify-email#token=secret-1');
    await fill(user);

    await heading('Sign in');
    screen.getByText('Your account is ready. Sign in with the password you just set.');
    await user.type(screen.getByLabelText('Email'), 'anh@example.com');
    await user.type(screen.getByLabelText('Password'), 'a long sentence 1');
    // Signed out already in the second case, so the answer that is left over is not needed.
    if (session.current().status === 'signedOut') answerWith(signedIn('New account'));
    await user.click(button('Sign in'));
    await screen.findByText('New account');
    expect(location.pathname).toBe('/');
  });

  test('that the account is ready is said also after another session has ended here', async () => {
    answerWith(signedIn('Somebody else'), sessionEnded());
    await act(() => session.refresh());
    await act(() => session.refresh());
    answerWith(linkWorks(), noContent(), problem(503, { code: 'auth.busy' }));
    const user = open('/verify-email#token=secret-1');
    await fill(user);

    await heading('Sign in');
    screen.getByText('Your account is ready. Sign in with the password you just set.');
  });

  test('a used or expired link is reported when it is opened', async () => {
    const sent = answerWith(problem(410, { code: 'email_verification.invalid_link' }));
    open('/verify-email#token=old');

    await heading('This link no longer works');
    expect(sent).toHaveLength(1);
  });

  test.each([
    ['no answer', new TypeError('Failed to fetch')],
    ['too many checks', problem(429, { code: 'rate_limited', retry_after_seconds: 60 })],
    ['an error of the server', problem(500, { code: 'internal_error' })],
  ])('%s to the check shows the form anyway', async (_, answer) => {
    answerWith(answer);
    open('/verify-email#token=secret-1');

    await heading('Complete your account');
    expect(screen.queryByRole('alert')).toBeNull();
  });

  test('a server that is too busy to hash the password keeps the form', async () => {
    answerWith(linkWorks(), problem(503, { code: 'auth.busy' }));
    const user = open('/verify-email#token=secret-1');
    await fill(user);

    expect((await screen.findByRole('alert')).textContent).toContain('The server is very busy');
    screen.getByRole('heading', { name: 'Complete your account' });
  });

  test.each([
    [problem(409, { code: 'username.taken' }), 'Username', 'Somebody else has this username'],
    [problem(422, { code: 'password.breached' }), 'Password', 'appears in a known data leak'],
    [fieldProblem('/display_name', 'too_long'), 'Display name', 'at most 64 characters'],
  ])(
    'an error belongs to its field and the link stays usable (%#)',
    async (answer, label, text) => {
      const sent = answerWith(linkWorks(), answer, noContent(), signedIn());
      const user = open('/verify-email#token=secret-1');
      await fill(user);

      const field = screen.getByLabelText(label);
      await waitFor(() => {
        expect(field.getAttribute('aria-invalid')).toBe('true');
      });
      expect(field.getAttribute('aria-describedby')?.split(' ').map(textOf).join()).toContain(text);
      expect(document.activeElement).toBe(field);

      await user.click(button('Start messaging'));
      await heading('Conversations');
      expect(sent).toHaveLength(4);
    },
  );

  test('every field is checked before a request', async () => {
    const sent = answerWith(linkWorks());
    const user = open('/verify-email#token=secret-1');
    await user.type(await screen.findByLabelText('Password'), 'too short');
    await user.type(screen.getByLabelText('Username'), 'Ngọc Ánh');
    await user.click(button('Start messaging'));

    for (const label of ['Password', 'Display name', 'Username']) {
      expect(screen.getByLabelText(label).getAttribute('aria-invalid')).toBe('true');
    }
    expect(document.activeElement).toBe(screen.getByLabelText('Password'));
    expect(sent).toHaveLength(1);
  });

  test('a link that expires while the form is open offers a new one', async () => {
    const sent = answerWith(
      linkWorks(),
      problem(410, { code: 'email_verification.invalid_link' }),
      accepted(),
    );
    const user = open('/verify-email#token=old');
    await fill(user);

    await heading('This link no longer works');
    await user.type(screen.getByLabelText('Email'), 'anh@example.com');
    await user.click(button('Send verification link'));
    await heading('Open your email to verify it');
    expect(sent.at(-1)?.path).toBe('/v1/auth/register');
  });

  test('a second link opened in the same tab replaces the first', async () => {
    const sent = answerWith(
      problem(410, { code: 'email_verification.invalid_link' }),
      linkWorks(),
      noContent(),
      signedIn(),
    );
    const user = open('/verify-email#token=old');
    await heading('This link no longer works');

    history.replaceState(null, '', '/verify-email#token=new');
    takeTokenFromAddress();
    await heading('Complete your account');
    await fill(user);
    await heading('Conversations');
    expect(sent[2]?.body).toMatchObject({ token: 'new' });
  });

  test('a refused link stays refused after leaving the page and going back', async () => {
    answerWith(problem(410, { code: 'email_verification.invalid_link' }));
    const user = open('/verify-email#token=old');
    await heading('This link no longer works');

    await user.click(screen.getByRole('link', { name: 'Sign in' }));
    await heading('Sign in');
    history.back();

    await heading('This link no longer works');
  });

  test('an answer to the first link does not interrupt the form of a second one', async () => {
    let answerFirst: (response: Response) => void = () => undefined;
    vi.stubGlobal('fetch', (request: Request) =>
      request.url.endsWith('/check')
        ? Promise.resolve(linkWorks())
        : new Promise<Response>((resolve) => {
            answerFirst = resolve;
          }),
    );
    const user = open('/verify-email#token=first');
    await fill(user);

    history.replaceState(null, '', '/verify-email#token=second');
    act(takeTokenFromAddress);
    await waitFor(() => {
      expect(screen.getByLabelText<HTMLInputElement>('Display name').value).toBe('');
    });
    await user.type(screen.getByLabelText('Display name'), 'Second');
    await act(async () => {
      answerFirst(noContent());
      await new Promise((resolve) => setTimeout(resolve, 20));
    });

    await heading('Complete your account');
    expect(screen.getByLabelText<HTMLInputElement>('Display name').value).toBe('Second');
  });

  test.each([
    ['no answer', new TypeError('Failed to fetch')],
    ['an error of the server', problem(500, { code: 'internal_error' })],
  ])('%s, then "used", says that the account may be ready', async (_, first) => {
    answerWith(linkWorks(), first, problem(410, { code: 'email_verification.invalid_link' }));
    const user = open('/verify-email#token=secret-1');
    await fill(user);
    await screen.findByRole('alert');
    await user.click(button('Start messaging'));

    await heading('Your account may be ready');
    screen.getByRole('link', { name: 'Sign in' });
  });

  test('a password that could not be checked stored nothing, so "used" means used', async () => {
    answerWith(
      linkWorks(),
      problem(503, { code: 'password.check_unavailable' }),
      problem(410, { code: 'email_verification.invalid_link' }),
    );
    const user = open('/verify-email#token=secret-1');
    await fill(user);
    await screen.findByRole('alert');
    await user.click(button('Start messaging'));

    await heading('This link no longer works');
  });
});

describe('signing in and out (FR-003, FR-004)', () => {
  async function enter(user: ReturnType<typeof userEvent.setup>) {
    await user.type(await screen.findByLabelText('Email'), 'anh@example.com');
    await user.type(screen.getByLabelText('Password'), 'a long sentence 1');
    await user.click(button('Sign in'));
  }

  test('opens the application with the own name and no controls for conversations', async () => {
    answerWith(signedIn());
    const user = open('/sign-in');
    await enter(user);

    await heading('Conversations');
    screen.getByText('Ngọc Ánh');
    expect(location.pathname).toBe('/');
    expect(screen.queryByRole('textbox')).toBeNull();
  });

  test('a double click on the button sends one request', async () => {
    const sent = answerWith(signedIn());
    const user = open('/sign-in');
    await user.type(screen.getByLabelText('Email'), 'anh@example.com');
    await user.type(screen.getByLabelText('Password'), 'a long sentence 1');
    await user.dblClick(button('Sign in'));

    await heading('Conversations');
    expect(sent).toHaveLength(1);
  });

  test.each([
    [problem(401, { code: 'auth.invalid_credentials' }), 'Incorrect email or password'],
    [problem(503, { code: 'auth.busy' }), 'The server is very busy'],
    [problem(404, { code: 'not_found' }), 'Signing in is switched off'],
    [problem(429, { code: 'rate_limited', retry_after_seconds: 90 }), 'Wait 2 minutes'],
    [new TypeError('Failed to fetch'), 'No connection to the server'],
    [Response.json({ mfa_token: 'x' }, { status: 202 }), 'Something went wrong'],
  ])('a refused sign-in says why and keeps the form (%#)', async (answer, text) => {
    answerWith(answer);
    const user = open('/sign-in');
    await enter(user);

    await screen.findByText(new RegExp(text));
    expect(screen.getByLabelText<HTMLInputElement>('Email').value).toBe('anh@example.com');
  });

  test('without a session every address leads to sign-in, and nothing has ended', async () => {
    open('/somewhere');
    await heading('Sign in');
    expect(screen.queryByRole('alert')).toBeNull();
    expect(document.body.textContent).not.toContain('session has ended');
  });

  test('signing out leads to sign-in', async () => {
    answerWith(signedIn(), noContent());
    const user = open('/sign-in');
    await enter(user);
    await user.click(await screen.findByRole('button', { name: 'Sign out' }));

    await heading('Sign in');
    expect(document.body.textContent).not.toContain('session has ended');
  });

  test('a sign-out that the server did not confirm says that the user is still signed in', async () => {
    answerWith(signedIn(), new TypeError('Failed to fetch'), noContent());
    const user = open('/sign-in');
    await enter(user);
    await user.click(await screen.findByRole('button', { name: 'Sign out' }));

    expect((await screen.findByRole('alert')).textContent).toContain('You are still signed in');
    await user.click(button('Sign out'));
    await heading('Sign in');
  });

  test('a session that the server has ended leads to sign-in and says so', async () => {
    answerWith(signedIn(), sessionEnded());
    const user = open('/sign-in');
    await enter(user);
    await heading('Conversations');
    await act(() => session.refresh());

    await heading('Sign in');
    screen.getByText('Your session has ended. Sign in again to continue.');
  });

  test('opening the application without a connection does not ask to sign in', async () => {
    stop();
    answerWith(new TypeError('Failed to fetch'), signedIn());
    stop = session.start();
    const user = open('/');

    await heading('No connection to the server');
    await user.click(button('Try again'));
    await heading('Conversations');
  });
});

describe('the button that shows the password (design.md §3)', () => {
  test('shows and hides it, and hides it when the form is sent', async () => {
    answerWith(problem(401, { code: 'auth.invalid_credentials' }));
    const user = open('/sign-in');
    const password = screen.getByLabelText<HTMLInputElement>('Password');
    await user.type(screen.getByLabelText('Email'), 'anh@example.com');
    await user.type(password, 'a long sentence 1');
    expect(password.type).toBe('password');

    await user.click(button('Show password'));
    expect(password.type).toBe('text');
    expect(password.value).toBe('a long sentence 1');
    await user.click(button('Hide password'));
    expect(password.type).toBe('password');

    await user.click(button('Show password'));
    await user.click(button('Sign in'));
    await screen.findByText(/Incorrect email or password/);
    expect(password.type).toBe('password');
  });
});

describe('language and theme', () => {
  test('switching the language translates everything, also an error on screen, and is remembered', async () => {
    const user = open('/register');
    await user.click(button('Send verification link'));
    screen.getByText('Enter your email address.');

    await user.click(button('Tiếng Việt'));

    await heading('Tạo tài khoản');
    screen.getByText('Nhập địa chỉ email của bạn.');
    expect(document.documentElement.lang).toBe('vi');
    expect(document.title).toBe('Tạo tài khoản · chat-core');
    expect(localStorage.getItem('chat-core.locale')).toBe('vi');
  });

  test('choosing a theme sets it for the page and is remembered', async () => {
    const user = open('/register');
    await user.click(button('Use dark theme'));
    expect(document.documentElement.dataset.theme).toBe('dark');
    expect(localStorage.getItem('chat-core.theme')).toBe('dark');
    await user.click(button('Use light theme'));
    expect(document.documentElement.dataset.theme).toBe('light');
  });
});

function textOf(id: string) {
  return document.getElementById(id)?.textContent ?? '';
}
