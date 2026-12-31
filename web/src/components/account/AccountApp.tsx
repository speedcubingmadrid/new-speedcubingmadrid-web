import { useEffect, useRef, useState, type KeyboardEvent } from 'react';
import { Alert } from '../ui';
import '../../styles/forms.css';
import {
  MY_DATA_ANCHOR,
  showsGuardiansTab,
  tabFromLocation,
  wantsMyData,
  type TabId,
} from '../../lib/client/account-tabs';
import type { Me } from '../../lib/client/types';
import AccessPanel from './AccessPanel';
import ConsentsPanel from './ConsentsPanel';
import DataPanel from './DataPanel';
import GuardiansPanel from './GuardiansPanel';
import { useResource } from './hooks';
import MembershipPanel from './MembershipPanel';
import LeaguePanel from './LeaguePanel';
import MyDataPanel from './MyDataPanel';
import ProfileAlert from './ProfileAlert';
import { WcaNotice } from './WcaPanel';
import type { WcaStatus } from '../../lib/client/wca';
import { fullName, switchAccount } from '../../lib/client/guardians';

const TABS = [
  { id: 'datos', label: 'Datos' },
  { id: 'acceso', label: 'Acceso' },
  { id: 'socio', label: 'Socio' },
  { id: 'liga', label: 'Liga' },
  { id: 'consentimientos', label: 'Consentimientos' },
  { id: 'hijos', label: 'Hijos y tutores' },
] as const;

/** Tab about the own sign-in: hidden while a guardian acts on a child's account. */
const OWN_ONLY: readonly TabId[] = ['acceso'];

/**
 * Account area. Authentication is checked client-side: `GET /api/me` answering 401 redirects to
 * `/acceder?returnUrl=...`. The page shell contains no personal data.
 */
export default function AccountApp() {
  const me = useResource<Me>('/api/me');
  const wca = useResource<WcaStatus>('/api/me/wca');
  const [tab, setTab] = useState<TabId>('datos');
  const [scrollToMyData, setScrollToMyData] = useState(false);
  const refs = useRef<Record<string, HTMLButtonElement | null>>({});

  useEffect(() => {
    setTab(tabFromLocation(window.location.hash, window.location.search));
    setScrollToMyData(wantsMyData(window.location.hash, window.location.search));
    const onHash = () => setTab(tabFromLocation(window.location.hash, window.location.search));
    window.addEventListener('hashchange', onHash);
    return () => window.removeEventListener('hashchange', onHash);
  }, []);

  const select = (id: TabId) => {
    setTab(id);
    history.replaceState(null, '', `#${id}`);
  };

  const acting = Boolean(me.data?.actor);
  const tabs = TABS.filter(
    (t) =>
      (!acting || !OWN_ONLY.includes(t.id)) &&
      (t.id !== 'hijos' || (me.data !== null && showsGuardiansTab(me.data))),
  );

  // Old "#mis-datos" links: that part is now below "Datos"; scroll to it once it is on screen.
  const ready = me.data !== null;
  useEffect(() => {
    if (!scrollToMyData || !ready) return;
    const timer = window.setTimeout(
      () => document.getElementById(MY_DATA_ANCHOR)?.scrollIntoView(),
      0,
    );
    setScrollToMyData(false);
    return () => window.clearTimeout(timer);
  }, [scrollToMyData, ready]);
  const current: TabId = tabs.some((t) => t.id === tab) ? tab : 'datos';

  const onKeyDown = (event: KeyboardEvent, index: number) => {
    const delta = event.key === 'ArrowRight' ? 1 : event.key === 'ArrowLeft' ? -1 : 0;
    if (delta === 0) return;
    event.preventDefault();
    const next = tabs[(index + delta + tabs.length) % tabs.length]!;
    select(next.id);
    refs.current[next.id]?.focus();
  };

  if (me.error) return <Alert kind="error">{me.error}</Alert>;
  if (!me.data) return <p role="status">Cargando tu cuenta…</p>;
  const user = me.data;

  return (
    <div>
      {user.actor ? (
        <div className="alert acting-banner" role="status">
          <p>
            Estás gestionando la cuenta de <strong>{fullName(user)}</strong>. Lo que cambies aquí se
            guarda en su cuenta.
          </p>
          <button
            type="button"
            className="btn-button"
            onClick={() => void switchAccount(null).catch(() => window.location.reload())}
          >
            Volver a mi cuenta
          </button>
        </div>
      ) : (
        <p>
          Hola, <strong>{user.firstName}</strong>.
        </p>
      )}
      <ProfileAlert me={user} refreshKey={tabs.findIndex((t) => t.id === current)} />
      {!acting && <WcaNotice status={wca} onLink={() => select('acceso')} />}
      <div className="tabs" role="tablist" aria-label="Secciones de la cuenta">
        {tabs.map((t, i) => (
          <button
            key={t.id}
            ref={(el) => {
              refs.current[t.id] = el;
            }}
            type="button"
            role="tab"
            id={`tab-${t.id}`}
            aria-selected={current === t.id}
            aria-controls={`panel-${t.id}`}
            tabIndex={current === t.id ? 0 : -1}
            onClick={() => select(t.id)}
            onKeyDown={(e) => onKeyDown(e, i)}
          >
            {t.label}
          </button>
        ))}
      </div>
      <div role="tabpanel" id={`panel-${current}`} aria-labelledby={`tab-${current}`} tabIndex={0}>
        {current === 'datos' && (
          <>
            <DataPanel me={user} onChange={me.setData} />
            <MyDataPanel acting={acting} />
          </>
        )}
        {current === 'acceso' && <AccessPanel />}
        {current === 'socio' && <MembershipPanel />}
        {current === 'liga' && <LeaguePanel />}
        {current === 'consentimientos' && <ConsentsPanel />}
        {current === 'hijos' && <GuardiansPanel me={user} />}
      </div>
    </div>
  );
}
