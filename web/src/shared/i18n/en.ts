import type { Messages } from './messages';

export const en: Messages = {
  display: {
    useDark: 'Use dark theme',
    useLight: 'Use light theme',
  },
  signIn: {
    title: 'Sign in',
    noAccount: 'No account yet?',
    register: 'Register',
    email: 'Email',
    password: 'Password',
    submit: 'Sign in',
    submitting: 'Signing in…',
    accountReady: 'Your account is ready. Sign in with the password you just set.',
  },
  session: {
    opening: 'Opening your conversations…',
    unreachableTitle: 'No connection to the server',
    unreachable: 'Check your network. The page tries again by itself.',
    retry: 'Try again',
    retrying: 'Trying again…',
  },
  home: {
    title: 'Conversations',
    empty: 'Your conversations will be here.',
    signOut: 'Sign out',
    signingOut: 'Signing out…',
    signOutFailed:
      'You are still signed in: the server did not confirm the sign-out. Check your network and try again.',
  },
  password: {
    show: 'Show password',
    hide: 'Hide password',
  },
  sample: {
    first: 'Are you there yet?',
    second: 'Just got off the bus, no signal in the tunnel',
    third: 'Only now I see what you wrote',
    fourth: 'Good, as long as you made it. Go eat something',
  },
  register: {
    title: 'Create an account',
    haveAccount: 'Already have an account?',
    signIn: 'Sign in',
    email: 'Email',
    hint: 'You set your password and name after opening the verification link in the email.',
    submit: 'Send verification link',
    submitting: 'Sending…',
  },
  openEmail: {
    title: 'Open your email to verify it',
    body: 'If <strong>{email}</strong> can be used to register, you will receive a verification link in a few minutes. Open it to get started.',
    again: 'Send again',
    sending: 'Sending…',
    change: 'Change email address',
    spam: 'Nothing there? Check your spam folder.',
    sentAgain: 'We received your request. The email can take a few minutes.',
  },
  complete: {
    title: 'Complete your account',
    subtitle: 'Only your password and name are left.',
    checking: 'Checking the link…',
    password: 'Password',
    passwordHint: 'At least 12 characters. A long sentence you remember is best.',
    displayName: 'Display name',
    username: 'Username',
    usernameHint:
      'Friends enter exactly this name to find you. You can change it once every 30 days.',
    submit: 'Start messaging',
    submitting: 'Creating your account…',
  },
  link: {
    expiredTitle: 'This link no longer works',
    expired: 'This link was used or has expired. Enter your email again to get a new one.',
    uncertainTitle: 'Your account may be ready',
    uncertain:
      'Your earlier attempt may have worked although no answer arrived. Try to sign in with the password you just set. If that fails, enter your email again to get a new link.',
    missingTitle: 'Open the link in your email again',
    missing:
      'This page needs the verification link from your email. Open that link again, or enter your email to get a new one.',
  },
  crash: {
    title: 'This page ran into a problem',
    body: 'Reload the page to continue.',
    reload: 'Reload the page',
  },
  errors: {
    emailRequired: 'Enter your email address.',
    emailInvalid: 'Enter a full address, such as name@example.com.',
    passwordRequired: 'Enter a password.',
    passwordTooShort: 'Use at least 12 characters.',
    passwordTooLong: 'Use at most 128 characters.',
    passwordInvalid: 'The password contains a character that cannot be used. Choose another one.',
    passwordBreached: 'This password appears in a known data leak. Choose another one.',
    passwordCheckUnavailable:
      'The password cannot be checked at the moment. Try again in a few minutes.',
    displayNameRequired: 'Enter the name others should see.',
    displayNameTooLong: 'Use at most 64 characters.',
    displayNameInvalid: 'The name contains a character that cannot be used. Enter it again.',
    usernameInvalid:
      'Use 3 to 32 characters: a to z in lower case, digits, underscores and dots. No dot at the beginning or the end.',
    usernameTaken: 'Somebody else has this username. Choose another one.',
    wrongCredentials: 'Incorrect email or password. Check both and try again.',
    sessionEnded: 'Your session has ended. Sign in again to continue.',
    busy: 'The server is very busy at the moment. Wait a few seconds, then try again.',
    signInClosed: 'Signing in is switched off at the moment. Try again later.',
    registrationClosed: 'Registration is closed at the moment. Try again later.',
    rateLimited: 'You have tried many times. Wait {wait}, then try again.',
    rateLimitedUnknown: 'You have tried many times. Wait a moment, then try again.',
    network:
      'No connection to the server. Check your network and try again; what you entered is still here.',
    unknown: 'Something went wrong. Try again in a few minutes.',
  },
};
