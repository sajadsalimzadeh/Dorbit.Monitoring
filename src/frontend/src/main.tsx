import { StrictMode } from 'react';
import { createRoot } from 'react-dom/client';
import { BrowserRouter } from 'react-router-dom';
import App from './App';
import './styles.css';
import { loadRuntimeSettings } from './settings';

const root = createRoot(document.getElementById('root')!);
root.render(<p className="startup" role="status">در حال بارگذاری تنظیمات…</p>);
void loadRuntimeSettings().then(() => {
  root.render(<StrictMode><BrowserRouter basename="/dashboard"><App/></BrowserRouter></StrictMode>);
}).catch((error: unknown) => {
  root.render(<main><h1>تنظیمات برنامه بارگذاری نشد</h1><p role="alert">{error instanceof Error ? error.message : 'خطای تنظیمات'}</p><button className="primary" onClick={() => window.location.reload()}>تلاش مجدد</button></main>);
});
