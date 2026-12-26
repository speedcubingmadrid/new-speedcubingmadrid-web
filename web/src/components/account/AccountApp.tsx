import { useEffect, useRef, useState, type KeyboardEvent } from 'react';
import { Alert } from '../ui';
import '../../styles/forms.css';
import { tabFromLocation, type TabId } from '../../lib/client/account-tabs';
import type { Me } from '../../lib/client/types';
import AccessPanel from './AccessPanel';
import ConsentsPanel from './ConsentsPanel';
import DataPanel from './DataPanel';
import { useResource } from './hooks';
import MembershipPanel from './MembershipPanel';
import MyDataPanel from './MyDataPanel';
import ProfileAlert from './ProfileAlert';
import { WcaNotice } from './WcaPanel';
import type { WcaStatus } from '../../lib/client/wca';

const TABS = [
  { id: 'datos', label: 'Datos' },
  { id: 'acceso', label: 'Acceso' },
  { id: 'socio', label: 'Socio' },
  { id: 'consentimientos', label: 'Consentimientos' },
  { id: 'mis-datos', label: 'Mis datos' },
] as const;

/**
 * Account area. Authentication is checked client-side: `GET /api/me` answering 401 redirects to
 * `/acceder?returnUrl=...`. The page shell contains no personal data.
 */
export default function AccountApp() {
  const me = useResource<Me>('/api/me');
  const wca = useResource<WcaStatus>('/api/me/wca');
  const [tab, setTab] = useState<TabId>('datos');
  const refs = useRef<Record<string, HTMLButtonElement | null>>({});

  useEffect(() => {
    setTab(tabFromLocation(window.location.hash, window.location.search));
    const onHash = () => setTab(tabFromLocation(window.location.hash, window.location.search));
    window.addEventListener('hashchange', onHash);
    return () => window.removeEventListener('hashchange', onHash);
  }, []);

  const select = (id: TabId) => {
    setTab(id);
    history.replaceState(null, '', `#${id}`);
  };

  const onKeyDown = (event: KeyboardEvent, index: number) => {
    const delta = event.key === 'ArrowRight' ? 1 : event.key === 'ArrowLeft' ? -1 : 0;
    if (delta === 0) return;
    event.preventDefault();
    const next = TABS[(index + delta + TABS.length) % TABS.length]!;
    select(next.id);
    refs.current[next.id]?.focus();
  };

  if (me.error) return <Alert kind="error">{me.error}</Alert>;
  if (!me.data) return <p role="status">Cargando tu cuenta…</p>;
  const user = me.data;

  return (
    <div>
      <p>
        Hola, <strong>{user.firstName}</strong>.
      </p>
      <ProfileAlert me={user} refreshKey={TABS.findIndex((t) => t.id === tab)} />
      <WcaNotice status={wca} onLink={() => select('acceso')} />
      <div className="tabs" role="tablist" aria-label="Secciones de la cuenta">
        {TABS.map((t, i) => (
          <button
            key={t.id}
            ref={(el) => {
              refs.current[t.id] = el;
            }}
            type="button"
            role="tab"
            id={`tab-${t.id}`}
            aria-selected={tab === t.id}
            aria-controls={`panel-${t.id}`}
            tabIndex={tab === t.id ? 0 : -1}
            onClick={() => select(t.id)}
            onKeyDown={(e) => onKeyDown(e, i)}
          >
            {t.label}
          </button>
        ))}
      </div>
      <div role="tabpanel" id={`panel-${tab}`} aria-labelledby={`tab-${tab}`} tabIndex={0}>
        {tab === 'datos' && <DataPanel me={user} onChange={me.setData} />}
        {tab === 'acceso' && <AccessPanel />}
        {tab === 'socio' && <MembershipPanel />}
        {tab === 'consentimientos' && <ConsentsPanel />}
        {tab === 'mis-datos' && <MyDataPanel />}
      </div>
    </div>
  );
}
