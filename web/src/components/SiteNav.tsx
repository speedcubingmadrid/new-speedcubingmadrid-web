import { useCallback, useEffect, useRef, useState, type KeyboardEvent } from 'react';
import { resolveHeaderState, visibilityFor, type HeaderInfo } from '../lib/client/header-state';
import { http } from '../lib/client/http';
import { navId } from '../lib/client/nav-id';
import {
  dropdownKey,
  MAIN_MENU,
  MEMBERS_MENU,
  type MenuItem,
  type MenuLeaf,
} from '../lib/client/menu';

interface Props {
  /** Path of the page being rendered (the micro-cache key is the path, so this is safe to render server-side). */
  currentPath: string;
}

function linkProps(leaf: MenuLeaf, currentPath: string) {
  return {
    href: leaf.href,
    rel: leaf.external ? 'noopener noreferrer' : undefined,
    'data-unavailable': leaf.unavailable ? '' : undefined,
    'aria-current': !leaf.unavailable && currentPath === leaf.href ? ('page' as const) : undefined,
  };
}

interface DropdownProps {
  id: string;
  label: string;
  /** Parent link (omit for a button-only parent such as "Área socios"). */
  parent?: MenuLeaf;
  items: MenuLeaf[];
  open: boolean;
  onOpenChange: (open: boolean) => void;
  currentPath: string;
  /** Extra class on the `<li>` (the user area uses `userbar__dd`). */
  className?: string;
}

function Dropdown({
  id,
  label,
  parent,
  items,
  open,
  onOpenChange,
  currentPath,
  className = 'nav__item',
}: DropdownProps) {
  const rootRef = useRef<HTMLLIElement>(null);
  const toggleRef = useRef<HTMLButtonElement>(null);
  const itemRefs = useRef<(HTMLAnchorElement | null)[]>([]);
  const [pendingFocus, setPendingFocus] = useState<number | 'last' | null>(null);

  useEffect(() => {
    if (!open || pendingFocus === null) return;
    const index = pendingFocus === 'last' ? items.length - 1 : pendingFocus;
    itemRefs.current[index]?.focus();
    setPendingFocus(null);
  }, [open, pendingFocus, items.length]);

  const onKeyDown = (event: KeyboardEvent, index: number) => {
    const result = dropdownKey(event.key, index, items.length, open);
    if (result.action === 'none') return;
    event.preventDefault();
    if (result.action === 'open') {
      onOpenChange(true);
      setPendingFocus(result.focus);
    } else if (result.action === 'close') {
      onOpenChange(false);
      if (result.focusToggle) toggleRef.current?.focus();
    } else {
      itemRefs.current[result.index]?.focus();
    }
  };

  const isCurrent = parent !== undefined && currentPath === parent.href;
  const hasCurrentChild = items.some((i) => !i.unavailable && currentPath === i.href);

  return (
    <li
      ref={rootRef}
      className={`${className} nav__dd${open ? ' nav__dd--open' : ''}`}
      onBlur={(event) => {
        // Close when focus leaves the whole dropdown (not when it just moves between its own controls).
        if (open && !rootRef.current?.contains(event.relatedTarget as Node | null)) {
          onOpenChange(false);
        }
      }}
    >
      {parent ? (
        <a {...linkProps(parent, currentPath)} aria-current={isCurrent ? 'page' : undefined}>
          {label}
        </a>
      ) : null}
      <button
        ref={toggleRef}
        type="button"
        className={parent ? 'nav__toggle nav__toggle--caret' : 'nav__toggle'}
        aria-expanded={open}
        aria-controls={`${id}-sub`}
        aria-label={parent ? `Submenú de ${label}` : undefined}
        data-current={hasCurrentChild ? 'true' : undefined}
        onClick={() => onOpenChange(!open)}
        onKeyDown={(e) => onKeyDown(e, -1)}
      >
        {parent ? '' : label}
        <span aria-hidden="true" className="nav__caret" />
      </button>
      <ul id={`${id}-sub`} className="nav__sub">
        {items.map((leaf, i) => (
          <li key={leaf.label}>
            <a
              {...linkProps(leaf, currentPath)}
              ref={(el) => {
                itemRefs.current[i] = el;
              }}
              onKeyDown={(e) => onKeyDown(e, i)}
              onClick={() => onOpenChange(false)}
            >
              {leaf.label}
            </a>
          </li>
        ))}
      </ul>
    </li>
  );
}

/**
 * Site header navigation. The server-rendered HTML (micro-cached, shared) contains only the public main menu; the
 * island adds, once it knows who is visiting (`GET /api/auth/session` then `GET /api/me/membership`, cached together in
 * sessionStorage for a few minutes), the members-only Galería entry in the menu and the separate user area
 * (top-right, outside the menu): Acceder / Registro, Hazte socio, Mi cuenta, Área socios, Panel. Space is reserved.
 */
export default function SiteNav({ currentPath }: Props) {
  const [known, setKnown] = useState<HeaderInfo | null>(null);
  const [resolved, setResolved] = useState(false);
  const [hydrated, setHydrated] = useState(false);
  const [mobileOpen, setMobileOpen] = useState(false);
  const [openId, setOpenId] = useState<string | null>(null);
  const navRef = useRef<HTMLElement>(null);
  const userRef = useRef<HTMLDivElement>(null);

  useEffect(() => {
    setHydrated(true);
    let active = true;
    void resolveHeaderState({
      fetchSession: () =>
        http.get<{ signedIn: boolean; showAdminPanel: boolean }>('/api/auth/session'),
      fetchMembership: () => http.get<{ isMember: boolean }>('/api/me/membership'),
    }).then((info) => {
      if (!active) return;
      setKnown(info);
      setResolved(true);
    });
    return () => {
      active = false;
    };
  }, []);

  useEffect(() => {
    if (openId === null) return;
    const onPointerDown = (event: PointerEvent) => {
      const target = event.target as Node;
      if (!navRef.current?.contains(target) && !userRef.current?.contains(target)) setOpenId(null);
    };
    document.addEventListener('pointerdown', onPointerDown);
    return () => document.removeEventListener('pointerdown', onPointerDown);
  }, [openId]);

  const setOpen = useCallback(
    (id: string) => (open: boolean) => setOpenId((cur) => (open ? id : cur === id ? null : cur)),
    [],
  );

  // When the API failed (neither 401 nor 2xx) fall back to the public view: sign-in links.
  const info: HeaderInfo | null =
    resolved && known === null ? { state: 'anonymous', showAdminPanel: false } : known;
  const show = visibilityFor(info?.state ?? null, info?.showAdminPanel ?? false);
  const items: MenuItem[] = MAIN_MENU.filter((item) => !item.membersOnly || show.gallery);

  return (
    <>
      <div ref={userRef} className="userbar" role="group" aria-label="Usuario">
        <ul className="userbar__list">
          {info === null && (
            <li className="userbar__item userbar__skeleton" aria-hidden="true">
              <span />
            </li>
          )}
          {show.guestLinks && (
            <li className="userbar__item">
              <a href="/acceder" aria-current={currentPath === '/acceder' ? 'page' : undefined}>
                Acceder
              </a>
              <span aria-hidden="true"> / </span>
              <a href="/registro" aria-current={currentPath === '/registro' ? 'page' : undefined}>
                Registro
              </a>
            </li>
          )}
          {show.panel && (
            <li className="userbar__item">
              <a className="userbar__panel" href="/admin/">
                Admin
              </a>
            </li>
          )}
          {show.membersMenu && (
            <Dropdown
              id="nav-area-socios"
              className="userbar__item"
              label={MEMBERS_MENU.label}
              items={MEMBERS_MENU.children}
              open={openId === MEMBERS_MENU.label}
              onOpenChange={setOpen(MEMBERS_MENU.label)}
              currentPath={currentPath}
            />
          )}
          {show.account && (
            <li className="userbar__item">
              <a href="/cuenta" aria-current={currentPath === '/cuenta' ? 'page' : undefined}>
                Mi cuenta
              </a>
            </li>
          )}
          {show.join && (
            <li className="userbar__item">
              <a className="btn" href="/hazte-socio">
                Hazte socio
              </a>
            </li>
          )}
        </ul>
      </div>
      <nav
        ref={navRef}
        aria-label="Principal"
        className={`nav${hydrated ? ' nav--js' : ''}${mobileOpen ? ' nav--open' : ''}`}
      >
        <button
          type="button"
          className="nav__burger"
          aria-expanded={mobileOpen}
          aria-controls="nav-panel"
          onClick={() => setMobileOpen((v) => !v)}
        >
          <span className="nav__burger-icon" aria-hidden="true" />
          <span>Menú</span>
        </button>
        <div id="nav-panel" className="nav__panel">
          <ul className="nav__list">
            {items.map((item) =>
              item.children ? (
                <Dropdown
                  key={item.label}
                  id={navId(item.label)}
                  label={item.label}
                  parent={item}
                  items={item.children}
                  open={openId === item.label}
                  onOpenChange={setOpen(item.label)}
                  currentPath={currentPath}
                />
              ) : (
                <li key={item.label} className="nav__item">
                  <a {...linkProps(item, currentPath)}>{item.label}</a>
                </li>
              ),
            )}
          </ul>
        </div>
      </nav>
    </>
  );
}
