import { StrictMode } from 'react';
import { createRoot } from 'react-dom/client';
import { session } from './api/session';
import { App } from './app/App';
import { deleteStoresWithoutSession } from './data/engine';
import { forgetOpenedOnSignOut } from './data/openedConversations';
import { push } from './data/push';
import { watchAddressForToken } from './features/account/linkToken';
import { startServiceWorker } from './shared/serviceWorker';
import './shared/styles/tokens.css';
import './shared/styles/fonts.css';
import './shared/styles/base.css';

// Before anything else can read the address.
watchAddressForToken();
forgetOpenedOnSignOut();
deleteStoresWithoutSession();
push.start();
session.start();
startServiceWorker();

const container = document.getElementById('root');
if (container === null) {
  throw new Error('Element #root not found in index.html');
}

createRoot(container).render(
  <StrictMode>
    <App />
  </StrictMode>,
);
