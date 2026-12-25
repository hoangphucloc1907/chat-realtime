import { render, screen } from '@testing-library/react';
import { MemoryRouter } from 'react-router';
import { expect, test } from 'vitest';
import { LocaleProvider } from '../../shared/i18n/LocaleProvider';
import { SignInForm } from './SignInForm';

const show = (code: string, retryAfterSeconds?: number) => {
  localStorage.setItem('chat-core.locale', 'en');
  render(
    <LocaleProvider>
      <MemoryRouter>
        <SignInForm problem={{ code, retryAfterSeconds }} busy={false} onSubmit={() => undefined} />
      </MemoryRouter>
    </LocaleProvider>,
  );
};

test('wrong credentials are one message at the password, without saying which is wrong (FR-003)', () => {
  show('auth.invalid_credentials');
  screen.getByText('Incorrect email or password. Check both and try again.');
  expect(screen.getByLabelText('Password').getAttribute('aria-invalid')).toBe('true');
});

test('too many attempts say how long to wait', () => {
  show('rate_limited', 40);
  expect(screen.getByRole('alert').textContent).toContain('Wait 40 seconds');
});
