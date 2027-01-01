import { BrowserRouter, Navigate, Route, Routes } from 'react-router';
import { ChangePasswordPage } from '../features/account/ChangePasswordPage';
import { ForgotPasswordPage } from '../features/account/ForgotPasswordPage';
import { RegisterPage } from '../features/account/RegisterPage';
import { ResetPasswordPage } from '../features/account/ResetPasswordPage';
import { SignInPage } from '../features/account/SignInPage';
import { StatusPage } from '../features/account/StatusPage';
import { VerifyEmailPage } from '../features/account/VerifyEmailPage';
import { ChatPage } from '../features/chat/ChatPage';
import { ConversationPane, NewPane, StartPane } from '../features/chat/ConversationPane';
import { ProfilePicturePage } from '../features/chat/ProfilePicturePage';
import { LocaleProvider } from '../shared/i18n/LocaleProvider';
import { ErrorBoundary } from '../shared/ui/ErrorBoundary';
import { SignedIn, SignedOut } from './SessionRoutes';

/** Application shell (CG-42): providers and routes. */
export function App() {
  return (
    <LocaleProvider>
      <ErrorBoundary>
        <BrowserRouter>
          <Routes>
            <Route element={<SignedIn />}>
              <Route element={<ChatPage />}>
                <Route path="/" element={<StartPane />} />
                <Route path="/new" element={<NewPane />} />
                <Route path="/c/:conversationId" element={<ConversationPane />} />
                <Route path="/password" element={<ChangePasswordPage />} />
                <Route path="/picture" element={<ProfilePicturePage />} />
                <Route path="/status" element={<StatusPage />} />
              </Route>
            </Route>
            <Route element={<SignedOut />}>
              <Route path="/register" element={<RegisterPage />} />
              <Route path="/sign-in" element={<SignInPage />} />
            </Route>
            {/* Also for somebody who is signed in and no longer knows the password. */}
            <Route path="/forgot-password" element={<ForgotPasswordPage />} />
            {/* These addresses are in the emails (AccountEmails.cs). */}
            <Route path="/verify-email" element={<VerifyEmailPage />} />
            <Route path="/reset-password" element={<ResetPasswordPage />} />
            <Route path="*" element={<Navigate to="/" replace />} />
          </Routes>
        </BrowserRouter>
      </ErrorBoundary>
    </LocaleProvider>
  );
}
