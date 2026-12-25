import { act, render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, test, vi } from 'vitest';
import { takeTokenFromAddress } from '../features/account/verificationToken';
import { accepted, answerWith, fieldProblem, noContent, problem } from '../test/server';
import { App } from './App';

function open(address: string) {
  history.replaceState(null, '', address);
  takeTokenFromAddress();
  render(<App />);
  return userEvent.setup();
}

const button = (name: string | RegExp) => screen.getByRole('button', { name });
const heading = (name: string) => screen.findByRole('heading', { level: 1, name });

beforeEach(() => {
  localStorage.setItem('chat-core.locale', 'en');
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
    await user.type(screen.getByLabelText('Password'), 'a long sentence 1');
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

  test('completes the account, then leads to sign-in', async () => {
    const sent = answerWith(noContent());
    const user = open('/verify-email#token=secret-1');
    await fill(user);

    await heading('Sign in');
    expect(screen.getByText(/Your account is ready/)).toBeTruthy();
    expect(sent).toEqual([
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
  });

  test.each([
    [problem(409, { code: 'username.taken' }), 'Username', 'Somebody else has this username'],
    [problem(422, { code: 'password.breached' }), 'Password', 'appears in a known data leak'],
    [fieldProblem('/display_name', 'too_long'), 'Display name', 'at most 64 characters'],
  ])(
    'an error belongs to its field and the link stays usable (%#)',
    async (answer, label, text) => {
      const sent = answerWith(answer, noContent());
      const user = open('/verify-email#token=secret-1');
      await fill(user);

      const field = screen.getByLabelText(label);
      await waitFor(() => {
        expect(field.getAttribute('aria-invalid')).toBe('true');
      });
      expect(field.getAttribute('aria-describedby')?.split(' ').map(textOf).join()).toContain(text);
      expect(document.activeElement).toBe(field);

      await user.click(button('Start messaging'));
      await heading('Sign in');
      expect(sent).toHaveLength(2);
    },
  );

  test('every field is checked before a request', async () => {
    const sent = answerWith(noContent());
    const user = open('/verify-email#token=secret-1');
    await user.type(screen.getByLabelText('Password'), 'too short');
    await user.type(screen.getByLabelText('Username'), 'Ngọc Ánh');
    await user.click(button('Start messaging'));

    for (const label of ['Password', 'Display name', 'Username']) {
      expect(screen.getByLabelText(label).getAttribute('aria-invalid')).toBe('true');
    }
    expect(document.activeElement).toBe(screen.getByLabelText('Password'));
    expect(sent).toHaveLength(0);
  });

  test('a used or expired link offers a new one', async () => {
    const sent = answerWith(problem(410, { code: 'email_verification.invalid_link' }), accepted());
    const user = open('/verify-email#token=old');
    await fill(user);

    await heading('This link no longer works');
    await user.type(screen.getByLabelText('Email'), 'anh@example.com');
    await user.click(button('Send verification link'));
    await heading('Open your email to verify it');
    expect(sent.at(-1)?.path).toBe('/v1/auth/register');
  });

  test('a second link opened in the same tab replaces the first', async () => {
    const sent = answerWith(problem(410, { code: 'email_verification.invalid_link' }), noContent());
    const user = open('/verify-email#token=old');
    await fill(user);
    await heading('This link no longer works');

    history.replaceState(null, '', '/verify-email#token=new');
    takeTokenFromAddress();
    await heading('Complete your account');
    await fill(user);
    await heading('Sign in');
    expect(sent.at(-1)?.body).toMatchObject({ token: 'new' });
  });

  test('a refused link stays refused after leaving the page and going back', async () => {
    answerWith(problem(410, { code: 'email_verification.invalid_link' }));
    const user = open('/verify-email#token=old');
    await fill(user);
    await heading('This link no longer works');

    await user.click(screen.getByRole('link', { name: 'Sign in' }));
    await heading('Sign in');
    history.back();

    await heading('This link no longer works');
  });

  test('an answer to the first link does not interrupt the form of a second one', async () => {
    let answerFirst: (response: Response) => void = () => undefined;
    vi.stubGlobal(
      'fetch',
      () =>
        new Promise<Response>((resolve) => {
          answerFirst = resolve;
        }),
    );
    const user = open('/verify-email#token=first');
    await fill(user);

    history.replaceState(null, '', '/verify-email#token=second');
    act(takeTokenFromAddress);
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
    answerWith(first, problem(410, { code: 'email_verification.invalid_link' }));
    const user = open('/verify-email#token=secret-1');
    await fill(user);
    await screen.findByRole('alert');
    await user.click(button('Start messaging'));

    await heading('Your account may be ready');
    screen.getByRole('link', { name: 'Sign in' });
  });

  test('a password that could not be checked stored nothing, so "used" means used', async () => {
    answerWith(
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

describe('sign-in, without a session yet', () => {
  test('sends nothing and says that it is not available', async () => {
    const sent = answerWith(noContent());
    const user = open('/sign-in');
    await user.type(screen.getByLabelText('Email'), 'anh@example.com');
    await user.type(screen.getByLabelText('Password'), 'a long sentence 1');
    await user.click(button('Sign in'));

    expect((await screen.findByRole('alert')).textContent).toContain('not available yet');
    expect(sent).toHaveLength(0);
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
