import { StrictMode } from 'react';
import { createRoot, hydrateRoot } from 'react-dom/client';
import { App } from './App';
import './styles/tokens.css';
import './styles/features.css';
import './styles/download.css';
import './styles/horizon.css';
import './styles/sequence.css';

const container = document.getElementById('root')!;
const app = (
  <StrictMode>
    <App />
  </StrictMode>
);
let useStaticChinese = container.hasChildNodes();
try {
  if (localStorage.getItem('melos-language') === 'en') useStaticChinese = false;
} catch {
  /* Storage is optional. */
}

if (useStaticChinese) hydrateRoot(container, app);
else createRoot(container).render(app);
