import { BrowserRouter, Navigate, Route, Routes } from 'react-router';
import { RegisterPage } from '../features/account/RegisterPage';
import { SignInPage } from '../features/account/SignInPage';
import { VerifyEmailPage } from '../features/account/VerifyEmailPage';
import { HomePage } from '../features/home/HomePage';
import { LocaleProvider } from '../shared/i18n/LocaleProvider';
import { ErrorBoundary } from './ErrorBoundary';
import { SignedIn, SignedOut } from './SessionRoutes';

/** Application shell (CG-42): providers and routes. */
export function App() {
  return (
    <LocaleProvider>
      <ErrorBoundary>
        <BrowserRouter>
          <Routes>
            <Route element={<SignedIn />}>
              <Route path="/" element={<HomePage />} />
            </Route>
            <Route element={<SignedOut />}>
              <Route path="/register" element={<RegisterPage />} />
              <Route path="/sign-in" element={<SignInPage />} />
            </Route>
            {/* The address is in the emails (AccountEmails.cs). */}
            <Route path="/verify-email" element={<VerifyEmailPage />} />
            <Route path="*" element={<Navigate to="/" replace />} />
          </Routes>
        </BrowserRouter>
      </ErrorBoundary>
    </LocaleProvider>
  );
}
