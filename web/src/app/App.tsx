import { BrowserRouter, Navigate, Route, Routes } from 'react-router';
import { RegisterPage } from '../features/account/RegisterPage';
import { SignInPage } from '../features/account/SignInPage';
import { VerifyEmailPage } from '../features/account/VerifyEmailPage';
import { LocaleProvider } from '../shared/i18n/LocaleProvider';
import { ErrorBoundary } from './ErrorBoundary';

/** Application shell (CG-42): providers and routes. The conversations come with STORY-0315. */
export function App() {
  return (
    <LocaleProvider>
      <ErrorBoundary>
        <BrowserRouter>
          <Routes>
            <Route path="/register" element={<RegisterPage />} />
            {/* The address is in the emails (AccountEmails.cs). */}
            <Route path="/verify-email" element={<VerifyEmailPage />} />
            <Route path="/sign-in" element={<SignInPage />} />
            <Route path="*" element={<Navigate to="/sign-in" replace />} />
          </Routes>
        </BrowserRouter>
      </ErrorBoundary>
    </LocaleProvider>
  );
}
